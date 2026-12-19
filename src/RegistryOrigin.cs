using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Threading;

namespace QingJian
{
    // Describes a recorded action only. Never grants permission to select or delete.
    internal sealed class RegistryOrigin
    {
        internal string Level,Description,Image;
        internal sealed class Entry
        {
            internal DateTime TimeUtc;
            internal string Target,Image,Action,Created;
        }
        static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
        const string Sysmon="Microsoft-Windows-Sysmon",Security="Microsoft-Windows-Security-Auditing";

        internal static Dictionary<string,RegistryOrigin> Read(IDictionary<string,DateTime> since,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(since.Count==0)return new Dictionary<string,RegistryOrigin>(Same);
            string sid=null;
            try{using(var me=WindowsIdentity.GetCurrent())sid=me.User.Value;}
            catch(Exception){} // Without a SID, never associate HKEY_USERS with HKCU.
            return Read(since,token,sid,DateTime.UtcNow,Events);
        }
        internal static string WindowFilter(bool audit,DateTime from,DateTime until)
        {
            return String.Format(CultureInfo.InvariantCulture,
                "*[System[Provider[@Name='{0}'] and EventID={1} and TimeCreated[@SystemTime >= '{2:o}' and @SystemTime <= '{3:o}']]]",
                audit?Security:Sysmon,audit?4657:12,from,until);
        }
        static IEnumerable<Entry> Events(bool audit,DateTime from,DateTime until)
        {
            // Extract only named fields. Do not render message/XML, registry values or command lines.
            var names=audit?new[]{"ObjectName","ProcessName"}:new[]{"TargetObject","Image","EventType","UtcTime"};
            var paths=Array.ConvertAll(names,name=>"Event/EventData/Data[@Name='"+name+"']");
            var query=new EventLogQuery(audit?"Security":Sysmon+"/Operational",PathType.LogName,
                WindowFilter(audit,from,until)){ReverseDirection=true};
            using(var fields=new EventLogPropertySelector(paths))
            using(var reader=new EventLogReader(query){BatchSize=32})
            {
                while(true)
                {
                    using(var row=(EventLogRecord)reader.ReadEvent(TimeSpan.FromMilliseconds(180)))
                    {
                        if(row==null)yield break;
                        if(row.Id!=(audit?4657:12) || !Same.Equals(row.ProviderName,audit?Security:Sysmon) ||
                            !row.TimeCreated.HasValue)throw new InvalidDataException();
                        var values=row.GetPropertyValues(fields);
                        yield return new Entry{TimeUtc=row.TimeCreated.Value.ToUniversalTime(),
                            Target=values[0] as string,Image=values[1] as string,
                            Action=audit?"4657":values[2] as string,Created=audit?null:values[3] as string};
                    }
                }
            }
        }

