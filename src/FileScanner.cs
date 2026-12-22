using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Text.RegularExpressions;

namespace QingJian
{
    // Only metadata is read. The same scopes and eligibility rules are used for revalidation.
    internal static class FileScanner
    {
        private enum Kind { Temp, Dump, Shader, Browser, Firefox, ArchivedError, Nvidia }

        private sealed class Scope
        {
            public readonly string Root;
            public readonly string Label;
            public readonly Kind Type;
            public readonly string Note;
            public bool Recursive { get { return Type == Kind.Temp || Type == Kind.Shader; } }

            public Scope(string root, string label, Kind type, string note = "")
            {
                Root = root;
                Label = label;
                Type = type;
                Note = note;
            }

            public bool Contains(string path)
            {
                return path.StartsWith(Root + "\\", StringComparison.OrdinalIgnoreCase) &&
                    (Recursive || path.IndexOf('\\', Root.Length + 1) < 0);
            }
        }

        private static readonly Regex Profile = new Regex(@"\A(?:Default|Profile [0-9]+)\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // Individual browser entries only. Leave shared data blocks, indexes and databases alone.
        private static readonly Regex CacheName = new Regex(@"\A(?:f_[0-9a-f]{6,16}|[0-9a-f]{16}_[012s])\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex FirefoxProfile = new Regex(@"\A[a-z0-9]{8}\.[\p{L}\p{N}_ .-]{1,128}\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex FirefoxEntry = new Regex(@"\A[0-9a-fA-F]{40}\z");
        private static readonly Regex NvidiaEntry = new Regex(@"\A[0-9a-f]{16}\.nvph\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // Only known WER event folders and diagnostic names, never arbitrary file attachments.
        private static readonly Regex WerEvent = new Regex(
            @"\A(?:AppCrash|AppHang|BEX64|BEX|Critical|NonCritical|Kernel|BlueScreen|MoAppCrash|MoAppHang|LiveKernelEvent|CLR20r3)_[^\\\x00-\x1f]+\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex WerDiagnostic = new Regex(
            @"\A(?:Report\.wer|(?:Report|Memory|MiniDump|TriageDump|WER(?:[0-9a-f]{4,8}|\.[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})\.tmp)\.m?dmp)\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private const FileAttributes UnsafeAttributes = FileAttributes.ReparsePoint |
            FileAttributes.Offline | FileAttributes.Encrypted | FileAttributes.Device |
            (FileAttributes)0x40000 | (FileAttributes)0x400000; // Cloud recall on open / access
        private const FileAttributes ExcludedFile = UnsafeAttributes | FileAttributes.Directory |
            FileAttributes.Hidden | FileAttributes.ReadOnly | FileAttributes.System;

        private static string Folder(Environment.SpecialFolder name)
        {
            return Environment.GetFolderPath(name, Environment.SpecialFolderOption.DoNotVerify);
        }

        public static void Scan(ScanContext context)
        {
            ScanAt(context, Selected(context, Environment.SpecialFolder.LocalApplicationData),
                Selected(context, Environment.SpecialFolder.Windows), DateTime.UtcNow,
                Selected(context, Environment.SpecialFolder.CommonApplicationData));
        }

        static string Selected(ScanContext context, Environment.SpecialFolder location)
        {
            string path = Folder(location);
            return context.Options.OnSelectedDrive(path) ? path : null;
        }

        internal static void ScanAt(ScanContext context, string local, string windows, DateTime utcNow,
            string common = null)
        {
            int days = context.Options.MinAgeDays;
            DateTime cutoff = utcNow.AddDays(-days);
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string stage = null;
            foreach (Scope scope in Scopes(local, windows, common, context, null))
            {
                context.Token.ThrowIfCancellationRequested();
                if (stage != scope.Label)
                {
                    stage = scope.Label;
                    context.Stage(stage);
                }
                var queue = new Stack<string>();
                queue.Push(scope.Root);
                while (queue.Count != 0)
                {
                    context.Token.ThrowIfCancellationRequested();
                    string dir = queue.Pop();
                    if (SafeStore.IsProtected(dir) || !visited.Add(dir) || !CheckDirectory(dir, context)) continue;
                    context.Visit(dir);
                    try
                    {
                        foreach (FileSystemInfo entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                        {
                            context.Token.ThrowIfCancellationRequested();
                            DirectoryInfo child = entry as DirectoryInfo;
                            if (child != null)
                            {
                                if (scope.Recursive && (child.Attributes & UnsafeAttributes) == 0)
                                    queue.Push(child.FullName);
                                continue;
                            }
                            if(SafeStore.IsProtected(entry.FullName)) continue;
                            context.Visit(entry.FullName);
                            try
                            {
                                FileInfo file = (FileInfo)entry;
                                bool recommended;
                                string label;
                                ScanMemo.Key key;
                                if(context.SkipKnown(file,scope.Label,cutoff,out key))continue;
                                if (!Eligible(scope, file, cutoff, out recommended, out label)){context.StoreMiss(key);continue;}
                                var result = new Finding(Category.Junk, file.Name, file.FullName,
                                    label + "，至少 " + days + " 天未修改" + scope.Note, file.Length, file.LastWriteTime);
                                result.InspectOnly = file.FullName.Length >= 260;
                                result.Recommended = recommended && !result.InspectOnly;
                                context.Add(result);
                            }
                            catch (Exception ex)
                            {
                                if (!IsFileError(ex)) throw;
                                Report(context, entry.FullName, ex);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        if (!IsFileError(ex)) throw;
                        Report(context, dir, ex);
                    }
                }
            }
        }

        internal static bool CanRecycle(Finding item, int minAgeDays, out bool recommended)
        {
            return Recheck(item, minAgeDays, out recommended,
                Folder(Environment.SpecialFolder.LocalApplicationData),
                Folder(Environment.SpecialFolder.Windows), DateTime.UtcNow,
                Folder(Environment.SpecialFolder.CommonApplicationData));
        }

        internal static bool Recheck(Finding item, int minAgeDays, out bool recommended,
            string local, string windows, DateTime utcNow, string common = null)
        {
            recommended = false;
            if (item == null || item.InspectOnly || item.Category != Category.Junk || !item.Bytes.HasValue ||
                !item.ModifiedLocal.HasValue || minAgeDays < 7 || minAgeDays > 90) return false;
            try
            {
                string path = item.Path;
                if (!LocalPath(path) || path.Length >= 260) return false;
                foreach (Scope scope in Scopes(local, windows, common, null, path))
                {
                    if (!scope.Contains(path)) continue;
                    if (!CheckDirectory(Path.GetDirectoryName(path), null)) return false;
                    FileInfo file = new FileInfo(path);
                    string label;
                    bool suggest;
                    if (!Eligible(scope, file, utcNow.AddDays(-minAgeDays), out suggest, out label) ||
                        file.Length != item.Bytes.Value || file.LastWriteTime != item.ModifiedLocal.Value)
                        return false;
                    recommended = suggest;
                    return true;
                }
                return false;
            }
            catch (Exception ex)
            {
                if (!IsFileError(ex)) throw;
                return false;
            }
        }

        private static bool Eligible(Scope scope, FileInfo file, DateTime cutoff,
            out bool recommended, out string label)
        {
            recommended = false;
            label = scope.Label;
            if ((file.Attributes & ExcludedFile) != 0 || file.LastWriteTimeUtc > cutoff ||
                file.CreationTimeUtc > cutoff || file.LastWriteTimeUtc.ToFileTimeUtc() <= 0 ||
                file.CreationTimeUtc.ToFileTimeUtc() <= 0) return false;
            string ext = file.Extension.ToLowerInvariant();
            bool dump = ext == ".dmp" || ext == ".mdmp";
            switch (scope.Type)
            {
                case Kind.Temp:
                    recommended = ext == ".tmp" || ext == ".temp";
                    if (dump) label += "中的转储文件";
                    if (ext == ".log" || ext == ".etl") label += "中的日志";
                    return recommended || dump || ext == ".log" || ext == ".etl";
                case Kind.Dump: return dump;
                case Kind.Shader: return ext == ".dxcache";
                case Kind.Browser: return CacheName.IsMatch(file.Name);
                case Kind.Firefox: return FirefoxEntry.IsMatch(file.Name);
                case Kind.ArchivedError: return WerDiagnostic.IsMatch(file.Name);
                case Kind.Nvidia: return NvidiaEntry.IsMatch(file.Name);
                default: return false;
            }
        }

        // Only known folders are trusted. In particular, TEMP can be redirected to an arbitrary folder.
        private static IEnumerable<Scope> Scopes(string local, string windows, string common, ScanContext context, string path)
        {
            bool user = LocalPath(local);
            bool system = LocalPath(windows);
            if (user) yield return new Scope(local + @"\Temp", "用户临时目录", Kind.Temp);
            if (system) yield return new Scope(windows + @"\Temp", "系统临时目录", Kind.Temp);
            if (user) yield return new Scope(local + @"\CrashDumps", "应用崩溃转储", Kind.Dump);
            if (system) yield return new Scope(windows + @"\Minidump", "系统崩溃转储", Kind.Dump);
            foreach (string location in new[] { local, common })
            {
                if (!LocalPath(location)) continue;
                string archive = location + @"\Microsoft\Windows\WER\ReportArchive";
                foreach (string eventName in Subfolders(archive, WerEvent, context, path))
                    yield return new Scope(archive + "\\" + eventName, "Windows 已归档错误报告",
                        Kind.ArchivedError, "。排查故障时请保留");
            }
            if (!user) yield break;
            yield return new Scope(local + @"\D3DSCache", "DirectX 着色器缓存", Kind.Shader);
            yield return new Scope(local + @"\NVIDIA\DXCache", "NVIDIA 着色器缓存", Kind.Nvidia,
                "。清理后可能需要重新编译着色器");
            string firefox = local + @"\Mozilla\Firefox\Profiles";
            foreach (string profile in Subfolders(firefox, FirefoxProfile, context, path))
                yield return new Scope(firefox + "\\" + profile + @"\cache2\entries", "Firefox 网页缓存",
                    Kind.Firefox, "。清理前请先退出 Firefox");
            foreach (string browser in new[] { "Edge", "Chrome" })
            {
                string data = local + (browser == "Edge" ? @"\Microsoft\Edge" : @"\Google\Chrome") + @"\User Data";
                foreach (string profile in Subfolders(data, Profile, context, path))
                {
                    string root = data + "\\" + profile;
                    yield return new Scope(root + @"\Cache\Cache_Data", browser + " 网页缓存", Kind.Browser);
                    yield return new Scope(root + @"\Code Cache\js", browser + " 代码缓存", Kind.Browser);
                    yield return new Scope(root + @"\Code Cache\wasm", browser + " 代码缓存", Kind.Browser);
                    yield return new Scope(root + @"\GPUCache", browser + " 图形缓存", Kind.Browser);
                }
            }
        }

        private static IEnumerable<string> Subfolders(string data, Regex allowed, ScanContext context, string path)
        {
            var names = new List<string>();
            if (path != null)
            {
                // Revalidation parses just this path, without inspecting any other directories.
                if (!path.StartsWith(data + "\\", StringComparison.OrdinalIgnoreCase)) return names;
                int end = path.IndexOf('\\', data.Length + 1);
                if (end < 0) return names;
                string name = path.Substring(data.Length + 1, end - data.Length - 1);
                if (allowed.IsMatch(name)) names.Add(name);
                return names;
            }
            if (SafeStore.IsProtected(data) || !CheckDirectory(data, context)) return names;
            context.Visit(data);
            try
            {
                foreach (DirectoryInfo dir in new DirectoryInfo(data).EnumerateDirectories())
                {
                    context.Token.ThrowIfCancellationRequested();
                    if (allowed.IsMatch(dir.Name) && (dir.Attributes & UnsafeAttributes) == 0)
                        names.Add(dir.Name);
                }
            }
            catch (Exception ex)
            {
                if (!IsFileError(ex)) throw;
                Report(context, data, ex);
            }
            return names;
        }

        private static bool LocalPath(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length < 4 || path[1] != ':' || path[2] != '\\' ||
                !((path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z')) ||
                path.IndexOf(':', 2) >= 0 || path.IndexOfAny(new[] { '*', '?', '/' }) >= 0 ||
                path.EndsWith("\\", StringComparison.Ordinal)) return false;
            return string.Equals(Path.GetFullPath(path), path, StringComparison.Ordinal) &&
                new DriveInfo(path.Substring(0, 3)).DriveType == DriveType.Fixed;
        }

        // Check every ancestor, including intermediate directories above the selected cache root.
        private static bool CheckDirectory(string path, ScanContext context)
        {
            try
            {
                if (!LocalPath(path)) return false;
                for (int i = 3; i <= path.Length; i++)
                {
                    if (i < path.Length && path[i] != '\\') continue;
                    if (path[i - 1] == ' ' || path[i - 1] == '.') return false;
                    FileAttributes a = File.GetAttributes(path.Substring(0, i));
                    if ((a & (FileAttributes.Directory | UnsafeAttributes)) != FileAttributes.Directory) return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                if (!IsFileError(ex)) throw;
                if (context != null) Report(context, path, ex);
                return false;
            }
        }

        private static bool IsFileError(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException ||
                ex is ArgumentException || ex is NotSupportedException;
        }

        private static void Report(ScanContext context, string path, Exception ex)
        {
            if (ex is FileNotFoundException || ex is DirectoryNotFoundException) return;
            if (ex is UnauthorizedAccessException || ex is SecurityException) context.Skip(path, "没有读取权限");
            else if (ex is PathTooLongException) context.Skip(path, "路径过长，无法完整检查");
            else context.Skip(path, "无法读取文件信息");
        }
    }
}
