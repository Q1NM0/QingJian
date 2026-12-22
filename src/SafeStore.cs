using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace QingJian
{
    // Isolate on the same volume. Create authenticated recovery metadata before the rename.
    internal static class SafeStore
    {
        static readonly StringComparison Eq=StringComparison.OrdinalIgnoreCase;
        static readonly string program=System.Reflection.Assembly.GetExecutingAssembly().Location;
        static readonly bool installed=File.Exists(Path.Combine(Path.GetDirectoryName(program),"QingJian.install"));
        static readonly string programFolder=Path.GetDirectoryName(program);
        static readonly byte[] purpose=Encoding.UTF8.GetBytes("QingJian Vault 2");
        internal static readonly object gate=new object();
        internal static string TestRoot=null;
        internal static string Data { get { return DataLocation.CurrentDirectory; } }
        static volatile string[] excluded;
        static string[] ActiveExclusions { get {return excluded??(excluded=ReadExclusions());} }
        internal static string[] Exclusions { get {return (string[])ActiveExclusions.Clone();} }
        internal static void ReloadExclusions(bool strict=false) {excluded=ReadExclusions(strict);}
        internal static bool Below(string path,string root)
        {
            return path.StartsWith(root,Eq) && (path.Length==root.Length || root.EndsWith("\\") || path[root.Length]=='\\');
        }
        static readonly HashSet<string> sensitive=new HashSet<string>(StringComparer.OrdinalIgnoreCase){
            ".kdbx",".key",".pem",".pfx",".p12",".gpg",".asc",".wallet",".db",".sqlite",".sqlite3",".mdb",
            ".accdb",".pst",".ost",".bak",".vhd",".vhdx",".vmdk",".sql",".qjf",".qji",".qjs",".qjr",
            ".doc",".docx",".docm",".dot",".dotx",".dotm",".xls",".xlsx",".xlsb",".xlsm",".xlt",".xltx",
            ".ppt",".pptx",".pptm",".pps",".ppsx",".potx",".odt",".odp",".ods",".odg",".wps",".wpt",
            ".et",".ett",".dps",".dpt",".rtf",".pdf",".csv",".one",".vsdx",".pages",".numbers",".keynote",
            ".sav",".save",".gsv",".sgm",".ess",".fos",".sl2",".rpgsave",".mcworld",".bson",".qmsg",
            ".db-wal",".db-shm",".db-journal",".sqlite-wal",".sqlite-shm",".sqlite-journal",".edb",".db3",
            ".kdb",".1pux",".1pif",".opvault",".psafe3",".pwm",".keyx",".ppk",".srm",".sav2",".sav3",".dsv",".rsv",".rxdata",".rvdata2"
        };
        static readonly HashSet<string> documents=new HashSet<string>(StringComparer.OrdinalIgnoreCase){
            ".doc",".docx",".docm",".xlsx",".xls",".xlsm",".ppt",".pptx",".csv",".pdf",".wps",".et",".odt",
            ".rtf",".txt",".md",".zip",".rar",".7z",".jpg",".jpeg",".png",".mp4",".mov",".psd",".dwg"
        };
        static readonly string[] criticalNames={"钱包","助记词","私钥","密钥","身份证","密码","财务","发票","合同","重要资料",
            "毕业论文","备份","password","wallet","recovery key","id_rsa","id_ed25519","seed phrase",
            "Login Data","Web Data","logins.json","key4.db","key3.db","credentials.json","recovery codes","私聊记录","恢复密钥"};
        static readonly string[] personalData={
            @"\Saved Games\",@"\SaveGames\",@"\SaveData\",@"\GameSaves\",@"\Saves\",@"\My Games\",
            @"\.ssh\",@"\.gnupg\",@"\.aws\",@"\Microsoft\Credentials\",@"\Microsoft\Vault\",@"\Microsoft\Protect\",
            @"\KeePass\",@"\1Password\",@"\Bitwarden\",@"\Signal\sql\",@"\WeChat Files\Msg\",@"\Msg\",
            @"\Rockstar Games\Profiles\",@"\remote\saves\",@"\savegame\",@"\Uplay\savegames\",
            @"\Steam\userdata\",@"\Steam\steamapps\compatdata\",@"\.minecraft\saves\",@"\游戏存档\",@"\存档\",
            @"\MsgAttach\",@"\db_storage\",@"\nt_qq\nt_data\Msg\",@"\MsgBackup\",@"\聊天记录\",@"\ChatHistory\",
            @"\WeChat\Msg\",@"\Weixin\Msg\",@"\QQ\Msg\",@"\Telegram Desktop\tdata\",@"\WhatsApp\Databases\"
        };
        static readonly string[] chatHomes={@"\WeChat Files\",@"\xwechat_files\",@"\Tencent Files\"};
        static readonly string[] chatCaches={@"\Cache\",@"\Code Cache\",@"\GPUCache\",@"\Cache_Data\",@"\HttpCache\"};
        static bool ChatData(string path,string name)
        {
            foreach(string home in chatHomes)
            {
                int start=path.IndexOf(home,Eq);
                if(start<0)continue;
                // Only common scratch files inside a specific cache under the account folder are candidates.
                // User media, unknown formats, message folders and database sidecars stay protected.
                if(!name.EndsWith(".tmp",Eq) && !name.EndsWith(".temp",Eq) && !name.EndsWith(".cache",Eq))return true;
                foreach(string folder in chatCaches)
                    if(path.IndexOf(folder,start+home.Length-1,Eq)>=0)return false;
                return true;
            }
            return false;
        }
        internal static bool Important(string path,bool automatic)
        {
            if(String.IsNullOrEmpty(path))return true;
            foreach(string part in personalData)if(path.IndexOf(part,Eq)>=0)return true;
            string name=Path.GetFileName(path);
            if(ChatData(path,name))return true;
            foreach(var word in criticalNames)
                if(path.IndexOf(word,Eq)>=0)return true;
            // Look through temporary suffixes such as .docx.tmp and .key.bak.
            while(name.Length!=0)
            {
                string ext=Path.GetExtension(name);
                if(String.IsNullOrEmpty(ext))break;
                if(sensitive.Contains(ext) || (automatic && documents.Contains(ext)))return true;
                name=Path.GetFileNameWithoutExtension(name);
            }
            return false;
        }
        // Probe only the existing local file. No content read, hydration, or closing other programs.
        internal static bool InUse(string path)
        {
            if(String.IsNullOrEmpty(path) || path.Length<4 || path[1]!=':' || path[2]!='\\')return false;
            bool busy;
            using(Probe(path,out busy))return busy;
        }
        static SafeFileHandle Probe(string path,out bool busy)
        {
            const uint openReparsePoint=0x00200000, noRecall=0x00100000;
            var handle=CreateFile(path,0x80000000,0,IntPtr.Zero,3,openReparsePoint|noRecall,IntPtr.Zero);
            int code=handle.IsInvalid?Marshal.GetLastWin32Error():0;
            busy=code==32 || code==33 || code==1224;
            return handle;
        }
        internal static bool CheckSnapshot(Finding item,out bool busy)
        {
            using(var handle=Probe(item.Path,out busy))
                return !handle.IsInvalid && item.Bytes.HasValue && item.ModifiedLocal.HasValue &&
                       Matches(handle,item.Bytes.Value,item.ModifiedLocal.Value.ToFileTime());
        }
        public static bool IsProtected(string path)
        {
            if(String.IsNullOrEmpty(path) || path.Length<3) return true;
            if(path.Equals(program,Eq) || (installed && Below(path,programFolder)) || DataLocation.Protected(path) || path.IndexOf(@"\.QingJian-Vault-",Eq)>=0 ||
                path.IndexOf(@"\QingJian-Drivers-",Eq)>=0) return true;
            foreach(string root in ActiveExclusions) if(Below(path,root))return true;
            return false;
        }
        // A missing list is empty. Failure to read an existing one must block edits and cleanup.
        internal static string[] ReadProtection(string name,bool strict)
        {
            try
            {
                DataLocation.CheckCurrent();
                string file=Path.Combine(Data,name);
                if((File.GetAttributes(file)&(FileAttributes.Directory|FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                    throw new IOException("保护名单不是可用的本地文件。");
                return File.ReadAllLines(file,new UTF8Encoding(false,true)).Where(x=>x.Length>0).ToArray();
            }
            catch(FileNotFoundException){return new string[0];}
            catch(DirectoryNotFoundException){return new string[0];}
            catch(Exception ex)
            {
                if(strict)throw new IOException("无法读取保护或忽略名单，操作已停止。"+ex.Message,ex);
                return new string[0];
            }
        }
        internal static string[] ReadExclusions(bool strict=false)
        {
            var paths=ReadProtection("exclude.txt",strict);
            if(strict)return paths.Select(Normal).ToArray();
            return paths.Where(x=>x.Length>=3).ToArray();
        }
        internal static void SaveExclusions(IEnumerable<string> paths)
        {
            var items=paths.Select(Normal).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            Write("exclude.txt",String.Join("\r\n",items));
            excluded=items;
        }
        internal static string Normal(string name)
        {
            if (String.IsNullOrWhiteSpace(name) || name.Length<3 || name[1]!=':' || name[2]!='\\' ||
                !Char.IsLetter(name[0]) || name.IndexOf(':',2)>=0 || name.IndexOfAny(new[]{'\n','\r','\0'})>=0)
                throw new IOException("请指定本机磁盘上的完整路径。");
            string path=Path.GetFullPath(name);
            if(!String.Equals(path,name,Eq) || path.Length>=260)throw new IOException("路径有歧义或过长，已保留原文件。");
            return path.Length>3?path.TrimEnd('\\'):path;
        }
        internal static void CheckDir(string path,bool create)
        {
            path=Normal(path);
            if(create && Below(path,Data))DataLocation.CheckCurrent();
            string current=path.Substring(0,3);
            foreach(string segment in path.Substring(3).Split(new[]{'\\'},StringSplitOptions.RemoveEmptyEntries))
            {
                current=Path.Combine(current,segment);
                if(create && !Directory.Exists(current))Directory.CreateDirectory(current);
                if((File.GetAttributes(current)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=FileAttributes.Directory)
                    throw new IOException("目录包含链接或不可用，操作已停止。");
            }
        }
        internal static void Write(string name,string value)
        {
            if(SafeLaunch.Store(name,value))return;
            lock(gate)
            {
                CheckDir(Data,true);
                string temp=Path.Combine(Data,Guid.NewGuid().ToString("N")+".new"), file=Path.Combine(Data,name);
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    var bytes=Encoding.UTF8.GetBytes(value);stream.Write(bytes,0,bytes.Length);stream.Flush(true);
                }
                if(File.Exists(file))
                {
                    if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)throw new IOException("配置不是普通文件。");
                    File.Replace(temp,file,null);
                }
                else File.Move(temp,file);
            }
        }
        internal static string Read(string name)
        {
            string temporary;
            if(SafeLaunch.Read(name,out temporary))return temporary;
            try{DataLocation.CheckCurrent();return File.ReadAllText(Path.Combine(Data,name),Encoding.UTF8);}catch{return "";}
        }
        internal static void History(string kind,string name,long size=0)
        {
            lock(gate)
            {
                CheckDir(Data,true);
                string log=Path.Combine(Data,"operations.tsv");
                if(File.Exists(log) && (File.GetAttributes(log)&FileAttributes.ReparsePoint)!=0)throw new IOException("无法验证历史文件。");
                string row=DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")+"\t"+kind+"\t"+size+"\t"+
                    name.Replace("\t"," ").Replace("\r"," ").Replace("\n"," ")+"\r\n";
                using(var s=new FileStream(log,FileMode.Append,FileAccess.Write,FileShare.Read))
                {
                    byte[] line=Encoding.UTF8.GetBytes(row);s.Write(line,0,line.Length);s.Flush(true);
                }
            }
        }
        internal static void Log(string kind,string name,long size=0)
        {
            try{History(kind,name,size);}catch{}
        }

        internal sealed class Entry
        {
            internal string Id,Original,Reason,Digest,Folder,BatchId;
            internal long Size,Time;
            internal DateTime Stored;
            internal string Payload {get{return Path.Combine(Folder,Id+".qjf");}}
            internal string Index {get{return Path.Combine(Folder,Id+".qji");}}
            public override string ToString(){return Stored.ToLocalTime().ToString("MM-dd HH:mm")+"     "+Format.Size(Size)+"     "+Original;}
        }
        static string Vault(string drive,bool create)
        {
            var sid=WindowsIdentity.GetCurrent().User;
            // Keep 2.2 vaults on their original volume. Moving preferences must never
            // copy isolated payloads to another disk or break old recovery records.
            string home=DataLocation.DefaultDirectory;
            string dir=home.StartsWith(drive,Eq)?Path.Combine(home,"Vault"):Path.Combine(drive,".QingJian-Vault-"+sid.Value);
            if(!Directory.Exists(dir))
            {
                if(!create)return null;
                CheckDir(Path.GetDirectoryName(dir),true);
                var acl=new DirectorySecurity();
                acl.SetAccessRuleProtection(true,false);
                acl.SetOwner(sid);
                acl.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
                Directory.CreateDirectory(dir,acl);
            }
            CheckDir(dir,false);
            var security=Directory.GetAccessControl(dir);
            if(!security.GetOwner(typeof(SecurityIdentifier)).Equals(sid) || !security.AreAccessRulesProtected)
                throw new IOException("无法验证当前用户的专用隔离目录。请检查磁盘权限。");
            foreach(FileSystemAccessRule rule in security.GetAccessRules(true,true,typeof(SecurityIdentifier)))
                if(rule.AccessControlType==AccessControlType.Allow && !sid.Equals(rule.IdentityReference))
                    throw new IOException("隔离目录权限与预期不符。");
            return dir;
        }
        static void Save(Entry e)
        {
            using(var m=new MemoryStream())
            using(var w=new BinaryWriter(m,Encoding.UTF8))
            {
                w.Write(e.Id);w.Write(e.Original);w.Write(e.Size);w.Write(e.Time);w.Write(e.Digest);w.Write(e.Stored.Ticks);w.Write(e.Reason);
                if(!String.IsNullOrEmpty(e.BatchId))w.Write(e.BatchId);
                w.Flush();
                var bytes=ProtectedData.Protect(m.ToArray(),purpose,DataProtectionScope.CurrentUser);
                using(var f=new FileStream(e.Index,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                { f.Write(bytes,0,bytes.Length);f.Flush(true); }
            }
        }
        static Entry Load(string file)
        {
            var info=new FileInfo(file);
            if(info.Length>128*1024 || (info.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("恢复信息异常。");
            byte[] bytes;
            using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var input=new BinaryReader(stream))
            {
                if(!SingleLink(stream) || stream.Length>128*1024)throw new IOException("恢复信息异常。");
                bytes=ProtectedData.Unprotect(input.ReadBytes((int)stream.Length),purpose,DataProtectionScope.CurrentUser);
            }
            using(var r=new BinaryReader(new MemoryStream(bytes),Encoding.UTF8))
            {
                var e=new Entry{Id=r.ReadString(),Original=Normal(r.ReadString()),Size=r.ReadInt64(),Time=r.ReadInt64(),
                    Digest=r.ReadString(),Stored=new DateTime(r.ReadInt64(),DateTimeKind.Utc),Reason=r.ReadString(),Folder=info.DirectoryName};
                Guid id;
                if(r.BaseStream.Position<r.BaseStream.Length)
                {
                    e.BatchId=r.ReadString();
                    if(!Guid.TryParseExact(e.BatchId,"N",out id) || r.BaseStream.Position!=r.BaseStream.Length)
                        throw new IOException("恢复批次异常。");
                }
                if(!Guid.TryParseExact(e.Id,"N",out id) || !String.Equals(e.Index,file,Eq) ||
                    !e.Original.StartsWith(Path.GetPathRoot(file),Eq))throw new IOException("恢复记录不匹配。");
                return e;
            }
        }
        public static List<Entry> List(out int errors,CancellationToken token=default(CancellationToken))
        {
            var list=new List<Entry>();errors=0;
            foreach(string drive in TestRoot!=null?new[]{Path.GetPathRoot(TestRoot)}:DiskCatalog.ReadyRoots())
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    string dir=Vault(drive,false);
                    if(dir==null)continue;
                    foreach(string file in Directory.EnumerateFiles(dir,"*.qji"))
                    {
                        token.ThrowIfCancellationRequested();
                        try {var e=Load(file);if(File.Exists(e.Payload))list.Add(e);else errors++;}
                        catch{errors++;}
                    }
                }
                catch(OperationCanceledException){throw;}
                catch{errors++;}
            }
            return list.OrderByDescending(e=>e.Stored).ToList();
        }
        public static void Put(string path,long bytes,DateTime modifiedUtc,string reason,string expectedHash=null)
        {
            path=Normal(path);
            if(IsProtected(path)||Important(path,false)||!DiskCatalog.IsReady(Path.GetPathRoot(path)))throw new IOException("路径受保护或磁盘不可用。");
            CheckDir(Path.GetDirectoryName(path),false);
            if(InUse(path))throw new IOException("文件可能正在使用，已跳过。请关闭相关软件后重新扫描。");
            string dir=Vault(Path.GetPathRoot(path),true);
            var e=new Entry{Id=Guid.NewGuid().ToString("N"),Original=path,Reason=reason??"文件清理",Stored=DateTime.UtcNow,
                Size=bytes,Time=modifiedUtc.ToUniversalTime().ToFileTimeUtc(),Folder=dir,BatchId=CleanupBatch.Active};
            using(var f=Lock(path,e))
            {
                e.Digest=Hash(f);
                if(expectedHash!=null && !String.Equals(expectedHash,e.Digest,Eq))
                    throw new IOException("文件内容在复核后改变，已跳过。");
                Save(e);
                VerifiedEntry(e);
                try {Rename(f.SafeFileHandle,e.Payload);}
                catch{try{File.Delete(e.Index);}catch{}throw;}
            }
            Log("移入隔离区",path,bytes);
        }
        static Entry VerifiedEntry(Entry item)
        {
            string vault=Vault(Path.GetPathRoot(item.Original),false);
            if(!String.Equals(vault,item.Folder,Eq))throw new IOException("无法验证隔离目录。");
            var e=Load(item.Index);
            if(e.Original!=item.Original || e.Digest!=item.Digest || e.Size!=item.Size || e.Time!=item.Time || e.BatchId!=item.BatchId ||
                IsProtected(e.Original))throw new IOException("记录改变或原位置已受保护。");
            return e;
        }
        internal static void CheckRestore(Entry item,CancellationToken token)
        {
            var e=VerifiedEntry(item);
            CheckDir(Path.GetDirectoryName(e.Original),false);
            try
            {
                File.GetAttributes(e.Original);
                throw new IOException("原位置已有同名文件或目录。");
            }
            catch(FileNotFoundException){}
            using(var f=Lock(e.Payload,e,true))
            using(var sha=SHA256.Create())
            {
                byte[] buffer=new byte[65536];
                int length;
                while((length=f.Read(buffer,0,buffer.Length))>0)
                {
                    token.ThrowIfCancellationRequested();
                    sha.TransformBlock(buffer,0,length,buffer,0);
                }
                sha.TransformFinalBlock(buffer,0,0);
                if(BitConverter.ToString(sha.Hash).Replace("-","")!=e.Digest)
                    throw new IOException("隔离文件内容校验失败。");
            }
        }
        public static void Finish(Entry item,bool purge)
        {
            var e=VerifiedEntry(item);
            using(var f=Lock(e.Payload,e))
            {
                if(Hash(f)!=e.Digest)throw new IOException("校验失败，已保留隔离副本。");
                if(purge)
                {
                    History("准备彻底清理",e.Original,e.Size);
                    if(!SetFileInformationByHandle(f.SafeFileHandle,4,new byte[]{1},1))throw new Win32Exception();
                }
                else
                {
                    CheckDir(Path.GetDirectoryName(e.Original),false);
                    if(File.Exists(e.Original)||Directory.Exists(e.Original))throw new IOException("原位置已有同名文件，不会覆盖。");
                    Rename(f.SafeFileHandle,e.Original);
                }
            }
            if(File.Exists(e.Payload))throw new IOException("未能确认结果，请重新打开隔离区。");
            Log(purge?"彻底清理":"还原文件",e.Original,e.Size);
            try{File.Delete(e.Index);}catch{}
        }
        static string Hash(Stream file)
        {
            using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(file)).Replace("-","");
        }
        [StructLayout(LayoutKind.Sequential)]
        struct FileInfoNative
        {
            public uint Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
            public uint Volume, SizeHi, SizeLo, LinkCount, IndexHi, IndexLo;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern SafeFileHandle CreateFile(string name,uint access,uint share,IntPtr sa,uint creation,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle h,out FileInfoNative info);
        internal static bool SingleLink(FileStream file)
        {
            FileInfoNative info;
            return GetFileInformationByHandle(file.SafeFileHandle,out info) && info.LinkCount==1 &&
                (info.Attributes&(uint)(FileAttributes.ReparsePoint|FileAttributes.Directory|FileAttributes.Offline))==0;
        }
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle h,int kind,byte[] data,int bytes);
        static bool Matches(SafeFileHandle h,long size,long time)
        {
            FileInfoNative info;
            const FileAttributes bad=FileAttributes.Directory|FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System|
                FileAttributes.Offline|FileAttributes.Encrypted|FileAttributes.ReadOnly;
            return GetFileInformationByHandle(h,out info) && info.LinkCount==1 && (info.Attributes&((uint)bad|0x440000))==0 &&
                (((long)info.SizeHi<<32)|info.SizeLo)==size &&
                (((long)info.Written.dwHighDateTime<<32)|(uint)info.Written.dwLowDateTime)==time;
        }
        static FileStream Lock(string name,Entry e,bool readOnly=false)
        {
            var h=CreateFile(name,readOnly?0x80000000u:0x80010000u,0,IntPtr.Zero,3,0x00300000,IntPtr.Zero);
            if(h.IsInvalid){var error=new Win32Exception();h.Dispose();throw error;}
            try
            {
                if(!Matches(h,e.Size,e.Time))
                    throw new IOException("文件已变更、属于链接或不适合隔离。");
                return new FileStream(h,FileAccess.Read);
            }
            catch{h.Dispose();throw;}
        }
        // FILE_RENAME_INFO with ReplaceIfExists = FALSE. Rename the verified handle, not a path reopened later.
        static void Rename(SafeFileHandle h,string target)
        {
            int offset=IntPtr.Size*2;
            byte[] name=Encoding.Unicode.GetBytes(target);
            byte[] block=new byte[offset+4+name.Length+2];
            Buffer.BlockCopy(BitConverter.GetBytes(name.Length),0,block,offset,4);
            Buffer.BlockCopy(name,0,block,offset+4,name.Length);
            if(!SetFileInformationByHandle(h,3,block,block.Length))throw new Win32Exception();
        }
    }
}
