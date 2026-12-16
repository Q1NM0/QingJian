using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace QingJian
{
    internal static class UpgradeInfo
    {
        internal static string Category(DeviceDriver d)
        {
            switch((d.ClassName??"").Trim().ToUpperInvariant())
            {
                case "DISPLAY":return "显卡";
                case "MONITOR":return "显示器";
                case "NET":case "NETSERVICE":case "NETCLIENT":case "NETTRANS":return "网络适配器";
                case "AUDIOENDPOINT":case "MEDIA":case "AUDIOPROCESSINGOBJECT":return "音频和多媒体";
                case "SYSTEM":case "PROCESSOR":case "HDC":case "SMBIOS":return "主板、芯片组和处理器";
                case "FIRMWARE":return "固件";
                case "DISKDRIVE":case "CDROM":case "SCSIADAPTER":case "VOLUME":case "VOLUMESNAPSHOT":case "SDHOST":
                    return "磁盘和存储控制器";
                case "USB":case "USBDEVICE":case "HIDCLASS":case "MOUSE":case "KEYBOARD":case "BLUETOOTH":
                    return "USB、蓝牙和输入设备";
                case "IMAGE":case "CAMERA":case "PRINTQUEUE":case "PRINTER":return "打印和图像设备";
                default:return "其他设备";
            }
        }
        internal static string Advice(int? code)
        {
            switch(code)
            {
                case 0:return "设备未报告错误。若运行正常，可按需保留现有驱动。";
                case 14:return "请保存工作并手动重启，然后重新检查设备。";
                case 22:return "此设备已禁用。若为有意关闭，无需更新。可在设备管理器复核。";
                case 28:return "缺少驱动。先检查 Windows 更新，也可以按电脑型号核对厂商提供的驱动。";
                case 10:case 31:case 43:return "设备无法正常工作。请在设备管理器查看状态。若问题出现在更新后，检查是否可回退驱动。";
                case 52:return "请核对驱动数字签名并使用设备厂商或 Windows 提供的驱动。";
                default:return "请在设备管理器中核对设备属性与状态，无法据此判定驱动过期。";
            }
        }
        internal static string Brand()
        {
            try
            {
                using(var key=Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS",false))
                {
                    if(key==null)return "";
                    return String.Join("  ",new[]{"SystemManufacturer","SystemProductName","BaseBoardManufacturer","BaseBoardProduct"}
                        .Select(s=>(key.GetValue(s,"",RegistryValueOptions.DoNotExpandEnvironmentNames) as string??"").Trim())
                        .Where(s=>s.Length>0 && s.Length<100 && !Regex.IsMatch(s,@"[\p{Cc}\p{Cf}]|default string|to be filled|system product name",RegexOptions.IgnoreCase))
                        .Distinct(StringComparer.OrdinalIgnoreCase));
                }
            }
            catch {return "";}
        }
        internal static string RestoreState()
        {
            try
            {
                int total=0;
                DateTime last=DateTime.MinValue;
                var options=new EnumerationOptions{ReturnImmediately=true,Rewindable=false,Timeout=TimeSpan.FromSeconds(6)};
                using(var query=new ManagementObjectSearcher(new ManagementScope(@"\\.\root\default"),
                    new ObjectQuery("SELECT SequenceNumber, CreationTime FROM SystemRestore"),options))
                using(var rows=query.Get())
                foreach(ManagementBaseObject row in rows)
                using(row)
                {
                    total++;
                    try
                    {
                        var time=ManagementDateTimeConverter.ToDateTime((string)row["CreationTime"]);
                        if(time>last)last=time;
                    } catch(Exception){}
                }
                return total==0?"未查到系统还原点。建议先在「系统保护」中创建。":
                    "检测到 "+total+" 个系统还原点"+(last==DateTime.MinValue?"":"，最近一次为 "+last.ToString("yyyy-MM-dd HH:mm"))+"。可用性以 Windows 为准。";
            }
            catch { return "未能读取还原点状态，请在「系统保护」中核对。可能需要管理员权限。"; }
        }
        internal sealed class Vendor
        {
            internal readonly string Name,Pattern,Url;
            internal Vendor(string name,string pattern,string url){Name=name;Pattern=pattern;Url=url;}
            internal bool Match(string value){return Regex.IsMatch(value??"",Pattern,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);}
        }
        internal static readonly Vendor[] Sources={
            new Vendor("NVIDIA","NVIDIA|GeForce","https://www.nvidia.com/zh-cn/drivers/"),
            new Vendor("AMD",@"\bAMD\b|Advanced Micro Devices|Radeon","https://www.amd.com/zh-cn/support/download/drivers.html"),
            new Vendor("Intel","Intel","https://www.intel.cn/content/www/cn/zh/download-center/home.html"),
            new Vendor("联想","lenovo|ThinkPad","https://pcsupport.lenovo.com/cn/zh"),
            new Vendor("华硕","asus","https://www.asus.com.cn/support/download-center/"),
            new Vendor("戴尔","Dell","https://www.dell.com/support/home/zh-cn?app=drivers"),
            new Vendor("惠普",@"\bHP\b|Hewlett","https://support.hp.com/cn-zh/document/ish_3043722-4179343-16"),
            new Vendor("华为","huawei","https://consumer.huawei.com/cn/support/driver-list/"),
            new Vendor("微星",@"Micro-Star|\bMSI\b","https://www.msi.com/support/download"),
            new Vendor("技嘉","Gigabyte","https://www.gigabyte.com/Support"),
            new Vendor("微软 Surface","Surface","https://support.microsoft.com/zh-cn/surface/")
        };

        internal static string HistoryPath
        {
            get {return Path.Combine(SafeStore.Data,"DriverHistory");}
        }
        // One file per operation. Never replace existing files or execute log content.
        internal static void WriteHistory(string folder,string body)
        {
            if(String.Equals(folder,HistoryPath,StringComparison.OrdinalIgnoreCase))DataLocation.CheckCurrent();
            if(!UpgradeBackup.LocalSyntax(folder))throw new IOException("记录目录无效。");
            string parent=Path.GetDirectoryName(folder);
            if(!Directory.Exists(parent))
            {
                UpgradeBackup.RequireLocal(Path.GetDirectoryName(parent),true);
                Directory.CreateDirectory(parent);
            }
            UpgradeBackup.RequireLocal(parent,true);
            if(!Directory.Exists(folder))Directory.CreateDirectory(folder);
            UpgradeBackup.RequireLocal(folder,true);
            DateTime now=DateTime.Now;
            string name=now.ToString("yyyyMMdd-HHmmss-fff")+"-"+Guid.NewGuid().ToString("N")+".txt";
            using(var file=new FileStream(Path.Combine(folder,name),FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var writer=new StreamWriter(file,new UTF8Encoding(false)))
            {
                string value=Regex.Replace(body??"", @"[\p{Cf}\x00-\x09\x0b\x0c\x0e-\x1f]"," ");
                writer.Write(now.ToString("yyyy-MM-dd HH:mm:ss")+"    "+(value.Length>36000?value.Substring(0,36000)+"…":value));
            }
        }
        internal static string ReadHistory(string folder)
        {
            if(!Directory.Exists(folder))return "尚未保存驱动操作记录。";
            UpgradeBackup.RequireLocal(folder,true);
            var items=new List<string>();
            foreach(string file in Directory.EnumerateFiles(folder,"*.txt")
                .Where(p=>Regex.IsMatch(Path.GetFileName(p),@"^\d{8}-\d{6}-\d{3}-[a-f0-9]{32}\.txt$"))
                .OrderByDescending(p=>p,StringComparer.Ordinal).Take(100))
            {
                try
                {
                    UpgradeBackup.RequireLocal(file,false);
                    if(new FileInfo(file).Length<=128*1024)items.Add(File.ReadAllText(file));
                }
                catch(IOException){}
            }
            return items.Count==0?"尚未保存驱动操作记录。":String.Join("\r\n\r\n",items);
        }
    }
}
