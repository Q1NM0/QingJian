using System;
using System.Collections.Generic;
using System.IO;

namespace QingJian
{
    internal static class DriverReportTests
    {
        static void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
        }

        // 全部采用虚构的设备和更新，不读取系统设备清单。
        public static void Main(string[] args)
        {
            string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "driver-report-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "demo.html");
            bool keep = false;
            try
            {
                DateTime time = new DateTime(2026, 12, 12, 15, 22, 36);
                var devices = new List<string[]> {
                    new[] { "示例无线网络适配器", "示例半导体", "12.17.20.4", "2025-04-12", "正常", "有候选更新" },
                    new[] { "示例显示控制器", "图像科技", "3.8.0.1021", "2025-09-30", "正常", "未列出候选" },
                    new[] { "USB 音频设备", "音频科技", "", null, "已禁用", "未检查" }
                };
                var updates = new List<string[]> {
                    new[] { "示例半导体网络适配器驱动", "示例无线网络适配器", "12.17.20.4",
                        "12.17.21.2", "2026-06-20", "版本较新，请核对设备型号。" }
                };
                var log = new List<string> { "读取到 3 个本机设备。", "完成更新检查，找到 1 项候选更新。" };
                DriverReport.Save(path, time, "检查已完成", devices, updates, log);
                string sample = File.ReadAllText(path);
                foreach (string text in new[] { "轻检", "驱动检查报告", "2026-12-12 15:22:36", "检查已完成",
                    "设备清单", "3 个", "1 项", "2 条", "12.17.21.2", "已禁用", "—", "Content-Security-Policy",
                    "default-src 'none'", "@media print", "</html>" })
                    Check(sample.Contains(text), "missing report data");
                foreach (string forbidden in new[] { "https:", "http:", "<script", "url(", "src=" })
                    Check(!sample.Contains(forbidden), "network or script content");
                DriverReport.Save(path, time, null, null, null, null);
                string empty = File.ReadAllText(path);
                Check(!empty.Contains("已禁用") && empty.Contains("没有可列出的候选更新") &&
                    empty.Contains("没有可列出的设备信息") && !empty.Contains("已是最新"), "empty report");

                var untrusted = new List<string[]> {
                    new[] { "</td><script>bad</script>", "<b>xyz</b>", "A&B", "缺失\u202E", "a\nb", "引号'\"" }
                };
                DriverReport.Save(path, time, "<img src=x onerror='test'>", untrusted, untrusted,
                    new List<string> { "<svg/onload='test'>" });
                string encoded = File.ReadAllText(path);
                foreach (string text in new[] { "&lt;script&gt;", "&lt;img", "&lt;svg", "&lt;b&gt;",
                    "A&amp;B", @"\u202E", @"\u000A", "&quot;" })
                    Check(encoded.Contains(text), "missing escape");
                foreach (string raw in new[] { "<script", "<img", "<svg", "\u202E", "a\nb" })
                    Check(!encoded.Contains(raw), "unsafe raw markup");
                try
                {
                    DriverReport.Save(path + ".txt", time, "", devices, updates, log);
                    throw new Exception("unexpected extension accepted");
                }
                catch (IOException) { Check(!File.Exists(path + ".txt"), "unexpected output"); }
                try
                {
                    DriverReport.Save(path, time, "", devices, new List<string[]> { new string[7] }, log);
                    throw new Exception("unexpected columns accepted");
                }
                catch (InvalidDataException) { Check(File.ReadAllText(path) == encoded, "truncated old file"); }
                using (var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    try
                    {
                        DriverReport.Save(path, time, "", devices, updates, log);
                        throw new Exception("locked report replaced");
                    }
                    catch (IOException) { }
                }
                Check(File.ReadAllText(path) == encoded, "locked report was changed");
                Check(Directory.GetFiles(folder).Length == 1, "residual temporary file");
                Console.WriteLine("Driver report tests passed");
                if (Array.IndexOf(args, "--preview") >= 0)
                {
                    DriverReport.Save(path, time, "检查已完成", devices, updates, log);
                    keep = true;
                    Console.WriteLine(path);
                }
            }
            finally
            {
                if (!keep)
                {
                    File.Delete(path);
                    Directory.Delete(folder);
                }
            }
        }
    }
}
