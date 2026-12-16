using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Volume = QingJian.DiskCatalog.Volume;

namespace QingJian
{
    // No drives are mounted or changed. Real checks read volume metadata only.
    internal static class DiskCatalogTests
    {
        static int tests;
        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            ++tests;
        }

        [DllImport("kernel32.dll", ExactSpelling = true)]
        static extern uint GetThreadErrorMode();

        static void TestInputs()
        {
            foreach (string root in new[] { null, "", " ", "C", "C:", @"C:folder", @"C:\\", "C:/",
                @"C:\Folder", @"C:\..", @"\Device\HarddiskVolume2", @"\\?\C:\", @"\\example\share\",
                @"\\.\PhysicalDrive0", @"  C:\", @"C:\ ", @"1:\", @"Ｃ:\", @"ſ:\", "C:\0" })
            {
                Check(!DiskCatalog.IsReady(root), "invalid root accepted");
                Check(DiskCatalog.Description(root) == "不可用", "description exposed for invalid root");
            }
            foreach (string target in new[] { null, "", @"\??\C:\Folder", @"\??\C:\",
                @"\??\UNC\server\share", @"\Device\LanmanRedirector\;X:000000\server\share",
                @"\Device\Mup\server\share", @"\Device\WebDavRedirector", @"\Device\RdpDr\;Z:0000",
                @"\Device\CdRom0", @"\Device\Floppy0", @"\Device\HarddiskVolumeShadowCopy3",
                @"\Device\HarddiskVolume", @"\Device\HarddiskVolume-1", @"\Device\HarddiskVolume１",
                @"\Device\HarddiskVolume1\dir", @"\Device\HarddiskVolume3\", @"\Device\HarddiskVolume1 " })
                Check(!DiskCatalog.DirectVolume(target), "redirected or unsupported target accepted");
            Check(DiskCatalog.DirectVolume(@"\Device\HarddiskVolume1"), "regular volume");
            Check(DiskCatalog.DirectVolume(@"\device\harddiskvolume205"), "case and number");
        }

        static void TestAliases()
        {
            var map = new Dictionary<string, Volume> {
                { @"A:\", new Volume("device1", "id1", 40, 100) },
                { @"B:\", null },
                { @"C:\", new Volume("device2", "id2", 0, 100) },
                { @"D:\", new Volume("device3", "ID2", 0, 100) },
                { @"E:\", new Volume("DEVICE2", "id3", 0, 100) },
                { @"Z:\", new Volume("device1", "id1", 40, 100) }
            };
            const uint mask = 31u | (1u << 25);
            int reads = 0;
            Func<string, Volume> read = delegate(string root) { ++reads; return map[root]; };
            Check(String.Join(",", DiskCatalog.SelectRoots(mask, @"Z:\", read)) == @"Z:\,C:\",
                "prefer Windows drive, ignore unready drives and deduplicate both identifiers");
            Check(reads == map.Count, "each assigned letter read once");
            Check(String.Join(",", DiskCatalog.SelectRoots(mask, null, read)) == @"A:\,C:\",
                "deterministic order when Windows root unknown");
            Check(DiskCatalog.SelectRoots(0u, @"Z:\", read).Length == 0, "no drives");
            Check(DiskCatalog.SelectRoots(2u, @"Z:\", read).Length == 0, "unavailable drive only");
        }

        static void TestLive()
        {
            uint mode = GetThreadErrorMode();
            string[] roots = DiskCatalog.ReadyRoots();
            string windows = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows))
                .ToUpperInvariant();
            Check(roots.Length > 0 && roots[0] == windows, "Windows drive should be first on this host");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string root in roots)
            {
                Check(root.Length == 3 && root[0] >= 'A' && root[0] <= 'Z' && root.Substring(1) == @":\",
                    "canonical letter");
                Check(seen.Add(root), "duplicate root");
                Check(DiskCatalog.IsReady(root) && DiskCatalog.IsReady(root.ToLowerInvariant()), "drive not ready");
                var info = new DriveInfo(root);
                Check(info.DriveType == DriveType.Fixed && info.TotalSize > 0, "unexpected volume");
                string text = DiskCatalog.Description(root);
                Check(text.StartsWith(root == windows ? "系统盘   可用 " : "可用 ", StringComparison.Ordinal) &&
                    text.EndsWith(" / 共 " + Format.Size(info.TotalSize), StringComparison.Ordinal), "capacity format");
                Check(!text.Contains("\\") && !text.Contains("{"), "device identifier in UI");
                Console.WriteLine(root + " " + text);
            }
            Check(mode == GetThreadErrorMode(), "thread error mode changed");
        }

        public static void Main()
        {
            TestInputs();
            TestAliases();
            TestLive();
            Console.WriteLine("DiskCatalog: {0} checks passed", tests);
        }
    }
}
