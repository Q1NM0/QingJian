using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Microsoft.Win32;

namespace QingJian
{
    // 全程只读。用真实注册表交叉检查结果，不创建或更改任何测试键。
    internal static class EmptyKeyScannerTests
    {
        private static void Verify(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
        }

        public static void Main()
        {
            Verify(EmptyKeyScanner.IsEmpty(0, 0), "empty");
            Verify(!EmptyKeyScanner.IsEmpty(0, 1), "one value, even if data is empty");
            Verify(!EmptyKeyScanner.IsEmpty(1, 0), "one subkey");
            Verify(!EmptyKeyScanner.IsEmpty(1, 1), "nonempty");
            Verify(!EmptyKeyScanner.CanRemove(null), "null");
            foreach (string valid in new[] { @"HKLM\SOFTWARE\Acme\Tool",
                @"HKCU\SOFTWARE\测试软件", @"HKLM\SOFTWARE\WOW6432Node\Acme\1.0" })
                Verify(EmptyKeyScanner.IsApplicationPath(valid), "application scope");
            foreach (string invalid in new[] { null, "", @"HKLM\SOFTWARE", @"HKLM\SYSTEM\Acme",
                @"HKCU\SOFTWARE\WOW6432Node", @"HKCU\SOFTWARE\mICROSOFT\Office",
                @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Edge", @"HKCU\SOFTWARE\Classes\CLSID",
                @"HKCU\SOFTWARE\Policies\Acme", @"HKLM\SOFTWARE\Acme\\Tool", @"HKLM\SOFTWARE\Acme\",
                @"HKCU\SOFTWARE\..", @"HKCU\SOFTWARE\Acme/Tool", @"HKU\SOFTWARE\Acme",
                @"HKCU\SOFTWARE\Acme" + '\0' + "Tool", @"HKLM\SOFTWARE\" + new string('a', 256),
                @"HKCU\SOFTWARE\Acme" + '\n' + "Tool", @"HKCU\SOFTWARE\A]cme",
                @"HKCU\SOFTWARE\Acme" + '\u202E' + "Tool" })
                Verify(!EmptyKeyScanner.IsApplicationPath(invalid), "reject unsafe path");

            var cancelled = new ScanContext(new Options(), new CancellationToken(true));
            try
            {
                EmptyKeyScanner.Scan(cancelled);
                throw new Exception("cancellation was ignored");
            }
            catch (OperationCanceledException) { Verify(cancelled.Visited == 0, "cancel before scan"); }

            CheckLive(false);
            CheckLive(true);
        }

        private static void CheckLive(bool deep)
        {
            var context = new ScanContext(new Options { DeepRegistry = deep }, CancellationToken.None);
            Stopwatch timer = Stopwatch.StartNew();
            EmptyKeyScanner.Scan(context);
            timer.Stop();
            Verify(context.Visited >= 2, "both hives");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int confirmed = 0, inspect = 0;
            foreach (var f in context.Results)
            {
                Verify(seen.Add(f.Path), "duplicate");
                Verify(f.Category == Category.EmptyKey && !f.Selected && !f.Recommended, "classification");
                if (f.InspectOnly)
                {
                    Verify(!EmptyKeyScanner.CanRemove(f), "inspection only");
                    inspect++;
                    continue;
                }
                Verify(EmptyKeyScanner.IsApplicationPath(f.Path), "application branch");
                Verify(f.ModifiedLocal.HasValue, "missing modification time");
                if (!EmptyKeyScanner.CanRemove(f)) continue;  // 注册表可能在两次读取之间变更。
                Verify(!EmptyKeyScanner.CanRemove(new Finding(f.Category, f.Title, f.Path,
                    f.Reason, null, f.ModifiedLocal.Value.AddTicks(1))), "stale time");
                var test = new Finding(f.Category, f.Title, f.Path, f.Reason, null, f.ModifiedLocal);
                test.InspectOnly = true;
                Verify(!EmptyKeyScanner.CanRemove(test), "inspect flag");
                Verify(!EmptyKeyScanner.CanRemove(new Finding(Category.Leftover, f.Title, f.Path,
                    f.Reason, null, f.ModifiedLocal)), "wrong category");
                RegistryHive hive = f.Path.StartsWith("HKCU\\") ?
                    RegistryHive.CurrentUser : RegistryHive.LocalMachine;
                RegistryView view = Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32;
                using (RegistryKey root = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey key = root.OpenSubKey(f.Path.Substring(5), false))
                    Verify(key != null && key.SubKeyCount == 0 && key.ValueCount == 0, "independent check");
                confirmed++;
            }
            Console.WriteLine("Deep={0}, visited={1}, results={2}, confirmed={3}, inspect={4}, skipped={5}, ms={6}",
                deep, context.Visited, context.Results.Count, confirmed, inspect, context.Skipped, timer.ElapsedMilliseconds);
            Verify(confirmed > 0 || inspect == context.Results.Count, "failed to confirm live findings");
        }
    }
}
