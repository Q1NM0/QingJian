using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

[assembly: AssemblyTitle("轻检安装助手")]
[assembly: AssemblyProduct("轻检安装助手")]
[assembly: AssemblyVersion("3.4.1.0")]
[assembly: ComVisible(false)]

namespace QingJianSetup
{
    // Every managed filename is fixed. A registration is a location hint only.
    // The protected receipt binds an installation to one folder and its file hashes.
    internal sealed class Package
    {
        internal const string Id="QingJian.15a18e90-9bbd-490e-8f85-d3e6568bdd4b";
        internal const string RegistryPath=@"Software\Microsoft\Windows\CurrentVersion\Uninstall\"+Id;
        internal static readonly Version Version=Assembly.GetExecutingAssembly().GetName().Version;
        internal static readonly string Self=Assembly.GetExecutingAssembly().Location;
        internal readonly string Folder,App,Helper,Guide,Record;
        internal readonly string[] Links;
        internal bool Installed,Residual;
        bool checkDestination;
        readonly string[] saved=new string[5];
        readonly string oldReceipt;
        internal readonly List<string> Notes=new List<string>();
        internal Action<int,string> Progress;
        internal CancellationToken Token;
        string launchReceipt;
        static readonly StringComparison Same=StringComparison.OrdinalIgnoreCase;

        void Stage(int percent,string description)
        {
            if(percent<=70)Token.ThrowIfCancellationRequested();
            var notify=Progress;
            // A detached progress sink must never undo a committed registration.
            if(notify!=null)
            {
                try{notify(percent,description);}
                catch(Exception){Progress=null;}
            }
            // Synchronize with the UI disabling Cancel at 70%. Once changes start,
            // finish the transaction or roll it back on a real failure.
            if(percent<=70)Token.ThrowIfCancellationRequested();
        }

