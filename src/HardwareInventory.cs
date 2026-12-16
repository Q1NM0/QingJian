using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace QingJian
{
    internal sealed class MachineItem
    {
        internal readonly string Group, Title, Detail;
        internal MachineItem(string group, string title, string detail)
        {
            Group=group; Title=title; Detail=detail;
        }
    }

    // WMI values are copied while the original object is alive. Queries are fixed,
    // local and read-only. Hardware, process and event identifiers stay off the wire.
    internal sealed class MachineRow : Dictionary<string,object>
    {
        internal MachineRow() : base(StringComparer.OrdinalIgnoreCase) {}
        internal string Value(string key)
        {
            object o;
            return TryGetValue(key,out o) && o!=null ?
                Convert.ToString(o,CultureInfo.InvariantCulture).Trim() : "";
        }
        internal long? Number(string key)
        {
            long n;
            return Int64.TryParse(Value(key),NumberStyles.Integer,CultureInfo.InvariantCulture,out n) ? (long?)n : null;
        }
        internal string Letters(string key)
        {
            object o;
            if(!TryGetValue(key,out o) || !(o is ushort[]))return "";
            return new string(((ushort[])o).TakeWhile(n=>n!=0).Where(n=>n>=32).Select(n=>(char)n).ToArray()).Trim();
        }
    }

    internal static partial class MachineHealth
    {
        const string Cim=@"root\cimv2", Storage=@"root\Microsoft\Windows\Storage", Wmi=@"root\wmi";
        internal const string Missing="未取得";
        internal static string Text(string s) { return String.IsNullOrWhiteSpace(s)?Missing:s; }
        internal static string Join(params string[] parts)
        {
            return String.Join("  ·  ",parts.Where(s=>!String.IsNullOrWhiteSpace(s)).Distinct());
        }
        static string Size(long? bytes) { return bytes>0?Format.Size(bytes.Value):Missing; }
        static string Unit(long? n,string unit) {return n>0?n.Value.ToString("N0")+unit:Missing;}
        static string RowName(MachineRow row,params string[] fields)
        {
            return Text(fields.Select(row.Value).FirstOrDefault(v=>!String.IsNullOrWhiteSpace(v)));
        }
        static MachineRow AssociatedSensor(ManagementObject disk)
        {
            var sensor=new MachineRow();
            if(disk==null)return sensor;
            try
            {
                var options=new EnumerationOptions {ReturnImmediately=true,Rewindable=false,Timeout=TimeSpan.FromSeconds(3)};
                using(var counters=disk.GetRelated("MSFT_StorageReliabilityCounter","MSFT_PhysicalDiskToStorageReliabilityCounter",
                    null,null,null,null,false,options))
                    foreach(ManagementBaseObject value in counters)
                    using(value)
                    {
                        foreach(PropertyData p in value.Properties)
                            if(p.Value!=null && (p.Name=="Temperature" || p.Name=="PowerOnHours" || p.Name=="TemperatureMax" ||
                                p.Name=="Wear" || p.Name=="ReadErrorsUncorrected" || p.Name=="WriteErrorsUncorrected"))
                                sensor[p.Name]=p.Value;
                        break;
                    }
            }
            catch(Exception){}
            return sensor;
        }
        internal static List<MachineRow> Read(string query, CancellationToken token, string scope=Cim, int limit=8192)
        {
            token.ThrowIfCancellationRequested();
            var found=new List<MachineRow>();
            var opts=new EnumerationOptions {ReturnImmediately=true, Rewindable=false, BlockSize=16, Timeout=TimeSpan.FromSeconds(5)};
            using(var search=new ManagementObjectSearcher(new ManagementScope(@"\\.\"+scope),new ObjectQuery("SELECT "+query),opts))
            using(var result=search.Get())
            {
                foreach(ManagementBaseObject item in result)
                using(item)
                {
                    token.ThrowIfCancellationRequested();
                    var copy=new MachineRow();
                    foreach(PropertyData prop in item.Properties)
                        if(prop.Value!=null)copy[prop.Name]=prop.Value;
                    if(scope==Storage && query.EndsWith(" FROM MSFT_PhysicalDisk",StringComparison.Ordinal))
                        foreach(var pair in AssociatedSensor(item as ManagementObject))copy[pair.Key]=pair.Value;
                    found.Add(copy);
                    if(found.Count>=limit)break;
                }
            }
            return found;
        }
        static List<MachineRow> TryRead(string query,CancellationToken token,string scope=Cim)
        {
            try{return Read(query,token,scope);}
            catch(OperationCanceledException){throw;}
            catch(Exception){return new List<MachineRow>();}
        }

        internal static List<MachineItem> Inventory(CancellationToken token)
        {
            var list=new List<MachineItem>();
            Action<string,string,string> add=(g,t,d)=>list.Add(new MachineItem(g,Text(t),Text(d)));
            var pc=TryRead("Manufacturer,Model,TotalPhysicalMemory FROM Win32_ComputerSystem",token).FirstOrDefault()??new MachineRow();
            var os=TryRead("Caption,Version,OSArchitecture FROM Win32_OperatingSystem",token).FirstOrDefault()??new MachineRow();
            add("电脑与系统","电脑",Join(pc.Value("Manufacturer"),pc.Value("Model")));
            add("电脑与系统","Windows",Join(os.Value("Caption"),os.Value("OSArchitecture"),os.Value("Version")));
            add("电脑与系统","系统激活",Activation(TryRead("LicenseStatus FROM SoftwareLicensingProduct WHERE "+
                "ApplicationID='55c92734-d682-4d71-983e-d6ec3f16059f' AND PartialProductKey IS NOT NULL AND LicenseIsAddon=FALSE",token)));
            var cpus=TryRead("Name,NumberOfCores,NumberOfLogicalProcessors FROM Win32_Processor",token);
            if(cpus.Count==0)add("处理器与内存","处理器","型号未取得  ·  "+Environment.ProcessorCount+" 个可用逻辑处理器");
            foreach(var cpu in cpus)add("处理器与内存","处理器",Join(cpu.Value("Name"),
                Unit(cpu.Number("NumberOfCores")," 核"),Unit(cpu.Number("NumberOfLogicalProcessors")," 线程")));
            var ram=TryRead("Manufacturer,Capacity,ConfiguredClockSpeed,Speed,DeviceLocator FROM Win32_PhysicalMemory",token);
            add("处理器与内存","物理内存",Size(pc.Number("TotalPhysicalMemory"))+" 可供系统使用");
            if(ram.Count==0)add("处理器与内存","内存条","未取得厂商、插槽和速率信息");
            foreach(var mem in ram)
            {
                long? speed=mem.Number("ConfiguredClockSpeed");
                if(!(speed>0))speed=mem.Number("Speed");
                add("处理器与内存","内存条",Join(mem.Value("Manufacturer"),mem.Value("DeviceLocator"),Size(mem.Number("Capacity")),
                    speed>0?"固件报告 "+speed.Value+" MHz":"频率未取得"));
            }
            var boards=TryRead("Manufacturer,Product FROM Win32_BaseBoard",token);
            add("主板与固件","主板",String.Join("\n",boards.Select(x=>Join(x.Value("Manufacturer"),x.Value("Product")))));
            var bios=TryRead("Manufacturer,SMBIOSBIOSVersion,ReleaseDate FROM Win32_BIOS",token);
            add("主板与固件","BIOS",String.Join("\n",bios.Select(x=>Join(x.Value("Manufacturer"),x.Value("SMBIOSBIOSVersion"),Date(x.Value("ReleaseDate"))))));
            token.ThrowIfCancellationRequested();
            var cards=VideoAdapters();
            if(cards.Count==0)
                foreach(var card in TryRead("Name FROM Win32_VideoController",token))
                    cards.Add(Join(card.Value("Name"),"专用显存未取得"));
            if(cards.Count==0)cards.Add(Missing);
            foreach(var gpu in cards)add("显卡与屏幕","显卡",gpu);
            var monitors=TryRead("ManufacturerName,UserFriendlyName,ProductCodeID FROM WmiMonitorID WHERE Active=TRUE",token,Wmi);
            foreach(var mon in monitors)add("显卡与屏幕","显示器",Join(mon.Letters("ManufacturerName"),
                mon.Letters("UserFriendlyName"),mon.Letters("ProductCodeID")));
            if(monitors.Count==0)add("显卡与屏幕","显示器","未取得显示器型号");
            var modes=ScreenModes();
            if(modes.Count==0)modes.Add(Missing);
            foreach(string mode in modes)add("显卡与屏幕","当前输出",mode);
            var disks=TryRead("ObjectId,DeviceId,FriendlyName,Model,Size,MediaType,HealthStatus FROM MSFT_PhysicalDisk",token,Storage);
            if(disks.Count>0)
            {
                var sensors=TryRead("DeviceId,Temperature,PowerOnHours FROM MSFT_StorageReliabilityCounter",token,Storage);
                foreach(var disk in disks)
                {
                    string id=disk.Value("DeviceId");
                    var matches=sensors.Where(s=>id!=""&&s.Value("DeviceId")==id).ToList();
                    var sensor=matches.Count==1?matches[0]:disk;
                    add("存储设备","磁盘 "+id,Join(RowName(disk,"FriendlyName","Model"),DiskType(disk.Number("MediaType")),
                        Size(disk.Number("Size")),DiskState(disk.Number("HealthStatus")))+"\n"+Sensor(sensor));
                }
            }
            else
            {
                var basic=TryRead("Model,Index,Size,Status FROM Win32_DiskDrive",token);
                if(basic.Count==0)add("存储设备","物理磁盘","未取得磁盘信息");
                foreach(var disk in basic)add("存储设备","磁盘 "+disk.Value("Index"),Join(disk.Value("Model"),Size(disk.Number("Size")),
                    "设备状态 "+Text(disk.Value("Status")))+"\n健康度、温度和通电时间未取得");
            }
            var batteries=TryRead("Name,EstimatedChargeRemaining FROM Win32_Battery",token);
            var design=TryRead("InstanceName,DesignedCapacity FROM BatteryStaticData",token,Wmi);
            var charged=TryRead("InstanceName,FullChargedCapacity FROM BatteryFullChargedCapacity",token,Wmi);
            foreach(var b in batteries)
            {
                long? n=b.Number("EstimatedChargeRemaining");
                add("电源","电池",Join(b.Value("Name"),n>=0&&n<=100?"当前电量 "+n+"%":"电量未取得"));
            }
            if(batteries.Count==0 && design.Count==0)add("电源","电池","未检测到电池或设备不提供信息");
            if(batteries.Count>0 && design.Count==0)add("电源","电池健康","未取得设计容量，无法估算");
            foreach(var b in design)
            {
                var full=charged.Where(x=>x.Value("InstanceName")!="" && x.Value("InstanceName")==b.Value("InstanceName")).ToList();
                add("电源","电池健康",Battery(b.Number("DesignedCapacity"),full.Count==1?full[0].Number("FullChargedCapacity"):null));
            }
            token.ThrowIfCancellationRequested();
            return list;
        }

        static string Date(string s)
        {
            DateTime date;
            return s.Length>=8 && DateTime.TryParseExact(s.Substring(0,8),"yyyyMMdd",CultureInfo.InvariantCulture,
                DateTimeStyles.None,out date)?date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture):"";
        }
        internal static string Activation(List<MachineRow> rows)
        {
            var status=rows.Select(r=>r.Number("LicenseStatus")).Distinct().ToArray();
            if(status.Contains(1L))return "Windows 报告已激活";
            if(status.Length!=1)return "请在 Windows 激活设置中核对";
            switch(status[0])
            {
                case 0:return "未授权";
                case 2:case 3:case 4:case 6:return "处于宽限期，请到系统设置核对";
                case 5:return "处于通知状态，请到系统设置核对";
                default:return Missing;
            }
        }
        internal static string Battery(long? design,long? full)
        {
            if(!(design>0 && full>0 && design<UInt32.MaxValue && full<UInt32.MaxValue))
                return "容量数据不完整，无法估算";
            double ratio=100.0*full.Value/design.Value;
            if(ratio>150)return "容量数据异常，无法估算";
            return String.Format("满充容量约为设计容量的 {0:0.#}%  ·  满充 {1:N0} / 设计 {2:N0}",ratio,full,design);
        }
        static string DiskType(long? n)
        {
            switch(n){case 3:return "HDD";case 4:return "SSD";case 5:return "SCM";default:return "";}
        }
        internal static string DiskState(long? n)
        {
            switch(n) {case 0:return "健康状态正常";case 1:return "健康状态警告";case 2:return "健康状态异常"; default:return "健康状态未知";}
        }
        internal static string Sensor(MachineRow row)
        {
            long? temp=row.Number("Temperature"),hours=row.Number("PowerOnHours");
            return Join(temp>0&&temp<255?temp+" °C":"温度未取得",hours>0&&hours<=65535?"累计通电 "+hours.Value.ToString("N0")+" 小时":"通电时间未取得");
        }

        // IDXGIAdapter1 uses pointer-sized memory counters. The WMI AdapterRAM
        // field is a UInt32 and cannot represent many modern graphics cards.
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct AdapterInfo
        {
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Description;
            public uint VendorId,DeviceId,SubSysId,Revision;
            public UIntPtr DedicatedVideoMemory,DedicatedSystemMemory,SharedSystemMemory;
            public uint LuidLow; public int LuidHigh;
            public uint Flags;
        }
        [ComImport,Guid("770AAE78-F26F-4DBA-A829-253C83D1B387"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface Factory
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            void EnumAdapters(); void MakeWindowAssociation(); void GetWindowAssociation(); void CreateSwapChain(); void CreateSoftwareAdapter();
            [PreserveSig] int EnumAdapters1(uint index,out Adapter adapter);
        }
        [ComImport,Guid("29038F61-3839-4626-91FD-086879011A05"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface Adapter
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            void EnumOutputs(); void GetDesc(); void CheckInterfaceSupport();
            [PreserveSig] int GetDesc1(out AdapterInfo info);
        }
        [DllImport("dxgi.dll",ExactSpelling=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int CreateDXGIFactory1(ref Guid iid,out Factory factory);

        internal static List<string> VideoAdapters()
        {
            var cards=new List<string>();
            Factory factory=null;
            try
            {
                Guid iid=typeof(Factory).GUID;
                if(CreateDXGIFactory1(ref iid,out factory)<0)return cards;
                for(uint i=0;i<32;i++)
                {
                    Adapter adapter=null;
                    try
                    {
                        if(factory.EnumAdapters1(i,out adapter)<0)break;
                        AdapterInfo info;
                        if(adapter.GetDesc1(out info)<0 || (info.Flags&2)!=0)continue;
                        ulong bytes=info.DedicatedVideoMemory.ToUInt64();
                        cards.Add(Join(info.Description.Trim(),bytes>0 && bytes<=Int64.MaxValue?
                            "专用显存 "+Format.Size((long)bytes):"未报告专用显存"));
                    }
                    finally{if(adapter!=null)Marshal.ReleaseComObject(adapter);}
                }
            }
            catch(Exception){}
            finally{if(factory!=null)Marshal.ReleaseComObject(factory);}
            return cards;
        }
        // DEVMODEW layout documented by wingdi.h. No monitor serials are read.
        [StructLayout(LayoutKind.Explicit,Size=220)] struct Mode
        {
            [FieldOffset(68)] public ushort Size;
            [FieldOffset(172)] public uint Width;
            [FieldOffset(176)] public uint Height;
            [FieldOffset(184)] public uint Hz;
        }
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern bool EnumDisplaySettings(string device,int index,ref Mode mode);
        internal static List<string> ScreenModes()
        {
            var list=new List<string>();
            try
            {
                int n=0;
                foreach(var s in Screen.AllScreens)
                {
                    var mode=new Mode {Size=220}; n++;
                    if(EnumDisplaySettings(s.DeviceName,-1,ref mode))
                        list.Add(Join(s.Primary?"主屏":"屏幕 "+n,mode.Width+" × "+mode.Height,mode.Hz>1?mode.Hz+" Hz":"刷新率未取得"));
                }
            }
            catch(Exception){}
            return list;
        }

        internal static string Html(IEnumerable<MachineItem> items,DateTime when)
        {
            var s=new StringBuilder("<!doctype html><html lang='zh-CN'><meta charset='utf-8'>"+
                "<meta http-equiv='Content-Security-Policy' content=\"default-src 'none'; style-src 'unsafe-inline'\">"+
                "<meta name='viewport' content='width=device-width,initial-scale=1'><title>轻检 · 电脑配置</title>"+
                "<style>body{margin:2em auto;padding:0 1em;max-width:52em;color:#153947;font:15px/1.7 'Microsoft YaHei UI',sans-serif}"+
                "h2{margin-top:1.7em;font-size:18px;color:#007862}table{border-collapse:collapse;width:100%}th,td{text-align:left;vertical-align:top;padding:10px;border-bottom:1px solid #dce8e6}th{width:8em;background:#edf7f6}td{white-space:pre-wrap;overflow-wrap:anywhere}</style>"+
                "<h1>轻检 · 电脑配置</h1><p>"+when.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture)+"　·　硬件信息来自本机，分享前请检查内容。</p>");
            foreach(var g in items.GroupBy(i=>i.Group))
            {
                s.Append("<h2>").Append(WebUtility.HtmlEncode(g.Key)).Append("</h2><table>");
                foreach(var item in g)
                    s.Append("<tr><th>").Append(WebUtility.HtmlEncode(item.Title)).Append("</th><td>")
                        .Append(WebUtility.HtmlEncode(item.Detail)).Append("</td></tr>");
                s.Append("</table>");
            }
            return s.Append("<p>传感器数据取决于设备和访问权限。未取得数据不能用来判断设备故障。</p></html>").ToString();
        }
        internal static void Save(string path,IEnumerable<MachineItem> items,DateTime when)
        {
            path=Path.GetFullPath(path);
            if(!String.Equals(Path.GetExtension(path),".html",StringComparison.OrdinalIgnoreCase))throw new IOException("请选择 .html 文件。");
            string temp=Path.Combine(Path.GetDirectoryName(path),Path.GetRandomFileName());
            bool created=false;
            try
            {
                using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    created=true;
                    using(var writer=new StreamWriter(file,new UTF8Encoding(false)))writer.Write(Html(items,when));
                }
                if(!File.Exists(path)) File.Move(temp,path);
                else
                {
                    if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("不能覆盖链接文件。");
                    File.Replace(temp,path,null);
                }
                created=false;
            }
            finally {if(created)File.Delete(temp);}
        }
    }
}
