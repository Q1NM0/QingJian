using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Text.RegularExpressions;

namespace QingJian
{
    // A root-level Temp directory can belong to the user. Only immediate files with
    // recognizable temporary names qualify, and every result requires manual review.
    internal static class DriveJunkScanner
    {
        const FileAttributes Unsafe = FileAttributes.ReparsePoint | FileAttributes.Offline |
            FileAttributes.Device | FileAttributes.Encrypted | (FileAttributes)0x40000 | (FileAttributes)0x400000;
        const FileAttributes Protected = Unsafe | FileAttributes.Hidden | FileAttributes.System |
            FileAttributes.ReadOnly;
        static readonly Regex Generated = new Regex(
            @"\A(?:tmp[0-9a-f]{3,8}|(?:tmp[_-]?)?(?:[0-9a-f]{32}|[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}))\.(?:tmp|temp)\z",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        internal static bool RootSyntax(string root)
        {
            return root != null && root.Length == 3 && root[1] == ':' && root[2] == '\\' &&
                ((root[0] >= 'A' && root[0] <= 'Z') || (root[0] >= 'a' && root[0] <= 'z'));
        }

        public static void Scan(ScanContext context, string[] roots)
        {
            context.Token.ThrowIfCancellationRequested();
            if (roots == null) return;
            DateTime now = DateTime.UtcNow;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string root in roots)
            {
                context.Token.ThrowIfCancellationRequested();
                if (!RootSyntax(root) || !seen.Add(root)) continue;
                if (!DiskCatalog.IsReady(root))
                {
                    context.Skip(root, "所选固定磁盘已不可用");
                    continue;
                }
                ScanAt(context, root, now);
            }
        }

        // The public entry point accepts drive roots only. Tests supply an isolated fixture root.
        internal static void ScanAt(ScanContext context, string root, DateTime now)
        {
            int days = context.Options.MinAgeDays;
            if (days < 7 || days > 90) return;
            DateTime cutoff = now.AddDays(-days);
            foreach (string folder in new[] { "Temp", "Tmp" })
            {
                context.Token.ThrowIfCancellationRequested();
                string directory = Path.Combine(root, folder);
                try
                {
                    if (SafeStore.IsProtected(directory) || !SafeDirectory(directory)) continue;
                    context.Stage("检查 " + directory + " 的临时文件");
                    context.Visit(directory);
                    foreach (FileInfo file in new DirectoryInfo(directory).EnumerateFiles())
                    {
                        if(SafeStore.IsProtected(file.FullName)) continue;
                        context.Visit(file.FullName);
                        try
                        {
                            if (!Eligible(file, cutoff)) continue;
                            string reason = Char.ToUpperInvariant(root[0]) + " 盘 " + folder +
                                " 临时文件，名称符合临时文件规则，至少 " + days +
                                " 天未修改。目录可能由用户创建，请核对文件用途";
                            context.Add(new Finding(Category.Junk, file.Name, file.FullName, reason,
                                file.Length, file.LastWriteTime) { DriveJunk = true, Recommended = false });
                        }
                        catch (Exception ex)
                        {
                            if (!ReadError(ex)) throw;
                            Report(context, file.FullName, ex);
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (!ReadError(ex)) throw;
                    Report(context, directory, ex);
                }
            }
        }

        internal static bool CanRecycle(Finding item, int minAgeDays, out bool recommended)
        {
            recommended = false;
            if (item == null || !item.DriveJunk || String.IsNullOrEmpty(item.Path) ||
                item.Path.Length < 4 || item.Path.Length >= 260) return false;
            string root = item.Path.Substring(0, 3);
            return RootSyntax(root) && DirectChild(root, item.Path) && DiskCatalog.IsReady(root) &&
                RecheckAt(item, minAgeDays, root, DateTime.UtcNow);
        }

        static bool DirectChild(string root, string path)
        {
            string parent = root.EndsWith("\\", StringComparison.Ordinal) ? root : root + "\\";
            if (!path.StartsWith(parent, StringComparison.OrdinalIgnoreCase)) return false;
            string[] parts = path.Substring(parent.Length).Split('\\');
            return parts.Length == 2 && (parts[0].Equals("Temp", StringComparison.OrdinalIgnoreCase) ||
                parts[0].Equals("Tmp", StringComparison.OrdinalIgnoreCase)) && Generated.IsMatch(parts[1]);
        }

        internal static bool RecheckAt(Finding item, int days, string root, DateTime now)
        {
            if (item == null || !item.DriveJunk || item.Recommended || item.InspectOnly ||
                item.Category != Category.Junk || !item.ModifiedLocal.HasValue || !item.Bytes.HasValue ||
                days < 7 || days > 90 || String.IsNullOrEmpty(item.Path) || item.Path.Length >= 260 ||
                !DirectChild(root, item.Path)) return false;
            try
            {
                if (!SafeDirectory(Path.GetDirectoryName(item.Path))) return false;
                var file = new FileInfo(item.Path);
                return file.Name == item.Title && Eligible(file, now.AddDays(-days)) &&
                    file.Length == item.Bytes.Value && file.LastWriteTime == item.ModifiedLocal.Value;
            }
            catch (Exception ex)
            {
                if (!ReadError(ex)) throw;
                return false;
            }
        }

        static bool Eligible(FileInfo file, DateTime cutoff)
        {
            return Generated.IsMatch(file.Name) && (file.Attributes & (Protected | FileAttributes.Directory)) == 0 &&
                file.LastWriteTimeUtc <= cutoff && file.CreationTimeUtc <= cutoff &&
                file.LastWriteTimeUtc.ToFileTimeUtc() > 0 && file.CreationTimeUtc.ToFileTimeUtc() > 0;
        }

        static bool SafeDirectory(string path)
        {
            if (String.IsNullOrEmpty(path) || path.Length < 4 || !RootSyntax(path.Substring(0, 3)) ||
                path != Path.GetFullPath(path) || new DriveInfo(path.Substring(0, 3)).DriveType != DriveType.Fixed)
                return false;
            for (int i = 3; i <= path.Length; i++)
            {
                if (i < path.Length && path[i] != '\\') continue;
                FileAttributes attributes = File.GetAttributes(path.Substring(0, i));
                FileAttributes deny = i == path.Length ? Protected : Unsafe;
                if ((attributes & (FileAttributes.Directory | deny)) != FileAttributes.Directory) return false;
            }
            return true;
        }

        static bool ReadError(Exception ex)
        {
            return ex is IOException || ex is SecurityException || ex is UnauthorizedAccessException ||
                ex is ArgumentException || ex is NotSupportedException;
        }

        static void Report(ScanContext context, string path, Exception ex)
        {
            if (ex is FileNotFoundException || ex is DirectoryNotFoundException) return;
            context.Skip(path, ex is SecurityException || ex is UnauthorizedAccessException ?
                "没有读取临时文件的权限" : "无法核实临时文件信息");
        }
    }
}
