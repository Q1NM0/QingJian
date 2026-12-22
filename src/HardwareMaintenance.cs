using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;

namespace QingJian
{
    // The dashboard only asks for Windows health warnings. Do not guess a
    // disk's health from absent SMART data or a drive letter.
    internal static class HealthAlerts
    {
        internal static string DiskWarning()
        {
            try
            {
                var rows=MachineHealth.Read("DeviceId,HealthStatus FROM MSFT_PhysicalDisk WHERE HealthStatus=1 OR HealthStatus=2",
                    CancellationToken.None,@"root\Microsoft\Windows\Storage",64);
                return Summarize(rows);
            }
            catch {return "";}
        }

        internal static string Summarize(IEnumerable<MachineRow> rows)
        {
            int bad=rows.Count(x=>x.Number("HealthStatus")==2);
            int warn=rows.Count(x=>x.Number("HealthStatus")==1);
            if(bad+warn==0)return "";
            return MachineHealth.Join(bad>0?bad+" 块硬盘状态异常":"",warn>0?warn+" 块硬盘有警告":"")+
                "。请先备份重要数据，再查看「硬盘健康」。";
        }
    }

    internal static partial class MachineHealth
    {
        static string Metric(long? value)
        {
            return value>=0 && value<Int64.MaxValue?value.Value.ToString("N0"):Missing;
        }
        internal static string Reliability(MachineRow sensor)
        {
            var wear=sensor.Number("Wear");
            var read=sensor.Number("ReadErrorsUncorrected");
            var written=sensor.Number("WriteErrorsUncorrected");
            var temp=sensor.Number("Temperature");
            var limit=sensor.Number("TemperatureMax");
            string warning=Join(wear==100?"已达到设备报告的预计磨损上限":"",
                (read>0 && read<Int64.MaxValue)||(written>0 && written<Int64.MaxValue)?"有未纠正错误记录，请先备份再核对厂家诊断":"",
                temp>0 && temp<255 && limit>0 && limit<255 && temp>limit?"当前温度超过设备报告的上限，请核对散热":"");
            return Sensor(sensor)+"\n"+Join(wear>=0 && wear<=100?"磨损指标 "+wear+"%":"磨损指标未取得",
                "未纠正读错误 "+Metric(read),"写错误 "+Metric(written))+(warning==""?"":"\n"+warning);
        }
        internal static List<MachineItem> DiskHealth(CancellationToken token)
        {
            var result=new List<MachineItem>();
            var disks=TryRead("ObjectId,DeviceId,FriendlyName,Model,Size,MediaType,HealthStatus FROM MSFT_PhysicalDisk",token,Storage);
            if(disks.Count==0)
            {
                foreach(var row in TryRead("Index,Model,Size,Status FROM Win32_DiskDrive",token))
                    result.Add(new MachineItem("设备信息","磁盘 "+row.Value("Index"),
                        Join(row.Value("Model"),Size(row.Number("Size")),"设备状态 "+Text(row.Value("Status")))));
                result.Insert(0,new MachineItem("健康状态","详细指标未取得","系统未提供可读的物理磁盘健康数据，不能据此判断硬盘正常。"));
                AddEndurance(result,token);
                return result;
            }
            var warning=HealthAlerts.Summarize(disks);
            int known=disks.Count(x=>x.Number("HealthStatus")==0);
            result.Add(new MachineItem("健康状态","物理磁盘共 "+disks.Count+" 块",warning!=""?warning:
                known==disks.Count?"Windows 当前未报告状态异常，请定期备份。":"部分状态未知，未读到明确警告。"));
            var counters=TryRead("DeviceId,Temperature,TemperatureMax,PowerOnHours,Wear,ReadErrorsUncorrected,WriteErrorsUncorrected FROM MSFT_StorageReliabilityCounter",token,Storage);
            foreach(var disk in disks.OrderByDescending(x=>x.Number("HealthStatus")==2).ThenByDescending(x=>x.Number("HealthStatus")==1))
            {
                token.ThrowIfCancellationRequested();
                string id=disk.Value("DeviceId");
                var matches=counters.Where(x=>id!="" && x.Value("DeviceId")==id).ToList();
                if(matches.Count==1 && disks.Count(d=>d.Value("DeviceId")==id)==1)
                    foreach(var pair in matches[0])if(!disk.ContainsKey(pair.Key))disk[pair.Key]=pair.Value;
                result.Add(new MachineItem("硬盘详情","磁盘 "+Text(id),Join(RowName(disk,"FriendlyName","Model"),DiskType(disk.Number("MediaType")),
                    Size(disk.Number("Size")),DiskState(disk.Number("HealthStatus")))+"\n"+Reliability(disk)+
                    (disk.Number("MediaType")==4?"\n"+NvmeHealth.Estimate(disk.Number("Wear")):"")));
            }
            AddEndurance(result,token);
            return result;
        }

