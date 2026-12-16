using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Reflection;

namespace QingJian
{
    internal static class MaintenanceTests
    {
        static void Check(bool yes,string why){if(!yes)throw new Exception(why);}
        [STAThread] static int Main(string[] args)
        {
            try
            {
                SafeStore.TestRoot=Path.GetFullPath("health-tests-"+Guid.NewGuid().ToString("N").Substring(0,7));
                Check(Desktop.CompareRelease(Assembly.GetExecutingAssembly().GetName().Version.ToString()).Contains("相同"),"same version");
                Check(Desktop.CompareRelease("20.0.0").Contains("新"),"higher");
                Check(Desktop.CompareRelease("1.2.0").Contains("早"),"lower");
                var addr=ReleaseFeed.Endpoint("https://example.org/releases/latest.txt");
                var abc="BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD";
                var manifest=ReleaseFeed.Parse(addr,"2.1.0\r\n"+abc+"\r\n"+abc.ToLowerInvariant()+"\r\n");
                Check(manifest.Version>new Version("2.0.0.0") && manifest.Portable==abc && manifest.Setup==abc,"feed");
                foreach(string url in new[]{"http://example.com/","file:///C:/","https://user@example.org/file"})
                {
                    try{ReleaseFeed.Endpoint(url);throw new Exception("invalid address allowed");}catch(IOException){}
                }
                string target=SafeStore.TestRoot+".bin";
                try{ReleaseFeed.VerifyAndSave(new byte[]{1,2,3},abc,target);}catch(IOException){}
                Check(!File.Exists(target),"hash mismatch");
                ReleaseFeed.VerifyAndSave(new byte[]{97,98,99},abc,target);
                Check(File.ReadAllText(target)=="abc","verified");
                string next=target+".next",backup=target+".old";
                File.WriteAllText(next,"replacement");
                ProgramUpdate.Swap(target,next,backup);
                Check(File.ReadAllText(target)=="replacement" && File.ReadAllText(backup)=="abc","portable update, original retained");
                try{ProgramUpdate.Swap(target,next,backup+".rollback");throw new Exception("missing next");}catch(IOException){}
                Check(File.ReadAllText(target)=="replacement" && !File.Exists(backup+".rollback"),"rollback");
                try{manifest.RequireUpgrade();throw new Exception("custom feed cannot install");}catch(IOException){}
                try{ReleaseFeed.Parse(new Uri(ReleaseFeed.DefaultUrl),"99.1.0.0\n"+abc+"\n"+abc);throw new Exception("unsigned default");}catch(IOException){}
                if(args.Contains("--channel"))
                {
                    var publicFeed=ReleaseFeed.Check(ReleaseFeed.Site+"/latest.txt",CancellationToken.None).GetAwaiter().GetResult();
                    Console.WriteLine("2.0-compatible channel returned "+publicFeed.Version);
                }
                try{ReleaseFeed.VerifyAndSave(new byte[]{97,98,99},abc,target);throw new Exception("overwrite");}catch(IOException){}
                if(args.Contains("--live"))
                {
                    dynamic service=Desktop.Scheduler();
                    string summary;
                    Desktop.HasTask((object)service.GetFolder(@"\"),out summary);
                    dynamic def=Desktop.HealthDefinition((object)service,DateTime.Now.AddMinutes(6));
                    Check((string)def.Actions[1].Arguments=="--scheduled-health" && (int)def.Principal.RunLevel==0 &&
                        (int)def.Principal.LogonType==3 && (int)def.Triggers.Count==1 && (int)def.Actions.Count==1,"daily local task");
                    Console.WriteLine("Task Scheduler read and in-memory task definition verified, nothing registered.");
                    Desktop.Scheduled();
                    string report=SafeStore.Read("health.log");
                    Check(report.Contains("定时体检") && report.Contains("设备") && report.Contains("垃圾文件"),"scheduled report");
                    Console.WriteLine("Local health report OK");
                }
                Console.WriteLine("Maintenance passed.");
                return 0;
            }
            catch(Exception e){Console.WriteLine(e);return 1;}
        }
    }
}
