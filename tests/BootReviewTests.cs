using System;
using System.Linq;
using System.Threading;
namespace QingJian
{
    internal static class BootReviewTests
    {
        static int n;
        static void Check(bool ok,string name){if(!ok)throw new Exception(name);n++;}
        static int Main(string[] args)
        {
            try
            {
                var date=new DateTime(2026,12,3,4,30,0,DateTimeKind.Utc);
                string fixture="<Event xmlns='urn:x'><EventData><Data Name='Name'>QuickMail.exe</Data><Data Name='TotalTime'>5300</Data>"+
                    "<Data Name='DegradationTime'>2140</Data><Data Name='Path'>C:\\Private\\owner.exe</Data></EventData></Event>";
                var app=BootDelay.Parse(101,date,fixture);
                Check(app!=null && app.Name=="QuickMail.exe" && app.Type=="应用" && app.Milliseconds==2140,"app");
                var driver=BootDelay.Parse(102,date.AddHours(-1),fixture.Replace("QuickMail.exe","DemoDriver.sys").Replace(">2140<",">3200<"));
                Check(driver.Type=="驱动","driver");
                var service=BootDelay.Parse(103,date,fixture.Replace("QuickMail.exe","DemoService"));
                Check(service.Type=="服务","service");
                Check(BootDelay.Parse(101,date,"bad xml")==null && BootDelay.Parse(100,date,fixture)==null,"unrelated");
                Check(BootDelay.Parse(101,date,fixture.Replace(">2140<",">0<"))==null,"no delay");
                Check(BootDelay.Parse(101,date,fixture.Replace("QuickMail.exe","D:\\User\\secret.exe"))==null,"no private name");
                var rows=BootDelay.Summary(new[]{app,service,driver,app}).ToArray();
                Check(rows.Length==3 && rows[0].Detail.Contains("DemoDriver.sys"),"largest explicit degradation first");
                Check(rows.Any(a=>a.Detail.Contains("2 条")) && !rows.Any(a=>a.Detail.Contains("Private")),"count, no paths");
                string slow="<Event><Data Name='param1'>30000</Data><Data Name='param2'>DemoService</Data></Event>";
                Check(BootDelay.Service(7009,slow)=="DemoService" && BootDelay.Service(7011,slow)=="DemoService","timeout evidence");
                Check(BootDelay.Service(7022,"<Event><Data Name='param1'>Update test</Data></Event>")=="Update test","service hang");
                Check(BootDelay.Service(7023,slow)=="" && BootDelay.Service(7009,slow.Replace("DemoService",@"C:\private\file"))=="","unsupported or private");
                if(args.Contains("--live"))
                {
                    var live=MachineHealth.Diagnostics(CancellationToken.None);
                    Console.WriteLine("Rows "+live.Count+" boot markers "+live.Count(x=>x.Group.Contains("启动"))+" denied "+live.Any(x=>x.Detail.Contains("权限"))+" service clues "+live.Count(x=>x.Detail.Contains("服务超时")));
                }
                Console.WriteLine("Boot review passed "+n);return 0;
            }
            catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}
