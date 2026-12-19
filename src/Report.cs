using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;

namespace QingJian
{
    internal static class Report
    {
        public static void Save(ScanContext context, string target)
        {
            target = Path.GetFullPath(target);
            if (!String.Equals(Path.GetExtension(target), ".html", StringComparison.OrdinalIgnoreCase))
                throw new IOException("请将检查报告保存为 .html 文件。");
            // 写完再替换，避免写入出错时截断原文件。
            string temp = Path.Combine(Path.GetDirectoryName(target), Path.GetRandomFileName());
            bool created = false;
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    using (var writer = new StreamWriter(file, new UTF8Encoding(false)))
                        Write(writer, context);
                }
                if (File.Exists(target)) File.Replace(temp, target, null);
                else File.Move(temp, target);
                created = false;
            }
            finally
            {
                if (created) File.Delete(temp);
            }
        }

        static string Text(string data)
        {
            if (String.IsNullOrEmpty(data)) return "";
            StringBuilder safe = null;
            for (int i = 0; i < data.Length; i++)
            {
                char c = data[i];
                if (Char.IsControl(c) || (c >= '\u2028' && c <= '\u202E') ||
                    (c >= '\u2066' && c <= '\u2069'))
                {
                    if (safe == null) safe = new StringBuilder(data.Substring(0, i));
                    safe.Append(@"\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                }
                else if (safe != null) safe.Append(c);
            }
            return WebUtility.HtmlEncode(safe == null ? data : safe.ToString());
        }

        static string Number(int n) { return n.ToString("N0", CultureInfo.InvariantCulture); }
        static string Time(DateTime d) { return d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture); }
        static string Size(long bytes) { return Text(Format.Size(bytes)); }

        static string Scope(Category category, Options options)
        {
            switch (category)
            {
                case Category.Junk:
                    return (options.MultiDrive ? "仅检查所选盘的文件，包含盘根 Temp、Tmp 里特定命名的旧临时文件。" : "") +
                        "检查用户和系统临时目录、崩溃转储、DirectX、NVIDIA、Edge、Chrome 和部分应用与开发工具缓存。" +
                        "还会检查 Firefox 独立缓存文件和 Windows 已归档错误报告中的部分文件，这两类默认不勾选。" +
                        "仅列出创建和最后修改均已满 " + Number(options.MinAgeDays) + " 天的指定类型文件。";
                case Category.EmptyKey:
                    return "检查 HKCU 和 HKLM 下 SOFTWARE 的应用分支，包含 32 位软件分支。" +
                        (options.DeepRegistry ? "深入检查还会列出 Microsoft 部分应用分支的空项，仅供查看。" :
                        "常规检查跳过 Microsoft 分支。") +
                        "跳过 Classes、策略等系统分支。仅当键没有子项、没有值时才列出，空字符串也算一个值。历史遗留根据旧程序路径和现状推断，未跟踪卸载。删除后再次出现、已经还原或内置浏览器可能使用的空项只供查看。";
                case Category.Personal:
                    if (options.MultiDrive)
                        return "分析所选固定盘中可访问的普通文件夹。大文件、旧安装包、压缩包、空目录、散落的旧临时文件与疑似未完成的下载仅供查看。" +
                            (options.Duplicates ? "重复文件用 SHA-256 跨盘核对，合计读取上限 8 GB。" : "本次未启用重复内容比对。");
                    return "只读分析指定目录。大文件、旧安装包和压缩包、空目录及重复文件可能需要保留。重复文件核对有读取上限。";
                default:
                    return "核对本机及当前用户的卸载记录和 App Paths 程序路径。仅列出能确认目标程序文件缺失的记录。" +
                        "软件搬迁或更新也可能造成路径失效。";
            }
        }

        static void Write(TextWriter w, ScanContext c)
        {
            var groups = c.Options.MultiDrive ? new[] { Category.Junk, Category.EmptyKey, Category.Leftover, Category.Personal } :
                c.Options.Folder == null ? new[] { Category.Junk, Category.EmptyKey, Category.Leftover } : new[] { Category.Personal };
            bool[] enabled = c.Options.Folder == null ? new[] { c.Options.Junk, c.Options.EmptyKey, c.Options.Leftover, true } : new[] { true };
            var counts = new Dictionary<Category, int>();
            foreach (Category group in groups) counts[group] = 0;
            long bytes = 0, analysisBytes = 0;
            foreach (Finding f in c.Results)
            {
                counts[f.Category]++;
                if (f.Category == Category.Junk && f.Bytes.HasValue) bytes += f.Bytes.Value;
                if (f.Category == Category.Personal && f.Bytes.HasValue) analysisBytes += f.Bytes.Value;
            }
            bool partial = c.Cancelled || c.Incomplete;
            string status = c.Cancelled ? "检查已停止" : c.Incomplete ? "部分检查未完成" :
                c.Skipped > 0 ? "检查结束，部分位置已跳过" : "检查完成";
            w.WriteLine("<!doctype html><html lang='zh-CN'><head><meta charset='utf-8'>");
            w.WriteLine("<meta http-equiv='Content-Security-Policy' content=\"default-src 'none'; " +
                "style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'\">");
            w.WriteLine("<meta name='viewport' content='width=device-width,initial-scale=1'>" +
                "<title>轻检 · 本机检查报告</title><style>" + Styles + "</style></head><body id='top'><main>");
            w.WriteLine("<header><h1><b>轻检</b>本机检查报告</h1><div class='dates'>检查开始　" +
                Time(c.Start) + "<br>报告导出　" + Time(DateTime.Now) + "</div></header>");
            w.WriteLine("<div class='summary'><strong class='" + (partial || c.Skipped > 0 ? "warning" : "ok") +
                "'>" + status + "</strong><span>已检查 " + Number(c.Visited) + " 处</span><span>当前结果 " +
                Number(c.Results.Count) + " 项</span><a href='#operations'>操作记录 " + Number(c.Operations.Count) +
                " 条</a><a href='#skips'>跳过 " + Number(c.Skipped) + " 处</a></div>");
            if (partial)
                w.WriteLine("<p class='warning'>本报告仅包含已取得的结果。已启用的类别中可能有部分位置尚未检查。</p>");
            w.WriteLine("<nav aria-label='各类结果'>");
            for (int i = 0; i < groups.Length; i++)
            {
                Category group = groups[i];
                string amount = !enabled[i] ? "未启用" : Number(counts[group]) + " 项";
                if (enabled[i] && group == Category.Junk) amount += " · " + Size(bytes);
                if (enabled[i] && group == Category.Personal) amount += " · " + Size(analysisBytes);
                w.WriteLine("<a href='#g" + i + "'>" + Text(Format.Type(group)) + "<strong>" +
                    amount + "</strong></a>");
            }
            w.WriteLine("</nav><p class='note'>本报告列出导出时剩余的结果。文件大小合计不代表实际可释放空间。" +
                "空注册表项可能仍被应用使用，疑似残留也可能属于已安装的软件。处理前请核对完整路径及用途。</p>");
            if (c.Options.MultiDrive)
            {
                Section(w,"volumes", c.Options.AllReady ? "全部本地固定盘" : "指定磁盘", Number(c.Options.DriveRoots.Length) + " 个");
                w.WriteLine("<table><thead><tr><th>盘符</th><th>垃圾文件</th><th>只读分析</th><th>文件合计</th></tr></thead><tbody>");
                foreach (var root in c.Options.DriveRoots)
                {
                    int junk = 0, personal = 0;
                    long total = 0;
                    foreach (var item in c.Results)
                    {
                        if (!item.Path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                        if (item.Category == Category.Junk) junk++;
                        else if (item.Category == Category.Personal) personal++;
                        total += item.Bytes ?? 0;
                    }
                    w.WriteLine("<tr><td>" + Text(root) + "</td><td>" + Number(junk) + " 项</td><td>" +
                        Number(personal) + " 项</td><td>" + Size(total) + "</td></tr>");
                }
                w.WriteLine("</tbody></table><p>盘符仅限定文件扫描。注册表与卸载记录按本机统一检查。</p>");
                if (c.DriveLog.Count > 0) WriteLines(w,c.DriveLog);
                w.WriteLine("</section>");
            }
            for (int i = 0; i < groups.Length; i++)
            {
                Category group = groups[i];
                Section(w, "g" + i, Format.Type(group), enabled[i] ? Number(counts[group]) + " 项" : "未启用");
                if (enabled[i])
                {
                    w.WriteLine("<p class='scope'>" + Scope(group, c.Options) + "</p>");
                    if (counts[group] > 0) WriteTable(w, group, c.Results);
                    else w.WriteLine("<p>目前没有可列出的项目。</p>");
                }
                w.WriteLine("</section>");
            }
            Section(w, "operations", "操作记录", Number(c.Operations.Count) + " 条");
            if (c.Operations.Count == 0) w.WriteLine("<p>本次检查没有处理记录。</p>");
            else WriteLines(w, c.Operations);
            w.WriteLine("</section>");
            Section(w, "skips", "跳过明细", Number(c.Skipped) + " 处");
            if (c.Skipped == 0) w.WriteLine("<p>未记录到因访问失败等原因跳过的位置。</p>");
            if (c.Skipped > c.Skips.Count)
                w.WriteLine("<p class='warning'>明细仅保留前 " + Number(c.Skips.Count) + " 条。</p>");
            if (c.Skips.Count > 0) WriteLines(w, c.Skips);
            w.WriteLine("</section><footer>轻检　·　本地报告包含文件和注册表路径，分享前请检查其中的个人信息。</footer>" +
                "</main></body></html>");
        }

        static void Section(TextWriter w, string id, string title, string amount)
        {
            w.WriteLine("<section id='" + id + "'><h2>" + Text(title) + "<small>" + amount +
                "</small><a class='back' href='#top'>返回概览 ↑</a></h2>");
        }

        static void WriteTable(TextWriter w, Category group, List<Finding> results)
        {
            bool files = group == Category.Junk || group == Category.Personal;
            w.WriteLine("<table><thead><tr><th>名称与完整路径</th><th class='why'>判断依据</th>" +
                (files ? "<th class='size'>大小</th>" : "") +
                "<th class='date'>最后写入</th><th class='flag'>状态</th></tr></thead><tbody>");
            foreach (Finding f in results)
            {
                if (f.Category != group) continue;
                string badge = f.InspectOnly ? "review" : f.Category==Category.Junk && f.Recommended ? "ok" : "warning";
                w.Write("<tr><td><strong>" + Text(f.Title) + "</strong><div class='path'>" +
                    Text(f.Path) + "</div></td><td class='why'>" + Text(f.Reason) +
                    (group==Category.EmptyKey && f.ReviewNote!=null?"<br>"+Text(f.ReviewNote):"") + "</td>");
                if (files) w.Write("<td class='size'>" + Text(f.Size) + "</td>");
                w.WriteLine("<td class='date'>" + (f.ModifiedLocal.HasValue ? Time(f.ModifiedLocal.Value) : "—") +
                    "</td><td class='flag'><span class='" + badge + "'>" + Text(f.Badge) + "</span></td></tr>");
            }
            w.WriteLine("</tbody></table>");
        }

        static void WriteLines(TextWriter w, List<string> lines)
        {
            w.WriteLine("<ol>");
            foreach (string line in lines) w.WriteLine("<li>" + Text(line) + "</li>");
            w.WriteLine("</ol>");
        }

        const string Styles = @"
*{box-sizing:border-box}
body{margin:0;font:14px/1.6 'Segoe UI','Microsoft YaHei UI','Microsoft YaHei',sans-serif;color:#172d39;background:white}
main{max-width:1120px;margin:auto;padding:34px 42px}
header,.summary,nav{display:flex;align-items:center;flex-wrap:wrap;gap:10px 26px}
header{justify-content:space-between;border-bottom:3px solid #007968;padding-bottom:16px}
h1{margin:0;font-size:25px;letter-spacing:.5px}
h1 b{color:#007968;margin-right:18px;padding-right:18px;border-right:1px solid #cbdbd8}
a{color:#007968;text-decoration:none}
a:hover{text-decoration:underline}
.dates,small,.back,footer{font-size:13px;color:#536971;font-weight:400}
.dates,.summary,nav,table{font-variant-numeric:tabular-nums}
.summary{margin:19px 0;color:#475c65}
nav{background:#f0f8f6;padding:16px 0;gap:0;border-radius:10px}
nav a{flex:1;padding:0 22px;color:#39555b}
nav a+a{border-left:1px solid #cadfda}
nav strong{display:block;font-size:21px;line-height:1.5;color:#172d39}
.note,.scope{font-size:13px;color:#4e656d;margin:12px 0}
section{margin-top:30px}
h2{font-size:18px;margin:0;break-after:avoid}
h2 small{margin-left:12px}
.back{float:right;line-height:2.2;color:#007968}
.ok{color:#007968}
.warning{color:#945506}
.review{color:#576a76}
table{width:100%;table-layout:fixed;border-collapse:collapse;text-align:left;font-size:13px}
th,td{padding:11px 10px;vertical-align:top;border-bottom:1px solid #dae5e5}
th{background:#edf3f4;color:#3e5960;font-weight:600}
td,li{overflow-wrap:anywhere;word-break:break-word}
.why{width:26%}
.size{width:11%}
.date{width:12%}
.flag{width:9%;text-align:center}
.flag span{font-weight:600;white-space:nowrap}
.path,li{white-space:pre-wrap;unicode-bidi:isolate}
.path{font-size:12px;color:#506871;word-break:break-all;margin-top:3px}
ol{margin:6px 0;padding-left:2em}
li{padding:7px 0;border-bottom:1px solid #e5eaea}
li::marker{color:#007968}
footer{border-top:1px solid #bdd2d1;padding-top:15px;margin-top:32px}
@media screen and (max-width:780px){
 main{padding:20px}h1{font-size:21px}.summary{gap:6px 15px}
 nav{display:block;padding:7px 15px}nav a{display:flex;padding:6px 0;justify-content:space-between}
 nav a+a{border:0}nav strong{font-size:15px}
 table,tbody,td{display:block}thead{display:none}
 tr{display:flex;gap:6px 15px;flex-wrap:wrap;padding:13px 0;border-bottom:1px solid #dae5e5}
 td{padding:0;border:0}td:first-child,.why{width:100%}.size,.date,.flag{width:auto}
 .date:before{content:'写入 '}.date,.size{color:#506871}
}
@page{size:A4;margin:14mm}
@media print{
 main{padding:0}body,table,.path,.scope,.note,small,footer,.dates{font-size:9pt}
 h1{font-size:16pt}h2,nav strong{font-size:12pt}
 header,nav{padding:8pt 0}.summary{margin:9pt 0;gap:4pt 12pt}
 nav{border-block:1px solid #b4c8c6;border-radius:0}
 section{margin-top:16pt}.back{display:none}
 h2,.scope,thead{page-break-after:avoid}thead{display:table-header-group}
 tr,li{break-inside:avoid;page-break-inside:avoid}th,td{padding:5pt 3pt}
 th{border-top:1px solid #b4c8c6}.date{width:13%}
}";
    }
}
