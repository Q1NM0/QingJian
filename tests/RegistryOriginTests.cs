using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace QingJian
{
    // Synthetic projections of named EventData fields. No live logs or registry writes.
    internal static class RegistryOriginTests
    {
        const string Sid="S-1-5-21-1-2-3-1001";
        const string Key=@"HKCU\SOFTWARE\Example\Options";
        const string Target=@"HKU\"+Sid+@"\Software\Example\Options";
        const string App=@"C:\Program Files\Example\Desktop.exe";
        static readonly DateTime Now=new DateTime(2025,1,6,14,5,32,DateTimeKind.Utc);
        static int count;

        static void Check(bool good,string label)
        {
            if(!good)throw new Exception(label);
            count++;
        }
        static RegistryOrigin.Entry Create(string target=Target,string image=App,int seconds=-10,string action="CreateKey")
        {
            var time=Now.AddSeconds(seconds);
            return new RegistryOrigin.Entry{TimeUtc=time,Target=target,Image=image,Action=action,
                Created=time.ToString("yyyy-MM-dd HH:mm:ss.fff",CultureInfo.InvariantCulture)};
        }
        static RegistryOrigin Find(params RegistryOrigin.Entry[] rows)
        {
            var since=new Dictionary<string,DateTime>{{Key,Now.AddMinutes(-1).ToLocalTime()}};
            return RegistryOrigin.Read(since,CancellationToken.None,Sid,Now,
                (audit,from,to)=>audit?new RegistryOrigin.Entry[0]:rows)[Key.ToLowerInvariant()];
        }
        static int Main()
        {
            try{Run();Console.WriteLine("Registry origin checks passed: "+count);return 0;}
            catch(Exception ex){Console.Error.WriteLine(ex.Message);return 1;}
        }
        static void Run()
        {
            var entry=Find(Create());
            Check(entry.Level=="已确认" && entry.Description.Contains(App) && entry.Description.Contains("Sysmon 12") &&
                entry.Description.Contains(Now.AddSeconds(-10).ToLocalTime().ToString("HH:mm:ss",CultureInfo.InvariantCulture)),
                "exact path create after deletion must identify process, evidence and local time");
            Check(Find(Create(image:"-"),Create()).Level=="无法确定","a later unknown writer invalidates previous attribution");
            Check(Find(Create(action:"DeleteKey"),Create()).Level=="无法确定","delete invalidates an older create");
            Check(Find(Create(image:@"C:\Windows\System32\svchost.exe"),Create()).Description.Contains("宿主"),
                "keep the most recent create, do not guess a service");
            foreach(string wrong in new[]{Key,Target.Replace(Sid,Sid+"0"),Target.Replace(Sid,Sid+"_Classes"),
                Target.Replace("Example","WOW6432Node\\Example"),Target.Substring(0,Target.LastIndexOf('\\')),
                Target+"2",Target+"\\subkey",null})
                Check(Find(Create(wrong)).Level=="无法确定","ignore foreign, ambiguous or partial paths");
            Check(Find(Create(@"HKEY_USERS\"+Sid+@"\Software\EXAMPLE\options")).Level=="已确认","long root spelling");
            foreach(string action in new[]{"DeleteValue","RenameValue","SetValue","OpenKey","DeleteKey",null})
                Check(Find(Create(action:action)).Level=="无法确定","wrong operation");
            foreach(string invalid in new[]{null,"","Desktop.exe",@"\\machine\path\app.exe","C:\\Example\\A\nB.exe",
                "C:\\Example\\A\u202eb.exe",@"C:\bin\..\app.exe",@"C:\bin\app.exe --option"})
                Check(Find(Create(image:invalid)).Level=="无法确定","broken or misleading path");
            foreach(int offset in new[]{-61,-60,1})
                Check(Find(Create(seconds:offset)).Level=="无法确定","check exact time against deletion and scan");
            var bad=Create();
            bad.Created="2025-01-06 14:04:32.999";
            Check(Find(bad).Level=="无法确定","deletion log only has seconds precision");
            bad=Create();
            bad.TimeUtc=Now.AddMinutes(-3);
            Check(Find(bad).Level=="无法确定","ignore inconsistent timestamps");
            bad=Create();
            bad.Created=null;
            Check(Find(bad).Level=="无法确定","require the time of the operation itself");
            var since=new Dictionary<string,DateTime>{{Key,Now.AddMinutes(-1).ToLocalTime()}};
            var auditRow=Create(@"\REGISTRY\USER\"+Sid+@"\Software\Example\Options",action:"4657");
            var result=RegistryOrigin.Read(since,CancellationToken.None,Sid,Now,
                (audit,from,to)=>audit?new[]{auditRow}:new RegistryOrigin.Entry[0]);
            Check(result[Key].Level=="疑似关联" && result[Key].Description.Contains("4657") &&
                result[Key].Description.Contains("值") && result[Key].Description.Contains(App),
                "a value write never proves creation");
            result=RegistryOrigin.Read(since,CancellationToken.None,Sid,Now,
                (audit,from,to)=>audit?new[]{auditRow}:new[]{Create()});
            Check(result[Key].Level=="已确认" && result[Key].Description.Contains("Sysmon"),"prefer direct evidence");
            result=RegistryOrigin.Read(since,CancellationToken.None,Sid,Now,
                (audit,from,to)=>audit?new[]{auditRow}:new[]{Create(seconds:-4,action:"DeleteKey")});
            Check(result[Key].Level=="无法确定","a value write before a later deletion belongs to an older occurrence");
            result=RegistryOrigin.Read(since,CancellationToken.None,Sid,Now,
                (audit,from,to)=>audit?new[]{auditRow}:new[]{Create(seconds:-21,action:"DeleteKey")});
            Check(result[Key].Level=="疑似关联","keep value writes strictly after the latest deletion");
            auditRow.Target=auditRow.Target.Replace(Sid,Sid+"1");
            result=RegistryOrigin.Read(since,CancellationToken.None,Sid,Now,
                (audit,from,to)=>audit?new[]{auditRow}:new RegistryOrigin.Entry[0]);
            Check(result[Key].Level=="无法确定","other account in security log");
            var machine=@"HKLM\SOFTWARE\WOW6432Node\Example\Options";
            since[machine]=Now.AddDays(-30).ToLocalTime();
            int scans=0;
            result=RegistryOrigin.Read(since,CancellationToken.None,Sid,Now,
                delegate(bool audit,DateTime from,DateTime to) {
                    scans++;
                    if(from!=Now.AddDays(-7) || to!=Now)throw new Exception("unbounded log window");
                    return audit?new[]{Create(@"\REGISTRY\MACHINE\SOFTWARE\WOW6432Node\Example\Options",action:"4657")}:
                        new[]{Create(),Create(machine,seconds:-8*86400)};
                });
            Check(result.Count==2 && scans==2 && result[Key].Level=="已确认" &&
                result[machine].Level=="疑似关联","single bounded request per channel, reject stale records");
            result=RegistryOrigin.Read(since,CancellationToken.None,null,Now,
                (audit,from,to)=>audit?new RegistryOrigin.Entry[0]:new[]{Create(),Create(machine)});
            Check(result[machine].Level=="已确认" && result[Key].Level=="无法确定","unknown account cannot claim HKCU");
            result=RegistryOrigin.Read(since,CancellationToken.None,Sid,Now,
                delegate(bool audit,DateTime from,DateTime to) {
                    if(audit)throw new UnauthorizedAccessException("sensitive detail");
                    throw new EventLogNotFoundException();
                });
            Check(result[Key].Description.Contains("权限") && result[Key].Description.Contains("Sysmon") &&
                !result[Key].Description.Contains("sensitive detail"),"unavailable channels give actionable reasons");
            int consumed=0;
            result=RegistryOrigin.Read(since,CancellationToken.None,Sid,Now,
                (audit,from,to)=>Enumerable.Repeat(Create("unrelated"),4096).Select(e=>{consumed++;return e;}));
            Check(consumed<=2560 && result[Key].Description.Contains("上限"),"shared per-channel caps across keys");
            bool cancelled=false;
            try{RegistryOrigin.Read(since,new CancellationToken(true),Sid,Now,(audit,from,to)=>new RegistryOrigin.Entry[0]);}
            catch(OperationCanceledException){cancelled=true;}
            Check(cancelled,"cancel before opening the channels");
            Check(RegistryOrigin.Read(new Dictionary<string,DateTime>(),CancellationToken.None).Count==0,"empty scan");
            var missing=RegistryOrigin.Read(new Dictionary<string,DateTime>{{Key,DateTime.MinValue}},CancellationToken.None);
            Check(missing[Key].Level=="无法确定","skip unknown deletion time");
            var query=RegistryOrigin.WindowFilter(false,Now.AddMinutes(-1),Now);
            Check(query.Contains("EventID=12") && query.Contains("Microsoft-Windows-Sysmon") &&
                query.Contains("2025-01-06T14:04:32") && query.Contains("2025-01-06T14:05:32"),
                "restrict the query to named provider, event type and UTC time window");
            query=RegistryOrigin.WindowFilter(true,Now.AddMinutes(-1),Now);
            Check(query.Contains("EventID=4657") && query.Contains("Microsoft-Windows-Security-Auditing"),"value audit query");
        }
    }
}
