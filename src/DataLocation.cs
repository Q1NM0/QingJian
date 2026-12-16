using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace QingJian
{
    // Settings are per Windows user, even when a portable copy or scheduled task
    // launches from another directory. Only the location is stored in HKCU.
    internal static class DataLocation
    {
        const string Preference=@"Software\QingJian", Setting="DataDirectory", Marker=".qingjian-data";
        const string Package="QingJian.15a18e90-9bbd-490e-8f85-d3e6568bdd4b";
        const StringComparison Eq=StringComparison.OrdinalIgnoreCase;
        static readonly string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        static readonly string original=Path.Combine(local,"QingJian");
        static readonly string publisher=Path.Combine(local,"QingJianPublisher");
        static readonly SecurityIdentifier user=WindowsIdentity.GetCurrent().User;
        static volatile string active, configuredPublisher, installed, sandbox, sandboxSetting;
        static volatile string[] previous=new string[0];
        static EventWaitHandle session;

        internal static string DefaultDirectory {get{return SafeStore.TestRoot??original;}}
        internal static string CurrentDirectory {get{return sandbox==SafeStore.TestRoot && active!=null?active:DefaultDirectory;}}
        internal static string ConfiguredDirectory
        {
            get
            {
                if(SafeStore.TestRoot!=null)return sandbox==SafeStore.TestRoot?sandboxSetting??DefaultDirectory:DefaultDirectory;
                using(var key=Registry.CurrentUser.OpenSubKey(Preference,false))
                {
                    object value=key==null?null:key.GetValue(Setting,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                    if(value==null)return DefaultDirectory;
                    if(!(value is string) || String.IsNullOrWhiteSpace((string)value))throw new IOException("数据位置配置无效。");
                    return (string)value;
                }
            }
        }
        internal static bool Protected(string path)
        {
            if(SafeStore.Below(path,CurrentDirectory) || SafeStore.Below(path,DefaultDirectory) ||
               SafeStore.Below(path,publisher) || (configuredPublisher!=null && SafeStore.Below(path,configuredPublisher)) ||
               (installed!=null && SafeStore.Below(path,installed)))return true;
            foreach(var prior in previous)if(SafeStore.Below(path,prior))return true;
            return false;
        }

        // A named event is a shared process lease. It vanishes at the last close,
        // including crashes. A short mutex serializes startup and lease upgrades.
        static string Scope {get{return @"Global\QingJian.Data."+user.Value+
            (SafeStore.TestRoot==null?"":".Test."+DefaultDirectory.ToUpperInvariant().GetHashCode().ToString("X8"));}}
        static void Guard(bool exclusive,Action action)
        {
            lock(SafeStore.gate)
            {
                bool created,held=false;
                var rights=new MutexSecurity();
                rights.AddAccessRule(new MutexAccessRule(user,MutexRights.FullControl,AccessControlType.Allow));
                using(var mutex=new Mutex(false,Scope+".Lock",out created,rights))
                {
                    try
                    {
                        try {held=mutex.WaitOne(3000);} catch(AbandonedMutexException){held=true;}
                        if(!held)throw new IOException("另一个轻检正在切换数据目录，请稍后重试。");
                        if(session!=null)session.Dispose();
                        var access=new EventWaitHandleSecurity();
                        access.AddAccessRule(new EventWaitHandleAccessRule(user,EventWaitHandleRights.FullControl,AccessControlType.Allow));
                        session=new EventWaitHandle(false,EventResetMode.ManualReset,Scope+".Session",out created,access);
                        if(exclusive && !created)throw new IOException("请先关闭其他轻检窗口，等待定时体检结束后再更改数据位置。");
                        action();
                    }
                    catch(IOException){throw;}
                    catch(Exception ex){throw new IOException("轻检无法使用此数据位置。"+ex.GetBaseException().Message,ex);}
                    finally{if(held)mutex.ReleaseMutex();}
                }
            }
        }

        static void ReadLocations()
        {
            if(sandbox!=SafeStore.TestRoot)
            {
                active=sandboxSetting=configuredPublisher=installed=null;
                previous=new string[0];sandbox=SafeStore.TestRoot;
            }
            if(SafeStore.TestRoot!=null)return;
            using(var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\"+Package,false))
            {
                installed=key!=null && key.GetValue("QingJianPackage") as string==Package?
                    key.GetValue("InstallLocation",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string:null;
                if(!UpgradeBackup.LocalSyntax(installed) || installed.Length<=3)installed=null;
            }
            using(var key=Registry.CurrentUser.OpenSubKey(Preference,false))
            {
                configuredPublisher=key==null?null:key.GetValue("PublisherDirectory",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                if(!UpgradeBackup.LocalSyntax(configuredPublisher) || configuredPublisher.Length<=3)configuredPublisher=null;
                var old=key==null?null:key.GetValue("PreviousDataDirectories") as string[];
                previous=old==null?new string[0]:old.Where(p=>UpgradeBackup.LocalSyntax(p)&&p.Length>3).ToArray();
            }
        }
        static void Commit(string target,string prior)
        {
            var old=previous.Where(p=>!p.Equals(target,Eq)).ToList();
            if(!String.IsNullOrEmpty(prior) && !prior.Equals(DefaultDirectory,Eq) && !old.Contains(prior,StringComparer.OrdinalIgnoreCase))old.Add(prior);
            if(SafeStore.TestRoot!=null)sandboxSetting=target;
            else using(var key=Registry.CurrentUser.CreateSubKey(Preference))
            {
                if(old.Count>0 || previous.Length>0)key.SetValue("PreviousDataDirectories",old.ToArray(),RegistryValueKind.MultiString);
                if(target.Equals(DefaultDirectory,Eq))key.DeleteValue(Setting,false);
                else key.SetValue(Setting,target,RegistryValueKind.String);
            }
            previous=old.ToArray();active=target;SafeStore.ReloadExclusions();
        }

        internal static void Initialize()
        {
            Guard(false,delegate{
                ReadLocations();
                string path=Normalize(ConfiguredDirectory);
                ValidateSource(path,true);
                active=path;SafeStore.ReloadExclusions();
            });
        }
        // Only after explicit confirmation. Never create an empty replacement at
        // a missing location or silently change the user's preference.
        internal static void RecoverDefault()
        {
            Guard(true,delegate{
                ReadLocations();
                string path=Normalize(DefaultDirectory);
                ValidateSource(path,true);
                string old=null;
                // Malformed prior settings must not prevent an explicit reset.
                try {old=Normalize(ConfiguredDirectory);}catch(IOException){}catch(ArgumentException){}catch(NotSupportedException){}
                Commit(path,old);
            });
        }
        internal static void ResetToDefault(){Change(DefaultDirectory);}
        internal static void UseExisting(string target)
        {
            Guard(true,delegate{
                ReadLocations();
                target=Normalize(target);
                if(target.Equals(DefaultDirectory,Eq))throw new IOException("请选择以前使用过的自定义数据目录。");
                ValidateSource(target,true);
                InspectOrCopy(target,null);
                var excluded=Path.Combine(target,"exclude.txt");
                if(File.Exists(excluded))
                    foreach(var line in File.ReadLines(excluded,Encoding.UTF8))if(line.Length!=0)SafeStore.Normal(line);
                ValidateSource(target,false);
                if(!CurrentDirectory.Equals(target,Eq))Commit(target,CurrentDirectory);
            });
        }

        static bool Overlap(string a,string b){return SafeStore.Below(a,b)||SafeStore.Below(b,a);}
        static string Normalize(string value)
        {
            string path=SafeStore.Normal(value);
            if(path.Length<=3 || !UpgradeBackup.LocalSyntax(path) || !DiskCatalog.IsReady(Path.GetPathRoot(path)))
                throw new IOException("请选择本机固定磁盘上的独立文件夹，不能选择根目录、网络或特殊路径。");
            if(path.Equals(DefaultDirectory,Eq))return path;
            if(path.Length>150)throw new IOException("数据目录路径请控制在 150 个字符以内，为备份及记录预留空间。");
            var program=System.Reflection.Assembly.GetExecutingAssembly().Location;
            var folder=Path.GetDirectoryName(program);
            if(Overlap(path,DefaultDirectory) || Overlap(path,publisher) ||
                (configuredPublisher!=null && Overlap(path,configuredPublisher)) || (installed!=null && Overlap(path,installed)) ||
                SafeStore.Below(program,path) || (File.Exists(Path.Combine(folder,"QingJian.install")) && SafeStore.Below(path,folder)) ||
                path.IndexOf(@"\.QingJian-Vault-",Eq)>=0 || path.IndexOf(@"\QingJian-Drivers-",Eq)>=0 ||
                path.IndexOf(@"\$Recycle.Bin",Eq)>=0 || path.IndexOf(@"\System Volume Information",Eq)>=0)
                throw new IOException("请选择独立的数据目录，避开程序、隔离区、密钥和原默认目录。");
            foreach(var location in new[]{Environment.SpecialFolder.Windows,Environment.SpecialFolder.ProgramFiles,
                Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.CommonApplicationData})
            {
                var root=Environment.GetFolderPath(location);
                if(root.Length>3 && Overlap(path,root))throw new IOException("请选择系统和公共程序目录以外的本机文件夹。");
            }
            return path;
        }
        static DirectorySecurity PrivateAccess()
        {
            var rights=new DirectorySecurity();
            rights.SetAccessRuleProtection(true,false);rights.SetOwner(user);
            rights.AddAccessRule(new FileSystemAccessRule(user,FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
            return rights;
        }
        static void VerifyAccess(string folder)
        {
            var acl=Directory.GetAccessControl(folder);
            if(!acl.GetOwner(typeof(SecurityIdentifier)).Equals(user) || !acl.AreAccessRulesProtected ||
               acl.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                    .Any(r=>r.AccessControlType==AccessControlType.Allow && !user.Equals(r.IdentityReference)))
                throw new IOException("数据目录缺少当前账户的专用权限，请选择支持 Windows 权限的磁盘和独立目录。");
        }
        static void Probe(string path)
        {
            var temp=Path.Combine(path,Guid.NewGuid().ToString("N")+".new");
            using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.DeleteOnClose))f.WriteByte(0);
        }
        static string Identity(string path){return "QingJian.Data.v1\n"+path.ToUpperInvariant();}
        // If a drive is removed while the app is open, do not re-create the
        // custom folder on a new disk that happens to get the same drive letter.
        internal static void CheckCurrent()
        {
            string path=CurrentDirectory;
            if(!path.Equals(DefaultDirectory,Eq))ValidateSource(path,false);
        }
        static void ValidateSource(string path,bool probe)
        {
            bool standard=path.Equals(DefaultDirectory,Eq);
            try{UpgradeBackup.RequireLocal(path,true);}
            catch(FileNotFoundException){if(standard)return;throw;}
            catch(DirectoryNotFoundException){if(standard)return;throw;}
            if(!standard)
            {
                VerifyAccess(path);
                string marker=Path.Combine(path,Marker);
                UpgradeBackup.RequireLocal(marker,false);
                using(var file=File.OpenRead(marker))
                using(var reader=new BinaryReader(file))
                {
                    if(!SafeStore.SingleLink(file) || file.Length>8192 ||
                       Encoding.UTF8.GetString(ProtectedData.Unprotect(reader.ReadBytes((int)file.Length),null,DataProtectionScope.CurrentUser))!=Identity(path))
                        throw new IOException("无法确认原数据目录，请重新连接原磁盘。");
                }
                if(probe)Probe(path);
            }
        }
        static void PrepareEmpty(string path)
        {
            SafeStore.CheckDir(Path.GetDirectoryName(path),true);
            if(Directory.Exists(path))
            {
                UpgradeBackup.RequireLocal(path,true);
                if(Directory.EnumerateFileSystemEntries(path).Any())throw new IOException("目标目录已有内容，请选择新建或空的专用目录。");
                var owner=Directory.GetAccessControl(path).GetOwner(typeof(SecurityIdentifier));
                if(!user.Equals(owner))throw new IOException("目标目录不属于当前账户，请指定一个尚不存在的新目录。");
                Directory.SetAccessControl(path,PrivateAccess());
            }
            else Directory.CreateDirectory(path,PrivateAccess());
            UpgradeBackup.RequireLocal(path,true);VerifyAccess(path);Probe(path);
        }

        static IEnumerable<string> Contents(string path,int level)
        {
            if(level>24)throw new IOException("数据目录的层级过深，切换已停止。");
            UpgradeBackup.RequireLocal(path,true);
            foreach(string entry in Directory.EnumerateFileSystemEntries(path))
            {
                string name=Path.GetFileName(entry);
                if(level==0 && (name.Equals(Marker,Eq) || name.Equals("Vault",Eq) || name.Equals("Updates",Eq) || name.EndsWith(".new",Eq)))continue;
                bool folder=(File.GetAttributes(entry)&FileAttributes.Directory)!=0;
                UpgradeBackup.RequireLocal(entry,folder);
                yield return entry;
                if(folder)foreach(string child in Contents(entry,level+1))yield return child;
            }
        }
        // Reopening an existing folder probes all persistent files but does not
        // merge their contents. A copy keeps read leases through verification.
        static void InspectOrCopy(string source,string target)
        {
            var entries=Directory.Exists(source)?Contents(source,0).OrderBy(x=>x,StringComparer.Ordinal).ToArray():new string[0];
            var locks=new Dictionary<string,FileStream>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach(var entry in entries)
                {
                    if(target!=null && !UpgradeBackup.LocalSyntax(target+entry.Substring(source.Length)))
                        throw new IOException("目标路径过长，请选择更短的数据目录。");
                    if(Directory.Exists(entry))continue;
                    UpgradeBackup.RequireLocal(entry,false);
                    var input=new FileStream(entry,FileMode.Open,FileAccess.Read,FileShare.Read);
                    locks.Add(entry,input);
                    if(!SafeStore.SingleLink(input))throw new IOException("数据包含链接，未切换目录。");
                    if(target==null)input.CopyTo(Stream.Null);
                }
                if(target!=null)PrepareEmpty(target);
                if(target!=null)foreach(var entry in entries)
                {
                    var dest=target+entry.Substring(source.Length);
                    FileStream input;
                    if(!locks.TryGetValue(entry,out input)){SafeStore.CheckDir(dest,true);continue;}
                    SafeStore.CheckDir(Path.GetDirectoryName(dest),false);
                    using(var output=new FileStream(dest,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {input.CopyTo(output);output.Flush(true);}
                    input.Position=0;
                    using(var sha=SHA256.Create())
                    using(var copy=File.OpenRead(dest))
                        if(!SafeStore.SingleLink(copy) || !sha.ComputeHash(input).SequenceEqual(sha.ComputeHash(copy)))
                            throw new IOException("复制后文件校验失败，原数据已保留。");
                }
                if(Directory.Exists(source) && !entries.SequenceEqual(Contents(source,0).OrderBy(x=>x,StringComparer.Ordinal)))
                    throw new IOException("复制时数据目录发生了变化，请关闭其他轻检后重试。");
            }
            finally{foreach(var input in locks.Values)input.Dispose();}
        }
        internal static void Change(string target)
        {
            Guard(true,delegate{
                ReadLocations();
                string source=Normalize(ConfiguredDirectory);
                if(!source.Equals(CurrentDirectory,Eq))throw new IOException("当前数据位置已变化，请重启轻检。");
                target=Normalize(target);
                ValidateSource(source,false);
                if(source.Equals(target,Eq))return;
                if(Overlap(source,target) || previous.Any(p=>Overlap(p,target)))
                    throw new IOException("目标和原数据或历史备份目录不能互相包含。");
                InspectOrCopy(source,target);
                if(!target.Equals(DefaultDirectory,Eq))
                {
                    byte[] receipt=ProtectedData.Protect(Encoding.UTF8.GetBytes(Identity(target)),null,DataProtectionScope.CurrentUser);
                    using(var file=new FileStream(Path.Combine(target,Marker),FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {file.Write(receipt,0,receipt.Length);file.Flush(true);}
                }
                ValidateSource(target,true);
                Commit(target,source);
            });
        }
    }
}
