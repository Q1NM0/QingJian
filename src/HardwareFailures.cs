using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace QingJian
{
    internal sealed class FailureRecord
    {
        internal DateTime Utc;
        internal DateTime? ShutdownUtc;
        internal int Id;
        internal string Detail,Code;
        internal bool Configuration;
        internal bool Incident {get{return Id==41 || Id==6008 || Id==1001;}}
        internal static FailureRecord From(string source,int id,DateTime utc,string xml)
        {
            if(utc.Kind!=DateTimeKind.Utc)return null;
            string label=MachineHealth.EventKind(source,id);
            string code="";
            if(id==41 || id==1001)code=MachineHealth.StopCode(xml,id);
            if(source=="Microsoft-Windows-Kernel-PnP" && (id==400 || id==411 || id==219))
            {
                var fields=DiagnosticFields.Read(xml,"DriverName","DriverProvider","DriverVersion","ServiceName","FailureName");
                if(id==400)
                {
                    string inf=DiagnosticFields.Label(fields,"DriverName");
                    string version=DiagnosticFields.Label(fields,"DriverVersion");
                    if(inf=="" || version=="")return null;
                    label=MachineHealth.Join("设备配置记录",DiagnosticFields.Label(fields,"DriverProvider"),inf,version);
                }
                else if(id==411)label=MachineHealth.Join("设备启动异常",DiagnosticFields.Label(fields,"ServiceName"),
                    DiagnosticFields.Label(fields,"DriverName"));
                // 219's DriverName is the device instance ID. Only use the failed service's short name.
                else
                {
                    string name;
                    if(fields.TryGetValue("FailureName",out name) && name.StartsWith(@"\Driver\",StringComparison.OrdinalIgnoreCase))
                        fields["FailureName"]=name.Substring(8);
                    label=MachineHealth.Join("驱动加载警告",DiagnosticFields.Label(fields,"FailureName"));
                }
            }
            else if(id==4101 && source=="Display")label="显示驱动曾无响应";
            else if((id==7 || id==51 || id==153) && String.Equals(source,"disk",StringComparison.OrdinalIgnoreCase))label="磁盘读写异常或重试";
            else if(id==129 && (source=="stornvme" || source=="storahci" || source=="iaStorAC"))label="存储设备重置";
            if(label=="")return null;
            return new FailureRecord{Utc=utc,Id=id,Detail=label,Code=code,Configuration=id==400};
        }
    }

    internal static class FailureReview
    {
        // 6008 may carry matching local and UTC SYSTEMTIME entries. This data is optional.
        // If the format, day of week, local conversion or chronology does not agree, use only
        // the log timestamp and do not claim to know the shutdown time.
        static DateTime? Time(byte[] bytes,int at,DateTimeKind kind)
        {
            Func<int,int> value=i=>BitConverter.ToUInt16(bytes,at+2*i);
            try{
                var stamp=new DateTime(value(0),value(1),value(3),value(4),value(5),value(6),value(7),kind);
                if((int)stamp.DayOfWeek==value(2))return stamp;
            }catch(ArgumentOutOfRangeException){}
            return null;
        }
        internal static DateTime? Shutdown(byte[] bytes,DateTime reported)
        {
            if(bytes==null || bytes.Length!=64 || reported.Kind!=DateTimeKind.Utc)return null;
            DateTime? local=Time(bytes,0,DateTimeKind.Unspecified),utc=Time(bytes,16,DateTimeKind.Utc);
            if(!local.HasValue || !utc.HasValue || utc>reported || reported-utc.Value>TimeSpan.FromDays(30) ||
                utc.Value.ToLocalTime().Ticks!=local.Value.Ticks)return null;
            return utc;
        }

        static string Advice(string code)
        {
            switch(code)
            {
                case "0x0000009F":return "驱动电源状态异常。核对休眠、唤醒和外设驱动的近期变动。";
                case "0x00000116":return "显示超时恢复失败。核对显卡驱动版本、近期更新和散热。";
                case "0x00000124":return "硬件报告严重错误。请先备份重要文件，再查看附近的 WHEA 记录和硬件诊断。";
                case "0x000000D1":return "内核驱动访问内存异常。请对照近期驱动变动并保留转储供进一步分析。";
                case "0x0000001A":return "内存管理异常。保存工作后可运行 Windows 内存诊断，并核对近期驱动变动。";
                case "":return "未读到停止代码，无法确定是否蓝屏。若反复发生，请核对供电、死机记录和散热。";
                default:return "请用此停止代码核对可靠性历史和近期变更。需要确定模块时应进一步分析转储。";
            }
        }

        static string Local(DateTime time){return time.ToLocalTime().ToString("MM-dd HH:mm:ss",CultureInfo.InvariantCulture);}
        static string Clue(FailureRecord item)
        {
            return Local(item.Utc)+"    "+item.Detail+"    ID "+item.Id;
        }
        internal static List<MachineItem> Analyze(IEnumerable<FailureRecord> input)
        {
            var rows=input.Where(x=>x!=null).OrderByDescending(x=>x.Utc).ToList();
            var incidents=rows.Where(x=>x.Id==41).Select(x=>new List<FailureRecord>{x}).ToList();
            foreach(var item in rows.Where(r=>r.Id==6008 || r.Id==1001))
            {
                // Do not quietly merge two restarts, or combine two different stop codes.
                var near=incidents.Where(g=>!g.Any(x=>x.Id==item.Id) &&
                    (g[0].Utc-item.Utc).Duration()<=TimeSpan.FromMinutes(5) &&
                    (item.Code=="" || !g.Any(x=>x.Code!="" && x.Code!=item.Code)))
                    .OrderBy(g=>(g[0].Utc-item.Utc).Duration()).FirstOrDefault();
                if(near==null)incidents.Add(new List<FailureRecord>{item});else near.Add(item);
            }
            var result=new List<MachineItem>();
            foreach(var group in incidents.OrderByDescending(g=>g[0].Utc).Take(5))
            {
                var stamp=group[0].Utc;
                var shutdown=group.Select(x=>x.ShutdownUtc).FirstOrDefault(t=>t.HasValue && t.Value<=stamp);
                var pivot=shutdown??stamp;
                var code=group.Select(x=>x.Code).FirstOrDefault(x=>x!="")??"";
                var sources=String.Join(" / ",group.Select(x=>x.Id));
                string title=code!="" || group.Any(x=>x.Id==1001)?"系统停止错误":"非正常关机";
                var lines=new List<string>{MachineHealth.Join(title,code,"ID "+sources),Advice(code)};
                if(shutdown.HasValue)lines.Add("异常关机时间线索    "+Local(shutdown.Value)+"（事件 6008）");
                else lines.Add("只取得记录时间，无法确定关机时刻。");
                var clues=rows.Where(x=>!x.Incident && !x.Configuration).ToArray();
                var before=clues.Where(x=>x.Utc<=pivot && pivot-x.Utc<=TimeSpan.FromMinutes(15)).Take(3);
                var after=clues.Where(x=>x.Utc>stamp && x.Utc-stamp<=TimeSpan.FromMinutes(5)).Reverse().Take(2);
                var configuration=rows.FirstOrDefault(x=>x.Configuration && x.Utc<=pivot && pivot-x.Utc<=TimeSpan.FromHours(24));
                int previous=lines.Count;
                foreach(var item in before)lines.Add("此前    "+Clue(item));
                foreach(var item in after)lines.Add("记录后    "+Clue(item));
                if(configuration!=null)lines.Add("前 24 小时    "+Clue(configuration));
                if(previous==lines.Count)lines.Add("所读日志范围内未找到附近的其他线索。");
                else lines.Add("时间接近无法证明因果。配置记录也可能来自设备重新接入。");
                result.Add(new MachineItem("关联排查    ·    按记录时间",Local(stamp),String.Join("\n",lines)));
            }
            return result;
        }

        internal static void Extra(List<FailureRecord> rows,List<MachineItem> list,CancellationToken token)
        {
            if(!rows.Any(r=>r.Incident))return;
            foreach(string log in new[]{"System","Microsoft-Windows-Kernel-PnP/Configuration"})
            {
                string ids=log=="System"?"EventID=219 or EventID=4101 or EventID=7 or EventID=51 or EventID=129 or EventID=153":
                    "EventID=400 or EventID=411";
                string caption=log=="System"?"设备异常日志":"设备配置日志";
                try
                {
                    int count=0;
                    var query=new EventLogQuery(log,PathType.LogName,"*[System[("+ids+") and TimeCreated[timediff(@SystemTime) <= 2592000000]]]"){ReverseDirection=true};
                    using(var reader=new EventLogReader(query))
                    {
                        while(count<400)
                        {
                            token.ThrowIfCancellationRequested();
                            using(var item=reader.ReadEvent(TimeSpan.FromSeconds(2)))
                            {
                                if(item==null)break;
                                count++;
                                if(!item.TimeCreated.HasValue)continue;
                                var clue=FailureRecord.From(item.ProviderName,item.Id,item.TimeCreated.Value.ToUniversalTime(),
                                    item.ProviderName=="Microsoft-Windows-Kernel-PnP"?item.ToXml():"");
                                if(clue!=null)rows.Add(clue);
                            }
                        }
                    }
                    if(count>=400)list.Add(new MachineItem("近 30 天",caption,"仅分析最近 400 条候选记录。"));
                }
                catch(OperationCanceledException){throw;}
                catch{list.Add(new MachineItem("近 30 天",caption,"部分记录无法读取，关联线索可能不完整。"));}
            }
            list.InsertRange(0,Analyze(rows));
        }
    }
}
