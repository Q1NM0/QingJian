using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace QingJian
{
    // Windows STORAGE_DEVICE_PROTOCOL_SPECIFIC_PROPERTY, read-only SMART/health log page 02.
    // https://learn.microsoft.com/windows/win32/fileio/working-with-nvme-devices
    internal static class NvmeHealth
    {
        const int Header=48,Payload=512;
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern SafeFileHandle CreateFile(string name,uint access,FileShare share,IntPtr security,
            FileMode mode,uint attributes,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool DeviceIoControl(SafeFileHandle handle,uint code,[In] byte[] input,int inputSize,
            [Out] byte[] output,int outputSize,out int returned,IntPtr overlapped);

        static void Write(byte[] bytes,int offset,int value){Buffer.BlockCopy(BitConverter.GetBytes(value),0,bytes,offset,4);}
        internal static string Read(long number)
        {
            if(number<0 || number>65535)return null;
            try
            {
                using(var h=CreateFile(@"\\.\PhysicalDrive"+number.ToString(CultureInfo.InvariantCulture),
                    0,FileShare.ReadWrite,IntPtr.Zero,FileMode.Open,0,IntPtr.Zero))
                {
                    if(h.IsInvalid)return null;
                    var query=new byte[Header+Payload];
                    Write(query,0,50); // StorageDeviceProtocolSpecificProperty
                    Write(query,8,3); // ProtocolTypeNvme
                    Write(query,12,2); // NVMeDataTypeLogPage
                    Write(query,16,2); // NVME_LOG_PAGE_HEALTH_INFO
                    Write(query,24,Header-8);
                    Write(query,28,Payload);
                    int returned;
                    var answer=new byte[query.Length];
                    return DeviceIoControl(h,0x002D1400,query,query.Length,answer,answer.Length,out returned,IntPtr.Zero)?
                        Explain(answer,returned):null;
                }
            }
            catch(UnauthorizedAccessException){return null;}
            catch(IOException){return null;}
        }
        internal static string Estimate(long? wear)
        {
            if(!wear.HasValue || wear<0 || wear>100)return "预计剩余耐久度未取得";
            return wear==100?"已达到预计写入耐久度，请确认备份":"预计剩余耐久度约 "+(100-wear)+"%";
        }
        internal static string Explain(byte[] bytes,int count)
        {
            if(bytes==null || count>bytes.Length || count<Header+Payload)return null;
            if(BitConverter.ToInt32(bytes,0)!=Header || BitConverter.ToInt32(bytes,4)!=Header ||
                BitConverter.ToInt32(bytes,8)!=3 || BitConverter.ToInt32(bytes,12)!=2 ||
                BitConverter.ToInt32(bytes,16)!=2)return null;
            int offset=BitConverter.ToInt32(bytes,24),length=BitConverter.ToInt32(bytes,28);
            if(offset<Header-8 || length<Payload || offset>count-8-length)return null;
            int page=offset+8;
            if(!bytes.Skip(page).Take(Payload).Any(b=>b!=0 && b!=255))return null;
            // DataUnitWritten is a rounded-up little-endian 128-bit count in 1000 x 512-byte units.
            double units=0;
            for(int i=15;i>=0;i--)units=units*256+bytes[page+48+i];
            double gb=units*512000d/1e9;
            string writes=units==0 || units>=18446744073709551616d?"未取得":
                gb<0.01?"不足 0.01 GB":gb<1000?gb.ToString("0.00",CultureInfo.InvariantCulture)+" GB":
                (gb/1000).ToString("0.00",CultureInfo.InvariantCulture)+" TB";
            int used=bytes[page+5];
            var endurance=used>=100?"已达到预计写入耐久度，请确认备份":Estimate(used);
            return endurance+"    ·    累计主机写入 "+writes+
                (bytes[page]!=0?"\n控制器报告健康警告，请先备份并使用厂商工具核对。":"");
        }
    }

    internal static partial class MachineHealth
    {
        static void AddEndurance(List<MachineItem> result,CancellationToken token)
        {
            // A disk number is not interchangeable with DeviceId on virtualized systems.
            // List controller reports separately. Do not associate solely by model or drive letter.
            var disks=TryRead("Number,FriendlyName,BusType FROM MSFT_Disk WHERE BusType=17",token,Storage);
            foreach(var disk in disks.Take(64))
            {
                token.ThrowIfCancellationRequested();
                var number=disk.Number("Number");
                if(!number.HasValue || disk.Number("BusType")!=17 || disks.Count(d=>d.Number("Number")==number)!=1)continue;
                var text=NvmeHealth.Read(number.Value);
                result.Add(new MachineItem("NVMe 耐久度","系统磁盘 "+number.Value,
                    Text(disk.Value("FriendlyName"))+"\n"+(text??"未取得 SMART 日志，无法核对累计写入。可查阅厂商诊断工具。")));
            }
        }
    }
}