        static string PathFor(string target,string sid,bool audit)
        {
            if(String.IsNullOrEmpty(target) || target.Length>2304)return null;
            if(audit)
            {
                const string local=@"\REGISTRY\MACHINE\";
                if(target.StartsWith(local,StringComparison.OrdinalIgnoreCase))
                    return @"HKLM\"+target.Substring(local.Length);
                var prefix=@"\REGISTRY\USER\"+sid+@"\";
                return !String.IsNullOrEmpty(sid) && target.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)?
                    @"HKCU\"+target.Substring(prefix.Length):null;
            }
            if(target.StartsWith(@"HKLM\",StringComparison.OrdinalIgnoreCase))return target;
            const string machine=@"HKEY_LOCAL_MACHINE\";
            if(target.StartsWith(machine,StringComparison.OrdinalIgnoreCase))
                return @"HKLM\"+target.Substring(machine.Length);
            // HKCU alone has no account information in a system-wide log.
            if(!String.IsNullOrEmpty(sid))
                foreach(var prefix in new[]{@"HKU\"+sid+@"\",@"HKEY_USERS\"+sid+@"\"})
                    if(target.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                        return @"HKCU\"+target.Substring(prefix.Length);
            return null;
        }
        internal static bool SafeImage(string image)
        {
            if(String.IsNullOrEmpty(image) || image.Length<8 || image.Length>1024 ||
                !Char.IsLetter(image[0]) || image[0]>127 || image[1]!=':' || image[2]!='\\' ||
                !image.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))return false;
            foreach(char c in image)
                if(Char.IsControl(c) || Char.GetUnicodeCategory(c)==UnicodeCategory.Format ||
                    c=='\u2028' || c=='\u2029')return false;
            foreach(string part in image.Substring(3).Split('\\'))
                if(part.Length==0 || part.EndsWith(".") || part.Trim()!=part ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars())>=0)return false;
            return true;
        }
        static string Describe(DateTime utc,string image)
        {
            return utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture)+"\n"+image+
                "\n日志记录的是进程，宿主程序背后的服务或脚本仍需核对。";
        }
        static RegistryOrigin Evidence(Entry row,DateTime start,DateTime until,bool audit)
        {
            if(!SafeImage(row.Image))return null;
            if(audit)
                return row.Action=="4657"?new RegistryOrigin{Level="疑似关联",Image=row.Image,
                    Description="安全事件 4657  该进程修改过此项中的值，无法证明它创建了该项。\n"+
                        Describe(row.TimeUtc,row.Image)}:null;
            // Sysmon's UtcTime is the actual operation time. Event publication can lag.
            DateTime time;
            if(row.Action!="CreateKey" || !DateTime.TryParseExact(row.Created,"yyyy-MM-dd HH:mm:ss.fff",
                CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out time) ||
                time.Ticks/TimeSpan.TicksPerSecond<=start.Ticks/TimeSpan.TicksPerSecond ||
                time>until || time>row.TimeUtc.AddSeconds(1))return null;
            return new RegistryOrigin{Level="已确认",Image=row.Image,Description="Sysmon 12    "+Path.GetFileName(row.Image)+" 创建了此项\n"+Describe(time,row.Image)};
        }

        internal static Dictionary<string,RegistryOrigin> Read(IDictionary<string,DateTime> since,CancellationToken token,
            string sid,DateTime until,Func<bool,DateTime,DateTime,IEnumerable<Entry>> read)
        {
            token.ThrowIfCancellationRequested();
            var clock=Stopwatch.StartNew();
            var result=new Dictionary<string,RegistryOrigin>(Same);
            var cutoff=new Dictionary<string,DateTime>(Same);
            DateTime from=until,earliest=until.AddDays(-7);
            foreach(var pair in since)
            {
                token.ThrowIfCancellationRequested();
                result[pair.Key]=new RegistryOrigin{Level="无法确定",Description="删除时间不明确，未查询历史日志。"};
                if(pair.Value==DateTime.MinValue ||
                    (pair.Value.Kind!=DateTimeKind.Utc && (TimeZoneInfo.Local.IsAmbiguousTime(pair.Value) ||
                        TimeZoneInfo.Local.IsInvalidTime(pair.Value))))continue;
                DateTime start=pair.Value.ToUniversalTime();
                if(start>=until)continue;
                if(start<earliest)start=earliest;
                cutoff[pair.Key]=start;
                if(start<from)from=start;
            }
            if(cutoff.Count==0)return result;
            var reasons=new List<string>();
            int missing=cutoff.Count;
            foreach(bool audit in new[]{false,true})
            {
                token.ThrowIfCancellationRequested();
                if(missing==0 || clock.ElapsedMilliseconds>=1500)break;
                string channel=audit?"安全日志":"Sysmon";
                int remaining=audit?512:2048;
                try
                {
                    // Read newest first. A later deletion or missing image must not let
                    // an older, unrelated creator take the credit for this occurrence.
                    var seen=new HashSet<string>(Same);
                    foreach(var row in read(audit,from,until))
                    {
                        token.ThrowIfCancellationRequested();
                        if(clock.ElapsedMilliseconds>=1500)break;
                        var path=PathFor(row.Target,sid,audit);
                        DateTime start;
                        if(path!=null && cutoff.TryGetValue(path,out start) && result[path].Level=="无法确定" &&
                            row.TimeUtc.Ticks/TimeSpan.TicksPerSecond>start.Ticks/TimeSpan.TicksPerSecond &&
                            row.TimeUtc<=until && seen.Add(path))
                        {
                            var origin=Evidence(row,start,until,audit);
                            if(origin!=null){result[path]=origin;if(--missing==0)break;}
                            // Do not attach earlier security-log writes to a replacement key.
                            else if(!audit)cutoff[path]=row.TimeUtc;
                        }
                        if(--remaining==0){reasons.Add(channel+"已达读取上限。");break;}
                    }
                }
                catch(OperationCanceledException){throw;}
                catch(EventLogNotFoundException){reasons.Add(audit?"未找到安全日志。":"未找到 Sysmon 日志。");}
                catch(UnauthorizedAccessException){reasons.Add(channel+"读取权限不足。");}
                catch(System.Security.SecurityException){reasons.Add(channel+"读取权限不足。");}
                catch(Exception){reasons.Add(channel+"无法读取。");}
            }
            token.ThrowIfCancellationRequested();
            if(clock.ElapsedMilliseconds>=1500)reasons.Add("已达查询时间上限。");
            var unknown="最近 7 天内未查到能确认此次重建的记录。"+String.Join("",reasons);
            foreach(var path in cutoff.Keys)
                if(result[path].Level=="无法确定")result[path].Description=unknown;
            return result;
        }
    }
}
