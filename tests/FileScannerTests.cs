using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace QingJian
{
    // Only synthetic files next to the test executable are touched. No recycling is performed.
    internal static class FileScannerTests
    {
        private static readonly DateTime Now = DateTime.UtcNow;
        private static readonly string Root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
            "fixtures-" + Guid.NewGuid().ToString("N").Substring(0, 10));
        private static readonly string Local = Path.Combine(Root, "Local");
        private static readonly string Windows = Path.Combine(Root, "Windows");
        private static readonly string Common = Path.Combine(Root, "Common");
        private static readonly Dictionary<string, bool> Expected =
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        private static void Check(bool test, string name)
        {
            if (!test) throw new Exception("FileScanner test failed: " + name);
        }

        private static string Make(string relative, bool? recommended)
        {
            string path = Path.Combine(Root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, "test");
            File.SetCreationTimeUtc(path, Now.AddDays(-11));
            File.SetLastWriteTimeUtc(path, Now.AddDays(-10));
            if (recommended.HasValue) Expected.Add(path, recommended.Value);
            return path;
        }

        private static Finding Snapshot(string path)
        {
            var info = new FileInfo(path);
            return new Finding(Category.Junk, info.Name, info.FullName, "test", info.Length, info.LastWriteTime);
        }

        private static bool Allows(Finding item, int days)
        {
            bool recommended;
            bool ok = FileScanner.Recheck(item, days, out recommended, Local, Windows, Now, Common);
            if (!ok) Check(!recommended, "rejected item incorrectly recommended");
            return ok;
        }

        public static void Main()
        {
            string temp = Make(@"Local\Temp\嵌套\sample.tmp", true);
            Make(@"Local\Temp\Sample.TEMP", true);
            Make(@"Windows\Temp\setup.TmP", true);
            Make(@"Windows\Temp\debug.log", false);
            Make(@"Local\Temp\trace.etl", false);
            Make(@"Local\Temp\crash.dmp", false);
            Make(@"Local\CrashDumps\App.exe.mdmp", false);
            Make(@"Windows\Minidump\small.dmp", false);
            Make(@"Local\D3DSCache\1234\demo.dxcache", false);
            Make(@"Local\Google\Chrome\User Data\Default\Cache\Cache_Data\f_00001a", false);
            Make(@"Local\Microsoft\Edge\User Data\Profile 1\Code Cache\js\0123456789ABCDEF_0", false);
            Make(@"Local\Microsoft\Edge\User Data\Default\GPUCache\f_ab1234", false);

            const string firefox = @"Local\Mozilla\Firefox\Profiles\";
            const string profile = firefox + @"abc123de.default-release\cache2\";
            const string entry = "0123456789ABCDEF0123456789ABCDEF01234567";
            const string archive = @"Local\Microsoft\Windows\WER\ReportArchive\AppCrash_Example\";
            const string systemArchive = @"Common\Microsoft\Windows\WER\ReportArchive\Kernel_141\";
            const string gpu = @"Local\NVIDIA\DXCache\";
            Make(profile + @"entries\" + entry, false);
            Make(firefox + @"abc123ef.自定义名称\cache2\entries\" + entry.ToLowerInvariant(), false);
            Make(archive + "Report.wer", false);
            Make(archive + "WER12ab.tmp.dmp", false);
            Make(systemArchive + "REPORT.WER", false);
            Make(systemArchive + "minidump.mdmp", false);
            Make(systemArchive + "WER.00112233-4455-6677-8899-aabbccddeeff.tmp.mdmp", false);
            Make(gpu + "00112233AABBCCDD.nvph", false);

            string[] excluded = {
                @"Local\Temp\doc.docx", @"Local\Temp\setup.tmp.exe", @"Local\Temp\backup.bak",
                @"Local\Temporary\foo.tmp", @"Local\Downloads\foo.tmp", @"Windows\System32\foo.tmp",
                @"Local\CrashDumps\notes.txt", @"Windows\Minidump\nested\foo.dmp",
                @"Local\D3DSCache\data.bin", @"Local\Microsoft\Edge\User Data\Default\GPUCache\data_1",
                @"Local\Google\Chrome\User Data\Default\Cache\Cache_Data\index",
                @"Local\Google\Chrome\User Data\Default\Cache\Cache_Data\notes.pdf",
                @"Local\Google\Chrome\User Data\Profile Fake\Cache\Cache_Data\f_00001a",
                @"Local\Google\Chrome\User Data\Default\Cache\Cache_Data\nested\f_00001a",
                @"Local\Microsoft\Edge\User Data\Default\History",
                profile + "index", profile + @"entries\index", profile + @"entries\" + entry + ".tmp",
                profile + @"entries\" + entry.Substring(1), profile + @"entries\subdir\" + entry,
                profile + @"doomed\" + entry, firefox + @"other\cache2\entries\" + entry,
                archive + "attachment.txt", archive + "user.dmp", archive + "notes.wer",
                archive + @"attachment\Report.wer", archive + "Report.wer.bak",
                systemArchive + "notes.xml", systemArchive + "WERwrong.tmp.mdmp",
                @"Local\Microsoft\Windows\WER\ReportQueue\AppCrash_test\Report.wer",
                @"Common\Microsoft\Windows\WER\ReportQueue\Kernel_141\minidump.mdmp",
                @"Local\Microsoft\Windows\WER\ReportArchive\unknown\Report.wer",
                @"Common\Microsoft\Windows\WER\ReportArchive\Report.wer",
                gpu + "notes.nvph", gpu + "00112233AABBCCDD.bin", gpu + "00112233AABBCCDD.toc",
                gpu + @"nested\00112233AABBCCDD.nvph"
            };
            foreach (string name in excluded) Check(!Allows(Snapshot(Make(name, null)), 7), "scope " + name);
            File.SetLastWriteTimeUtc(Make(@"Local\Temp\fresh.tmp", null), Now.AddDays(-6));
            File.SetCreationTimeUtc(Make(@"Local\Temp\new-copy.tmp", null), Now.AddDays(-2));
            File.SetCreationTimeUtc(Make(archive + "memory.dmp", null), Now.AddDays(-1));
            File.SetLastWriteTimeUtc(Make(profile + @"entries\" + new string('a', 40), null), Now.AddDays(-1));
            File.SetLastWriteTimeUtc(Make(gpu + "0123456789abcdef.nvph", null), Now.AddDays(-1));
            string readOnly = Make(@"Local\Temp\protected.tmp", null);
            File.SetAttributes(readOnly, FileAttributes.ReadOnly);
            try
            {
                var context = new ScanContext(new Options(), CancellationToken.None);
                FileScanner.ScanAt(context, Local, Windows, Now, Common);
                Check(context.Skipped == 0 && context.Found == Expected.Count, "count " + context.Found);
                foreach (Finding item in context.Results)
                {
                    bool expected, recommended;
                    Check(Expected.TryGetValue(item.Path, out expected), "unexpected " + item.Path);
                    Check(item.Recommended == expected && item.Selected == expected, "recommendation");
                    Check(item.Bytes == 4 && item.ModifiedLocal.HasValue, "metadata");
                    Check(FileScanner.Recheck(item, 7, out recommended, Local, Windows, Now, Common) &&
                        recommended == expected, "revalidation " + item.Title);
                    if (item.Path.Contains(@"\Firefox\"))
                        Check(item.Reason.Contains("退出 Firefox") && !item.Selected, "Firefox note");
                    if (item.Path.Contains(@"\WER\"))
                        Check(item.Reason.Contains("已归档") && item.Reason.Contains("请保留") && !item.Selected,
                            "archived report note");
                    if (item.Path.Contains(@"\NVIDIA\"))
                        Check(item.Reason.Contains("重新编译") && !item.Selected, "GPU note");
                    Check(!Allows(item, 14) && !Allows(item, 0), "age threshold");
                    Check(!FileScanner.CanRecycle(item, 7, out recommended), "synthetic location not trusted");
                }
                Check(!Allows(Snapshot(readOnly), 7), "read-only");
                Check(!Allows(null, 7), "null item");
                var longer = new ScanContext(new Options { MinAgeDays = 14 }, CancellationToken.None);
                FileScanner.ScanAt(longer, Local, Windows, Now, Common);
                Check(longer.Found == 0, "age filter");
                Finding original = Snapshot(temp);
                foreach (string invalid in new[] { null, "", @"\\unreachable.invalid\temp\x.tmp", temp + ":ads.tmp",
                    temp.Replace(@"\嵌套\", @"\嵌套\..\\嵌套\"), temp + "\\", temp.Replace("sample", "*") })
                    Check(!Allows(new Finding(Category.Junk, "x", invalid, "", original.Bytes,
                        original.ModifiedLocal), 7), "invalid path");
                var inspect = Snapshot(temp);
                inspect.InspectOnly = true;
                Check(!Allows(inspect, 7), "inspection only");
                Check(!Allows(new Finding(Category.EmptyKey, "", temp, "", original.Bytes,
                    original.ModifiedLocal), 7), "wrong type");
                File.SetLastWriteTimeUtc(temp, Now.AddDays(-9));
                Check(!Allows(original, 7), "changed timestamp");
                File.AppendAllText(temp, "!");
                File.SetLastWriteTimeUtc(temp, Now.AddDays(-10));
                Check(!Allows(original, 7), "changed size");
                var cancelled = new ScanContext(new Options(), new CancellationToken(true));
                try
                {
                    FileScanner.ScanAt(cancelled, Local, Windows, Now);
                    throw new Exception("Ignored cancellation");
                }
                catch (OperationCanceledException) { Check(cancelled.Visited == 0, "pre-cancelled"); }
                Console.WriteLine("FileScanner passed. Visited {0}, matched {1}, skipped {2}.",
                    context.Visited, context.Found, context.Skipped);
            }
            finally { File.SetAttributes(readOnly, FileAttributes.Normal); }
        }
    }
}