        internal static string BatteryWear(long? design,long? full)
        {
            string text=Battery(design,full);
            if(!(design>0 && full>0 && design<UInt32.MaxValue && full<UInt32.MaxValue) || (double)full.Value/design.Value>1.5)return text;
            if(full>design)return "满充高于标称值，暂不估算损耗。\n"+text;
            return "估算容量损耗 "+(100.0*(design.Value-full.Value)/design.Value).ToString("0.#")+"%\n"+text;
        }
        internal static List<MachineItem> BatteryDetails(CancellationToken token)
        {
            var design=TryRead("InstanceName,DesignedCapacity FROM BatteryStaticData",token,Wmi);
            var full=TryRead("InstanceName,FullChargedCapacity FROM BatteryFullChargedCapacity",token,Wmi);
            var cycles=TryRead("InstanceName,CycleCount FROM BatteryCycleCount",token,Wmi);
            var result=new List<MachineItem>();
            for(int i=0;i<design.Count;i++)
            {
                string key=design[i].Value("InstanceName");
                bool unique=key!="" && design.Count(r=>String.Equals(r.Value("InstanceName"),key,StringComparison.OrdinalIgnoreCase))==1;
                Func<MachineRow,bool> same=r=>unique && String.Equals(r.Value("InstanceName"),key,StringComparison.OrdinalIgnoreCase);
                var charge=full.Where(same).ToList();
                var count=cycles.Where(same).ToList();
                string message=BatteryWear(design[i].Number("DesignedCapacity"),charge.Count==1?charge[0].Number("FullChargedCapacity"):null);
                long? n=count.Count==1?count[0].Number("CycleCount"):null;
                result.Add(new MachineItem("容量估算","电池 "+(i+1),message+"\n循环次数 "+(n>0 && n<UInt32.MaxValue?Metric(n):Missing)));
            }
            var basic=TryRead("Name,EstimatedChargeRemaining,DesignCapacity,FullChargeCapacity FROM Win32_Battery",token);
            foreach(var item in basic)
            {
                var level=item.Number("EstimatedChargeRemaining");
                string summary=level>=0 && level<=100?"当前电量 "+level+"%":"当前电量未取得";
                if(design.Count==0)summary+="\n"+BatteryWear(item.Number("DesignCapacity"),item.Number("FullChargeCapacity"));
                result.Add(new MachineItem("Windows 电源信息",Text(item.Value("Name")),summary));
            }
            if(result.Count==0)result.Add(new MachineItem("电池信息","未取得容量","台式机可能没有电池，部分设备也不提供容量读数。"));
            return result;
        }

