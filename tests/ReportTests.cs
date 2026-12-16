using System;
using System.IO;
using System.Threading;

namespace QingJian
{
    internal static class ReportTests
    {
        static void Verify(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
        }

        // 只使用虚构的路径和记录。传入 --preview 可保留一份排版预览。
        public static void Main(string[] args)
        {
            string filename = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Guid.NewGuid().ToString("N") + ".html");
            bool keepPreview = false;
            try
            {
                var sample = new ScanContext(new Options { DeepRegistry = true, MinAgeDays = 14 },
                    CancellationToken.None);
                sample.Visited = 12345;
                DateTime when = new DateTime(2025, 12, 1, 10, 8, 26);
                sample.Add(new Finding(Category.Junk, "export.tmp", @"C:\Example\Temp\export.tmp",
                    "用户临时目录，至少 14 天未修改", 2 * 1024 * 1024, when) { Recommended = true });
                sample.Add(new Finding(Category.EmptyKey, "Preferences", @"HKCU\SOFTWARE\Example\Preferences",
                    "无子项，也没有任何值。应用可能用空项标记状态。", null, when));
                sample.Add(new Finding(Category.Leftover, "示例工具",
                    @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Example",
                    @"找不到卸载程序 C:\Example\uninstall.exe。目录仍在，请核对软件是否仍在使用。", null, when)
                    { InspectOnly = true });
                sample.Operations.Add(@"已移至回收站    C:\Example\Temp\old.tmp");
                sample.Skip(@"C:\Example\Protected", "没有读取权限");
                Report.Save(sample, filename);
                string preview = File.ReadAllText(filename);
                foreach (string expected in new[] { "轻检", "检查开始", "12,345", "当前结果 3 项", "2 MB",
                    "14 天", "Firefox", "Windows 已归档错误报告", "默认不勾选", "深入检查",
                    "推荐", "需核对", "仅查看", "已移至回收站", "没有读取权限",
                    "2025-12-01 10:08:26", "Content-Security-Policy", "@media print", "</html>" })
                    Verify(preview.Contains(expected), expected);

                var partial = new ScanContext(new Options { Junk = false }, CancellationToken.None);
                partial.Cancelled = true;
                partial.Add(new Finding(Category.EmptyKey, "</strong><script>hello</script>",
                    @"HKCU\SOFTWARE\A&B", "<img src=x>\u202E", null, null));
                partial.Operations.Add("<svg/onload='example'>");
                partial.Skip("<iframe>", "one\ntwo");
                partial.Skipped++;
                Report.Save(partial, filename);
                string actual = File.ReadAllText(filename);
                foreach (string expected in new[] { "检查已停止", "未启用", "仅保留前 1 条", "&lt;script&gt;",
                    "A&amp;B", "&lt;iframe&gt;", @"\u202E", @"one\u000Atwo" })
                    Verify(actual.Contains(expected), expected);
                foreach (string unexpected in new[] { "export.tmp", "<script", "<img", "<svg", "<iframe", "\u202E" })
                    Verify(!actual.Contains(unexpected), unexpected);

                try
                {
                    Report.Save(sample, filename + ".txt");
                    throw new Exception("accepted unexpected extension");
                }
                catch (IOException) { Verify(!File.Exists(filename + ".txt"), "unexpected output"); }
                using (File.Open(filename, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    try { Report.Save(sample, filename); throw new Exception("overwrote a locked file"); }
                    catch (IOException) { }
                }
                Verify(File.ReadAllText(filename) == actual, "locked report changed");
                var multi = new ScanContext(new Options {DriveRoots=new[]{@"C:\",@"D:\"}},CancellationToken.None);
                multi.Add(new Finding(Category.Personal,"example.zip",@"D:\Data\example.zip","旧压缩包",1024,when));
                multi.Add(new Finding(Category.Junk,"tmpf4cc.tmp",@"C:\Temp\tmpf4cc.tmp","旧临时文件",2048,when){DriveJunk=true});
                multi.DriveLog.Add("已检查两个测试盘 <test>"); Report.Save(multi,filename);
                string diskReport=File.ReadAllText(filename);
                foreach(string part in new[]{"全部本地固定盘", "文件分析", "1 KB", "2 KB", "已检查两个测试盘 &lt;test&gt;", @"D:\Data\example.zip", "仅查看"})
                    Verify(diskReport.Contains(part), "disk report "+part);
                Console.WriteLine("Report tests passed");
                if (Array.IndexOf(args, "--preview") >= 0)
                {
                    Report.Save(sample, filename);
                    keepPreview = true;
                    Console.WriteLine(filename);
                }
            }
            finally
            {
                if (!keepPreview) File.Delete(filename);
            }
        }
    }
}
