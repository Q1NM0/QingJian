using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace QingJian
{
    internal static class DriverRecheck
    {
        internal static bool ValidId(string id)
        {
            return !String.IsNullOrEmpty(id) && id.Length<200 &&
                Regex.IsMatch(id,@"\A[A-Za-z0-9_-]+\\[a-zA-Z0-9&_#{}+\-.,]+\\[a-zA-Z0-9&_#{}+\-.,]+\z");
        }
        internal static string State(DeviceDriver before,string target,InventoryResult current,bool reboot)
        {
            string suffix=reboot?"    ·    重启后请再核对":"";
            if(current==null || String.IsNullOrWhiteSpace(before.InstanceId))return "无法确认本机状态"+suffix;
            var rows=current.Devices.Where(x=>String.Equals(x.InstanceId,before.InstanceId,StringComparison.OrdinalIgnoreCase)).ToList();
            if(rows.Count==0)return "未找到原设备，请刷新本机清单"+suffix;
            if(rows.Count!=1)return "设备标识不唯一，暂不判断"+suffix;
            var row=rows[0];
            string info=DriverPolicy.Val(before.Version)+" → "+DriverPolicy.Val(row.Version)+"    ·    "+DriverPolicy.Label(row);
            if(reboot || row.ProblemCode!=0)return info+suffix;
            if(!current.Complete || String.IsNullOrEmpty(row.Version))return info+"，清单不完整";
            if(row.Signed==false)return info+"，未发现 Windows 签名记录";
            if(String.IsNullOrEmpty(target))return info+"，候选版本未知";
            return info+(row.Version==target?"，符合候选版本":"，与候选 "+target+" 不符，请核对");
        }
    }

    // Build an in-memory compatible-driver list for ONE signed INF. We never
    // select a package, invoke a class installer, stage files, or change a device.
    internal static class DriverInf
    {
        const uint SingleInf=0x10000,Quiet=0x800000,Compatible=2;
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct Signer
        {
            internal int Size;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]internal string Catalog;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]internal string Name;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]internal string Version;
            internal uint Score;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Device
        {
            internal int Size;
            internal Guid Class;
            internal uint Node;
            internal IntPtr Reserved;
        }
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct Parameters
        {
            internal int Size;
            internal uint Flags,Extra;
            internal IntPtr Window,Handler,Context,Queue,ClassReserved;
            internal uint Reserved;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]internal string Folder;
        }
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct Candidate
        {
            internal int Size;
            internal uint Type;
            internal IntPtr Reserved;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)]internal string Description;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)]internal string Manufacturer;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)]internal string Provider;
            internal uint DateLow,DateHigh;
            // DWORDLONG as two DWORDs also works with SetupAPI's x86 packing.
            internal ushort Revision,Build,Minor,Major;
        }
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern bool SetupVerifyInfFileW(string path,IntPtr alternate,ref Signer signer);
        [DllImport("setupapi.dll",ExactSpelling=true)]
        static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr type,IntPtr owner);
        [DllImport("setupapi.dll",ExactSpelling=true)]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr list);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern bool SetupDiOpenDeviceInfoW(IntPtr list,string id,IntPtr owner,uint flags,ref Device device);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern bool SetupDiGetDeviceInstallParamsW(IntPtr list,ref Device device,ref Parameters config);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern bool SetupDiSetDeviceInstallParamsW(IntPtr list,ref Device device,ref Parameters config);
        [DllImport("setupapi.dll",ExactSpelling=true)]
        static extern bool SetupDiBuildDriverInfoList(IntPtr list,ref Device device,uint type);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        static extern bool SetupDiEnumDriverInfoW(IntPtr list,ref Device device,uint type,uint index,ref Candidate driver);

        internal static string Compare(string path,DeviceDriver selected)
        {
            UpgradeBackup.RequireLocal(path,false);
            if(!String.Equals(Path.GetExtension(path),".inf",StringComparison.OrdinalIgnoreCase) || new FileInfo(path).Length>16*1024*1024)
                throw new IOException("请选择解压后的单个 INF 文件，最大 16 MB。");
            using(File.OpenRead(path))
            {
                var signer=new Signer{Size=Marshal.SizeOf(typeof(Signer))};
                if(!SetupVerifyInfFileW(path,IntPtr.Zero,ref signer) || String.IsNullOrWhiteSpace(signer.Name))
                    throw new IOException("无法验证 INF 的目录签名，请检查对应 CAT 是否完整。");
                if(!DriverRecheck.ValidId(selected.InstanceId))throw new IOException("无法安全核对设备标识。");
                var list=SetupDiCreateDeviceInfoList(IntPtr.Zero,IntPtr.Zero);
                if(list==IntPtr.Zero || list==new IntPtr(-1))throw new IOException("无法建立设备清单。");
                try
                {
                    var device=new Device{Size=Marshal.SizeOf(typeof(Device))};
                    var options=new Parameters{Size=Marshal.SizeOf(typeof(Parameters))};
                    if(!SetupDiOpenDeviceInfoW(list,selected.InstanceId,IntPtr.Zero,0,ref device) ||
                       !SetupDiGetDeviceInstallParamsW(list,ref device,ref options))throw new IOException("未能定位该设备。");
                    options.Flags|=SingleInf|Quiet;options.Folder=path;
                    var item=new Candidate{Size=Marshal.SizeOf(typeof(Candidate))};
                    if(!SetupDiSetDeviceInstallParamsW(list,ref device,ref options) ||
                       !SetupDiBuildDriverInfoList(list,ref device,Compatible) ||
                       !SetupDiEnumDriverInfoW(list,ref device,Compatible,0,ref item))
                        throw new IOException("Windows 未能确认这份 INF 适用于该设备，请核对型号、系统及架构。");
                    var v=new Version(item.Major,item.Minor,item.Build,item.Revision);
                    var other=new Candidate{Size=item.Size};
                    if(SetupDiEnumDriverInfoW(list,ref device,Compatible,1,ref other) || Marshal.GetLastWin32Error()!=259)
                        throw new IOException("不能唯一确定适用版本，请在设备管理器核对。");
                    if(v==new Version(0,0,0,0))throw new IOException("INF 未标明可比较的驱动版本。");
                    return "INF 签名    "+signer.Name+"\n兼容项    "+DriverPolicy.Val(item.Provider)+"  ·  "+item.Description+
                        "\n"+DriverCatalog.Compare(selected.Version,v.ToString())+"\n渠道以厂商发行说明为准。未检查驱动包内其他文件。";
                }
                finally{SetupDiDestroyDeviceInfoList(list);}
            }
        }
    }
}
