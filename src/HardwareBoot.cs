using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;

namespace QingJian
{
    // Parse only allow-listed fields. The raw XML may include paths, command lines and user IDs.
    internal static class DiagnosticFields
    {
        internal static Dictionary<string,string> Read(string xml,params string[] names)
        {
            var result=new Dictionary<string,string>();
            if(String.IsNullOrWhiteSpace(xml)||xml.Length>65536)return result;
            try
            {
                var doc=new XmlDocument{XmlResolver=null};
                using(var source=new StringReader(xml))
                using(var reader=XmlReader.Create(source,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=65536}))
                    doc.Load(reader);
                foreach(XmlElement data in doc.GetElementsByTagName("Data"))
                {
                    string key=data.GetAttribute("Name");
                    if(!names.Contains(key))continue;
                    if(result.ContainsKey(key)){result.Clear();break;}
                    result.Add(key,data.InnerText.Trim());
                }
            }
            catch(XmlException){result.Clear();}
            return result;
        }
        internal static string Label(Dictionary<string,string> source,string name)
        {
            string value;
            return source.TryGetValue(name,out value) && Regex.IsMatch(value,@"\A[\p{L}\p{Nd}_.()+ -]{1,72}\z")?value:"";
        }
    }
    internal sealed class BootDelay
    {
        internal DateTime Time;
        internal string Type,Name;
        internal int Milliseconds;
        internal static BootDelay Parse(int id,DateTime utc,string xml)
        {
            if(id<101 || id>103)return null;
            var fields=DiagnosticFields.Read(xml,"Name","DegradationTime");
            string value;int ms;
            var name=DiagnosticFields.Label(fields,"Name");
            if(name=="" || !fields.TryGetValue("DegradationTime",out value) ||
                !Int32.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out ms) || ms<=0)return null;
            return new BootDelay{Type=id==101?"应用":id==102?"驱动":"服务",Time=utc,Name=name,Milliseconds=ms};
        }
        internal static string Service(int id,string xml)
        {
            // Service Control Manager: 7009/7011 put timeout milliseconds in param1 and
            // the service name in param2. For 7022 the service name is the first field.
            if(id!=7009 && id!=7011 && id!=7022)return "";
            string field=id==7022?"param1":"param2";
            return DiagnosticFields.Label(DiagnosticFields.Read(xml,field),field);
        }
        internal static IEnumerable<MachineItem> Summary(IEnumerable<BootDelay> records)
        {
            foreach(var group in records.GroupBy(r=>r.Type+"|"+r.Name,StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g=>g.Max(x=>x.Milliseconds)).Take(8))
            {
                var latest=group.OrderByDescending(r=>r.Time).First();
                yield return new MachineItem("启动变慢线索",latest.Type+"   "+latest.Time.ToLocalTime().ToString("MM-dd HH:mm"),
                    latest.Name+"    ·    "+group.Count()+" 条    ·    最多额外耗时 "+group.Max(r=>r.Milliseconds).ToString("N0")+" ms\n"+
                    (latest.Type=="应用"?"可核对启动应用，按需关闭非必需自启。":latest.Type=="驱动"?"请在驱动检测中核对设备状态和版本。":"先核对所属软件和更新记录，不要直接停用服务。"));
            }
        }
    }

    internal static partial class MachineHealth
    {
        const string PerformanceLog="Microsoft-Windows-Diagnostics-Performance/Operational";
        static List<MachineItem> BootDelays(CancellationToken token)
        {
            var result=new List<BootDelay>();
            bool available=true;
            try
            {
                const string filter="*[System[(EventID=101 or EventID=102 or EventID=103) and TimeCreated[timediff(@SystemTime) <= 2592000000]]]";
                var query=new EventLogQuery(PerformanceLog,PathType.LogName,filter){ReverseDirection=true};
                using(var reader=new EventLogReader(query))
                {
                    for(int i=0;i<200;i++)
                    {
                        token.ThrowIfCancellationRequested();
                        using(var record=reader.ReadEvent(TimeSpan.FromSeconds(2)))
                        {
                            if(record==null)break;
                            if(!record.TimeCreated.HasValue || record.ProviderName!="Microsoft-Windows-Diagnostics-Performance")continue;
                            var entry=BootDelay.Parse(record.Id,record.TimeCreated.Value.ToUniversalTime(),record.ToXml());
                            if(entry!=null)result.Add(entry);
                        }
                    }
                }
            }
            catch(OperationCanceledException){throw;}
            catch{available=false;}
            var rows=BootDelay.Summary(result).ToList();
            if(!available || rows.Count==0)
                rows.Add(new MachineItem("启动变慢线索",available?"没有可用记录":"启动日志受限",available?
                    "近 30 天没有读到有效的降速记录。Windows 可能未记录所有项目。":
                    "当前权限或日志状态不允许完整读取。若有权限，可在事件查看器核对 Diagnostics-Performance 事件 101 至 103。"));
            return rows;
        }

        // On standard accounts Windows often denies Diagnostics-Performance. Fall back to a
        // different, explicitly labelled measurement, never to a fabricated total boot time.
        static void BootMilestones(List<MachineItem> list,CancellationToken token)
        {
            try
            {
                const string filter="*[System[(EventID=12 or EventID=6005 or EventID=7009 or EventID=7011 or EventID=7022) and TimeCreated[timediff(@SystemTime) <= 2592000000]]]";
                var query=new EventLogQuery("System",PathType.LogName,filter){ReverseDirection=true};
                DateTime? ready=null;
                int found=0;
                var timeouts=new List<KeyValuePair<DateTime,string>>();
                using(var reader=new EventLogReader(query))
                {
                    for(int i=0;i<250 && found<5;i++)
                    {
                        token.ThrowIfCancellationRequested();
                        using(var record=reader.ReadEvent(TimeSpan.FromSeconds(2)))
                        {
                            if(record==null)break;
                            if(!record.TimeCreated.HasValue)continue;
                            DateTime stamp=record.TimeCreated.Value.ToUniversalTime();
                            if(record.Id==6005 && record.ProviderName=="EventLog")ready=stamp;
                            if(record.ProviderName=="Service Control Manager" && (record.Id==7009 || record.Id==7011 || record.Id==7022))
                                timeouts.Add(new KeyValuePair<DateTime,string>(stamp,BootDelay.Service(record.Id,record.ToXml())));
                            if(record.Id!=12 || record.ProviderName!="Microsoft-Windows-Kernel-General")continue;
                            if(ready.HasValue && ready.Value>stamp && ready.Value<=stamp.AddMinutes(10))
                            {
                                var errors=timeouts.Where(x=>x.Key>=stamp && x.Key<=stamp.AddMinutes(3)).ToArray();
                                string services=String.Join("、",errors.Select(x=>x.Value).Where(x=>x!="")
                                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(3));
                                list.Add(new MachineItem("启动阶段参考",Stamp(record),"内核日志 → 事件日志服务   "+
                                    (ready.Value-stamp).TotalSeconds.ToString("0.0")+" 秒（仅此阶段）"+
                                    (errors.Length>0?"\n启动后 3 分钟内有 "+errors.Length+" 条服务超时或挂起记录"+
                                        (services==""?"":"，涉及 "+services)+"。请核对系统日志，无法据此确定启动延迟。":"")));
                                found++;
                            }
                            ready=null;timeouts.Clear();
                        }
                    }
                }
            }
            catch(OperationCanceledException){throw;}
            catch{}
        }
    }
}
