using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;

namespace QingJian
{
    internal static class FailureReviewTests
    {
        static int n;
        static void Check(bool ok,string name){if(!ok)throw new Exception(name);n++;}
        static void Stamp(byte[] b,int i,DateTime when)
        {
            foreach(int v in new[]{when.Year,when.Month,(int)when.DayOfWeek,when.Day,when.Hour,when.Minute,when.Second,when.Millisecond})
            {
                Buffer.BlockCopy(BitConverter.GetBytes((ushort)v),0,b,i,2);i+=2;
            }
        }
        static int Main(string[] args)
        {
            try
            {
                var boot=new DateTime(2026,9,14,3,4,5,DateTimeKind.Utc);
                var shutdown=boot.AddHours(-2);
                var bytes=new byte[64];
                Stamp(bytes,0,shutdown.ToLocalTime());Stamp(bytes,16,shutdown);
                Check(FailureReview.Shutdown(bytes,boot)==shutdown,"verified shutdown");
                Check(!FailureReview.Shutdown(bytes,shutdown.AddSeconds(-1)).HasValue,"future");
                bytes[4]=8;
                Check(!FailureReview.Shutdown(bytes,boot).HasValue && !FailureReview.Shutdown(new byte[15],boot).HasValue,"mismatch");
                var whole=new List<FailureRecord>();
                Func<string,int,DateTime,string,FailureRecord> record=(source,id,time,xml)=>FailureRecord.From(source,id,time,xml);
                var anchor=record("Microsoft-Windows-Kernel-Power",41,boot,"<Event><Data Name='BugcheckCode'>278</Data></Event>");
                var wer=record("Microsoft-Windows-WER-SystemErrorReporting",1001,boot.AddMinutes(1),"<Event><Data Name='param1'>0x00000116 (0x22)</Data></Event>");
                var log=record("EventLog",6008,boot.AddSeconds(15),"");
                log.ShutdownUtc=shutdown;whole.AddRange(new[]{anchor,wer,log});
                Check(record("Misleading",41,boot,"")==null && record("Unrelated",1001,boot,"")==null,"provider guard");
                var clue=record("Microsoft-Windows-Kernel-PnP",411,shutdown.AddSeconds(-30),
                    @"<Event><Data Name='ServiceName'>DemoVideo</Data><Data Name='DriverName'>oem3.inf</Data><Data Name='DeviceInstanceId'>private_value</Data></Event>");
                var distant=record("Microsoft-Windows-Kernel-PnP",411,shutdown.AddHours(-2),
                    "<Event><Data Name='ServiceName'>Distant</Data></Event>");
                whole.AddRange(new[]{clue,distant,record("Display",4101,shutdown.AddSeconds(-60),""),
                    record("Application Hang",1002,shutdown.AddSeconds(-50),"")});
                var summary=FailureReview.Analyze(whole);
                Check(summary.Count==1,"group repeated power, stop and eventlog");
                var line=summary[0].Detail;
                Check(line.Contains("DemoVideo") && line.Contains("oem3.inf") && !line.Contains("private_value") && !line.Contains("Distant"),"filtered driver evidence");
                Check(line.Contains("应用无响应") && line.Contains("显示") && line.Contains("0x00000116"),"correlated records");
                Check(line.Contains("6008") && line.Contains("41") && line.Contains("1001") && line.Contains("前"),"timeline sources");
                Check(FailureReview.Analyze(new[]{log}).Single().Detail.Contains("无法确定"),"no assumption without code");
                Check(FailureReview.Analyze(new[]{clue,distant}).Count==0,"no incident");
                Check(FailureReview.Analyze(new[]{anchor,record("Microsoft-Windows-Kernel-Power",41,boot.AddMinutes(1),"")}).Count==2,"separate restarts");
                var pnp=record("Microsoft-Windows-Kernel-PnP",400,shutdown.AddHours(-3),
                    @"<Event><Data Name='DriverName'>oem80.inf</Data><Data Name='DriverVersion'>34.0.7</Data><Data Name='DriverProvider'>DemoVendor</Data><Data Name='DeviceUpdated'>true</Data></Event>");
                whole.Add(pnp);
                Check(FailureReview.Analyze(whole)[0].Detail.Contains("34.0.7"),"preceding configuration");
                var power=record("Microsoft-Windows-Kernel-Power",41,boot,"<Event><Data Name='BugcheckCode'>159</Data></Event>");
                Check(FailureReview.Analyze(new[]{power}).Single().Detail.Contains("电源状态"),"power state issue");
                if(args.Contains("--live"))
                {
                    var rows=MachineHealth.CrashHistory(CancellationToken.None);
                    Console.WriteLine("Crash items "+rows.Count+", incident summaries "+rows.Count(x=>x.Group.Contains("关联排查"))+
                        ", with shutdown "+rows.Count(x=>x.Detail.Contains("异常关机时间")));
                }
                Console.WriteLine("Failure review passed "+n);return 0;
            }
            catch(Exception e){Console.WriteLine(e);return 1;}
        }
    }
}