        static string LocalFolder()
        {
            string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,Environment.SpecialFolderOption.DoNotVerify);
            if(String.IsNullOrEmpty(local))throw new IOException("当前账户的本地应用目录不可用。");
            return local;
        }
        static string Value(RegistryKey key,string name)
        {
            return key==null?null:key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }
        static string UninstallCommand(string folder)
        {
            return "\""+Path.Combine(folder,"卸载轻检.exe")+"\" --uninstall";
        }
        internal static string RegisteredLocation(string owner,string folder,string command)
        {
            if(owner!=Id || String.IsNullOrEmpty(folder) || !String.Equals(command,UninstallCommand(folder),Same))
                throw new IOException("安装位置登记不完整或不属于轻检，请核对当前账户的安装记录。");
            return folder;
        }
        static string RegisteredLocation()
        {
            using(var key=Registry.CurrentUser.OpenSubKey(RegistryPath,false))
                return key==null?null:RegisteredLocation(Value(key,"QingJianPackage"),Value(key,"InstallLocation"),Value(key,"UninstallString"));
        }
        static bool Within(string path,string parent)
        {
            if(String.IsNullOrEmpty(parent))return false;
            parent=parent.TrimEnd('\\');
            return path.Equals(parent,Same) || path.StartsWith(parent+"\\",Same);
        }
        internal static void CheckDestination(string folder,string data,string publisher)
        {
            CheckFolder(folder,false);
            if(!Path.GetFileName(folder).Equals("QingJian",Same))
                throw new IOException("安装目录名称必须为 QingJian。");
            string root=Path.GetPathRoot(folder);
            foreach(var blocked in new[]{"Windows","Program Files","Program Files (x86)","ProgramData","$Recycle.Bin","System Volume Information","Recovery","WindowsApps"})
                if(Within(folder,Path.Combine(root,blocked)))throw new IOException("请在系统目录之外选择安装位置。");
            foreach(var special in new[]{Environment.SpecialFolder.Windows,Environment.SpecialFolder.System,Environment.SpecialFolder.ProgramFiles,
                                         Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.CommonApplicationData})
                if(Within(folder,Environment.GetFolderPath(special,Environment.SpecialFolderOption.DoNotVerify)))
                    throw new IOException("请在系统目录之外选择安装位置。");
            if(folder.IndexOf(@"\.QingJian-Vault-",Same)>=0 || Within(folder,Path.GetTempPath()))
                throw new IOException("不能安装到临时目录或隔离区。");
            string local=LocalFolder();
            foreach(string reserved in new[]{data,publisher,Path.Combine(local,"QingJian"),Path.Combine(local,"QingJianPublisher")})
                if(!String.IsNullOrEmpty(reserved) && (Within(folder,reserved) || Within(reserved,folder)))
                    throw new IOException("安装目录不能与轻检数据、发布密钥目录互相包含。请选择其他位置。");
        }
        static void CheckDestination(string folder)
        {
            using(var key=Registry.CurrentUser.OpenSubKey(@"Software\QingJian",false))
                CheckDestination(folder,Value(key,"DataDirectory"),Value(key,"PublisherDirectory"));
        }
        internal static string TargetForSelection(string parent)
        {
            if(String.IsNullOrEmpty(parent) || parent.Length<3 || parent[1]!=':' || parent[2]!='\\')
                throw new IOException("请选择本机固定磁盘或文件夹。");
            if(parent.Length==3)return Path.Combine(parent,"Programs","QingJian");
            parent=parent.TrimEnd('\\');
            if(!CheckFolder(parent,false))throw new IOException("所选目录不存在。");
            return Path.GetFileName(parent).Equals("QingJian",Same)?parent:Path.Combine(parent,"QingJian");
        }
        internal static Package Current(string selection=null)
        {
            string registered=RegisteredLocation();
            if(registered!=null && selection!=null)throw new IOException("安装信息已变化，请重新打开安装包。");
            string folder=registered??(selection==null?Path.Combine(LocalFolder(),"Programs","QingJian"):TargetForSelection(selection));
            // After Windows uninstall, the running helper and its receipt can remain.
            // Reopening the downloaded installer and choosing that folder permits cleanup.
            if(selection==null && Path.GetFileName(Self).Equals("卸载轻检.exe",Same) &&
               Present(Path.Combine(Path.GetDirectoryName(Self),"QingJian.install")))
            {
                if(registered!=null && !Path.GetDirectoryName(Self).Equals(registered,Same))
                    throw new IOException("这份卸载器不属于当前安装位置。请从 Windows 已安装的应用中管理轻检。");
                folder=Path.GetDirectoryName(Self);
            }
            CheckDestination(folder);
            var package=new Package(folder,Link(Environment.SpecialFolder.DesktopDirectory),Link(Environment.SpecialFolder.Programs));
            if(registered!=null && !package.Installed && !package.Residual)
                throw new IOException("已登记的安装位置缺少当前账户的安装记录，请核对磁盘和安装位置。\n"+folder);
            if(selection!=null)package.CheckNewFolder();
            package.checkDestination=true;
            return package;
        }
        void CheckNewFolder()
        {
            if(!Installed && !Residual && CheckFolder(Folder,false) && Directory.EnumerateFileSystemEntries(Folder).Any())
                throw new IOException("此目录已有其他文件。请另选位置或先新建一个空文件夹。\n"+Folder);
        }
        static string Link(Environment.SpecialFolder folder)
        {
            string dir=Environment.GetFolderPath(folder,Environment.SpecialFolderOption.DoNotVerify);
            return String.IsNullOrEmpty(dir)?"":Path.Combine(dir,"轻检.lnk");
        }
        internal Package(string folder,string desktop,string menu)
        {
            Folder=folder; App=Path.Combine(Folder,"轻检.exe"); Helper=Path.Combine(Folder,"卸载轻检.exe");
            Guide=Path.Combine(Folder,"使用说明.txt"); Record=Path.Combine(Folder,"QingJian.install");
            Links=new[]{desktop,menu};
            for(int i=0;i<saved.Length;i++)saved[i]="";
            if(!CheckFolder(Folder,false) || !Present(Record))return;
            byte[] bytes=Read(Record);
            oldReceipt=Hash(bytes);
            saved=Decode(bytes,false);
            Installed=saved[0]!="";
            Residual=!Installed;
        }
        static byte[] Purpose(bool previous)
        {
            return Encoding.UTF8.GetBytes(previous?Id+".Previous":Id);
        }
        byte[] Encode(string[] hashes,bool previous=false)
        {
            string body=Id+"\n"+Folder+"\n"+String.Join("\n",hashes);
            return ProtectedData.Protect(Encoding.UTF8.GetBytes(body),Purpose(previous),DataProtectionScope.CurrentUser);
        }
        string[] Decode(byte[] bytes,bool previous)
        {
            string[] fields=Encoding.UTF8.GetString(ProtectedData.Unprotect(bytes,Purpose(previous),
                DataProtectionScope.CurrentUser)).Split('\n');
            if(fields.Length!=7 || fields[0]!=Id || !Folder.Equals(fields[1],Same))
                throw new IOException("安装记录不匹配，已保留现有文件。");
            for(int i=0;i<5;i++)
            {
                string s=fields[i+2];
                if(s.Length!=0 && (s.Length!=64 || !s.All(Uri.IsHexDigit)))throw new IOException("校验记录无效。");
            }
            return fields.Skip(2).ToArray();
        }

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern uint QueryDosDeviceW(string name,StringBuilder value,int length);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern uint GetLongPathNameW(string path,StringBuilder value,int length);
        [DllImport("kernel32.dll")]
        static extern bool GetFileInformationByHandle(SafeFileHandle file,out Info info);
        [StructLayout(LayoutKind.Sequential,Pack=4)]
        struct Info{public uint Flags; public long Created,Read,Written; public uint Volume,High,Low,Links,Top,Bottom;}
        static bool Present(string path)
        {
            try{File.GetAttributes(path);return true;}
            catch(FileNotFoundException){return false;}
            catch(DirectoryNotFoundException){return false;}
        }
        static bool CheckFolder(string path,bool create)
        {
            if(String.IsNullOrEmpty(path) || path.Length<4 || path.Length>205 || path[1]!=':' || path[2]!='\\' ||
                path.IndexOf(':',2)>=0 || !Path.GetFullPath(path).Equals(path,Same))
                throw new IOException("只支持本地磁盘的常规目录。");
            var device=new StringBuilder(2048);
            if(QueryDosDeviceW(path.Substring(0,2),device,device.Capacity)==0 ||
                !device.ToString().StartsWith(@"\Device\HarddiskVolume",Same) ||
                new DriveInfo(path.Substring(0,3)).DriveType!=DriveType.Fixed)
                throw new IOException("路径所在磁盘不受支持。");
            string[] segments=path.Substring(3).Split('\\');
            foreach(var segment in segments)
            {
                if(String.IsNullOrEmpty(segment) || segment.EndsWith(".") || segment.EndsWith(" ") ||
                    segment.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
                    throw new IOException("安装路径不明确。");
            }
            string at=path.Substring(0,3);
            foreach(var segment in segments)
            {
                at=Path.Combine(at,segment);
                if(!Present(at))
                {
                    if(!create)return false;
                    Directory.CreateDirectory(at);
                }
                if((File.GetAttributes(at)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
                    throw new IOException("路径包含链接或文件，无法安全继续。");
                if(segment.IndexOf('~')>=0)
                {
                    var full=new StringBuilder(260);
                    if(GetLongPathNameW(at,full,full.Capacity)==0 || !at.Equals(full.ToString(),Same))
                        throw new IOException("请使用文件夹的完整名称。");
                }
            }
            return true;
        }
        static byte[] Read(string path)
        {
            const FileAttributes bad=FileAttributes.Directory|FileAttributes.ReparsePoint|FileAttributes.Device|
                FileAttributes.Offline|FileAttributes.System;
            if((File.GetAttributes(path)&bad)!=0)throw new IOException("已保留特殊文件或链接。");
            using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                Info info;
                if(!GetFileInformationByHandle(input.SafeFileHandle,out info) || info.Links!=1 ||
                    (info.Flags&(uint)bad)!=0 || input.Length>64*1024*1024)
                    throw new IOException("无法核实文件归属，已停止。");
                using(var buffer=new MemoryStream()){input.CopyTo(buffer);return buffer.ToArray();}
            }
        }
        static string Hash(byte[] bytes)
        {
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","");
        }
        static byte[] Resource(string name)
        {
            using(var input=Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if(input==null)throw new IOException("缺少安装资源 "+name);
                using(var buffer=new MemoryStream()){input.CopyTo(buffer);return buffer.ToArray();}
            }
        }

        internal bool LinkAvailable(int index)
        {
            try
            {
                string path=Links[index];
                return !String.IsNullOrEmpty(path) && CheckFolder(Path.GetDirectoryName(path),false)
                    && (!Present(path) || Hash(Read(path))==saved[index+3]);
            }
            catch{return false;}
        }
        internal bool HasLink(int index){return saved[index+3]!="";}
        internal bool ExistingLink(int index)
        {
            try{return HasLink(index) && LinkAvailable(index) && Present(Links[index]);}
            catch{return false;}
        }
        internal void VerifyLaunch()
        {
            if(launchReceipt==null || !CheckFolder(Folder,false))
                throw new IOException("未找到本次安装完成的轻检，无法打开。");
            if(checkDestination)
            {
                CheckDestination(Folder);
                if(!String.Equals(RegisteredLocation(),Folder,Same))
                    throw new IOException("安装位置登记已变化，请核对后再打开轻检。");
            }
            var receipt=Read(Record);
            if(Hash(receipt)!=launchReceipt)
                throw new IOException("安装记录已变化，已停止打开轻检。");
            string[] recorded=Decode(receipt,false);
            string expected=recorded[0];
            if(expected!=Hash(Resource("QingJian.exe")) || Hash(Read(App))!=expected)
                throw new IOException("主程序校验未通过，已停止打开轻检。");
            if(Hash(Read(Helper))!=recorded[1] || Hash(Read(Guide))!=recorded[2])
                throw new IOException("安装助手或使用说明已变化，已停止打开轻检。请重新核对安装文件。");
            CheckProduct(App,Version);
        }
        static void CheckProduct(string path,Version expected)
        {
            var identity=AssemblyName.GetAssemblyName(path);
            if(identity.Name!="QingJian" || identity.Version!=expected || FileVersionInfo.GetVersionInfo(path).ProductName!="轻检")
                throw new IOException("主程序与预期的产品或版本不一致。");
        }
        internal void CheckUpgrade(Version from)
        {
            if(!Installed || Residual || !CheckFolder(Folder,false) || Self.Equals(Helper,Same) ||
               from==null || from.Revision<0 || from>=Version)
                throw new IOException("需要当前账户已有的较旧安装版。请核对安装位置和版本。");
            if(!Present(Record) || Hash(Read(Record))!=oldReceipt)
                throw new IOException("安装记录已更改，请重新检查更新。");
            string[] files={App,Helper,Guide};
            for(int i=0;i<files.Length;i++)
                if(saved[i].Length!=64 || !Present(files[i]) || Hash(Read(files[i]))!=saved[i])
                    throw new IOException("已安装文件不完整或已被修改。已停止自动更新。");
            CheckProduct(App,from);
        }
        static string Temporary(string folder,string ext)
        {
            return Path.Combine(folder,"qj-"+Guid.NewGuid().ToString("N")+ext);
        }
        byte[] Shortcut()
        {
            string path=Temporary(Folder,".lnk");
            if(Present(path))throw new IOException("临时快捷方式已存在。");
            dynamic shell=null,link=null;
            try
            {
                shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
                link=shell.CreateShortcut(path);
                link.TargetPath=App;link.WorkingDirectory=Folder;link.Description="轻检 · 电脑维护助手";
                link.IconLocation=App+",0";link.Save();
                return Read(path);
            }
            finally
            {
                if(link!=null)Marshal.ReleaseComObject((object)link);
                if(shell!=null)Marshal.ReleaseComObject((object)shell);
                if(Present(path) && (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0)File.Delete(path);
            }
        }

        sealed class Change
        {
            public string File,Old,New,Before,After;
            public bool Moved,Written;
        }
        readonly List<Change> changes=new List<Change>();
        void Queue(string path,string expected,byte[] bytes,bool replaceOnly=false,Version restoring=null)
        {
            string parent=Path.GetDirectoryName(path);
            if(!CheckFolder(parent,false))throw new IOException("文件夹不存在。");
            bool exists=Present(path);
            if(replaceOnly && !exists)throw new IOException("原安装文件已移除，更新已停止。");
            string before=exists && !String.IsNullOrEmpty(expected)?Hash(Read(path)):null;
            if(exists && (before==null || before!=expected))
                throw new IOException("发现同名或已修改的文件，未覆盖或删除。\n"+path);
            string after=bytes==null?null:Hash(bytes);
            if(after==before)return;
            if(path.Equals(Self,Same))throw new IOException("请从安装目录外启动原始安装包。");
            var change=new Change{File=path,Before=before,After=after,Old=Temporary(parent,".bak")};
            changes.Add(change);
            if(bytes!=null)
            {
                string staging=Temporary(parent,".new");
                using(var stream=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {change.New=staging;stream.Write(bytes,0,bytes.Length);stream.Flush(true);}
                if(Hash(Read(staging))!=after)throw new IOException("写入后的校验未通过。");
                if(replaceOnly && path.Equals(App,Same))CheckProduct(staging,restoring??Version);
            }
        }
        static void Discard(string path,string digest)
        {
            if(!String.IsNullOrEmpty(path) && CheckFolder(Path.GetDirectoryName(path),false) &&
               Present(path) && Hash(Read(path))==digest)File.Delete(path);
        }
        void Commit()
        {
            Stage(70,"正在应用文件更改并核对内容");
            foreach(var step in changes)
            {
                if(!CheckFolder(Path.GetDirectoryName(step.File),false))throw new IOException("目录已变化。");
                if(step.Before!=null)
                {
                    File.Move(step.File,step.Old);step.Moved=true;
                    if(Hash(Read(step.Old))!=step.Before)throw new IOException("原文件已变化。");
                }
                if(step.After!=null)
                {
                    File.Move(step.New,step.File);step.Written=true;
                    if(Hash(Read(step.File))!=step.After)throw new IOException("安装后校验未通过。");
                }
            }
        }
        void Finish(bool success)
        {
            if(success)Stage(97,"正在清理临时文件");
            for(int i=changes.Count-1;i>=0;i--)
            {
                var step=changes[i];
                try
                {
                    if(success)
                    {
                        if(step.Moved)Discard(step.Old,step.Before);
                    }
                    else
                    {
                        if(step.Moved && (!CheckFolder(Path.GetDirectoryName(step.File),false) ||
                            Hash(Read(step.Old))!=step.Before))
                            throw new IOException("原文件备份已变化。");
                        if(step.Written)Discard(step.File,step.After);
                        if(step.Moved)
                        {
                            File.Move(step.Old,step.File);
                            if(Hash(Read(step.File))!=step.Before)throw new IOException("恢复文件未通过校验。");
                        }
                    }
                    Discard(step.New,step.After);
                }
                catch{Notes.Add("请检查残留或备份文件  "+step.File+(step.Moved?"\n备份路径  "+step.Old:""));}
            }
            changes.Clear();
        }

        // A rollback set is separate from user data and has an independently
        // protected record bound to this account, this directory and these files.
        sealed class Snapshot
        {
            internal byte[][] Files=new byte[3][];
            internal string[] Hashes;
            internal string Receipt;
            internal Version Version;
        }
        string[] Files(bool previous)
        {
            return previous?new[]{Path.Combine(Folder,"qj-previous-app.bak"),Path.Combine(Folder,"qj-previous-helper.bak"),
                Path.Combine(Folder,"qj-previous-guide.bak"),Path.Combine(Folder,"qj-previous.install")}:
                new[]{App,Helper,Guide,Record};
        }
        Snapshot ReadSnapshot(bool previous,string committedReceipt=null)
        {
            string[] files=Files(previous);
            if(previous && !files.Any(Present))return null;
            if(files.Any(f=>!Present(f)))throw new IOException(previous?"上版备份不完整，已停止。":"当前安装文件不完整，请先修复。");
            var receipt=Read(files[3]);
            var snapshot=new Snapshot{Hashes=Decode(receipt,previous),Receipt=Hash(receipt)};
            if(!previous && snapshot.Receipt!=(committedReceipt??oldReceipt))throw new IOException("安装记录已改变，请重新打开安装包。");
            for(int i=0;i<3;i++)
            {
                snapshot.Files[i]=Read(files[i]);
                if(snapshot.Hashes[i]!=Hash(snapshot.Files[i]))
                    throw new IOException(previous?"上版备份已被修改，已停止。":"已安装文件被修改，已停止。");
            }
            snapshot.Version=AssemblyName.GetAssemblyName(files[0]).Version;
            CheckProduct(files[0],snapshot.Version);
            return snapshot;
        }
        static readonly Dictionary<string,Assembly> images=new Dictionary<string,Assembly>();
        // Keep the transaction open until the installed image, receipt and
        // recovery copy have been re-read. Do not start any executable here.
        void InspectUpgrade(string receiptHash,Version previous)
        {
            var current=ReadSnapshot(false,receiptHash);
            var retained=ReadSnapshot(true);
            if(current.Version!=Version || retained==null || retained.Version!=previous)
                throw new IOException("新版或上版备份未通过版本核对。");
            Assembly image;
            lock(images)
                if(!images.TryGetValue(current.Hashes[0],out image))
                    images[current.Hashes[0]]=image=Assembly.ReflectionOnlyLoad(current.Files[0]);
            var resource=image.GetManifestResourceInfo("Main.xaml");
            var layout=image.GetManifestResourceInfo("QingJian.g.resources");
            if(layout==null || (layout.ResourceLocation&ResourceLocation.Embedded)==0)
                throw new IOException("新版缺少预编译界面资源。");
            if(image.EntryPoint==null || resource==null || (resource.ResourceLocation&ResourceLocation.Embedded)==0)
                throw new IOException("新版程序入口或界面资源不完整。");
            using(var stream=image.GetManifestResourceStream("Main.xaml"))
            using(var reader=XmlReader.Create(stream,new XmlReaderSettings{
                DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=4*1024*1024}))
            {
                if(reader.MoveToContent()!=XmlNodeType.Element)throw new IOException("新版界面资源为空。");
                while(reader.Read()){}
            }
        }
        void PlanBackup(Package target,Snapshot before,Snapshot after)
        {
            var paths=target.Files(true);
            for(int i=0;i<3;i++)
                Queue(paths[i],before==null?null:before.Hashes[i],after==null?null:after.Files[i],before!=null);
            Queue(paths[3],before==null?null:before.Receipt,after==null?null:target.Encode(after.Hashes,true),before!=null);
        }
        internal Version PreviousVersion
        {
            get
            {
                if(!Installed || !Present(Files(true)[3]))return null;
                try{return ReadSnapshot(true).Version;}catch{return null;}
            }
        }
        Snapshot Managed()
        {
            if(!Installed || Residual || Self.Equals(Helper,Same) || !CheckFolder(Folder,false))
                throw new IOException("请关闭轻检，再打开安装目录外的当前版本安装包。");
            if(checkDestination)
            {
                CheckDestination(Folder);
                if(!String.Equals(RegisteredLocation(),Folder,Same))throw new IOException("安装登记已变化，请重新打开安装包。");
            }
            var current=ReadSnapshot(false);
            if(current.Version!=Version || Hash(Read(Self))!=saved[1])
                throw new IOException("请先更新或修复，然后从安装目录外运行与现有版本一致的安装包。");
            // An in-use image may be renamed by Windows. Avoid moving it while the app is running.
            using(new FileStream(App,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){}
            return current;
        }
        internal void Restore(Action<Version> registration)
        {
            launchReceipt=null;
            Stage(5,"正在检查当前安装");
            var current=Managed();
            Stage(20,"正在核验上版备份");
            var previous=ReadSnapshot(true);
            if(previous==null || previous.Version>=current.Version)throw new IOException("没有可用的旧版备份。");
            bool success=false;
            try
            {
                Stage(35,"正在准备上版程序文件");
                var updated=(string[])saved.Clone();
                var paths=Files(false);
                for(int i=0;i<3;i++)
                {
                    Queue(paths[i],saved[i],previous.Files[i],true,previous.Version);
                    updated[i]=previous.Hashes[i];
                }
                Stage(65,"正在准备恢复安装记录");
                Queue(Record,oldReceipt,Encode(updated),true);
                PlanBackup(this,previous,null);
                Commit();
                Stage(90,"正在恢复原版本的安装登记");
                registration(previous.Version);
                success=true;
            }
            finally{Finish(success);}
        }
        static void CheckSchedule(string app)
        {
            dynamic service=null,root=null,task=null;
            try
            {
                service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true));
                service.Connect();root=service.GetFolder(@"\");
                string name="QingJian-Health-"+System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
                try{task=root.GetTask(name);}
                catch(Exception ex)
                {
                    if((uint)ex.HResult==0x80070002 || (uint)ex.HResult==0x8004130F)return;
                    throw;
                }
                if(String.Equals((string)task.Definition.Actions[1].Path,app,Same))
                    throw new IOException("请先在轻检中关闭定时体检，迁移完成后可在新位置重新开启。");
            }
            finally
            {
                if(task!=null)Marshal.ReleaseComObject((object)task);
                if(root!=null)Marshal.ReleaseComObject((object)root);
                if(service!=null)Marshal.ReleaseComObject((object)service);
            }
        }
        internal void Migrate(string destination,Action<Package> registration,Func<byte[]> linkFactory)
        {
            launchReceipt=null;
            Stage(5,"正在检查当前安装和备份");
            var current=Managed();
            var previous=ReadSnapshot(true);
            Stage(20,"正在检查目标位置");
            if(Within(destination,Folder) || Within(Folder,destination))
                throw new IOException("新旧安装位置不能相同或互相包含。");
            if(checkDestination){CheckDestination(destination);CheckSchedule(App);}
            else CheckDestination(destination,null,null);
            var target=new Package(destination,Links[0],Links[1]);
            if(target.Installed || target.Residual)throw new IOException("目标已有安装记录，请选择空目录。");
            target.CheckNewFolder();
            CheckFolder(destination,true);
            bool success=false;
            try
            {
                var source=Files(false);
                var paths=target.Files(false);
                var updated=(string[])saved.Clone();
                Stage(35,"正在准备目标目录中的程序文件");
                for(int i=0;i<3;i++)Queue(paths[i],null,current.Files[i]);
                if(previous!=null)PlanBackup(target,null,previous);
                Stage(55,"正在核对原有快捷方式");
                byte[] shortcut=null;
                for(int i=0;i<2;i++)
                {
                    if(!HasLink(i))continue;
                    if(!LinkAvailable(i) || !Present(Links[i]))
                    {
                        updated[i+3]="";
                        Notes.Add("已略过被修改或已删除的快捷方式。");
                        continue;
                    }
                    if(shortcut==null)shortcut=linkFactory==null?target.Shortcut():linkFactory();
                    Queue(Links[i],saved[i+3],shortcut,true);
                    updated[i+3]=Hash(shortcut);
                }
                Stage(65,"正在准备迁移安装记录");
                Queue(target.Record,null,target.Encode(updated));
                // Old files are only retired once all destination writes are prepared.
                for(int i=0;i<3;i++)Queue(source[i],saved[i],null,true);
                Queue(Record,oldReceipt,null,true);
                if(previous!=null)PlanBackup(this,previous,null);
                Commit();
                Stage(90,"正在登记新的安装位置");
                registration(target);
                success=true;
            }
            finally{Finish(success);}
            try{if(CheckFolder(Folder,false))Directory.Delete(Folder,false);}
            catch{Notes.Add("原目录仍有其他文件，已保留。");}
        }

        internal void Apply(bool remove,bool desktop,bool menu,Action<bool> registration,Func<byte[]> linkFactory,Version from=null)
        {
            launchReceipt=null;
            Stage(5,"正在检查安装位置");
            bool update=from!=null;
            if(checkDestination)
            {
                CheckDestination(Folder);
                string registered=RegisteredLocation();
                if(registered!=null && !registered.Equals(Folder,Same))
                    throw new IOException("已有其他位置的安装记录，请重新打开安装包。");
            }
            Stage(14,update?"正在核对已安装的版本":"正在核对安装记录");
            if(update)
            {
                if(remove)throw new IOException("更新过程中不能卸载程序。");
                // Verify again after waiting. The previous process may already have closed.
                CheckUpgrade(from);
            }
            if(remove && !Installed && !Residual)throw new IOException("未发现本账户的安装记录。");
            if(!CheckFolder(Folder,!remove && !update))throw new IOException("安装目录已不存在。");
            CheckNewFolder();
            if(!String.Equals(oldReceipt,Present(Record)?Hash(Read(Record)):null,Same))
                throw new IOException("安装记录已变化，请重新启动安装包。");
            bool archive=false;
            Version prior=null;
            if(Present(App) && !remove)
            {
                if(saved[0]=="" || Hash(Read(App))!=saved[0])
                    throw new IOException("发现同名或已修改的应用，已保留。\n"+App);
                var installedVersion=AssemblyName.GetAssemblyName(App).Version;
                if(installedVersion>Version)
                    throw new IOException("本机已有较新的版本。请使用相同或更新的安装包。");
                archive=installedVersion<Version;
                if(archive)prior=installedVersion;
            }
            bool inUse=Self.Equals(Helper,Same);
            bool success=false;
            try
            {
                if(archive)
                {
                    Stage(24,"正在准备上版备份");
                    PlanBackup(this,ReadSnapshot(true),ReadSnapshot(false));
                }
                if(remove)
                {
                    Stage(24,"正在核对上版备份");
                    Snapshot previous=null;
                    try{previous=ReadSnapshot(true);}
                    catch{Notes.Add("上版备份无法核验，已保留。");}
                    if(previous!=null)PlanBackup(this,previous,null);
                }
                var updated=new string[]{"","","","",""};
                string[] destinations={App,Helper,Guide};
                string[] labels={"轻检主程序","安装助手","使用说明"};
                for(int i=0;i<destinations.Length;i++)
                {
                    Stage(30+i*8,(remove?"正在核对":"正在准备并校验")+labels[i]);
                    if(i==1 && inUse && remove)
                    {
                        if(saved[i]!=Hash(Read(Self)))throw new IOException("当前卸载器与安装记录不匹配。");
                        updated[i]=saved[i];continue;
                    }
                    byte[] bytes=remove?null:i==0?Resource("QingJian.exe"):i==1?Read(Self):Resource("Guide.txt");
                    Queue(destinations[i],saved[i],bytes,update);
                    if(bytes!=null)updated[i]=Hash(bytes);
                }
                Stage(55,update?"正在保留原有快捷方式":"正在核对快捷方式");
                byte[] shortcut=null;
                for(int i=0;i<2;i++)
                {
                    // The main executable keeps its path. Leave existing, deleted and
                    // user-customized shortcuts untouched during in-app updates.
                    if(update){updated[i+3]=saved[i+3];continue;}
                    bool wanted=!remove && (i==0?desktop:menu);
                    if(!wanted && saved[i+3]=="")continue;
                    if(!LinkAvailable(i))
                    {
                        Notes.Add("快捷方式位置不可用或同名文件已更改，已略过。");continue;
                    }
                    if(wanted && shortcut==null)shortcut=linkFactory==null?Shortcut():linkFactory();
                    Queue(Links[i],saved[i+3],wanted?shortcut:null);
                    if(wanted)updated[i+3]=Hash(shortcut);
                }
                Stage(65,remove?"正在准备移除安装记录":"正在准备安装记录");
                byte[] receipt=!remove || inUse?Encode(updated):null;
                string receiptHash=remove?null:Hash(receipt);
                Queue(Record,oldReceipt,receipt,update);
                Commit();
                if(archive)
                {
                    Stage(82,"正在复核新版程序、界面资源和上版备份");
                    InspectUpgrade(receiptHash,prior);
                }
                // A custom installation must be discoverable for the next update.
                // If registration fails, roll the owned file changes back as well.
                Stage(90,remove?"正在移除 Windows 安装登记":"正在向 Windows 登记轻检");
                registration(remove);
                success=true;
                launchReceipt=receiptHash;
            }
            finally
            {
                bool rollback=archive && !success && changes.Any(x=>x.Moved || x.Written);
                Finish(success);
                if(rollback)
                {
                    try
                    {
                        if(ReadSnapshot(false).Version!=prior)throw new IOException();
                        Notes.Insert(0,"已自动恢复并核对旧版文件。当前版本 "+prior.ToString(3)+"。");
                    }
                    catch{Notes.Insert(0,"未能确认旧版完整恢复。请保留备份，并用原安装包核对原位置。");}
                }
            }
            if(remove && inUse)Notes.Add("正在运行的卸载器与安装记录已保留。如需移除它们，请在原始安装包中选择以下目录，再点「清理卸载器」。\n"+Folder);
            if(remove && !inUse)
            {
                try{if(CheckFolder(Folder,false))Directory.Delete(Folder,false);}
                catch{Notes.Add("安装目录含有其他文件或正在使用，已保留。");}
            }
        }

        internal void Register(bool remove)
        {
            RegisterAt(remove,this,Version);
        }
        internal void RegisterAt(bool remove,Package target,Version targetVersion)
        {
            const string owner="QingJianPackage";
            string uninstall=UninstallCommand(Folder);
            string[] keys={owner,"DisplayName","Publisher","DisplayVersion","InstallLocation","DisplayIcon","UninstallString","NoModify","NoRepair"};
            var old=new Dictionary<string,object>();
            var kinds=new Dictionary<string,RegistryValueKind>();
            bool created=false;
            using(var existing=Registry.CurrentUser.OpenSubKey(RegistryPath,false))
            {
                if(existing!=null)
                {
                    if(Value(existing,owner)!=Id || !String.Equals(Value(existing,"InstallLocation"),Folder,Same) ||
                       !String.Equals(Value(existing,"UninstallString"),uninstall,Same) ||
                       existing.SubKeyCount!=0 || existing.GetValueNames().Except(keys,StringComparer.OrdinalIgnoreCase).Any())
                        throw new IOException("发现不同的卸载信息，已保留。");
                    foreach(string name in existing.GetValueNames())
                    {
                        old[name]=existing.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                        kinds[name]=existing.GetValueKind(name);
                    }
                }
                else if(remove)return;
                else if(target!=this || targetVersion!=Version)throw new IOException("原安装登记已消失，操作已取消。");
                else created=true;
            }
            if(remove)
            {
                Registry.CurrentUser.DeleteSubKey(RegistryPath,false);
                UpdateOfflineHandler(null);
                return;
            }
            try
            {
                using(var key=Registry.CurrentUser.CreateSubKey(RegistryPath))
                {
                    key.SetValue(owner,Id);key.SetValue("UninstallString",UninstallCommand(target.Folder));
                    key.SetValue("DisplayName","轻检");key.SetValue("DisplayVersion",targetVersion.ToString(3));
                    key.SetValue("Publisher","轻检");key.SetValue("InstallLocation",target.Folder);key.SetValue("DisplayIcon",target.App);
                    key.SetValue("NoModify",1,RegistryValueKind.DWord);key.SetValue("NoRepair",1,RegistryValueKind.DWord);
                    key.Flush();
                }
            }
            catch
            {
                try
                {
                    bool empty=false;
                    using(var key=Registry.CurrentUser.OpenSubKey(RegistryPath,true))
                    {
                        if(key!=null && Value(key,owner)==Id)
                        {
                            foreach(string name in keys)
                                if(old.ContainsKey(name))key.SetValue(name,old[name],kinds[name]);
                                else key.DeleteValue(name,false);
                            empty=key.ValueCount==0 && key.SubKeyCount==0;
                        }
                    }
                    if(created && empty)Registry.CurrentUser.DeleteSubKey(RegistryPath,false);
                }
                catch{Notes.Add("未能完整恢复卸载登记，请用当前安装包检查安装位置。");}
                throw;
            }
            // Older rollback targets do not understand the offline import switch.
            UpdateOfflineHandler(targetVersion>=new Version(3,1,0,0)?target.App:null);
        }
        void UpdateOfflineHandler(string target)
        {
            try
            {
                if(!OfflineAssociation.Change(new OfflineAssociation.CurrentUser(),App,target))
                    Notes.Add("保留了已有的 .qjupdate 打开方式。需要时可在轻检内选择「离线更新」。");
            }
            catch{Notes.Add("未能完整更新 .qjupdate 打开方式，可在轻检内选择「离线更新」。");}
        }
    }

    // Optional per-user file association. Never touch Windows' protected
    // UserChoice, another handler, or an association outside the installer.
    internal static class OfflineAssociation
    {
        internal const string Extension=".qjupdate",Type="QingJian.OfflineUpdate",
            Command=Type+@"\shell\open\command",Owner="QingJianPackage",Label="轻检离线更新包";
        static readonly string[] paths={Command,Type+@"\shell\open",Type+@"\shell",Type,Extension};
        static string Open(string app){return "\""+app+"\" --offline-update \"%1\"";}

        internal interface Store
        {
            bool OtherDefault();
            bool Exists(string path);
            string Get(string path,string name);
            void Set(string path,string name,string value);
            void Forget(string path,string name,string expected);
            void Prune(string path);
            void Refresh();
        }
        internal sealed class CurrentUser : Store
        {
            const string Classes=@"Software\Classes\";
            [DllImport("shell32.dll")]
            static extern void SHChangeNotify(int evt,uint flags,IntPtr a,IntPtr b);
            public void Refresh(){SHChangeNotify(0x08000000,0,IntPtr.Zero,IntPtr.Zero);}
            public bool OtherDefault()
            {
                using(var choice=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\"+Extension+@"\UserChoice"))
                    if(choice!=null && !String.Equals(choice.GetValue("ProgId") as string,Type,StringComparison.OrdinalIgnoreCase))return true;
                using(var ext=Registry.LocalMachine.OpenSubKey(Classes+Extension))
                using(var type=Registry.LocalMachine.OpenSubKey(Classes+Type))
                    return ext!=null || type!=null;
            }
            public bool Exists(string path)
            {
                using(var key=Registry.CurrentUser.OpenSubKey(Classes+path))return key!=null;
            }
            public string Get(string path,string name)
            {
                using(var key=Registry.CurrentUser.OpenSubKey(Classes+path))
                    return key==null?null:key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            }
            public void Set(string path,string name,string value)
            {
                using(var key=Registry.CurrentUser.CreateSubKey(Classes+path))key.SetValue(name,value,RegistryValueKind.String);
            }
            public void Forget(string path,string name,string expected)
            {
                using(var key=Registry.CurrentUser.OpenSubKey(Classes+path,true))
                    if(key!=null && String.Equals(key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string,expected,StringComparison.Ordinal))
                        key.DeleteValue(name,false);
            }
            public void Prune(string path)
            {
                using(var key=Registry.CurrentUser.OpenSubKey(Classes+path))
                    if(key==null || key.ValueCount!=0 || key.SubKeyCount!=0)return;
                Registry.CurrentUser.DeleteSubKey(Classes+path,false);
            }
        }
        static void Retire(Store store,string app)
        {
            if(store.Get(Extension,Owner)==Package.Id)
            {
                store.Forget(Extension,"",Type);
                store.Forget(Extension,Owner,Package.Id);
            }
            if(store.Get(Type,Owner)==Package.Id)
            {
                store.Forget(Command,"",Open(app));
                store.Forget(Type,"",Label);
                store.Forget(Type,Owner,Package.Id);
            }
            foreach(var key in paths)store.Prune(key);
        }
        internal static bool Change(Store store,string oldApp,string newApp)
        {
            bool handled=store.Get(Type,Owner)==Package.Id && store.Get(Command,"")==Open(oldApp);
            bool extension=store.Get(Extension,Owner)==Package.Id && store.Get(Extension,"")==Type;
            if(newApp==null)
            {
                if(!handled)return true;
                Retire(store,oldApp);store.Refresh();
                return true;
            }
            // Shell command templates reserve percent placeholders.
            if(newApp.Contains("%") || newApp.Contains("\""))
            {
                if(handled){Retire(store,oldApp);store.Refresh();}
                return false;
            }
            if(handled)
            {
                if(oldApp!=newApp){store.Set(Command,"",Open(newApp));store.Refresh();}
                return extension;
            }
            if(store.OtherDefault() || store.Exists(Extension) || store.Exists(Type))return false;
            try
            {
                store.Set(Type,Owner,Package.Id);
                store.Set(Type,"",Label);
                store.Set(Command,"",Open(newApp));
                store.Set(Extension,Owner,Package.Id);
                store.Set(Extension,"",Type);
            }
            catch{Retire(store,newApp);throw;}
            store.Refresh();return true;
        }
    }

    // One surface for manual installation, in-app handoff and their final results.
    // Percentages are milestones reported by Package, never a countdown.
    internal enum InstallState { Options, Running, Done, Cancelled, Failed }
    internal sealed class InstallTrack : Control
    {
        internal int Percent;
        internal InstallState State;
        internal InstallTrack()
        {
            DoubleBuffered=true;TabStop=false;AccessibleRole=AccessibleRole.ProgressBar;
            Font=new Font("Microsoft YaHei UI",9);
        }
        internal void Set(int percent,InstallState state)
        {
            Percent=percent;State=state;AccessibleName="进度 "+percent+"%";
            Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            float scale=Width/540f;
            var g=e.Graphics;
            g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var teal=Color.FromArgb(0,120,101);
            var pale=Color.FromArgb(222,235,233);
            var muted=Color.FromArgb(88,111,120);
            var ink=State==InstallState.Failed?Color.FromArgb(176,56,42):State==InstallState.Cancelled?muted:teal;
            var phases=new[]{"检查环境","准备文件","应用更改","完成"};
            int[] points={0,28,70,100};
            float begin=34*scale,range=Width-2*begin,cy=11*scale;
            using(var line=new Pen(pale,4*scale))
            using(var fill=new Pen(ink,4*scale))
            using(var white=new SolidBrush(Color.White))
            {
                g.DrawLine(line,begin,cy,begin+range,cy);
                g.DrawLine(fill,begin,cy,begin+range*Percent/100,cy);
                for(int i=0;i<4;i++)
                {
                    bool reached=Percent>=points[i];
                    float x=begin+range*points[i]/100;
                    using(var dot=new SolidBrush(reached?ink:pale))
                        g.FillEllipse(dot,x-8*scale,cy-8*scale,16*scale,16*scale);
                    g.FillEllipse(white,x-3*scale,cy-3*scale,6*scale,6*scale);
                    var rect=Rectangle.Round(new RectangleF(x-34*scale,25*scale,68*scale,26*scale));
                    TextRenderer.DrawText(g,phases[i],Font,rect,reached?ink:muted,TextFormatFlags.HorizontalCenter|TextFormatFlags.NoPadding);
                }
            }
        }
    }

    internal sealed class SetupStatus : Panel
    {
        internal readonly Label Title,Subtitle,Stage,Percent;
        internal readonly TextBox Detail;
        internal readonly Button Copy,Back,Next;
        internal readonly InstallTrack Track;
        internal readonly Label Feedback;
        internal string Summary;
        internal Action<string> CopyText=Clipboard.SetText;
        readonly Color accent=Color.FromArgb(0,120,101),muted=Color.FromArgb(77,103,114);
        Label Line(string name,string text,int x,int y,int width,int height,float size,bool bold,Color color)
        {
            var label=new Label{Name=name,Text=text,Bounds=new Rectangle(x,y,width,height),AutoEllipsis=true,
                Font=new Font("Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular),ForeColor=color,UseMnemonic=false};
            Controls.Add(label);return label;
        }
        Button ActionButton(string name,int x,int width,bool primary)
        {
            var b=new Button{Name=name,Bounds=new Rectangle(x,382,width,40),FlatStyle=FlatStyle.Flat,UseMnemonic=false,
                ForeColor=primary?Color.White:accent,BackColor=primary?accent:Color.FromArgb(231,245,241),Cursor=Cursors.Hand};
            b.FlatAppearance.BorderSize=0;Controls.Add(b);return b;
        }
        internal SetupStatus()
        {
            Name="ResultPanel";BackColor=Color.White;Dock=DockStyle.Fill;Visible=false;
            Line("Brand","轻检     /     "+Package.Version.ToString(3),30,22,350,28,11,true,accent);
            Title=Line("ResultTitle","",28,63,435,47,21,true,Color.FromArgb(20,53,62));
            Percent=Line("ProgressText","",458,65,112,43,19,true,accent);Percent.TextAlign=ContentAlignment.TopRight;
            Subtitle=Line("ResultSubtitle","",30,119,540,44,10,false,muted);
            Track=new InstallTrack{Name="Progress",Bounds=new Rectangle(30,169,540,55)};
            Controls.Add(Track);
            Stage=Line("DetailTitle","",30,234,540,26,10,true,Color.FromArgb(20,53,62));
            var box=new Panel{Bounds=new Rectangle(30,264,540,90),BackColor=Color.FromArgb(240,246,246),Padding=new Padding(12,9,6,8)};
            Detail=new TextBox{Name="Details",ReadOnly=true,BorderStyle=BorderStyle.None,BackColor=box.BackColor,
                ForeColor=Color.FromArgb(50,76,84),Multiline=true,ScrollBars=ScrollBars.Vertical,TabStop=true,
                AccessibleName="操作详情",Dock=DockStyle.Fill};
            box.Controls.Add(Detail);Controls.Add(box);
            Copy=ActionButton("CopyDetails",30,107,false);Copy.Text="复制详情";
            Feedback=Line("CopyFeedback","",144,392,129,25,9,false,muted);
            Back=ActionButton("BackOrClose",278,108,false);
            Next=ActionButton("ResultAction",398,172,true);
            Copy.Click+=delegate{
                try{CopyText(Summary);Feedback.Text="已复制";}
                catch{Detail.Focus();Detail.SelectAll();Feedback.Text="请按 Ctrl+C";}
            };
        }
        internal void SetProgress(int value,InstallState state)
        {
            Track.Set(value,state);
            Percent.ForeColor=state==InstallState.Failed?Color.FromArgb(176,56,42):state==InstallState.Cancelled?muted:accent;
            Percent.Text=state==InstallState.Cancelled?"":value+"%";
            Title.ForeColor=state==InstallState.Failed?Percent.ForeColor:Color.FromArgb(20,53,62);
        }
        internal void Describe(string what,string text)
        {
            Stage.Text=what;
            Detail.Text=(text??"").Replace("\r\n","\n").Replace("\n","\r\n");
            Detail.Select(0,0);Detail.ScrollToCaret();
            Summary="轻检 "+Package.Version.ToString(3)+"   "+Title.Text+"\r\n"+Subtitle.Text+"\r\n"+what+"\r\n"+Detail.Text;
            Feedback.Text="";
        }
    }

    internal sealed class SetupWindow : Form
    {
        readonly Color accent=Color.FromArgb(0,120,101);
        readonly Color secondary=Color.FromArgb(68,97,105);
        Package package;
        readonly CheckBox desktop,menu;
        readonly bool uninstall;
        readonly TextBox location;
        readonly Label heading,note;
        readonly Button browse,cleanup,primary,migrate,restore;


        internal readonly SetupStatus Status=new SetupStatus();
        internal InstallState State{get;private set;}
        internal Action<bool> Registration{get;set;}
        internal Func<byte[]> ShortcutSource{get;set;}
        internal Func<Package> Reload;
        internal Action<string> Launch=OpenInstalled;
        CancellationTokenSource stop;
        string operation,choice,path,shortcuts;
        bool locked,allowLaunch,waiting;
        void ShowStatus()
        {
            AcceptButton=null;
            foreach(Control c in Controls)if(c!=Status)c.Visible=false;
            Status.Show();Status.BringToFront();
            Status.Next.Enabled=true;
        }
        void ReturnToOptions()
        {
            try
            {
                bool keep=package!=null && !package.Installed && !package.Residual;
                bool wantDesktop=desktop.Checked,wantMenu=menu.Checked;
                Package current=Reload();
                package=null;
                Display(current);
                if(keep && !current.Installed && !current.Residual)
                {
                    desktop.Checked=desktop.Enabled && wantDesktop;
                    menu.Checked=menu.Enabled && wantMenu;
                }
                primary.Focus();
            }
            catch(Exception ex){ShowFailure(ex);}
        }
        static void OpenInstalled(string executable)
        {
            var start=new ProcessStartInfo(executable){WorkingDirectory=Path.GetDirectoryName(executable),UseShellExecute=true};
            using(var child=Process.Start(start))
                if(child==null)throw new IOException("系统没有返回启动结果。");
        }
        void Next()
        {
            if(State==InstallState.Running){CancelWork();return;}
            if(State!=InstallState.Done){ReturnToOptions();return;}
            if(!allowLaunch){Close();return;}
            try
            {
                using(File.OpenRead(package.App))
                {
                    package.VerifyLaunch();
                    Launch(package.App);
                }
                Close();
            }
            catch(Exception ex)
            {
                Status.Title.Text=operation+"已完成";
                Status.Subtitle.Text="轻检未能打开。请核对下方原因，处理后可重试。";
                Status.Copy.Visible=true;
                Status.Next.Text="重试打开";
                Status.Describe("启动失败",ex.Message+"\n"+package.App+Notes());
            }
        }
        string Notes()
        {
            return package==null || package.Notes.Count==0?"":"\n"+String.Join("\n",package.Notes);
        }
        void CancelWork()
        {
            if(locked || stop==null || stop.IsCancellationRequested)return;
            stop.Cancel();
            Status.Next.Enabled=false;
            Status.Next.Text="正在取消…";
            Status.Subtitle.Text="正在清理临时文件，请稍候。";
        }
        protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
        {
            if(keyData==Keys.Escape)
            {
                if(State==InstallState.Running)CancelWork();
                else if(State==InstallState.Options)BeforeCancel();
                else Close();
                return true;
            }
            return base.ProcessCmdKey(ref msg,keyData);
        }
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if(State==InstallState.Running)
            {
                e.Cancel=true;
                CancelWork();
            }
            base.OnFormClosing(e);
        }
        void BeforeCancel()
        {
            operation=uninstall?"卸载":package.Installed?"更新或修复":"安装";
            path=package.Folder;ShowCancelled();
        }
        void Outcome(InstallState state,string caption,string subtitle,string label,string details)
        {
            State=state;
            ShowStatus();
            Status.Title.Text=caption;Status.Subtitle.Text=subtitle;
            Status.SetProgress(state==InstallState.Done?100:Status.Track.Percent,state);
            Status.Describe(label,details);
            Status.Copy.Visible=state==InstallState.Failed || (package!=null && package.Notes.Count!=0);
            Status.Back.Visible=state!=InstallState.Done || allowLaunch;
            Status.Back.Text=state==InstallState.Done?"完成":"关闭";
            Status.Next.Text=state==InstallState.Done?(allowLaunch?"打开轻检":"完成"):"返回选项";
            if(Status.Back.Visible)Status.Back.Focus();else Status.Next.Focus();
        }
        void ShowFailure(Exception error)
        {
            string reason=error.Message.Trim();
            if(reason=="")reason=error.GetType().Name;
            string tip=waiting?"请退出旧版轻检，返回选项后可手动更新。":
                "请按下方提示核对安装位置、权限和正在使用的文件，再返回选项。";
            Outcome(InstallState.Failed,operation+"未完成",tip,"失败原因",
                reason+Notes()+(String.IsNullOrEmpty(path)?"":"\n位置    "+path));
        }
        void ShowCancelled()
        {
            Outcome(InstallState.Cancelled,"已取消"+operation,"本次操作未提交。你可以返回选项重新开始，或关闭此窗口。",
                "所选位置",(path??"")+Notes());
        }
        void Progress(int value,string description)
        {
            if(InvokeRequired){Invoke(new Action<int,string>(Progress),value,description);return;}
            if(State!=InstallState.Running || stop.IsCancellationRequested)return;
            if(value>=70)
            {
                locked=true;Status.Next.Enabled=false;Status.Next.Text="正在完成…";
                Status.Stage.Text="正在应用更改，请勿关闭电脑";
            }
            Status.Subtitle.Text=description;
            Status.SetProgress(value,InstallState.Running);
            // Paint before returning, including on local drives that finish in a few frames.
            Status.Update();Status.Track.Update();Status.Percent.Update();Status.Subtitle.Update();
        }
        static Task OnInstallerThread(Action action)
        {
            // Shortcut creation uses WScript.Shell. Keep its COM calls on one STA thread.
            var complete=new TaskCompletionSource<bool>();
            var thread=new Thread(new ThreadStart(delegate{
                try{action();complete.SetResult(true);}
                catch(Exception ex){complete.SetException(ex);}
            }));
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();return complete.Task;
        }
        async void Perform(string verb,string target,bool canOpen,Action change,UpdateRequest handoff=null)
        {
            if(State!=InstallState.Options)return;
            operation=verb;path=target;allowLaunch=canOpen;
            waiting=handoff!=null;locked=false;
            State=InstallState.Running;
            stop=new CancellationTokenSource();
            package.Notes.Clear();
            package.Token=stop.Token;package.Progress=Progress;
            ShowStatus();
            Status.Copy.Visible=Status.Back.Visible=false;
            Status.Next.Text="取消"+operation;
            Status.Title.Text="正在"+operation+"轻检";
            Status.Describe("操作位置",path);
            Progress(0,waiting?"正在等待旧版轻检退出。请先保存工作并关闭其他轻检窗口。":"正在检查安装条件…");
            Status.Refresh();
            Exception failure=null;bool cancelled=false;
            try
            {
                if(waiting)
                {
                    var clock=Stopwatch.StartNew();
                    while(!handoff.Ready)
                    {
                        if(clock.Elapsed.TotalSeconds>=45)throw new IOException("旧版轻检仍在运行，未能开始更新。");
                        await Task.Delay(180,stop.Token);
                    }
                    waiting=false;
                }
                stop.Token.ThrowIfCancellationRequested();
                await OnInstallerThread(change);
            }
            catch(OperationCanceledException ex)
            {
                if(stop.IsCancellationRequested && !locked)cancelled=true;else failure=ex;
            }
            catch(Exception ex){failure=ex;}
            finally
            {
                package.Progress=null;package.Token=CancellationToken.None;stop.Dispose();stop=null;
            }
            if(cancelled){ShowCancelled();return;}
            if(failure!=null){ShowFailure(failure);return;}
            string subtitle=canOpen?"轻检 "+Package.Version.ToString(3)+" 已就绪。"+shortcuts:
                operation=="卸载"?"个人数据、隔离文件和历史记录已保留。":
                operation=="恢复"?"已恢复上个版本。请从原位置打开轻检。":"请从新的安装位置打开轻检。";
            string details=(canOpen?package.App:path)+Notes();
            Outcome(InstallState.Done,operation+"完成",subtitle,package.Notes.Count>0?"操作位置与提示":canOpen?"程序位置":"操作位置",details);
        }
        void Install(bool remove,UpdateRequest handoff=null)
        {
            if(State!=InstallState.Options)return;
            bool automatic=handoff!=null;
            bool desk=automatic?package.HasLink(0):desktop.Checked;
            bool start=automatic?package.HasLink(1):menu.Checked;
            Version from=automatic?handoff.From:null;
            string verb=remove?"卸载":automatic?"更新":package.Installed?"更新或修复":"安装";
            shortcuts="以后可双击下方位置的轻检.exe 打开。";
            Perform(verb,package.Folder,!remove,delegate{
                package.Apply(remove,desk,start,Registration??package.Register,ShortcutSource,from);
                if(remove)return;
                try
                {
                    var installed=new Package(package.Folder,package.Links[0],package.Links[1]);
                    bool onDesktop=installed.ExistingLink(0),inMenu=installed.ExistingLink(1);
                    if(onDesktop || inMenu)shortcuts="下次可从"+(onDesktop && inMenu?"桌面或开始菜单":onDesktop?"桌面":"开始菜单")+"打开轻检。";
                }
                catch(Exception){/* The installation already committed. Fall back to the verified program location. */}
            },handoff);
        }

        Label LabelAt(string caption,int x,int y,int width,int height,float size,bool bold,Color color)
        {
            var line=new Label {Text=caption,Location=new Point(x,y),Size=new Size(width,height),
                Font=new Font("Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular),
                ForeColor=color,UseMnemonic=false,AutoEllipsis=true};
            Controls.Add(line);return line;
        }
        Button Command(string caption,int x,int y,int width,Color fill,Color ink,Action click)
        {
            var button=new Button{Text=caption,Location=new Point(x,y),Size=new Size(width,40),FlatStyle=FlatStyle.Flat,
                BackColor=fill,ForeColor=ink,Cursor=Cursors.Hand,UseMnemonic=false};
            button.FlatAppearance.BorderSize=0;button.Click+=delegate{click();};Controls.Add(button);return button;
        }
        CheckBox Choice(string caption,int x)
        {
            var control=new CheckBox{Text=caption,Location=new Point(x,237),Size=new Size(248,32)};
            Controls.Add(control);return control;
        }
        void Display(Package selected)
        {
            State=InstallState.Options;
            Status.Visible=false;Status.Track.Percent=0;
            foreach(Control c in Controls)if(c!=Status)c.Visible=true;
            bool first=package==null;
            package=selected;
            bool fresh=!package.Installed && !package.Residual;
            heading.Text=uninstall?"卸载轻检":package.Installed?"管理已安装的轻检":"安装轻检";
            location.Text=package.Folder;
            bool manage=package.Installed && !uninstall && !Package.Self.Equals(package.Helper,StringComparison.OrdinalIgnoreCase);
            location.Width=fresh || manage?420:536;
            location.Select(0,0);
            browse.Visible=fresh;
            migrate.Visible=manage;
            restore.Visible=manage && package.PreviousVersion!=null;
            cleanup.Visible=!fresh && !uninstall;
            cleanup.Text=package.Residual?"清理卸载器":"卸载轻检";
            primary.Text=uninstall?"卸载轻检":package.Installed?"更新或修复":"安装轻检";
            var choices=new[]{desktop,menu};
            for(int i=0;i<choices.Length;i++)
            {
                choices[i].Visible=!uninstall;
                bool wasChecked=choices[i].Checked;
                choices[i].Enabled=package.LinkAvailable(i);
                choices[i].Checked=choices[i].Enabled && (package.Installed?package.ExistingLink(i):first || wasChecked);
            }
            if(uninstall)
                note.Text="请先在「设置 → 定时体检与保护 → 定时体检」停用任务，检查并还原需要的隔离文件。卸载保留个人数据、隔离区、备份和历史记录。";
            else if(package.Installed)
                note.Text="更新沿用原位置并保留一份旧版。迁移或恢复前请先更新到本安装包版本，关闭轻检，迁移前还需关闭定时体检。快捷方式选项仅用于更新或修复。";
            else if(package.Residual)
                note.Text="此处保留了上次卸载时正在使用的卸载器和安装记录。可在原位置重新安装，或用原始安装包清理它们，再选择新位置。";
            else
                note.Text="选择磁盘时使用 Programs\\QingJian，选择文件夹时使用其 QingJian 子目录。安装后可在「设置与更新 → 数据存储位置」更改数据目录。";
            if(!uninstall && (!desktop.Enabled || !menu.Enabled))note.Text+=" 灰色选项表示目录不可用或有同名项目。";
        }
        void Browse()
        {
            using(var dialog=new FolderBrowserDialog{Description="选择本地磁盘或文件夹。安装前请核对窗口中显示的完整安装位置。",ShowNewFolderButton=true})
            {
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                try{var next=Package.Current(dialog.SelectedPath);choice=dialog.SelectedPath;Display(next);}
                catch(Exception ex){MessageBox.Show(this,ex.Message,"不能使用此位置",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
            }
        }

        internal SetupWindow(Package p,bool removing,UpdateRequest handoff=null,Exception problem=null,bool updateError=false)
        {
            uninstall=removing && (p==null || p.Installed);
            AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
            Font=new Font("Microsoft YaHei UI",10);BackColor=Color.White;ForeColor=Color.FromArgb(20,53,62);
            ClientSize=new Size(600,450);Text="轻检  ·  安装与卸载";FormBorderStyle=FormBorderStyle.FixedDialog;
            MaximizeBox=false;MinimizeBox=false;StartPosition=FormStartPosition.CenterScreen;
            try{Icon=Icon.ExtractAssociatedIcon(Package.Self);}catch{}
            LabelAt("轻检     /     "+Package.Version.ToString(3),30,22,520,28,11,true,accent);
            heading=LabelAt("",28,56,548,48,21,true,ForeColor);
            LabelAt(uninstall?"仅移除本账户轻检管理的离线包关联。":"仅当前账户使用。安装后可双击 .qjupdate，已有打开方式会保留。",30,109,540,30,10,false,secondary);
            LabelAt("安装位置",30,149,530,24,10,true,ForeColor);
            location=new TextBox{ReadOnly=true,BorderStyle=BorderStyle.None,BackColor=Color.FromArgb(239,247,245),
                ForeColor=secondary,Location=new Point(32,181),Size=new Size(420,47),Multiline=true,
                AccessibleName="完整安装位置",ScrollBars=ScrollBars.Vertical,TabStop=true};
            Controls.Add(location);
            browse=Command("更改位置",464,182,106,Color.FromArgb(225,245,239),accent,Browse);
            migrate=Command("迁移位置",464,182,106,Color.FromArgb(225,245,239),accent,delegate{Manage(true);});
            desktop=Choice("桌面快捷方式",30);menu=Choice("开始菜单快捷方式",285);
            note=LabelAt("",30,uninstall?245:281,542,90,10,false,secondary);
            Command("取消",30,382,94,Color.FromArgb(240,246,246),secondary,BeforeCancel);
            restore=Command("恢复上版",132,382,98,Color.FromArgb(225,245,239),accent,delegate{Manage(false);});
            cleanup=Command("",238,382,143,Color.FromArgb(253,240,237),
                Color.FromArgb(164,51,48),delegate{Run(true);});
            primary=Command("",395,382,175,accent,Color.White,delegate{Run(uninstall);});
            Controls.Add(Status);
            Status.Back.Click+=delegate{Close();};Status.Next.Click+=delegate{Next();};
            Reload=()=>Package.Current(choice);
            if(p!=null)Display(p);
            if(problem!=null)
            {
                operation=updateError?"更新":removing?"卸载":"安装";
                waiting=updateError;path=p==null?null:p.Folder;
                ShowFailure(problem);
            }
            else if(handoff!=null)
            {
                Text="轻检  ·  软件更新";
                foreach(Control c in Controls)if(c!=Status)c.Visible=false;
                Shown+=delegate{Install(false,handoff);};
            }
        }

        void Manage(bool move)
        {
            try
            {
                string destination=null,prompt;
                if(move)
                {
                    using(var dialog=new FolderBrowserDialog{Description="请选择新安装位置，关闭定时体检后再迁移。",ShowNewFolderButton=true})
                    {
                        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                        destination=Package.TargetForSelection(dialog.SelectedPath);
                    }
                    prompt="将程序和上版备份迁移到以下目录，并更新原有快捷方式及卸载登记？\n"+destination+
                        "\n\n旧位置只移除可核验的程序文件。个人数据仍在原数据目录，定时体检需在新位置重新开启。";
                }
                else
                {
                    var old=package.PreviousVersion;
                    if(old==null)throw new IOException("找不到完整的旧版备份。");
                    prompt="确认将程序和卸载器恢复到 "+old.ToString(3)+"？\n此操作将替换当前版本并用掉这份上版备份。个人数据不会回退。";
                }
                if(MessageBox.Show(this,prompt,"请先关闭轻检",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                if(move)Perform("迁移",destination,false,delegate{package.Migrate(destination,target=>package.RegisterAt(false,target,Package.Version),null);});
                else Perform("恢复",package.Folder,false,delegate{package.Restore(version=>package.RegisterAt(false,package,version));});
            }
            catch(Exception ex){operation=move?"迁移":"恢复";path=package.Folder;ShowFailure(ex);}
        }

        void Run(bool remove)
        {
            if(remove && MessageBox.Show(this,"确认移除本账户安装的轻检、上版程序备份及其快捷方式？\n请先关闭轻检和定时体检，检查隔离区。个人数据和隔离文件将保留。"+
                (Package.Self.Equals(package.Helper,StringComparison.OrdinalIgnoreCase)?"\n正在运行的卸载器和校验记录将保留。":""),
                "确认卸载",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            Install(remove);
        }
    }

    // A PID and version are hints, never destinations or commands. Resolve the old
    // process only if it is still running. Recheck the per-user receipt either way.
    internal sealed class UpdateRequest : IDisposable
    {
        internal readonly Version From;
        readonly Process process;
        UpdateRequest(Version version,Process app){From=version;process=app;}
        internal bool Ready {get{return process==null || process.HasExited;}}
        internal static UpdateRequest Open(Package package,string[] args,Func<int,Process> lookup)
        {
            int pid; Version from;
            if(args.Length!=3 || args[0]!="--update-from" ||
               !Int32.TryParse(args[1],NumberStyles.None,CultureInfo.InvariantCulture,out pid) || pid<=0 ||
               !Version.TryParse(args[2],out from) || from.Revision<0 || args[2]!=from.ToString())
                throw new IOException("更新请求格式无效。");
            package.CheckUpgrade(from);
            Process app;
            try{app=lookup(pid);}
            catch(ArgumentException){return new UpdateRequest(from,null);}
            try
            {
                // Keep the opened process handle until it exits, even if its ID is reused.
                if(!app.HasExited)
                {
                    try
                    {
                        using(var here=Process.GetCurrentProcess())
                        {
                            if(app.SessionId!=here.SessionId || !String.Equals(app.MainModule.FileName,package.App,StringComparison.OrdinalIgnoreCase))
                                throw new IOException("发起更新的程序与当前账户的安装位置不一致。");
                        }
                    }
                    catch(InvalidOperationException){if(!app.HasExited)throw;}
                    catch(System.ComponentModel.Win32Exception){if(!app.HasExited)throw;}
                }
                return new UpdateRequest(from,app);
            }
            catch{app.Dispose();throw;}
        }
        public void Dispose(){if(process!=null)process.Dispose();}
    }

    internal static class Program
    {
        [STAThread] static void Main(string[] args)
        {
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                bool first;
                using(var guard=new Mutex(true,@"Local\"+Package.Id,out first))
                {
                    if(!first)throw new IOException("已有一个安装窗口，请先完成当前操作。");
                    bool update=args.Length>0 && args[0]=="--update-from";
                    bool removing=args.Length==1 && args[0]=="--uninstall";
                    Package package=null;
                    UpdateRequest request=null;
                    Exception problem=null;
                    try
                    {
                        package=Package.Current();
                        if(update)request=UpdateRequest.Open(package,args,Process.GetProcessById);
                    }
                    catch(Exception ex){problem=ex;}
                    using(request)
                    using(var window=new SetupWindow(package,removing,request,problem,update))
                        Application.Run(window);
                }
            }
            catch(Exception ex){MessageBox.Show(ex.Message,"轻检安装助手",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
        }
    }
}
