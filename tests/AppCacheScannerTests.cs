using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace QingJian
{
    // Synthetic files only, never perform a recycle operation.
    internal static class AppCacheScannerTests
    {
        static readonly DateTime Now = DateTime.UtcNow;
        static readonly string Root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
            "app-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        static readonly string Local = Path.Combine(Root, "Local");
        static readonly string Roaming = Path.Combine(Root, "Roaming");
        static readonly Dictionary<string, string> Expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static void Assert(bool ok, string name)
        {
            if (!ok) throw new Exception("AppCacheScanner test failed: " + name);
        }

        static string Make(string name, string label)
        {
            string path = Path.Combine(Root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, "test");
            File.SetCreationTimeUtc(path, Now.AddDays(-11));
            File.SetLastWriteTimeUtc(path, Now.AddDays(-10));
            if (label != null) Expected.Add(path, label);
            return path;
        }

        static Finding Snapshot(string path)
        {
            FileInfo f = new FileInfo(path);
            return new Finding(Category.Junk, f.Name, f.FullName, "", f.Length, f.LastWriteTime);
        }

        static bool Check(Finding item, int days)
        {
            return AppCacheScanner.Recheck(item, days, Local, Roaming, Now);
        }

        public static void Main()
        {
            const string brave = @"Local\BraveSoftware\Brave-Browser\User Data\";
            const string code = @"Roaming\Code\Code Cache\js\";
            const string slack = @"Roaming\Slack\";
            const string pip = @"Local\pip\Cache\http-v2\a\b\c\d\e\";
            string orphan = pip + "abcde" + new string('f', 51);
            string pair = pip + "abcde" + new string('1', 51);
            string nuget = @"Local\NuGet\v3-cache\" + new string('a', 40) + @"$ps___api.nuget.org_v3_index.json\";
            Make(brave + @"Default\Cache\Cache_Data\f_000001", "Brave 网页缓存");
            Make(@"Local\Vivaldi\User Data\Profile 2\Code Cache\wasm\6291aa7fcd911111_0", "Vivaldi WebAssembly");
            Make(@"Local\Opera Software\Opera Stable\Cache\Cache_Data\f_000001", "Opera 网页缓存");
            Make(@"Roaming\Opera Software\Opera GX Stable\Default\GPUCache\f_abcde9", "Opera GX 图形缓存");
            Make(@"Local\LibreWolf\Profiles\0ab12c3d.default\cache2\entries\" + new string('a', 40), "LibreWolf 网页缓存");
            string cached = Make(code + "aabbccddeeff0011_0", "VS Code JavaScript");
            Make(slack + @"GPUCache\f_000003", "Slack 图形缓存");
            Make(@"Roaming\discord\Code Cache\js\f_000001", "Discord JavaScript");
            Make(@"Roaming\Tencent\WeChat\Code Cache\js\f_000001", "微信 JavaScript");
            Make(@"Local\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\Default\GPUCache\f_000001",
                "Teams 新版 图形缓存");
            Make(@"Local\pip\Cache\selfcheck\" + new string('8', 56), "pip 版本");
            string metadata = Make(orphan, "pip 缺少正文");
            Make(@"Local\npm-cache\_cacache\tmp\0a1b2c3d", "npm 临时缓存");
            Make(nuget + "list_example.sdk.dat", "NuGet 包版本");
            Make(@"Local\Microsoft\VisualStudio\17.0_00ab12cd\ComponentModelCache\Microsoft.VisualStudio.Default.cache",
                "Visual Studio 组件模型");

            string[] excluded = {
                brave + @"Other\GPUCache\f_000001", brave + @"Default\GPUCache\index",
                brave + @"Default\GPUCache\data_0", brave + @"Default\GPUCache\nested\f_000001",
                brave + @"Default\Cookies", brave + @"Default\Login Data", brave + @"Default\History",
                code + "notes.txt", code + "f_000001.exe", @"Roaming\Code\User\globalStorage\f_000001",
                @"Roaming\Code\User\workspaceStorage\f_000001", slack + @"Cache\Cache_Data\f_000001",
                slack + @"messages\f_000001", @"Roaming\Tencent\WeChat\Cache\Cache_Data\f_000001",
                @"Roaming\Tencent\WeChat\FileStorage\f_000001", @"Roaming\Unknown\Code Cache\js\f_000001",
                @"Local\Code\Code Cache\js\f_000001", @"Local\pip\Cache\wheels\x.whl",
                @"Local\pip\Cache\http-v2\" + new string('a', 56), pip + new string('a', 56),
                pair, pair + ".body", @"Local\npm-cache\_cacache\content-v2\sha512\0a1b2c3d",
                @"Local\npm-cache\_cacache\index-v5\0a1b2c3d", @"Local\npm-cache\_cacache\tmp\0a1b2c3d.tgz",
                nuget + "service_index.dat", nuget + "nupkg_sample.dat", nuget + "example.nupkg",
                @"Local\NuGet\v3-cache\username\list_example.dat",
                @"Local\Microsoft\VisualStudio\17.0_00ab12cd\ComponentModelCache\custom.cache"
            };
            foreach (string name in excluded) Make(name, null);
            foreach (string name in excluded) Assert(!Check(Snapshot(Path.Combine(Root, name)), 7), name);
            File.SetLastWriteTimeUtc(Make(code + "f_000004", null), Now.AddDays(-2));
            File.SetCreationTimeUtc(Make(code + "f_000005", null), Now.AddDays(-2));
            string readOnly = Make(code + "f_000006", null);
            File.SetAttributes(readOnly, FileAttributes.ReadOnly);
            try
            {
                var context = new ScanContext(new Options(), CancellationToken.None);
                AppCacheScanner.ScanAt(context, Local, Roaming, Now);
                Assert(context.Skipped == 0 && context.Found == Expected.Count, "count " + context.Found);
                foreach (Finding item in context.Results)
                {
                    string label;
                    bool recommended;
                    Assert(Expected.TryGetValue(item.Path, out label) && item.Reason.StartsWith(label), "scope label");
                    Assert(!item.Selected && !item.Recommended && item.Bytes == 4, "no default selection");
                    Assert(Check(item, 7) && !Check(item, 14) && !Check(item, 1), "recheck");
                    Assert(!AppCacheScanner.CanRecycle(item, 7, out recommended) && !recommended, "untrusted path");
                }
                Assert(!Check(Snapshot(readOnly), 7), "read-only");
                var before = Snapshot(cached);
                foreach (string bad in new[] { null, "", @"\\offline.invalid\share\Cache\f_000001", cached + ":ads",
                    cached.Replace(@"\js\", @"\js\..\js\"), cached.Replace("0011", "*") })
                    Assert(!Check(new Finding(Category.Junk, "", bad, "", before.Bytes, before.ModifiedLocal), 7), "invalid path");
                File.SetLastWriteTimeUtc(cached, Now.AddDays(-9));
                Assert(!Check(before, 7), "changed timestamp");
                File.AppendAllText(cached, "!");
                File.SetLastWriteTimeUtc(cached, Now.AddDays(-10));
                Assert(!Check(before, 7), "changed size");
                var orphaned = Snapshot(metadata);
                Make(orphan + ".body", null);
                Assert(!Check(orphaned, 7), "paired since scan");
                try
                {
                    var cancelled = new ScanContext(new Options(), new CancellationToken(true));
                    AppCacheScanner.ScanAt(cancelled, Local, Roaming, Now);
                    throw new Exception("Cancellation ignored");
                }
                catch (OperationCanceledException) { }
                Console.WriteLine("AppCacheScanner passed. Visited {0}, matched {1}, skipped {2}.",
                    context.Visited, context.Found, context.Skipped);
            }
            finally { File.SetAttributes(readOnly, FileAttributes.Normal); }
        }
    }
}
