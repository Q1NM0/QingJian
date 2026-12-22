using System;
using System.Collections.Generic;
using System.Linq;

namespace QingJian
{
    // Only scanner-defined cache labels are allowed in the local receipt. They
    // describe categories, not processes. No paths, profile names or file IDs.
    internal static class CleanupInsights
    {
        const string Receipts="cache-cleaned-33.txt";
        static readonly HashSet<string> products=new HashSet<string>(new[]{
            "Edge","Chrome","Firefox","NVIDIA","DirectX","Brave","Brave Beta","Brave Nightly","Vivaldi","Chromium",
            "Yandex Browser","QQ 浏览器","360 极速浏览器","Chrome Beta","Chrome Dev","Chrome Canary","Edge Beta","Edge Dev",
            "Edge Canary","Opera","Opera GX","LibreWolf","Waterfox","VS Code","VS Code Insiders","VSCodium","Cursor",
            "Windsurf","GitHub Desktop","Discord","Discord Canary","Discord PTB","Slack","Teams","Teams 新版",
            "Zettlr","Todoist","Logseq","Typora","Joplin","MarkText","Insomnia","Mattermost","RocketChat","StandardNotes","SignalBeta",
            "微信","微信新版","QQ","Signal","Notion","Obsidian","Figma","Postman","Element","pip","npm","NuGet","Visual Studio"
        },StringComparer.Ordinal);
        static readonly string[] types={" 网页缓存"," 图形缓存"," JavaScript 代码缓存"," WebAssembly 代码缓存"," 代码缓存",
            " 着色器缓存"," 版本查询缓存"," 缺少正文的 HTTP 缓存元数据"," 临时缓存"," 包版本查询缓存"," 组件模型缓存"};

        internal static string Product(string label)
        {
            if(label.IndexOf("缓存",StringComparison.Ordinal)<0)return null;
            foreach(string suffix in types)
                if(label.EndsWith(suffix,StringComparison.Ordinal))
                {
                    string name=label.Substring(0,label.Length-suffix.Length);
                    if(products.Contains(name))return name;
                }
            return null;
        }
        static Dictionary<string,long> Read(DateTime utc)
        {
            var marks=new Dictionary<string,long>();
            foreach(var line in SafeStore.ReadProtection(Receipts,true))
            {
                var p=line.Split('|');long ticks;
                if(p.Length==2 && Product(p[0])!=null && long.TryParse(p[1],out ticks) &&
                    ticks>=utc.AddDays(-90).Ticks && ticks<=utc.Ticks)marks[p[0]]=ticks;
            }
            return marks;
        }
        internal static void Record(IEnumerable<Finding> done,DateTime utc)
        {
            var labels=done.Where(f=>f.Category==Category.Junk).Select(f=>f.DisplayType).Distinct().Where(x=>Product(x)!=null).ToList();
            if(labels.Count==0)return;
            var marks=Read(utc);
            foreach(var label in labels)marks[label]=utc.Ticks;
            SafeStore.Write(Receipts,String.Join("\n",marks.Select(m=>m.Key+"|"+m.Value)));
        }
        internal sealed class Source
        {
            internal string Name;
            internal long Bytes,After,Recent;
            internal readonly HashSet<DateTime> Writes=new HashSet<DateTime>();
            internal int Days {get{return Writes.Count;}}
            internal bool Frequent {get{return Days>=3 && Recent>=100L*1048576;}}
        }
        internal static List<Source> Sources(IEnumerable<Finding> rows,DateTime utc)
        {
            Dictionary<string,long> marks;
            try{marks=Read(utc);}catch{marks=new Dictionary<string,long>();}
            var sources=new Dictionary<string,Source>();
            var limit=utc.AddDays(-90);
            foreach(var item in rows)
            {
                if(item.Category!=Category.Junk || item.DriveJunk || !item.ModifiedLocal.HasValue || !item.Bytes.HasValue)continue;
                string label=item.DisplayType;
                string product=Product(label);
                if(product==null)continue;
                Source source;
                if(!sources.TryGetValue(product,out source))sources[product]=source=new Source{Name=product};
                source.Bytes+=item.Bytes.Value;
                DateTime time=item.ModifiedLocal.Value.ToUniversalTime();
                if(time<limit || time>utc)continue;
                source.Writes.Add(item.ModifiedLocal.Value.ToLocalTime().Date);
                source.Recent+=item.Bytes.Value;
                long last;
                if(marks.TryGetValue(label,out last) && time.Ticks>last)source.After+=item.Bytes.Value;
            }
            return sources.Values.OrderByDescending(x=>x.After>0).ThenByDescending(x=>x.Frequent).ThenByDescending(x=>x.Bytes).ToList();
        }
        internal static string Impact(Finding row)
        {
            if(row.Category==Category.EmptyKey)return "空注册表项仍可能由软件使用，删除后可能重建或影响设置。";
            if(row.Category==Category.Leftover)return "移除卸载登记后，软件可能从应用列表中消失，影响修复或卸载。";
            if(row.Category!=Category.Junk)return "个人文件仅供分析，请先确认已有备份。";
            if(row.DriveJunk)return "磁盘上的临时目录可能由你创建，请逐个核对内容。";
            string label=row.DisplayType;
            if(label.Contains("日志") || label.Contains("转储") || label.Contains("错误报告"))
                return "排查蓝屏或应用崩溃时需要这些记录，建议保留。";
            if(label.Contains("着色器") || label.Contains("图形缓存"))
                return "图形缓存重建时可能短暂卡顿，常玩的游戏建议保留缓存。";
            if(label.Contains("网页缓存"))
                return "网页资源可能需要重新下载，弱网或离线使用时建议保留。";
            if(label.Contains("代码缓存"))
                return "程序或网页再次启动时需要重新编译代码，可能变慢。";
            if(label.Contains("组件模型缓存"))return "下次启动可能需要重建组件索引，建议先退出开发工具。";
            if(label.Contains("缓存"))return "开发工具可能重新联网查询或下载依赖，请等安装和构建完成。";
            if(row.AutoPick)return "临时文件已通过核实。请先保存工作，安装或更新尚未结束时请保留。";
            return "用途未充分确认，建议保留。请勿移走运行中程序依赖的文件。";
        }
        internal static string Report(IEnumerable<Finding> completed,int failed,int stopped,bool isolate)
        {
            var files=completed.Where(f=>f.Category==Category.Junk).ToList();
            int done=completed.Count(),keys=done-files.Count;
            string text="成功 "+done+" 项    ·    失败 "+failed+" 项    ·    未执行 "+stopped+" 项";
            if(files.Count>0)text+="\n"+files.Count+" 个文件移入"+(isolate?"隔离区":"回收站")+"，仍占用约 "+
                Format.Size(files.Sum(f=>f.Bytes??0))+"，文件立即释放 0 B。";
            if(keys>0)text+="\n已备份并删除 "+keys+" 个注册表项，备份仍占用空间。";
            return text;
        }
        internal static string NetSpace(IEnumerable<VolumeDelta.Measurement> volumes)
        {
            const string unknown="无法核对全部磁盘的空间变化。";
            decimal net=0;
            int count=0;
            foreach(var volume in volumes)
            {
                if(!volume.Valid)return unknown;
                net+=(decimal)volume.After-volume.Before;
                count++;
            }
            if(count==0 || Math.Abs(net)>long.MaxValue)return unknown;
            return "实测可用空间"+(net==0?"无变化":(net>0?"净增加 ":"净减少 ")+Format.Size((long)Math.Abs(net)))+
                "。同时运行的程序和备份写入也会影响结果。";
        }
    }
}
