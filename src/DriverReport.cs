using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;

namespace QingJian
{
    internal static class DriverReport
    {
        static readonly string[] DeviceColumns = { "设备名", "厂商", "当前版本", "驱动日期", "设备状态", "更新检查" };
        static readonly string[] UpdateColumns = { "更新标题", "匹配设备", "当前版本", "候选版本", "日期", "说明" };

        public static void Save(string path, DateTime time, string status, List<string[]> devices,
            List<string[]> updates, List<string> log)
        {
            path = Path.GetFullPath(path);
            if (!String.Equals(Path.GetExtension(path), ".html", StringComparison.OrdinalIgnoreCase))
                throw new IOException("请将驱动检查报告保存为 .html 文件。");
            // 在目标目录独占创建临时文件。内容写完并落盘后才替换原报告。
            string temp = Path.Combine(Path.GetDirectoryName(path), Path.GetRandomFileName());
            bool owned = false;
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    owned = true;
                    using (var writer = new StreamWriter(file, new UTF8Encoding(false), 4096, true))
                        Write(writer, time, status, devices ?? new List<string[]>(),
                            updates ?? new List<string[]>(), log ?? new List<string>());
                    file.Flush(true);
                }
                if (File.Exists(path))
                {
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("无法替换链接文件，请选择其他名称。");
                    File.Replace(temp, path, null);
                }
                else File.Move(temp, path);
                owned = false;
            }
            finally { if (owned) File.Delete(temp); }
        }

        // 所有动态文本只放进文本节点。控制字符和双向排版标记按字面显示。
        static string Text(string input)
        {
            if (String.IsNullOrWhiteSpace(input)) return "—";
            var clean = new StringBuilder(input.Length);
            foreach (char c in input)
            {
                if (Char.IsControl(c) || c == '\u200E' || c == '\u200F' ||
                    (c >= '\u2028' && c <= '\u202E') || (c >= '\u2066' && c <= '\u2069'))
                    clean.Append(@"\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                else clean.Append(c);
            }
            return WebUtility.HtmlEncode(clean.ToString());
        }

        static string Amount(int count) { return count.ToString("N0", CultureInfo.InvariantCulture); }
        static string Stamp(DateTime time)
        {
            return time == DateTime.MinValue ? "—" : time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        static void Write(TextWriter w, DateTime time, string status, List<string[]> devices,
            List<string[]> updates, List<string> log)
        {
            w.WriteLine("<!doctype html><html lang='zh-CN'><head><meta charset='utf-8'>");
            w.WriteLine("<meta http-equiv='Content-Security-Policy' content=\"default-src 'none'; " +
                "style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'\">");
            w.WriteLine("<meta name='viewport' content='width=device-width, initial-scale=1'>" +
                "<title>轻检 · 驱动检查报告</title><style>" + Styles + "</style></head><body id='top'><main>");
            w.WriteLine("<header><h1><b>轻检</b>驱动检查报告</h1><div>本机检查　" + Stamp(time) +
                "<br>报告导出　" + Stamp(DateTime.Now) + "</div></header>");
            w.WriteLine("<p class='status'>检查状态　<strong>" + Text(status) + "</strong></p>");
            w.WriteLine("<nav aria-label='报告目录'><a href='#updates'>候选更新<strong>" + Amount(updates.Count) +
                " 项</strong></a><a href='#devices'>设备清单<strong>" + Amount(devices.Count) +
                " 个</strong></a><a href='#log'>检查记录<strong>" + Amount(log.Count) + " 条</strong></a></nav>");
            Heading(w, "updates", "候选更新", Amount(updates.Count) + " 项");
            if (updates.Count > 0)
            {
                w.WriteLine("<p>请核对匹配设备、当前版本和候选版本。候选列表只反映本次检查的结果。</p>");
                Table(w, UpdateColumns, updates);
            }
            else w.WriteLine("<p>本次没有可列出的候选更新。请结合检查状态和记录确认是否完成了更新检查。</p>");
            w.WriteLine("</section>");
            Heading(w, "devices", "设备清单", Amount(devices.Count) + " 个");
            if (devices.Count > 0)
            {
                w.WriteLine("<p>驱动日期取自驱动包信息。横线表示没有取得相应数据，不能据此判断缺少驱动。</p>");
                Table(w, DeviceColumns, devices);
            }
            else w.WriteLine("<p>本次没有可列出的设备信息。</p>");
            w.WriteLine("</section>");
            Heading(w, "log", "检查记录", Amount(log.Count) + " 条");
            if (log.Count == 0) w.WriteLine("<p>本次没有附加记录。</p>");
            else
            {
                w.WriteLine("<ol>");
                foreach (string entry in log) w.WriteLine("<li>" + Text(entry) + "</li>");
                w.WriteLine("</ol>");
            }
            w.WriteLine("</section><footer>轻检　·　报告包含设备名称、驱动版本和检查记录，分享前请核对内容。</footer>" +
                "</main></body></html>");
        }

        static void Heading(TextWriter w, string id, string heading, string count)
        {
            w.WriteLine("<section id='" + id + "'><h2>" + heading + "<small>" + count +
                "</small><a href='#top'>返回概览 ↑</a></h2>");
        }

        static void Table(TextWriter w, string[] columns, List<string[]> rows)
        {
            w.Write("<table><thead><tr>");
            foreach (string heading in columns) w.Write("<th scope='col'>" + heading + "</th>");
            w.WriteLine("</tr></thead><tbody>");
            foreach (string[] row in rows)
            {
                if (row == null || row.Length != columns.Length)
                    throw new InvalidDataException("报告表格列数不正确，已停止导出。");
                w.Write("<tr>");
                for (int i = 0; i < columns.Length; i++)
                    w.Write("<td data-label='" + columns[i] + "'>" + Text(row[i]) + "</td>");
                w.WriteLine("</tr>");
            }
            w.WriteLine("</tbody></table>");
        }

        const string Styles = @"
*{box-sizing:border-box}
body{margin:0;background:#fff;color:#172d39;font:14px/1.6 'Segoe UI','Microsoft YaHei UI','Microsoft YaHei',sans-serif;font-variant-numeric:tabular-nums}
main{max-width:1220px;padding:34px 42px;margin:auto}
header{display:flex;align-items:center;justify-content:space-between;gap:12px;flex-wrap:wrap;border-bottom:3px solid #007968;padding-bottom:16px}
h1{font-size:25px;letter-spacing:.5px;margin:0}
h1 b{color:#007968;border-right:1px solid #cbdbd8;margin-right:18px;padding-right:18px}
header div,small,footer,h2 a,p{font-size:13px;color:#50676f;font-weight:400}
a,h2 a{color:#007968;text-decoration:none}
a:hover{text-decoration:underline}
.status{font-size:14px;margin:18px 0}
.status strong{color:#172d39}
nav{display:flex;background:#f0f8f6;border-radius:10px;padding:16px 0}
nav a{flex:1;padding:0 22px;color:#39555b}
nav a+a{border-left:1px solid #cadfda}
nav strong{display:block;line-height:1.5;color:#172d39;font-size:21px}
section{margin-top:30px}
h2{margin:0;font-size:18px}
h2 small{margin-left:12px}
h2 a{float:right;line-height:2.2}
p{margin:11px 0}
table{font-size:13px;border-collapse:collapse;table-layout:fixed;width:100%;text-align:left}
th,td{padding:10px;vertical-align:top;border-bottom:1px solid #dbe6e5}
th{background:#edf3f4;color:#3e5960;font-weight:600}
th:first-child{width:26%}
th:nth-child(2){width:16%}
th:nth-child(3),th:nth-child(4){width:14%}
th:nth-child(5){width:12%}
td:first-child{font-weight:600}
#updates td:nth-child(4){color:#007665;font-weight:600}
td,li,p{overflow-wrap:anywhere;word-break:break-word;unicode-bidi:isolate}
ol{margin:6px 0;padding-left:2em}
li{padding:7px 0;border-bottom:1px solid #e5eaea}
li::marker{color:#007968}
footer{border-top:1px solid #bdd2d1;padding-top:15px;margin-top:32px}
@media screen and (max-width:860px){
 main{padding:20px}h1{font-size:21px}nav{display:block;padding:7px 15px}
 nav a{display:flex;padding:6px 0;justify-content:space-between}
 nav a+a{border:0}nav strong{font-size:15px}
 table,tbody,tr{display:block}thead{display:none}
 tr{padding:10px 0;border-bottom:1px solid #c9d9d8}
 td{display:grid;grid-template-columns:5.2em minmax(0,1fr);padding:3px 0;border:0}
 td:before{content:attr(data-label);color:#536970;font-weight:400}
}
@page{size:A4;margin:12mm}
@media print{
 main{padding:0}body,table,small,p,.status,footer,header div{font-size:9pt}
 h1{font-size:16pt}h2,nav strong{font-size:12pt}
 header,nav{padding:8pt 0}nav{border-block:1px solid #b4c8c6;border-radius:0}
 section{margin-top:16pt}h2 a{display:none}
 h2,p,thead{break-after:avoid;page-break-after:avoid}thead{display:table-header-group}
 tr,li{break-inside:avoid;page-break-inside:avoid}th,td{padding:5pt 3pt}
 th{border-top:1px solid #b4c8c6}
}";
    }
}
