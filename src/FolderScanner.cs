using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace QingJian
{
    // 手动选择文件夹或按盘分析，所有结果均只读。
    internal static class FolderScanner
    {
        const long MB = 1024L * 1024;
        const int MaxDepth = 32;
        const int MaxStored = 100000;
        const FileAttributes RootFlags = FileAttributes.Hidden | FileAttributes.System;
        const FileAttributes Unsafe = FileAttributes.Hidden | FileAttributes.System |
            FileAttributes.Encrypted | FileAttributes.Offline | FileAttributes.ReparsePoint |
            FileAttributes.Device | (FileAttributes)0x40000 | (FileAttributes)0x80000 |
            (FileAttributes)0x100000 | (FileAttributes)0x400000; // 云文件占位及固定状态
        const StringComparison Ignore = StringComparison.OrdinalIgnoreCase;
        static readonly HashSet<string> Excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "Windows", "Windows.old", "WindowsApps", "WinSxS", "Program Files", "Program Files (x86)",
            "ProgramData", "AppData", "Application Data", "Local Settings", "Documents and Settings",
            "System Volume Information", "Recovery", "PerfLogs", "Boot", "EFI", "Config.Msi",
            "MSOCache", "WpSystem", "ModifiableWindowsApps", "Packages", "User Data", "node_modules",
            "__pycache__", "venv", "steamapps", "SteamLibrary", "XboxGames", "WindowsImageBackup",
            "WindowsAppsMSIXVC", "WUTemp", "Windows10Upgrade", "ESD", "OEM", "System32",
            "SysWOW64", "Program Files (Arm)", "Applications", "Apps", "AppDataLocal", "MSIXVC",
            "inetpub", "DriverStore", "Program Files (x64)", "Package Cache", "squirrelTemp",
            "RECYCLER", "Recycled", "RecoveryImage", "Windows.~BT", "Documents and Settings.old",
            "Google Drive File Stream", "iCloud", "MEGAsync", "Box Sync", "Nutstore", "SynologyDrive",
            "OneDrive", "Dropbox", "Google Drive", "GoogleDrive", "iCloudDrive", "iCloud Drive",
            "iCloud Photos", "BaiduSyncdisk", "BaiduNetdisk", "坚果云", "百度网盘", "阿里云盘"
        };
        static readonly HashSet<string> Archives = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".zst", ".cab"
        };
        static readonly HashSet<string> Installers = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            ".msi", ".msp", ".msix", ".msixbundle", ".appx", ".appxbundle", ".apk", ".dmg"
        };
        static readonly Regex Setup = new Regex(@"(?:setup|installer|^install|[-_ ]install|安装程序|安装包)(?:$|[0-9 ._()\-])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        sealed class Entry
        {
            public string Path, Label;
            public long Bytes, WriteTime, Created;
            public uint Volume;
            public ulong FileId;
            public int Group;

            public bool Matches(NativeInfo info)
            {
                return info.Size == Bytes && info.Written == WriteTime && info.Created == Created &&
                       info.Volume == Volume && info.FileId == FileId;
            }
        }

        sealed class SkippedPath : IOException { public SkippedPath(string reason) : base(reason) { } }

        sealed class Job
        {
            public ScanContext Context;
            public int Remaining, Group, Indexed, StartFound, NoIndex, NoHash, Omitted;
            public long Cutoff, Budget;
            public bool Drives, Duplicates;
            public string Profile, ProfileParent;
            public string HashLabel { get { return Drives ? "跨盘核对 SHA-256" : "核对同大小文件的 SHA-256"; } }
            public DigestIndex Index;
            public SortedDictionary<long, List<Entry>> Sizes;
            public readonly HashSet<string> Protected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> Covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> Volumes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public bool ImportantDirectory(string path)
            {
                return (Drives && Volumes.Contains(path)) || path.Equals(Profile, Ignore) ||
                    path.Equals(ProfileParent, Ignore);
            }

            public bool CanAdd(string path)
            {
                if (Context.Found - StartFound < MaxStored) return true;
                Omitted++;
                Context.Incomplete = true;
                Context.Skip(path, "只读分析结果已达 10 万条上限");
                return false;
            }
        }

        static string ProfilePath()
        {
            return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile,
                Environment.SpecialFolderOption.DoNotVerify);
        }

        static Job CreateJob(ScanContext context, bool drives, bool duplicates, long budget, string profile)
        {
            var job = new Job { Context = context, Budget = budget,
                Drives = drives, Duplicates = duplicates, StartFound = context.Found,
                Profile = String.IsNullOrEmpty(profile) ? "" : profile.TrimEnd('\\'),
                Cutoff = context.Start.ToUniversalTime().AddDays(-30).ToFileTimeUtc() };
            if (job.Profile.Length > 3) job.ProfileParent = Path.GetDirectoryName(job.Profile);
            if (duplicates)
            {
                job.Sizes = new SortedDictionary<long, List<Entry>>();
            }
            foreach (var id in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles,
                Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ApplicationData,
                Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.CommonApplicationData })
                job.Protected.Add(Environment.GetFolderPath(id, Environment.SpecialFolderOption.DoNotVerify));
            foreach (string variable in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
            {
                string path = Environment.GetEnvironmentVariable(variable);
                if (!String.IsNullOrEmpty(path)) job.Protected.Add(path.TrimEnd('\\'));
            }
            // 此前专用清理规则已列出的文件不能再用作“保留参照”。
            foreach (var finding in context.Results)
                if (finding.Category == Category.Junk) job.Covered.Add(finding.Path);
            return job;
        }

        public static void Scan(ScanContext context, string folder)
        {
            ScanWithLimits(context, folder, 100000, 2048 * MB);
        }

        internal static void ScanWithLimits(ScanContext context, string folder, int limit, long budget)
        {
            context.Stage("分析所选文件夹");
            var job = CreateJob(context, false, true, budget, ProfilePath());
            job.Remaining = limit;
            folder = (folder ?? "").TrimEnd('\\');
            try
            {
                if (!AllowedRoot(job, folder))
                {
                    context.Skip(folder, "只检查本地固定磁盘上的个人子文件夹，跳过系统、应用、云端和链接位置");
                    return;
                }
                context.Visit(folder);
                if (!Walk(job, folder, 0))
                {
                    context.Incomplete = true;
                    context.Skip(folder, "已到达单次文件与子目录检查数量上限，未遍历其余内容");
                }
            }
            catch (Exception e) { if (!Skip(context, folder, e)) throw; }
            Finish(job);
        }

        internal static void ScanDrives(ScanContext context, string[] roots, bool duplicates)
        {
            ScanVolumes(context, roots, duplicates, 1000000, 8192 * MB, ProfilePath(), DiskCatalog.IsReady);
        }

        // 将卷的就绪检查作为参数，测试可将各卷替换成隔离的样本目录。
        internal static void ScanVolumes(ScanContext c, string[] roots, bool duplicates, int limit,
            long budget, string profile, Func<string, bool> isReady)
        {
            c.Token.ThrowIfCancellationRequested();
            var job = CreateJob(c, true, duplicates, budget, profile);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in roots ?? new string[0])
            {
                if (!seen.Add(root)) continue;
                c.Stage("分析本地磁盘 " + root);
                int visited = c.Visited, skipped = c.Skipped;
                job.Remaining = limit;
                string status = "";
                try
                {
                    if (String.IsNullOrEmpty(root) || !isReady(root))
                    {
                        status = "请检查本地固定磁盘是否就绪";
                        c.Incomplete = true;
                        c.Skip(root ?? "", status);
                        continue;
                    }
                    job.Volumes.Add(root);
                    c.Visit(root);
                    if (!Walk(job, root, 0))
                    {
                        status = "达到本盘 " + limit.ToString("N0") + " 项遍历上限，未检查剩余内容";
                        c.Incomplete = true;
                        c.Skip(root, status);
                    }
                }
                catch (OperationCanceledException) { status = "检查已停止"; throw; }
                catch (Exception e)
                {
                    if (!Skip(c, root, e)) throw;
                    status = "无法继续读取本盘";
                    c.Incomplete = true;
                }
                finally
                {
                    c.DriveLog.Add(root + "　遍历 " + (c.Visited - visited).ToString("N0") +
                        " 处，跳过 " + (c.Skipped - skipped).ToString("N0") + " 处" +
                        (status.Length == 0 ? "" : "。 " + status));
                }
            }
            Finish(job);
            if (duplicates)
            {
                c.DriveLog.Add("跨盘比对读取预算已用 " + Format.Size(c.ReadBytes) +
                    "，抽样排除 " + c.Filtered + " 项，复用摘要 " + c.CacheHits + " 项" +
                    "，确认 " + job.Group + " 组重复文件。" +
                    (job.NoIndex == 0 ? "" : "达到 10 万个候选上限，另有 " + job.NoIndex + " 个文件未加入比对。") +
                    (job.NoHash == 0 ? "" : "读取预算不足，另有 " + job.NoHash + " 个同大小文件未计算哈希。"));
            }
            else c.DriveLog.Add("未启用重复文件比对，文件分析只读取元数据。");
            if (job.Omitted > 0)
                c.DriveLog.Add("只读结果达到 10 万条上限，另有 " + job.Omitted + " 项未列出。");
        }

        static void Finish(Job job)
        {
            if (!job.Duplicates) return;
            job.Context.Stage(job.HashLabel);
            job.Index=new DigestIndex(job.Context,job.Budget);
            int count=0;
            foreach(var pair in job.Sizes)if(pair.Value.Count>1)count+=pair.Value.Count;
            job.Context.BeginDigests(count);
            foreach (var pair in job.Sizes)
            {
                job.Context.Checkpoint();
                if (pair.Value.Count > 1) Compare(job, pair.Value);
                foreach (Entry entry in pair.Value) Emit(job, entry);
            }
            job.Index.Save();
            job.Sizes.Clear();
            job.Index=null;
        }

        static bool AllowedRoot(Job job, string path)
        {
            if (path.Length < 4 || path.Length >= 260 || path[1] != ':' || path[2] != '\\' ||
                Char.ToUpperInvariant(path[0]) < 'A' || Char.ToUpperInvariant(path[0]) > 'Z' ||
                path.IndexOf(':', 2) >= 0 || path != Path.GetFullPath(path) ||
                !DiskCatalog.IsReady(path.Substring(0, 3))) return false;
            if (path.Substring(3).Equals("Users", Ignore)) return false;
            if (path.Substring(3).StartsWith("Users\\", Ignore) &&
                !path.Equals(job.Profile, Ignore) && !path.StartsWith(job.Profile + "\\", Ignore) &&
                !path.Substring(3).Equals(@"Users\Public", Ignore) &&
                !path.Substring(3).StartsWith(@"Users\Public\", Ignore)) return false;
            string current = path.Substring(0, 3);
            foreach (string name in path.Substring(3).Split('\\'))
            {
                current = Path.Combine(current, name);
                FileAttributes mask = job.ImportantDirectory(current) ? Unsafe & ~RootFlags : Unsafe;
                if (Blocked(job, current, name) ||
                    (File.GetAttributes(current) & (mask | FileAttributes.Directory)) != FileAttributes.Directory)
                    return false;
            }
            return true;
        }

        static bool Blocked(Job job, string path, string name)
        {
            return path.Length >= 260 || name.Length == 0 || name[0] == '.' || name[0] == '$' ||
                name.EndsWith(" ", StringComparison.Ordinal) || name.EndsWith(".", StringComparison.Ordinal) ||
                name.StartsWith("OneDrive - ", Ignore) || Excluded.Contains(name) || job.Protected.Contains(path);
        }

        static bool Walk(Job job, string dir, int depth)
        {
            if(SafeStore.IsProtected(dir))return true;
            ScanContext c = job.Context;
            NativeInfo info;
            bool volume = job.Drives && depth == 0;
            using (OpenChecked(dir, true, false, out info, job.ImportantDirectory(dir)))
            {
                // 不枚举用户容器里的其他配置文件，直接进入系统给出的当前用户目录。
                if (!volume && dir.Equals(job.ProfileParent, Ignore))
                {
                    if (depth >= MaxDepth || Blocked(job, job.Profile, Path.GetFileName(job.Profile)))
                    {
                        c.Skip(dir, "当前用户路径受限制或层级过深");
                        return true;
                    }
                    if (job.Remaining-- <= 0) return false;
                    c.Visit(job.Profile);
                    return Walk(job, job.Profile, depth + 1);
                }
                bool empty = true;
                foreach (var item in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                {
                    empty = false; // 即使只含隐藏或跳过的文件，也不属于空目录。
                    if (job.Remaining-- <= 0) return false;
                    string path = Path.Combine(dir, item.Name);
                    if(SafeStore.IsProtected(path))continue;
                    c.Visit(path);
                    try
                    {
                        if (job.Covered.Contains(path)) continue;
                        bool directory = item is DirectoryInfo;
                        bool trusted = directory && job.ImportantDirectory(path);
                        FileAttributes mask = trusted ? Unsafe & ~RootFlags : Unsafe;
                        if ((item.Attributes & mask) != 0 || Blocked(job, path, item.Name) ||
                            (directory && !trusted && item.Name.Equals("Users", Ignore)) ||
                            item.Extension.Equals(".lnk", Ignore) || item.Extension.Equals(".url", Ignore))
                        {
                            c.Skip(path, "跳过受保护、隐藏、云端、应用、链接或过长的路径");
                            continue;
                        }
                        if (directory)
                        {
                            if (depth >= MaxDepth) c.Skip(path, "超过 32 层目录检查上限");
                            else if (!Walk(job, path, depth + 1)) return false;
                        }
                        else Consider(job, (FileInfo)item);
                    }
                    catch (Exception e) { if (!Skip(c, path, e)) throw; }
                }
                if (empty && !volume && !dir.Equals(job.Profile, Ignore) && job.CanAdd(dir))
                    c.Add(new Finding(Category.Personal, Path.GetFileName(dir), dir,
                    "空文件夹。应用可能需要此目录。", null, DateTime.FromFileTime(info.Written)) { InspectOnly = true });
            }
            return true;
        }

        static string AgeCategory(FileInfo file, bool drives)
        {
            string ext = file.Extension;
            if (Archives.Contains(ext)) return "旧压缩包";
            if (Installers.Contains(ext) || (ext.Equals(".exe", Ignore) && !file.Name.StartsWith("unins", Ignore) &&
                Setup.IsMatch(Path.GetFileNameWithoutExtension(file.Name)))) return "疑似旧安装包";
            if (drives)
            {
                if (ext.Equals(".tmp", Ignore) || ext.Equals(".temp", Ignore)) return "旧临时文件";
                if (ext.Equals(".dmp", Ignore) || ext.Equals(".mdmp", Ignore)) return "旧转储文件";
                if (ext.Equals(".crdownload", Ignore) || ext.Equals(".part", Ignore) ||
                    ext.Equals(".partial", Ignore) || ext.Equals(".opdownload", Ignore))
                    return "疑似未完成的下载";
            }
            return null;
        }

        static void Consider(Job job, FileInfo file)
        {
            string ageCategory = AgeCategory(file, job.Drives);
            if (file.Length < (job.Duplicates ? MB : 100 * MB) && ageCategory == null) return;
            NativeInfo info;
            using (OpenChecked(file.FullName, false, false, out info)) { }
            var e = new Entry { Path = file.FullName, Bytes = info.Size, WriteTime = info.Written,
                Created = info.Created, Volume = info.Volume, FileId = info.FileId };
            if (e.Bytes >= 100 * MB) e.Label = "大文件（至少 100 MB）";
            if (ageCategory != null && info.Written > 0 && info.Created > 0 &&
                info.Written <= job.Cutoff && info.Created <= job.Cutoff)
                e.Label = (e.Label == null ? "" : e.Label + " · ") + ageCategory + "，创建和修改均已满 30 天";
            if (!job.Duplicates || e.Bytes < MB) { Emit(job, e); return; }
            if (job.Indexed >= MaxStored)
            {
                job.NoIndex++;
                job.Context.Incomplete = true;
                job.Context.Skip(e.Path, "候选文件已达 10 万个上限，未比对重复内容");
                Emit(job, e);
                return;
            }
            job.Indexed++;
            List<Entry> group;
            if (!job.Sizes.TryGetValue(e.Bytes, out group)) job.Sizes.Add(e.Bytes, group = new List<Entry>());
            group.Add(e);
        }

        static void Emit(Job job, Entry entry)
        {
            if (entry.Group != 0 || entry.Label == null || !job.CanAdd(entry.Path)) return;
            job.Context.Add(new Finding(Category.Personal, Path.GetFileName(entry.Path), entry.Path, entry.Label,
                entry.Bytes, DateTime.FromFileTime(entry.WriteTime)) { InspectOnly = true });
        }

        static void Compare(Job job, List<Entry> files)
        {
            files.Sort(delegate(Entry a, Entry b) {
                int c = a.Created.CompareTo(b.Created);
                return c != 0 ? c : StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path);
            });
            var references = new Dictionary<string, Entry>();
            var hashes=job.Index.Compare(files,files[0].Bytes,f=>f.Path,f=>OpenCandidate(job,f),
                (f,e)=>{
                    if(!Skip(job.Context,f.Path,e))throw e;
                    if(e is SkippedPath)f.Label=null;
                },f=>{
                    job.NoHash++;
                    job.Context.Incomplete=true;
                    job.Context.Skip(f.Path,"剩余内容读取预算不足，未比对重复文件");
                });
            job.Context.Stage(job.HashLabel+" · 预算已用 "+Format.Size(job.Context.ReadBytes));
            foreach (Entry file in files)
            {
                job.Context.Checkpoint();
                string hash;
                if(!hashes.TryGetValue(file,out hash))continue;
                try
                {
                    Entry original;
                    if (!references.TryGetValue(hash, out original))
                    {
                        references.Add(hash, file);
                        continue;
                    }
                    // 参照文件可能在两次散列之间被替换或移走，重新核对其标识和时间。
                    try
                    {
                        NativeInfo info;
                        RecheckParents(job, original.Path);
                        using (OpenChecked(original.Path, false, false, out info))
                            if (!original.Matches(info)) throw new SkippedPath("参照文件已更改，跳过比对");
                    }
                    catch (Exception e)
                    {
                        if (!Skip(job.Context, original.Path, e)) throw;
                        original.Label = null;
                        references[hash] = file;
                        continue;
                    }
                    if (original.Group == 0) original.Group = ++job.Group;
                    file.Label = "重复副本 #" + original.Group.ToString("D3") +
                        "，大小和 SHA-256 均相同。" + (file.Label == null ? "" : file.Label + "。") +
                        "保留参照　" + original.Path;
                }
                catch (Exception e)
                {
                    if (!Skip(job.Context, file.Path, e)) throw;
                    if (e is SkippedPath) file.Label = null;
                }
            }
        }

        // 枚举和比对之间，父目录可能被移走或替换为链接。
        static void RecheckParents(Job job, string path)
        {
            if (!DiskCatalog.IsReady(path.Substring(0, 3)))
                throw new SkippedPath("比对时本地磁盘已不可用");
            for (int i = path.IndexOf('\\', 3); i >= 0; i = path.IndexOf('\\', i + 1))
            {
                string dir = path.Substring(0, i);
                FileAttributes mask = job.ImportantDirectory(dir) ? Unsafe & ~RootFlags : Unsafe;
                if ((File.GetAttributes(dir) & (mask | FileAttributes.Directory)) != FileAttributes.Directory)
                    throw new SkippedPath("上级路径属性已改变，未读取文件内容");
            }
        }

        static FileStream OpenCandidate(Job job, Entry file)
        {
            NativeInfo info;
            RecheckParents(job, file.Path);
            var handle = OpenChecked(file.Path, false, true, out info);
            try
            {
                if (!file.Matches(info)) throw new SkippedPath("文件已更改，跳过比对");
                return new FileStream(handle,FileAccess.Read,4096,false);
            }
            catch {handle.Dispose();throw;}
        }

        static bool Skip(ScanContext context, string path, Exception ex)
        {
            if (!(ex is IOException || ex is SecurityException || ex is UnauthorizedAccessException ||
                  ex is ArgumentException || ex is NotSupportedException || ex is CryptographicException))
                return false;
            context.Skip(path, ex is SkippedPath ? ex.Message : "路径受限、文件正在使用或无法安全读取");
            return true;
        }

        // 对实际打开的对象验证最终路径、属性和硬链接数。内容读取期间不共享写入和删除。
        static SafeFileHandle OpenChecked(string path, bool directory, bool content, out NativeInfo info,
            bool allowRootFlags = false)
        {
            const uint OpenReparsePoint = 0x00200000, Directory = 0x02000000, Read = 0x80000000;
            SafeFileHandle h = CreateFileW(path, content ? Read : 0u, content ? 1u : 3u,
                IntPtr.Zero, 3, OpenReparsePoint | (directory ? Directory : 0u), IntPtr.Zero);
            try
            {
                if (h.IsInvalid || !GetFileInformationByHandle(h, out info)) throw new IOException("文件或目录不可用");
                FileAttributes mask = directory && allowRootFlags ? Unsafe & ~RootFlags : Unsafe;
                if ((info.Attributes & mask) != 0 || ((info.Attributes & FileAttributes.Directory) != 0) != directory)
                    throw new SkippedPath("对象类型或文件属性不符合检查条件");
                if (!directory && info.Links != 1) throw new SkippedPath("文件有硬链接或无法确定链接数量");
                var resolved = new StringBuilder(512);
                uint length = GetFinalPathNameByHandleW(h, resolved, (uint)resolved.Capacity, 0);
                if (length == 0 || length >= resolved.Capacity || !resolved.ToString().Equals(@"\\?\" + path, Ignore))
                    throw new SkippedPath("实际路径与所选路径不符");
                return h;
            }
            catch { h.Dispose(); throw; }
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct NativeInfo
        {
            public FileAttributes Attributes;
            public long Created, Accessed, Written;
            public uint Volume, High, Low, Links, IndexHigh, IndexLow;
            public long Size { get { return ((long)High << 32) | Low; } }
            public ulong FileId { get { return ((ulong)IndexHigh << 32) | IndexLow; } }
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
            uint mode, uint flags, IntPtr template);
        [DllImport("kernel32.dll")]
        static extern bool GetFileInformationByHandle(SafeFileHandle handle, out NativeInfo info);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint size, uint flags);
    }
}