        // Only extract the stop code. Do not show dump paths, report IDs,
        // user names, driver command lines or unrestricted event descriptions.
        internal static string StopCode(string xml,int eventId)
        {
            if(String.IsNullOrEmpty(xml) || xml.Length>65536)return "";
            try
            {
                var doc=new XmlDocument{XmlResolver=null};
                using(var reader=XmlReader.Create(new StringReader(xml),new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null}))
                    doc.Load(reader);
                foreach(XmlElement node in doc.GetElementsByTagName("Data"))
                {
                    uint code;
                    if(eventId==41 && node.GetAttribute("Name")=="BugcheckCode" &&
                        UInt32.TryParse(node.InnerText,NumberStyles.None,CultureInfo.InvariantCulture,out code) && code>0)
                        return "0x"+code.ToString("X8");
                    if(eventId!=1001 || (node.GetAttribute("Name")!="" && node.GetAttribute("Name")!="param1"))continue;
                    var match=Regex.Match(node.InnerText,@"^\s*0x([A-Fa-f0-9]{1,8})(?:\s|\(|$)");
                    if(match.Success && UInt32.TryParse(match.Groups[1].Value,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out code) && code>0)
                        return "0x"+code.ToString("X8");
                }
            }
            catch(XmlException){}
            return "";
        }
        internal static string EventKind(string provider,int id)
        {
            if(id==1001 && (provider=="Microsoft-Windows-WER-SystemErrorReporting" || provider=="BugCheck"))return "系统停止错误";
            if(id==41 && provider=="Microsoft-Windows-Kernel-Power")return "异常重启";
            if(id==6008 && provider=="EventLog")return "非正常关机";
            if(provider=="Microsoft-Windows-WHEA-Logger" && (id==18 || id==19 || id==17))return "硬件错误记录";
            if(id==1000 && provider=="Application Error")return "应用崩溃";
            if(id==1002 && provider=="Application Hang")return "应用无响应";
            return "";
        }

        internal static List<MachineItem> CrashHistory(CancellationToken token)
        {
            var list=new List<MachineItem>();
            var codes=new List<string>();
            var evidence=new List<FailureRecord>();
            foreach(string log in new[]{"System","Application"})
            {
                string ids=log=="System"?"EventID=41 or EventID=6008 or EventID=1001 or EventID=18 or EventID=19 or EventID=17":"EventID=1000 or EventID=1002";
                string group=log=="System"?"系统日志":"应用日志";
                var counts=new Dictionary<string,int>();
                int visited=0,shown=0;
                try
                {
                    var q=new EventLogQuery(log,PathType.LogName,"*[System[("+ids+") and TimeCreated[timediff(@SystemTime) <= 2592000000]]]"){ReverseDirection=true};
                    using(var reader=new EventLogReader(q))
                    {
                        while(visited<400)
                        {
                            token.ThrowIfCancellationRequested();
                            using(var ev=reader.ReadEvent(TimeSpan.FromSeconds(2)))
                            {
                                if(ev==null)break;
                                visited++;
                                string label=EventKind(ev.ProviderName,ev.Id);
                                if(label=="")continue;
                                string xml=(ev.Id==1001 || ev.Id==41)?ev.ToXml():"";
                                string code=xml==""?"":StopCode(xml,ev.Id);
                                if(ev.TimeCreated.HasValue)
                                {
                                    var r=FailureRecord.From(ev.ProviderName,ev.Id,ev.TimeCreated.Value.ToUniversalTime(),xml);
                                    if(r!=null)
                                    {
                                        if(ev.Id==6008)
                                        {
                                            var binary=ev.Properties.Select(p=>p.Value as byte[]).FirstOrDefault(b=>b!=null);
                                            r.ShutdownUtc=FailureReview.Shutdown(binary,r.Utc);
                                        }
                                        evidence.Add(r);
                                    }
                                }
                                if(code!="")codes.Add(code);
                                int count;
                                counts.TryGetValue(label,out count);counts[label]=count+1;
                                if(shown++<25)list.Add(new MachineItem(group,Stamp(ev),Join(label,ev.ProviderName,"ID "+ev.Id,code)));
                            }
                        }
                    }
                    list.Insert(0,new MachineItem("近 30 天",group,counts.Count==0?"没有读到匹配的事件。":
                        Join(String.Join("，",counts.Select(x=>x.Key+" "+x.Value+" 条")),visited==400?"仅分析最近 400 条候选事件":"")));
                }
                catch(OperationCanceledException){throw;}
                catch{list.Insert(0,new MachineItem("近 30 天",group,"日志不完整，可能没有读取权限。"));}
            }
            list.Insert(0,new MachineItem("近 30 天","停止代码",codes.Count==0?"没有提取到停止代码。异常关机也可能由断电或卡死引起。":
                String.Join("、",codes.GroupBy(x=>x).OrderByDescending(g=>g.Count()).Take(5).Select(g=>g.Key+" × "+g.Count()))+
                "\n请按发生时间在可靠性历史中对照近期驱动或应用变更。"));
            FailureReview.Extra(evidence,list,token);
            return list;
        }

