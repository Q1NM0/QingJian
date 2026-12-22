using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Xml;

namespace QingJian
{
    internal sealed class TaskSample
    {
        internal int Pid;
        internal string Name;
        internal long Start,Time,Memory;
        internal double? Cpu;
    }

    internal sealed class UsageSample
    {
        internal long Clock,Idle,Kernel,User;
        internal double? Cpu,Memory,Gpu;
        internal string MemoryDetail;
        internal readonly Dictionary<int,TaskSample> Processes=new Dictionary<int,TaskSample>();
    }

    internal static partial class MachineHealth
    {
        [StructLayout(LayoutKind.Sequential)] struct Memory
        {
            public uint Length,Load;
            public ulong Total,Available,TotalPage,AvailablePage,TotalVirtual,AvailableVirtual,Extended;
        }
        [DllImport("kernel32.dll")]
        static extern bool GlobalMemoryStatusEx(ref Memory memory);
        [DllImport("kernel32.dll")]
        static extern bool GetSystemTimes(out long idle,out long kernel,out long user);

        static string ReadMemory(out double? load)
        {
            var m=new Memory {Length=(uint)Marshal.SizeOf(typeof(Memory))};
            load=null;
            if(!GlobalMemoryStatusEx(ref m) || m.Total==0 || m.Total>Int64.MaxValue || m.Available>m.Total)return Missing;
            load=(m.Total-m.Available)*100.0/m.Total;
            return Format.Size((long)(m.Total-m.Available))+" / "+Format.Size((long)m.Total);
        }
        internal static double? Processor(UsageSample a,UsageSample b)
        {
            if(a==null || a.Kernel<=0 || b.Kernel<a.Kernel || b.User<a.User || b.Idle<a.Idle)return null;
            long total=(b.Kernel-a.Kernel)+(b.User-a.User),idle=b.Idle-a.Idle;
            // Kernel time includes idle time.
            return total>0 && total>=idle ? (double?)(100.0*(total-idle)/total) : null;
        }
        internal static double? BusiestEngine(IEnumerable<MachineRow> engines)
        {
            var totals=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
            foreach(var row in engines)
            {
                string name=row.Value("Name");
                int offset=name.IndexOf("luid_",StringComparison.OrdinalIgnoreCase);
                long? value=row.Number("UtilizationPercentage");
                if(offset<0 || !value.HasValue || value<0 || value>100)continue;
                string engine=name.Substring(offset);
                long n;
                totals.TryGetValue(engine,out n);
                totals[engine]=n+value.Value;
            }
            return totals.Count==0?null:(double?)Math.Min(100,totals.Values.Max());
        }
        internal static double? TaskLoad(TaskSample previous,TaskSample current,double interval,int processors)
        {
            if(previous.Start<=0 || current.Start!=previous.Start || current.Time<previous.Time || previous.Pid!=current.Pid ||
                interval<=0 || processors<=0)return null;
            return Math.Min(100,100.0*(current.Time-previous.Time)/TimeSpan.TicksPerSecond/interval/processors);
        }
        internal static UsageSample Sample(UsageSample previous,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var now=new UsageSample { Clock=Stopwatch.GetTimestamp() };
            if(GetSystemTimes(out now.Idle,out now.Kernel,out now.User))now.Cpu=Processor(previous,now);
            now.MemoryDetail=ReadMemory(out now.Memory);
            double delta=previous==null?0:(now.Clock-previous.Clock)/(double)Stopwatch.Frequency;
            Process[] processes=Process.GetProcesses();
            try
            {
                foreach(var process in processes)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if(process.Id==0)continue;
                        var current=new TaskSample {Pid=process.Id,Name=process.ProcessName,Memory=process.WorkingSet64};
                        now.Processes[current.Pid]=current;
                        current.Time=process.TotalProcessorTime.Ticks;
                        current.Start=process.StartTime.ToUniversalTime().Ticks;
                        TaskSample prior;
                        if(previous!=null && previous.Processes.TryGetValue(current.Pid,out prior))
                            current.Cpu=TaskLoad(prior,current,delta,Environment.ProcessorCount);
                    }
                    catch(Exception){} // A protected process can still provide its working set.
                }
            }
            finally{foreach(var p in processes)p.Dispose();}
            now.Gpu=BusiestEngine(TryRead("Name,UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine",token));
            return now;
        }

        internal static List<MachineItem> Startup(CancellationToken token)
        {
            var items=new List<MachineItem>();
            try
            {
                // Never retrieve command lines or run anything found here.
                var rows=Read("Name,Location FROM Win32_StartupCommand",token);
                foreach(var group in rows.OrderBy(r=>r.Value("Name")).GroupBy(r=>Text(r.Value("Name")),StringComparer.CurrentCultureIgnoreCase))
                {
                    string sources=String.Join("、",group.Select(r=>Location(r.Value("Location"))).Distinct());
                    items.Add(new MachineItem("登录启动项",group.Key,Join(sources,group.Count()>1?"共 "+group.Count()+" 条登记":"")));
                }
                if(items.Count==0)items.Add(new MachineItem("登录启动项","没有返回启动项","请在 Windows 启动应用中核对。"));
                else items.Insert(0,new MachineItem("启动概况",rows.Count+" 条登记",
                    "合并后 "+items.Count+" 个名称\n"+String.Join("  ·  ",rows.GroupBy(r=>Location(r.Value("Location")))
                        .Select(g=>g.Key+" "+g.Count()+" 条"))+"\n可在任务管理器的「启动应用」中查看启用状态及启动影响。"));
            }
            catch(OperationCanceledException){throw;}
            catch(Exception){items.Add(new MachineItem("登录启动项","未能读取启动项","权限或系统服务受限，请在 Windows 启动应用中核对。"));}
            return items;
        }
        internal static string Location(string s)
        {
            if(s.IndexOf("startup",StringComparison.OrdinalIgnoreCase)>=0)return "启动文件夹";
            if(s.StartsWith("HKLM",StringComparison.OrdinalIgnoreCase) || s.StartsWith("HKEY_LOCAL_MACHINE",StringComparison.OrdinalIgnoreCase))return "计算机注册表";
            if(s.StartsWith("HK",StringComparison.OrdinalIgnoreCase))return "用户注册表";
            return "系统登记";
        }
        internal static Dictionary<string,long> BootValues(string xml)
        {
            var doc=new XmlDocument {XmlResolver=null};
            using(var source=new System.IO.StringReader(xml))
            using(var reader=XmlReader.Create(source,new XmlReaderSettings {DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null}))
                doc.Load(reader);
            var values=new Dictionary<string,long>();
            foreach(XmlElement node in doc.GetElementsByTagName("Data"))
            {
                long n;
                if(Int64.TryParse(node.InnerText,NumberStyles.None,CultureInfo.InvariantCulture,out n))
                    values[node.GetAttribute("Name")]=n;
            }
            return values;
        }
        static string Seconds(Dictionary<string,long> values,string key)
        {
            long ms;
            return values.TryGetValue(key,out ms)?(ms/1000.0).ToString("0.0")+" 秒":Missing;
        }
        static string Stamp(EventRecord r)
        {
            return r.TimeCreated.HasValue?r.TimeCreated.Value.ToString("MM-dd HH:mm"):"时间未取得";
        }
        static void ReadBoot(List<MachineItem> list,CancellationToken token)
        {
            const string label="最近启动记录";
            var query=new EventLogQuery("Microsoft-Windows-Diagnostics-Performance/Operational",PathType.LogName,"*[System[EventID=100]]"){ReverseDirection=true};
            try
            {
                using(var events=new EventLogReader(query))
                {
                    for(int i=0;i<5;i++)
                    {
                        token.ThrowIfCancellationRequested();
                        using(var record=events.ReadEvent(TimeSpan.FromSeconds(2)))
                        {
                            if(record==null)break;
                            var b=BootValues(record.ToXml());
                            if(!b.ContainsKey("BootTime"))continue;
                            list.Add(new MachineItem(label,Stamp(record),Join("总计 "+Seconds(b,"BootTime"),"主阶段 "+Seconds(b,"MainPathBootTime"),
                                "桌面就绪后 "+Seconds(b,"BootPostBootTime"))));
                        }
                    }
                }
            }
            catch(OperationCanceledException){throw;}
            catch(Exception){}
            if(!list.Any(x=>x.Group==label))
            {
                list.Add(new MachineItem(label,"完整开机耗时未取得","Windows 未提供可读的启动性能记录。若能读取系统日志，仅显示部分阶段耗时。"));
                BootMilestones(list,token);
            }
            list.AddRange(BootDelays(token));
        }
        internal const int RecentLimit=200;
        sealed class Issues
        {
            internal bool Available;
            internal int Count,Critical,PowerEvents;
            internal DateTime? LastEventUtc;
            internal bool MissingTime;
            internal readonly Dictionary<string,int> Groups=new Dictionary<string,int>();
            internal string Amount
            {
                get{return !Available?"无法读取":Count+(Count>=RecentLimit?" 条以上":" 条")+"，其中关键事件 "+Critical+" 条";}
            }
        }

        static Issues ReadIssues(string log,CancellationToken token,DateTime? checkTime=null)
        {
            var result=new Issues();
            var end=(checkTime??DateTime.UtcNow).ToUniversalTime();
            string filter=HealthEvents.WindowFilter(end.AddHours(-24),end);
            try
            {
                var q=new EventLogQuery(log,PathType.LogName,filter){ReverseDirection=true};
                using(var events=new EventLogReader(q))
                {
                    while(result.Count<RecentLimit)
                    {
                        token.ThrowIfCancellationRequested();
                        using(var record=events.ReadEvent(TimeSpan.FromSeconds(2)))
                        {
                            if(record==null)break;
                            result.Count++;
                            if(record.Level==1)
                            {
                                result.Critical++;
                                if(!record.TimeCreated.HasValue){result.MissingTime=true;result.LastEventUtc=null;}
                                else if(!result.MissingTime)
                                {
                                    var stamp=record.TimeCreated.Value.ToUniversalTime();
                                    if(!result.LastEventUtc.HasValue || stamp>result.LastEventUtc.Value)result.LastEventUtc=stamp;
                                }
                                if(record.Id==41 && String.Equals(record.ProviderName,"Microsoft-Windows-Kernel-Power",StringComparison.OrdinalIgnoreCase))
                                    result.PowerEvents++;
                            }
                            string name=Text(record.ProviderName)+"  ·  ID "+record.Id;
                            int n;
                            result.Groups.TryGetValue(name,out n);
                            result.Groups[name]=n+1;
                        }
                    }
                }
                result.Available=true;
            }
            catch(OperationCanceledException){throw;}
            catch(Exception){}
            return result;
        }
        internal static List<MachineItem> Diagnostics(CancellationToken token)
        {
            var list=new List<MachineItem>();
            ReadBoot(list,token);
            foreach(string log in new[]{"System","Application"})
            {
                string group=log=="System"?"系统日志":"应用程序日志";
                var issues=ReadIssues(log,token);
                list.Add(new MachineItem(group,"关键和错误事件",issues.Amount));
                if(issues.Available)
                    foreach(var pair in issues.Groups.OrderByDescending(x=>x.Value).Take(6))
                        list.Add(new MachineItem(group,pair.Value+" 次",pair.Key));
            }
            return list;
        }
        // Called from the background health check. Avoid full WMI enumeration.
        internal static string Summary()
        {
            double? load;
            var memory=ReadMemory(out load);
            var system=ReadIssues("System",CancellationToken.None);
            return "物理内存已用 "+memory+"  ·  近 24 小时系统错误和关键事件 "+system.Amount;
        }
    }
}
