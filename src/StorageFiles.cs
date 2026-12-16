using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace QingJian
{
    internal enum StorageMode { Space, Duplicate, Move, Special, Downloads }

    internal sealed class StorageItem : INotifyPropertyChanged
    {
        internal string Path, Kind, Hash, Note, Game, DownloadRoot;
        internal long Bytes;
        internal DateTime Modified, Created;
        internal int Group;
        internal bool Keeper, ReviewOnly, Important, Busy;
        public string Title { get { return (Keeper?"[保留]  ":Busy?"[可能在用]  ":Important?"[资料保护]  ":ReviewOnly?"[仅查看]  ":"")+
            Kind+"    ·    "+Format.Size(Bytes)+"    ·    "+System.IO.Path.GetFileName(Path); } }
        public string Caption { get { return Modified.ToLocalTime().ToString("yyyy-MM-dd")+"    "+Path; } }
        public bool Allowed { get { return !Keeper && !ReviewOnly; } }
        public event PropertyChangedEventHandler PropertyChanged;
        bool selected;
        public bool Picked
        {
            get { return selected; }
            set {
                bool next=Allowed && value;
                if(next==selected)return;
                selected=next; Notify("Picked");
            }
        }
        void Notify(string property)
        {
            var h=PropertyChanged; if(h!=null)h(this,new PropertyChangedEventArgs(property));
        }
        internal void Keep(bool flag)
        {
            Keeper=flag;
            if(flag)Picked=false;
            Notify("Title");Notify("Allowed");
        }
        internal void CheckUsage()
        {
            if(!ReviewOnly && SafeStore.InUse(Path)){Busy=ReviewOnly=true;}
        }
    }

    internal static class StorageFiles
    {
        internal const StringComparison Same=StringComparison.OrdinalIgnoreCase;
        internal const FileAttributes Unsafe=FileAttributes.System|FileAttributes.Hidden|FileAttributes.Device|
            FileAttributes.Offline|FileAttributes.ReparsePoint|FileAttributes.Encrypted|(FileAttributes)0x5C0000;
        static readonly HashSet<string> Denied=new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "Windows","Windows.old","WindowsApps","WinSxS","Program Files","Program Files (x86)","Program Files (Arm)",
            "ProgramData","AppData","Application Data","Local Settings","Documents and Settings","System Volume Information",
            "Recovery","Boot","EFI","Config.Msi","MSOCache","WpSystem","WindowsImageBackup","Packages","node_modules",
            "__pycache__","venv","steamapps","SteamLibrary","XboxGames","DriverStore","RECYCLER","Recycled",
            "System32","SysWOW64","OEM","Apps","Applications","User Data","WeChat Files","xwechat_files","Tencent Files"
        };
        static readonly HashSet<string> Personal=new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            ".jpg",".jpeg",".png",".gif",".bmp",".webp",".tiff",".heic",".heif",".dng",".nef",".raw",".arw",
            ".mp4",".mov",".avi",".wmv",".webm",".flv",".mkv",".ts",".m4v",".mpeg",".mpg",".m2ts",".3gp",
            ".mp3",".flac",".wav",".aac",".ogg",".wma",".m4a",".ape",".srt",".ass",".vtt",
            ".pdf",".doc",".docx",".xls",".xlsx",".ppt",".pptx",".csv",".txt",".md",".epub",".rtf",".wps",
            ".odt",".ods",".odp",".zip",".rar",".7z",".tar",".gz",".xz",".iso",".psd",".ai",".svg"
        };
        static readonly string profile=Folder(Environment.SpecialFolder.UserProfile);
        static readonly string[] clouds=new[]{"OneDrive","OneDriveConsumer","OneDriveCommercial"}
            .Select(Environment.GetEnvironmentVariable).Where(p=>!String.IsNullOrWhiteSpace(p)).ToArray();
        static readonly string[] system=new[]{Environment.SpecialFolder.Windows,Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.LocalApplicationData,Environment.SpecialFolder.CommonApplicationData}
            .Select(Folder).Where(p=>p.Length>0).ToArray();

        internal static string Folder(Environment.SpecialFolder kind)
        {
            return Environment.GetFolderPath(kind,Environment.SpecialFolderOption.DoNotVerify);
        }
        internal static bool PersonalFile(string path){return Personal.Contains(Path.GetExtension(path));}
        internal static bool Local(string path)
        {
            return !String.IsNullOrEmpty(path) && path.Length>=3 && path.Length<260 && path[1]==':' &&
                path[2]=='\\' && path.IndexOf(':',2)<0 && !path.Contains("/") &&
                path==Path.GetFullPath(path) && DiskCatalog.IsReady(path.Substring(0,3));
        }
        internal static bool Inside(string path,string root)
        {
            return root.Length>0 && (path.Equals(root,Same) || path.StartsWith(root.TrimEnd('\\')+"\\",Same));
        }

        internal static bool AllowedName(string path,StorageMode mode)
        {
            if(path.Length>=260 || SafeStore.IsProtected(path)) return false;
            string name=Path.GetFileName(path);
            if(name.Length==0 || name[0]=='$' || name[0]=='.' || name.EndsWith(".") || name.EndsWith(" ") ||
                name.StartsWith("OneDrive",Same) || name.Equals("Dropbox",Same) || name.Equals("iCloudDrive",Same) ||
                name.Equals("Google Drive",Same) || name.Equals("百度网盘",Same) || clouds.Any(s=>path.Equals(s,Same))) return false;
            if(mode!=StorageMode.Space && mode!=StorageMode.Special &&
                (Denied.Contains(name) || system.Any(s=>path.Equals(s,Same))))return false;
            var parent=Path.GetDirectoryName(path);
            if(parent!=null && (String.Equals(parent,Path.GetDirectoryName(profile),Same) ||
                String.Equals(Path.GetFileName(parent),"Users",Same)) && !path.Equals(profile,Same) &&
                !(mode==StorageMode.Special && path.Equals(Environment.GetEnvironmentVariable("PUBLIC"),Same)))
                return false;
            return true;
        }

        internal static bool DirectoryOK(string path,StorageMode mode)
        {
            if(!Local(path) || SafeStore.IsProtected(path))return false;
            string current=path.Substring(0,3);
            foreach(string name in path.Substring(3).Split(new[]{'\\'},StringSplitOptions.RemoveEmptyEntries))
            {
                current=Path.Combine(current,name);
                if(!AllowedName(current,mode))return false;
                var mask=Unsafe;
                if(current.Equals(profile,Same) || current.Equals(Path.GetDirectoryName(profile),Same) ||
                    ((mode==StorageMode.Space || mode==StorageMode.Special) &&
                    (name.Equals("AppData",Same) || name.Equals("ProgramData",Same))))
                    mask&=~(FileAttributes.System|FileAttributes.Hidden);
                if((File.GetAttributes(current)&(mask|FileAttributes.Directory))!=FileAttributes.Directory)return false;
            }
            return true;
        }

        internal static StorageItem Item(FileInfo file,string kind)
        {
            bool important=SafeStore.Important(file.FullName,false);
            return new StorageItem{ Path=file.FullName, Kind=kind, Bytes=file.Length, Modified=file.LastWriteTimeUtc,
                Created=file.CreationTimeUtc, Important=important, ReviewOnly=(file.Attributes&FileAttributes.ReadOnly)!=0 || important };
        }

        [StructLayout(LayoutKind.Sequential,Pack=4)]
        struct Identity
        {
            public FileAttributes Attributes;
            public long Created, Accessed, Modified;
            public uint Volume, High, Low, Links, IndexHigh, IndexLow;
        }
        [DllImport("kernel32.dll")] static extern bool GetFileInformationByHandle(SafeFileHandle h,out Identity info);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle h,StringBuilder s,uint size,uint flags);

        internal static FileStream Read(StorageItem item,StorageMode mode)
        {
            string path=item.Path;
            if(!Local(path) || !DirectoryOK(Path.GetDirectoryName(path),mode) || !AllowedName(path,mode) ||
               (mode==StorageMode.Downloads ? !StorageSources.DownloadCandidate(item) :
                    mode!=StorageMode.Special && !PersonalFile(path)) ||
               (File.GetAttributes(path)&(Unsafe|FileAttributes.Directory))!=0)
                throw new IOException("文件受保护、不是普通文件或位置不可用。");
            var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,4096,
                mode==StorageMode.Duplicate || mode==StorageMode.Downloads?FileOptions.None:FileOptions.SequentialScan);
            try
            {
                Identity info;
                var full=new StringBuilder(512);
                uint n=GetFinalPathNameByHandleW(stream.SafeFileHandle,full,512,0);
                if(n==0 || n>=512 || !full.ToString().Equals(@"\\?\"+path,Same) ||
                    !GetFileInformationByHandle(stream.SafeFileHandle,out info) || info.Links!=1 ||
                    (info.Attributes&(Unsafe|FileAttributes.Directory))!=0 ||
                    stream.Length!=item.Bytes || info.Modified!=item.Modified.ToFileTimeUtc() ||
                    info.Created!=item.Created.ToFileTimeUtc())
                    throw new IOException("文件已变化或含链接，已跳过。");
                return stream;
            }
            catch {stream.Dispose();throw;}
        }

        internal static string Digest(FileStream stream,CancellationToken token)
        {
            using(var sha=new SHA256Cng())
            {
                var buffer=new byte[131072]; int read;
                while((read=stream.Read(buffer,0,buffer.Length))!=0)
                {
                    token.ThrowIfCancellationRequested();
                    sha.TransformBlock(buffer,0,read,buffer,0);
                }
                token.ThrowIfCancellationRequested();
                sha.TransformFinalBlock(buffer,0,0);
                return BitConverter.ToString(sha.Hash).Replace("-","");
            }
        }

        // Lock the retained copy against writers and deletion until all selected copies have been processed.
        internal static FileStream HoldKeeper(StorageItem keep,CancellationToken token)
        {
            if(!keep.Keeper || keep.Picked || keep.Group==0 || String.IsNullOrEmpty(keep.Hash))
                throw new IOException("请为每组选择一份要保留的文件。");
            var stream=Read(keep,keep.DownloadRoot==null?StorageMode.Duplicate:StorageMode.Downloads);
            try
            {
                if(Digest(stream,token)!=keep.Hash)throw new IOException("保留文件内容已变化。");
                return stream;
            }
            catch{stream.Dispose();throw;}
        }

        internal static void Quarantine(StorageItem item,StorageItem keeper,CancellationToken token,Func<string,bool> running=null)
        {
            if(!item.Picked || !item.Allowed)throw new IOException("未选择或不可处理。");
            if(item.Game!=null && (running??StorageSources.GameRunning)(item.Game))
                throw new IOException(item.Game+" 已运行或状态不明，请完全退出后再试。");
            bool download=item.DownloadRoot!=null;
            if(download && (!StorageSources.DownloadCandidate(item) || StorageSources.PackageName(item.Path)==null ||
                keeper==null && !StorageSources.OldPackage(item)))
                throw new IOException("该文件不符合下载整理条件。");
            if(keeper!=null)
            {
                if(!keeper.Keeper || item.Group<=0 || !String.Equals(item.DownloadRoot,keeper.DownloadRoot,Same) ||
                    item.Path.Equals(keeper.Path,Same) || item.Group!=keeper.Group ||
                    item.Hash==null || item.Hash!=keeper.Hash)throw new IOException("重复文件分组已变化。");
                using(var stream=Read(item,download?StorageMode.Downloads:StorageMode.Duplicate))
                    if(Digest(stream,token)!=keeper.Hash)throw new IOException("内容已变化，已保留。");
            }
            else
            {
                if(item.Group!=0 || item.Hash!=null)throw new IOException("未锁定要保留的文件。");
                using(var stream=Read(item,download?StorageMode.Downloads:StorageMode.Special))
                {
                    if(Path.GetExtension(item.Path).Equals(".lnk",Same) &&
                        (StorageLinks.Target(stream)!=item.Note || !StorageLinks.Missing(item.Note)))
                        throw new IOException("快捷方式目标已变化或无法核实。");
                }
            }
            token.ThrowIfCancellationRequested();
            SafeStore.Put(item.Path,item.Bytes,item.Modified,item.Kind,item.Hash);
        }

        // Copy without overwrite. Keep the source if copying, verification or quarantine fails.
        internal static void Transfer(StorageItem item,string directory,CancellationToken token)
        {
            if(!item.Picked || !item.Allowed || !DirectoryOK(directory,StorageMode.Move) ||
                directory.Length<=3 || !PersonalFile(item.Path))
                throw new IOException("请选择普通文件和其他磁盘上的个人子文件夹。");
            string target=Path.Combine(directory,Path.GetFileName(item.Path));
            if(Path.GetPathRoot(target).Equals(Path.GetPathRoot(item.Path),Same))
                throw new IOException("目标必须是另一块本地磁盘。");
            CopyAndIsolate(item,target,token);
        }

        internal static void CopyAndIsolate(StorageItem item,string target,CancellationToken token)
        {
            if(!item.Picked || !item.Allowed || !Local(target) ||
                !DirectoryOK(Path.GetDirectoryName(target),StorageMode.Move) ||
                Path.GetFileName(target)!=Path.GetFileName(item.Path))
                throw new IOException("目标文件不符合要求，已保留原件。");
            if(!AllowedName(target,StorageMode.Move) || File.Exists(target) || Directory.Exists(target))
                throw new IOException("目标同名、路径过长或受保护，未覆盖。");
            using(var source=Read(item,StorageMode.Move))
            {
                token.ThrowIfCancellationRequested();
                var hash=Digest(source,token);
                File.Copy(item.Path,target,false);
                var destination=Item(new FileInfo(target),"目标文件");
                using(var copy=Read(destination,StorageMode.Move))
                {
                    if(destination.Bytes!=item.Bytes || Digest(copy,token)!=hash)
                        throw new IOException("SHA-256 校验未通过，源文件已保留。");
                    source.Dispose();
                    token.ThrowIfCancellationRequested();
                    SafeStore.Put(item.Path,item.Bytes,item.Modified,"跨盘迁移到 "+target,hash);
                }
            }
        }
    }
}
