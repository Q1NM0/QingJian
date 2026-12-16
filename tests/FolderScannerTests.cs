using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace QingJian
{
    internal static class FolderScannerTests
    {
        const int MB = 1024 * 1024;
        static readonly string Root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "folder-" + Guid.NewGuid().ToString("N"));

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern bool CreateHardLinkW(string name, string file, IntPtr security);

        static string Sample(string name, long bytes, byte last, int days)
        {
            string path = Path.Combine(Root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            {
                stream.SetLength(bytes);
                if (last != 0) { stream.Position = bytes - 1; stream.WriteByte(last); }
            }
            var date = DateTime.UtcNow.AddDays(-days);
            File.SetCreationTimeUtc(path, date);
            File.SetLastWriteTimeUtc(path, date);
            return path;
        }

        static void Check(bool valid, string label)
        {
            if (!valid) throw new InvalidOperationException(label);
        }
        static ScanContext NewContext() { return new ScanContext(new Options(), CancellationToken.None); }
        static Finding Find(ScanContext context, string name)
        {
            return context.Results.Find(delegate(Finding f) { return f.Title == name; });
        }

        // 两个隔离的模拟卷。测试不列举真实盘符下的文件。
        static void Volumes()
        {
            string a = Path.Combine(Root, "VolumeA");
            string b = Path.Combine(Root, "VolumeB");
            string me = Path.Combine(a, @"Users\Example");
            string source = Sample(@"VolumeA\Users\Example\Downloads\retained.bin", MB, 44, 10);
            Sample(@"VolumeA\Users\OtherAccount\private.zip", 36, 0, 40);
            Sample(@"VolumeA\Users\Example\AppData\cache.zip", 37, 0, 40);
            Sample(@"VolumeA\Users\Example\Desktop\desktop.zip", 38, 0, 40);
            Sample(@"VolumeA\Windows\ignored.zip", 39, 0, 40);
            Sample(@"VolumeA\Program Files\qj\ignored2.zip", 43, 0, 40);
            Sample(@"VolumeB\Users\OtherAccount\private2.zip", 42, 0, 40);
            Sample(@"VolumeB\saved.bin", MB, 44, 3);
            Sample(@"VolumeB\independent.bin", MB, 45, 3);
            Sample(@"VolumeB\huge.bin", 100L * MB, 0, 1);
            Sample(@"VolumeB\new.tmp", 74, 0, 2);
            string old = Sample(@"VolumeB\still-active.part", 84, 0, 40);
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow);
            string known = Sample(@"VolumeB\known.tmp", 85, 0, 45);
            Directory.CreateDirectory(Path.Combine(b, "empty-child"));
            foreach (string ext in new[] { ".tmp", ".temp", ".dmp", ".mdmp", ".crdownload", ".part", ".partial", ".opdownload" })
                Sample(@"VolumeB\scattered" + ext, 41, 0, 40);
            foreach (var hidden in new[] { a, Path.Combine(a, "Users"), me, b })
                File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System);

            string[] roots = { a, a, Path.Combine(Root, "Unplugged"), b };
            Func<string, bool> simulatedReady = delegate(string root) { return root.StartsWith(Root + "\\", StringComparison.Ordinal); };
            var c = NewContext();
            c.Add(new Finding(Category.Junk, "known.tmp", known, "已有规则", 85, DateTime.Now));
            FolderScanner.ScanVolumes(c, roots, true, 10000, 8 * MB, me, simulatedReady);
            Check(c.DriveLog.Count == 4 && c.Incomplete, "one log per drive, unplugged drive skipped");
            Check(Find(c, "saved.bin") != null && Find(c, "saved.bin").Reason.Contains(source),
                "SHA-256 across volumes, including hidden root and profile");
            Check(Find(c, "desktop.zip") != null && Find(c, "empty-child") != null &&
                Find(c, "huge.bin") != null && Find(c, "retained.bin") == null, "cross-volume locations");
            foreach (var name in new[] { "private.zip", "private2.zip", "cache.zip", "ignored.zip",
                "ignored2.zip", "independent.bin", "new.tmp", "still-active.part" })
                Check(Find(c, name) == null, "private, unrelated, active or unchanged entry was listed");
            foreach (string skip in c.Skips) Check(!skip.Contains("OtherAccount"), "other profiles enumerated");
            Check(Find(c, "known.tmp").Category == Category.Junk, "existing candidate preserved");
            Check(c.Results.Count == 13, "expected current-user, empty, large, duplicate and eight old files");
            foreach (Finding f in c.Results)
                if (f.Category == Category.Personal) Check(f.InspectOnly && !f.Selected, "volume result selectable");

            var metadata = NewContext();
            using (File.Open(source, FileMode.Open, FileAccess.Read, FileShare.None))
                FolderScanner.ScanVolumes(metadata, new[] { a, b }, false, 10000, 0, me, simulatedReady);
            Check(Find(metadata, "saved.bin") == null && Find(metadata, "desktop.zip") != null &&
                Find(metadata, "huge.bin") != null && metadata.DriveLog[2].Contains("未启用"), "metadata only");
            foreach (string skip in metadata.Skips) Check(!skip.Contains("retained.bin"), "attempted content access");
            var budget = NewContext();
            FolderScanner.ScanVolumes(budget, new[] { a, b }, true, 10000, MB, me, simulatedReady);
            Check(Find(budget, "saved.bin") == null && budget.DriveLog[2].Contains("预算不足"), "shared read limit");

            Sample(@"ProgressA\first.bin", 16 * MB, 2, 6);
            Sample(@"ProgressB\second.bin", 16 * MB, 2, 1);
            var progress = NewContext();
            FolderScanner.ScanVolumes(progress, new[] { Path.Combine(Root, "ProgressA"), Path.Combine(Root, "ProgressB") },
                true, 10, 32 * MB, me, simulatedReady);
            Check(progress.Label.Contains("32 MB") && Find(progress, "second.bin") != null,
                "exact hash budget and progress");

            Sample(@"CapA\old1.tmp", 1, 0, 60);
            Sample(@"CapA\old2.tmp", 1, 0, 60);
            Sample(@"CapB\old3.tmp", 1, 0, 60);
            Sample(@"CapB\old4.tmp", 1, 0, 60);
            var perDrive = NewContext();
            FolderScanner.ScanVolumes(perDrive, new[] { Path.Combine(Root, "CapA"), Path.Combine(Root, "CapB") },
                false, 1, 0, me, simulatedReady);
            Check(perDrive.Incomplete && perDrive.Results.Count == 2 && perDrive.Visited == 4, "independent per-volume limit");
            var blocked = NewContext();
            FolderScanner.ScanDrives(blocked, new[] { Root, @"\\host\share", @"C:\Windows", @"D:", null }, false);
            Check(blocked.Visited == 0 && blocked.Skipped == 5, "public API rejected non-drive roots");
            try
            {
                FolderScanner.ScanDrives(new ScanContext(new Options(), new CancellationToken(true)), roots, true);
                throw new Exception("volume cancellation ignored");
            }
            catch (OperationCanceledException) { }
            Console.WriteLine("Volume tests passed. Cross-volume groups, scope, read limits, exclusions and cancellation.");
        }

        public static void Main()
        {
            Directory.CreateDirectory(Root);
            try
            {
                string original = Sample("original.zip", MB, 1, 60);
                Sample(@"子目录\copy.bin", MB, 1, 1);
                Sample("copy2.bin", MB, 1, 3);
                Sample("different.bin", MB, 2, 1);
                string other = Sample("another.bin", MB, 3, 2);
                Sample("another-copy.bin", MB, 3, 1);
                Sample("small.bin", MB - 1, 2, 1);
                Sample("small2.bin", MB - 1, 2, 1);
                Sample("large.bin", 100L * MB, 0, 1);
                Sample("old.zip", 25, 1, 31);
                Sample("old.msi", 25, 2, 31);
                Sample("ChromeSetup.exe", 32, 1, 45);
                Sample("uninstaller.exe", 32, 1, 45);
                Sample("program.exe", 32, 1, 45);
                Sample("fresh.rar", 25, 1, 20);
                Sample(@"AppData\bad1.zip", 4, 0, 60);
                Sample(@"OneDrive - Example\bad2.zip", 4, 0, 60);
                Sample(@"$Recycle.Bin\bad3.zip", 4, 0, 60);
                Sample(@"node_modules\bad4.zip", 4, 0, 60);
                File.SetAttributes(Sample(@"notempty\hidden.zip", 3, 1, 31), FileAttributes.Hidden);
                string linked = Sample("linked.zip", 40, 1, 45);
                bool hardLink = CreateHardLinkW(Path.Combine(Root, "link.zip"), linked, IntPtr.Zero);
                Directory.CreateDirectory(Path.Combine(Root, "empty"));
                var c = NewContext();
                FolderScanner.Scan(c, Root);
                foreach (var f in c.Results)
                    Check(f.Category == Category.Personal && f.InspectOnly && !f.Selected &&
                        !f.Selectable && !f.Recommended, "inspection only");
                Check(Find(c, "original.zip") == null && Find(c, "another.bin") == null, "preserved references");
                Check(Find(c, "copy.bin").Reason.Contains(original) && Find(c, "copy.bin").Reason.Contains("#001") &&
                    Find(c, "copy2.bin").Reason.Contains("#001"), "first group");
                Check(Find(c, "another-copy.bin").Reason.Contains(other) &&
                    Find(c, "another-copy.bin").Reason.Contains("#002"), "second group");
                Check(Find(c, "large.bin").Bytes == 100L * MB && Find(c, "large.bin").Reason.Contains("大文件"), "size threshold");
                Check(Find(c, "old.zip") != null && Find(c, "old.msi") != null &&
                    Find(c, "ChromeSetup.exe") != null && Find(c, "empty") != null, "old and empty");
                Check(c.Results.Count == (hardLink ? 8 : 9) && c.Skipped >= 5, "no false matches");
                Check(File.Exists(original) && File.Exists(linked) && File.Exists(Path.Combine(Root, "copy2.bin")), "read-only");
                foreach (string dir in new[] { @"\\test\share", @"C:\", Path.Combine(Root, "AppData"),
                    Path.Combine(Root, "OneDrive - Example") })
                {
                    var unsafeRoot = NewContext();
                    FolderScanner.Scan(unsafeRoot, dir);
                    Check(unsafeRoot.Skipped == 1 && unsafeRoot.Results.Count == 0, "blocked root");
                }
                var exhausted = NewContext();
                FolderScanner.ScanWithLimits(exhausted, Root, 1000, MB);
                Check(Find(exhausted, "copy.bin") == null && exhausted.Skipped > c.Skipped, "budget");
                var capped = NewContext();
                FolderScanner.ScanWithLimits(capped, Root, 2, 10 * MB);
                Check(capped.Incomplete && capped.Visited <= 3, "enumeration cap");
                try
                {
                    FolderScanner.Scan(new ScanContext(new Options(), new CancellationToken(true)), Root);
                    throw new Exception("cancellation ignored");
                }
                catch (OperationCanceledException) { }
                Console.WriteLine("Folder scan passed. Found={0}, skipped={1}, hard link test={2}",
                    c.Results.Count, c.Skipped, hardLink);
                Volumes();
            }
            finally
            {
                if (Path.GetDirectoryName(Path.GetFullPath(Root)) == AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'))
                    Directory.Delete(Root, true);
            }
        }
    }
}
