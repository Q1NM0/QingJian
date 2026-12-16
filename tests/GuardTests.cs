using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace QingJian
{
    // Reads one Windows time-zone definition in memory. Only synthetic data reaches disk.
    internal static class GuardTests
    {
        const string Header = "Windows Registry Editor Version 5.00\r\n\r\n";
        static int checks;
        static void Check(bool pass, string description)
        {
            if (!pass) throw new Exception("GuardTests: " + description);
            checks++;
        }

        static void Rejected(Action test, string description)
        {
            try { test(); }
            catch (IOException) { checks++; return; }
            throw new Exception("GuardTests: accepted " + description);
        }

        static void CheckNames()
        {
            Check(RegistryGuard.FullName(@"HKCU\SOFTWARE\测试\示例") ==
                @"HKEY_CURRENT_USER\SOFTWARE\测试\示例", "HKCU name");
            Check(RegistryGuard.FullName(@"HKLM\SOFTWARE\WOW6432Node\Example") ==
                @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Example", "HKLM name");
            foreach (string invalid in new string[] { null, "", @"HKCU\SOFTWARE", @"HKLM\SOFTWARE\",
                @"HKU\SOFTWARE\Example", @"HKLM\SYSTEM\Example", @"HKCU\SOFTWARE\A/B",
                @"HKCU\SOFTWARE\A[B", @"HKLM\SOFTWARE\A]B", @"HKLM\SOFTWARE\A" + '\0',
                @"HKLM\SOFTWARE\A" + "\r\n[HKEY_CURRENT_USER]", @"HKCU\SOFTWARE\A" + '\u2028',
                @"HKCU\SOFTWARE\A" + '\u2029', @"HKLM\SOFTWARE\" + new string('a', 2049) })
                Rejected(delegate { RegistryGuard.FullName(invalid); }, "invalid key name");
        }

        static string Hex(byte[] bytes)
        {
            return BitConverter.ToString(bytes).Replace('-', ',').ToLowerInvariant();
        }

        static void CheckValues()
        {
            var text = new StringBuilder();
            RegistryGuard.AppendValue(text, "", 1, new byte[] { 65, 0, 0, 0, 255 }, 4);
            Check(text.ToString() == "@=hex(1):41,00,00,00\r\n", "default value and exact count");
            text.Length = 0;
            RegistryGuard.AppendValue(text, "A\\B\"C", 3, new byte[0], 0);
            Check(text.ToString() == "\"A\\\\B\\\"C\"=hex(3):\r\n", "name escaping");
            int[] kinds = { 0, 1, 2, 3, 4, 7, 11 };
            byte[] binary = new byte[257];
            for (int n = 0; n < binary.Length; n++) binary[n] = (byte)(n % 256);
            byte[][] examples = {
                new byte[0], Encoding.Unicode.GetBytes("示例\0"), Encoding.Unicode.GetBytes("%TEMP%\0"),
                binary, BitConverter.GetBytes(0x1234abcd), Encoding.Unicode.GetBytes("项目 A\0项目 B\0\0"),
                BitConverter.GetBytes(0x0123456789abcdefL)
            };
            for (int i = 0; i < kinds.Length; i++)
            {
                text.Length = 0;
                RegistryGuard.AppendValue(text, "示例", kinds[i], examples[i], examples[i].Length);
                if (kinds[i] == 3) Check(text.ToString().Contains("17,\\\r\n  18"), "24-byte line wrap");
                string flat = text.ToString().Replace("\\\r\n  ", "");
                Check(flat == "\"示例\"=hex(" + kinds[i].ToString("x") + "):" + Hex(examples[i]) + "\r\n",
                    "raw value round-trip");
            }
            foreach (int type in new int[] { -1, 5, 6, 8, 9, 10, 12, 255 })
                Rejected(delegate { RegistryGuard.AppendValue(text, "x", type, binary, 1); }, "unsupported type");
            foreach (string bad in new[] { "bad\rfield", "bad\nfield", "bad\0field", "bad\u2028", "bad\u2029" })
                Rejected(delegate { RegistryGuard.AppendValue(text, bad, 3, binary, 1); }, "unsafe field");
        }

        static void SyntheticCopy()
        {
            string target = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "synthetic-guard-" + Guid.NewGuid().ToString("N") + ".txt");
            const string example = Header + "[HKEY_CURRENT_USER\\SOFTWARE\\虚构测试样本]\r\n" +
                "\"Example\"=hex(4):78,56,34,12\r\n\r\n";
            RegistryGuard.SaveCopy(target, example);
            Rejected(delegate { RegistryGuard.SaveCopy(target, "do not overwrite"); }, "overwrite");
            byte[] bytes = File.ReadAllBytes(target);
            Check(bytes.Length == example.Length * 2 + 2 && bytes[0] == 0xff && bytes[1] == 0xfe,
                "UTF-16LE byte order mark");
            Check(new UnicodeEncoding(false, false, true).GetString(bytes, 2, bytes.Length - 2) == example,
                "synthetic file round-trip");
        }

        [DllImport("advapi32.dll", ExactSpelling = true)]
        static extern int RegQueryInfoKeyW(SafeRegistryHandle key, IntPtr cls, IntPtr clsSize, IntPtr reserved,
            IntPtr childCount, IntPtr childSize, IntPtr maxClass, IntPtr valueCount, IntPtr maxName,
            IntPtr maxData, IntPtr security, out long time);
        [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int RegQueryValueExW(SafeRegistryHandle key, string name, IntPtr reserved,
            out int type, [Out] byte[] data, ref int size);

        static DateTime Written(RegistryKey key)
        {
            long stamp;
            IntPtr z = IntPtr.Zero;
            Check(RegQueryInfoKeyW(key.Handle, z, z, z, z, z, z, z, z, z, z, out stamp) == 0,
                "read-only key timestamp");
            return DateTime.FromFileTime(stamp);
        }

        static void SnapshotInMemory()
        {
            const string zones = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Time Zones";
            const string path = @"HKLM\" + zones + @"\UTC";
            string name = RegistryGuard.FullName(path);
            using (RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,
                Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32))
            using (RegistryKey parent = root.OpenSubKey(zones, false))
            using (RegistryKey key = parent.OpenSubKey("UTC", false))
            {
                Check(key != null && key.ValueCount > 0 && key.SubKeyCount == 0, "Windows UTC definition");
                DateTime written = Written(key);
                var item = new Finding(Category.Leftover, "", path, "", null, written);
                string text = RegistryGuard.Snapshot(key.Handle, name, item).Replace("\\\r\n  ", "");
                Check(text.StartsWith(Header + "[" + name + "]\r\n", StringComparison.Ordinal) &&
                    text.EndsWith("\r\n\r\n", StringComparison.Ordinal), "snapshot header and trailer");
                string[] values = key.GetValueNames();
                Check(text.Split(new[] { "=hex(" }, StringSplitOptions.None).Length == values.Length + 1,
                    "all values enumerated");
                foreach (string field in values)
                {
                    int type, length = 0;
                    Check(RegQueryValueExW(key.Handle, field, IntPtr.Zero, out type, null, ref length) == 0,
                        "query expected size");
                    var data = new byte[length];
                    Check(RegQueryValueExW(key.Handle, field, IntPtr.Zero, out type, data, ref length) == 0,
                        "read expected bytes");
                    string prefix = field.Length == 0 ? "@" : "\"" + field + "\"";
                    Check(text.Contains("\r\n" + prefix + "=hex(" + type.ToString("x") + "):" +
                        Hex(data) + "\r\n"), "independent byte comparison");
                }
                Rejected(delegate { RegistryGuard.Snapshot(key.Handle, name,
                    new Finding(Category.EmptyKey, "", path, "", null, written)); }, "values in empty key");
                Rejected(delegate { RegistryGuard.Snapshot(key.Handle, name,
                    new Finding(Category.Leftover, "", path, "", null, written.AddTicks(1))); }, "changed time");
                Rejected(delegate { RegistryGuard.Snapshot(key.Handle, name,
                    new Finding(Category.Leftover, "", path, "", null, null)); }, "missing time");
                var parentItem = new Finding(Category.Leftover, "", @"HKLM\" + zones, "", null, Written(parent));
                Rejected(delegate { RegistryGuard.Snapshot(parent.Handle,
                    RegistryGuard.FullName(parentItem.Path), parentItem); }, "key with children");
                Check(Written(key) == written, "time unchanged");
            }
        }

        public static void Main()
        {
            CheckNames();
            CheckValues();
            SyntheticCopy();
            SnapshotInMemory();
            Console.WriteLine("GuardTests passed: {0} checks, read-only registry access, synthetic output.", checks);
        }
    }
}
