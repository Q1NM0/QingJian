using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Linq;

namespace QingJian
{
    // Stored counts do not identify individual records. Read the matching window only on demand.
    internal static class HealthEvents
    {
        internal sealed class Entry
        {
            internal readonly DateTime TimeUtc;
            internal readonly int Level,Id;
            internal readonly string Source;
            internal Entry(DateTime timeUtc,int level,string source,int id)
            {
                TimeUtc=timeUtc;Level=level;Source=source;Id=id;
            }
        }

        internal static string WindowFilter(DateTime from,DateTime until)
        {
            return String.Format(CultureInfo.InvariantCulture,
                "*[System[(Level=1 or Level=2) and TimeCreated[@SystemTime >= '{0:o}' and @SystemTime <= '{1:o}']]]",from,until);
        }
        static IEnumerable<Entry> Read(DateTime from,DateTime until)
        {
            var query=new EventLogQuery("System",PathType.LogName,WindowFilter(from,until)){ReverseDirection=true};
            using(var reader=new EventLogReader(query))
            {
                while(true)
                {
                    using(var record=reader.ReadEvent(TimeSpan.FromSeconds(2)))
                    {
                        if(record==null)yield break;
                        // Never read the message, machine name, XML or event payload.
                        if(!record.TimeCreated.HasValue || !record.Level.HasValue)throw new InvalidOperationException();
                        yield return new Entry(record.TimeCreated.Value.ToUniversalTime(),record.Level.Value,record.ProviderName,record.Id);
                    }
                }
            }
        }

        static string DisplaySource(string name)
        {
            Guid id;
            if(String.IsNullOrWhiteSpace(name) || name.Length>64 || Guid.TryParse(name,out id) ||
                name.Any(c=>!Char.IsLetterOrDigit(c) && " .-_".IndexOf(c)<0))return "系统日志";
            const string prefix="Microsoft-Windows-";
            return name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) && name.Length>prefix.Length?
                name.Substring(prefix.Length):name;
        }

        internal static string Describe(CheckReport report)
        {
            return Describe(report,Read);
        }

        internal static string Describe(CheckReport report,Func<DateTime,DateTime,IEnumerable<Entry>> read)
        {
            if(report==null || report.Events<=0)return "";
            const string unavailable="无法核对体检时段的系统日志。体检只保留事件条数，可在 Windows 事件查看器中查看系统日志。";
            try
            {
                // Saved timestamps contain local ticks without a UTC offset.
                if(report.Date.Kind!=DateTimeKind.Utc && (TimeZoneInfo.Local.IsAmbiguousTime(report.Date) ||
                    TimeZoneInfo.Local.IsInvalidTime(report.Date)))return unavailable;
                DateTime end=report.Date.ToUniversalTime(),start=end.AddHours(-24);
                if(end>DateTime.UtcNow)return unavailable;
                var matches=read(start,end).Where(e=>e.TimeUtc>=start && e.TimeUtc<=end && (e.Level==1 || e.Level==2))
                    .Take(MachineHealth.RecentLimit).Where(e=>e.Level==1).ToList();
                if(matches.Count!=report.Events)
                    return "本机日志与体检时的关键事件条数不一致，无法确认具体记录。可重新体检，查看最近 24 小时的情况。";
                const int limit=4;
                var lines=new List<string>{"体检时段的系统日志"+(matches.Count>limit?"（仅显示最近 "+limit+" 条）":"")};
                bool power=false,other=false;
                foreach(var e in matches.Take(limit))
                {
                    lines.Add(e.TimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture)+
                        "  ·  "+DisplaySource(e.Source)+"  ·  ID "+e.Id);
                    if(e.Id==41 && String.Equals(e.Source,"Microsoft-Windows-Kernel-Power",StringComparison.OrdinalIgnoreCase))
                        power=true;
                    else other=true;
                }
                if(power)
                {
                    lines.Add("这次重启前，系统未正常关机。ID 41 记录的是重启时间，无法单凭它确定原因。");
                    lines.Add("处理建议    偶发可先观察。若反复出现，请检查供电，并在可靠性监视器中核对是否有死机或蓝屏。");
                }
                if(other || matches.Count>limit)lines.Add("打开「事件查看器 → Windows 日志 → 系统」，按时间、来源和 ID 核对事件说明，留意同类问题是否反复出现。");
                if(matches.Count==1)
                {
                    var expires=matches[0].TimeUtc.AddHours(24);
                    // Show the next full minute so the inclusive 24-hour window has passed.
                    lines.Add(expires<DateTime.UtcNow?"这条记录已超过 24 小时，可重新体检查看最新分数。":
                        "可在 "+expires.AddMinutes(1).ToLocalTime().ToString("MM-dd HH:mm",CultureInfo.InvariantCulture)+
                        " 重新体检，届时这条记录将不再计入评分。");
                }
                return String.Join("\r\n",lines);
            }
            catch(Exception){return unavailable;}
        }
    }
}