        internal static List<MachineItem> RestorePoints(CancellationToken token)
        {
            try
            {
                var rows=Read("SequenceNumber,CreationTime,Description FROM SystemRestore",token,@"root\default");
                var list=new List<MachineItem>();
                foreach(var point in rows.OrderByDescending(p=>p.Number("SequenceNumber")).Take(40))
                {
                    string stamp=Missing;
                    try{stamp=ManagementDateTimeConverter.ToDateTime(point.Value("CreationTime")).ToString("yyyy-MM-dd HH:mm");}
                    catch{}
                    list.Add(new MachineItem("最近的还原点",stamp,Join("#"+point.Value("SequenceNumber"),Text(AppSnapshot.Clean(point.Value("Description"),256)))));
                }
                list.Insert(0,new MachineItem("系统保护","本机还原点",rows.Count==0?"未查到还原点，请检查系统磁盘是否已启用保护。":
                    "共 "+rows.Count+" 个，最多显示最近 40 个。可用性以 Windows 为准。"));
                return list;
            }
            catch(OperationCanceledException){throw;}
            catch{return new List<MachineItem>{new MachineItem("系统保护","未能读取清单","权限或系统服务受限。请打开「系统保护」核查。")};}
        }

        internal static bool UsableAddress(IPAddress address)
        {
            if(IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))return false;
            if(address.AddressFamily==AddressFamily.InterNetworkV6)return !address.IsIPv6LinkLocal && !address.IsIPv6Multicast;
            byte[] ip=address.GetAddressBytes();
            return address.AddressFamily==AddressFamily.InterNetwork && ip[0]<224 && !(ip[0]==169 && ip[1]==254);
        }
        internal static string LinkDiagnosis(bool up,bool address,bool gateway,bool dns)
        {
            if(!up)return "未连接，请核对无线连接或网线。";
            if(!address)return "未读到可用地址，请检查网络分配。";
            if(!gateway)return "未发现默认网关，专用网络或 VPN 可能不需要。";
            if(!dns)return "未发现 DNS 服务器，请核对网络设置。";
            return "本机连接配置齐全，外网连通性需单独测试。";
        }
        internal static List<MachineItem> NetworkStatus(CancellationToken token)
        {
            var list=new List<MachineItem>();
            foreach(var adapter in NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.NetworkInterfaceType!=NetworkInterfaceType.Loopback)
                .OrderByDescending(n=>n.OperationalStatus==OperationalStatus.Up).Take(32))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    bool up=adapter.OperationalStatus==OperationalStatus.Up;
                    var details=adapter.GetIPProperties();
                    bool hasAddress=details.UnicastAddresses.Any(x=>UsableAddress(x.Address));
                    bool hasGateway=details.GatewayAddresses.Any(g=>!g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.IPv6Any));
                    bool hasDns=details.DnsAddresses.Count>0;
                    string speed=up && adapter.Speed>0?Math.Round(adapter.Speed/1000000d)+" Mbps":"";
                    list.Add(new MachineItem(up?"已连接的网络接口":"其他网络接口",adapter.Name,
                        Join(speed,hasAddress?"已取得地址":"",hasGateway?"已配置网关":"",hasDns?"已配置 DNS":"")+
                        "\n"+LinkDiagnosis(up,hasAddress,hasGateway,hasDns)));
                }
                catch{list.Add(new MachineItem("网络接口",adapter.Name,"未能读取接口配置。"));}
            }
            if(list.Count==0)list.Add(new MachineItem("网络接口","未读到网卡","请检查网络设置和设备状态。"));
            return list;
        }
    }
}
