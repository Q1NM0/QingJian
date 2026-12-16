using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace QingJian
{
    // Isolated fixtures emulate a volume's top-level folders, never an actual drive root.
    internal static class DriveJunkScannerTests
    {
        static readonly string Root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
            "volume-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        static readonly DateTime Now = DateTime.UtcNow;
        static readonly HashSet<string> Expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static void Assert(bool pass, string note)
        {
            if (!pass) throw new Exception("DriveJunkScanner: " + note);
        }

        static string Make(string relative, bool eligible)
        {
            string path = Path.Combine(Root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, "test");
            File.SetCreationTimeUtc(path, Now.AddDays(-15));
            File.SetLastWriteTimeUtc(path, Now.AddDays(-10));
            if (eligible) Expected.Add(path);
            return path;
        }

        static Finding Snapshot(string path)
        {
            var file = new FileInfo(path);
            return new Finding(Category.Junk, file.Name, path, "", file.Length, file.LastWriteTime)
                { DriveJunk = true };
        }

        static bool Allowed(Finding item, int days)
        {
            return DriveJunkScanner.RecheckAt(item, days, Root, Now);
        }

        public static void Main()
        {
            Assert(DriveJunkScanner.RootSyntax(@"C:\") && DriveJunkScanner.RootSyntax(@"d:\"), "valid root syntax");
            var invalid = new[] { null, "", "D", "D:", "D:/", @"D:\Temp", @"D:\..\",
                @"\\invalid.example\share\", @"\\?\C:\", @"\\.\C:\", @"1:\", @"A:\\", Root, Root + "\\" };
            foreach (string path in invalid) Assert(!DriveJunkScanner.RootSyntax(path), "unsafe drive source");
            var rejected = new ScanContext(new Options(), CancellationToken.None);
            DriveJunkScanner.Scan(rejected, invalid);
            DriveJunkScanner.Scan(rejected, null);
            Assert(rejected.Visited == 0 && rejected.Found == 0, "untrusted roots");
            string candidate = Make(@"Temp\tmp12a4.tmp", true);
            Make(@"Tmp\TMPabC12345.TeMp", true);
            Make(@"Temp\7b83a770-3ead-4f38-aa11-fbbbccc5ab04.tmp", true);
            Make(@"Tmp\tmp_7b83a7703ead4f38aa11fbbbccc5ab04.tmp", true);
            foreach (string name in new[] {
                @"Temp\notes.tmp", @"Tmp\project.temp", @"Temp\tmpZZZZ.tmp", @"Temp\tmp1234.tmp.exe",
                @"Tmp\tmp1234.log", @"Temp\tmp1234.dmp", @"Temp\tmp1234.bak", @"Tmp\profile.ini",
                @"Temp\child\tmp1234.tmp", @"Temp\Documents\tmp1234.tmp", @"Temporary\tmp1234.tmp",
                @"Windows\Temp\tmp1234.tmp", @"Users\Temp\tmp1234.tmp", @"Projects\Tmp\tmp1234.tmp",
                @"tmp1234.tmp", @"AppData\Local\Temp\tmp1234.tmp" })
                Assert(!Allowed(Snapshot(Make(name, false)), 7), "path allowlist " + name);
            File.SetLastWriteTimeUtc(Make(@"Temp\tmp0011.tmp", false), Now.AddDays(-1));
            File.SetCreationTimeUtc(Make(@"Temp\tmp0022.tmp", false), Now.AddDays(-1));
            string protect = Make(@"Tmp\tmp0033.tmp", false);
            File.SetAttributes(protect, FileAttributes.ReadOnly);
            try
            {
                var options = new Options { DriveRoots = new[] { Path.GetPathRoot(Root) } };
                var scan = new ScanContext(options, CancellationToken.None);
                DriveJunkScanner.ScanAt(scan, Root, Now);
                Assert(scan.Found == Expected.Count && scan.Skipped == 0, "count " + scan.Found);
                foreach (Finding item in scan.Results)
                {
                    bool recommended;
                    Assert(Expected.Contains(item.Path) && item.DriveJunk && !item.Recommended &&
                        !item.Selected && item.Selectable, "explicit selection");
                    Assert(item.Reason.Contains("用户创建") && item.Reason.Contains("核对"), "risk notice");
                    Assert(Allowed(item, 7) && !Allowed(item, 14) && !Allowed(item, 0), "age");
                    Assert(!DriveJunkScanner.CanRecycle(item, 7, out recommended) && !recommended,
                        "fixture path rejected by real root validation");
                }
                Assert(!Allowed(Snapshot(protect), 7), "protected file");
                var unselected = new ScanContext(new Options { DriveRoots = new string[0] }, CancellationToken.None);
                DriveJunkScanner.ScanAt(unselected, Root, Now);
                Assert(unselected.Found == 0, "unselected volume");
                var before = Snapshot(candidate);
                before.DriveJunk = false;
                Assert(!Allowed(before, 7), "missing source");
                before.DriveJunk = true;
                before.Recommended = true;
                Assert(!Allowed(before, 7), "invalid recommendation");
                before.Recommended = false;
                before.InspectOnly = true;
                Assert(!Allowed(before, 7), "inspection only");
                before.InspectOnly = false;
                foreach (string path in new[] { candidate + ":alt.tmp", candidate + "\\",
                    candidate.Replace(@"\Temp\", @"\Tmp\..\Temp\"), candidate.Replace("12a4", "*") })
                    Assert(!Allowed(new Finding(Category.Junk, before.Title, path, "", before.Bytes,
                        before.ModifiedLocal) { DriveJunk = true }, 7), "malformed path");
                File.SetLastWriteTimeUtc(candidate, Now.AddDays(-9));
                Assert(!Allowed(before, 7), "changed timestamp");
                File.AppendAllText(candidate, "!");
                File.SetLastWriteTimeUtc(candidate, Now.AddDays(-10));
                Assert(!Allowed(before, 7), "changed size");
                try
                {
                    DriveJunkScanner.ScanAt(new ScanContext(options, new CancellationToken(true)), Root, Now);
                    throw new Exception("Ignored cancellation");
                }
                catch (OperationCanceledException) { }
                Console.WriteLine("DriveJunkScanner passed. Visited {0}, matched {1}, skipped {2}.",
                    scan.Visited, scan.Found, scan.Skipped);
            }
            finally { File.SetAttributes(protect, FileAttributes.Normal); }
        }
    }
}
