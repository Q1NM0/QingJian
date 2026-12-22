using System;
using System.Linq;
using System.Threading;

namespace QingJian
{
    internal static class EnduranceTests
    {
        static int n;
        static void Check(bool ok,string name){if(!ok)throw new Exception(name);n++;}
        static void Put(byte[] packet,int pos,int value){Buffer.BlockCopy(BitConverter.GetBytes(value),0,packet,pos,4);}
        static int Main(string[] args)
        {
            try
            {
                var zero=new byte[560];
                Check(NvmeHealth.Explain(zero,560)==null,"blank descriptor");
                Put(zero,0,48);Put(zero,4,48);Put(zero,8,3);Put(zero,12,2);Put(zero,16,2);Put(zero,24,40);Put(zero,28,512);
                Check(NvmeHealth.Explain(zero,560)==null,"blank log");
                zero[48+5]=17;
                Put(zero,48+48,1953125);
                string text=NvmeHealth.Explain(zero,560);
                Check(text.Contains("83%") && text.Contains("1.00 TB"),"host writes and endurance");
                Check(NvmeHealth.Explain(zero,559)==null,"short response");
                zero[48+5]=104;Check(NvmeHealth.Explain(zero,560).Contains("达到") && !NvmeHealth.Explain(zero,560).Contains("-4%"),"wear over 100");
                zero[48+5]=255;zero[48]=4;
                Check(NvmeHealth.Explain(zero,560).Contains("备份"),"critical");
                Put(zero,48+48,0);
                Check(NvmeHealth.Explain(zero,560).Contains("未取得"),"absent write counter");
                Put(zero,24,int.MaxValue);Check(NvmeHealth.Explain(zero,560)==null,"offset overflow");
                Check(NvmeHealth.Estimate(12).Contains("88%"),"SSD wear");
                Check(NvmeHealth.Estimate(null).Contains("未取得") && !NvmeHealth.Estimate(255).Contains("255%"),"unknown counter");
                if(args.Contains("--live"))
                {
                    var rows=MachineHealth.DiskHealth(CancellationToken.None);
                    Console.WriteLine("Disk rows={0}; NVMe reports={1}; host writes={2}",rows.Count,rows.Count(x=>x.Group.Contains("NVMe")),rows.Count(x=>x.Detail.Contains(" TB") && x.Detail.Contains("累计主机写入")));
                    Check(rows.Any(),"disk results");
                }
                Console.WriteLine("Endurance passed "+n);return 0;
            }catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}
