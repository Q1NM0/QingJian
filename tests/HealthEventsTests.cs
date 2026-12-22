using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Entry=QingJian.HealthEvents.Entry;

namespace QingJian
{
    internal static class HealthEventsTests
    {
        static int checks;
        static void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException(why);
            checks++;
        }
        static int Main()
        {
            try{Run();return 0;}
            catch(Exception ex){Console.Error.WriteLine(ex.Message);return 1;}
        }
        static void Run()
        {
            var end=new DateTime(2024,6,5,12,0,0,DateTimeKind.Utc);
            var start=end.AddHours(-24);
            var report=new CheckReport{Date=end.ToLocalTime(),Events=1,Free=71,Memory=29,Missing=0};
            report=CheckReport.Parse(report.SaveText());
            string saved=report.SaveText();
            var power=new Entry(start.AddHours(3),1,"Microsoft-Windows-Kernel-Power",41);
            var other=new Entry(end,1,"Microsoft-Windows-Other",41);
            var error=new Entry(end.AddMinutes(-10),2,"Error",123);
            DateTime from=default(DateTime),until=default(DateTime);
            string text=HealthEvents.Describe(report,delegate(DateTime a,DateTime b){
                from=a;until=b;
                return new[]{new Entry(end.AddTicks(1),1,"New",987),error,power,new Entry(start.AddTicks(-1),1,"Old",456)};
            });
            Check(from.Kind==DateTimeKind.Utc && until.Kind==DateTimeKind.Utc && from==start && until==end,"saved 24-hour window");
            Check(text.Contains(power.TimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture)),"local log timestamp");
            Check(text.Contains("Kernel-Power") && text.Contains("ID 41") && text.Contains("正常关机") && text.Contains("反复"),"event 41 advice");
            Check(text.Contains("已超过 24 小时") && text.Contains("重新体检"),"expired events do not imply a continuing issue");
            DateTime fresh=DateTime.UtcNow.AddHours(-2);
            string current=HealthEvents.Describe(new CheckReport{Date=fresh,Events=1},delegate{
                return new[]{new Entry(fresh,1,"Microsoft-Windows-Kernel-Power",41)};
            });
            Check(current.Contains(fresh.AddDays(1).AddMinutes(1).ToLocalTime().ToString("MM-dd HH:mm",CultureInfo.InvariantCulture)) &&
                  current.Contains("重新体检") && !current.Contains("恢复满分"),"show next check time without promising a perfect score");
            Check(!text.Contains("987") && !text.Contains("456") && !text.Contains("123"),"ignore newer, older and non-critical records");
            Check(report.SaveText()==saved && report.Score==95,"no report changes");

            text=HealthEvents.Describe(report,delegate{return new[]{other};});
            Check(text.Contains("Other") && text.Contains("事件查看器") && !text.Contains("关机"),"same ID from different provider");
            text=HealthEvents.Describe(report,delegate{return new[]{new Entry(start,1,"Microsoft-Windows-Kernel-Power",42)};});
            Check(text.Contains("ID 42") && !text.Contains("关机"),"same provider, different ID and inclusive lower bound");
            text=HealthEvents.Describe(report,delegate{return new[]{power,other};});
            Check(!text.Contains("Kernel-Power") && !text.Contains("Other") && text.Contains("无法"),"mismatch hides unreliable attributions");
            var multiple=new CheckReport{Date=fresh,Events=2};
            text=HealthEvents.Describe(multiple,delegate{return new[]{new Entry(fresh.AddHours(-3),1,"Old",71),new Entry(fresh,1,"New",72)};});
            Check(text.Contains(fresh.AddHours(24).AddMinutes(1).ToLocalTime().ToString("MM-dd HH:mm",CultureInfo.InvariantCulture)),
                "multiple events expire after the newest record");
            multiple.PowerEvents=1;
            text=HealthEvents.Describe(multiple,delegate{return new[]{new Entry(fresh.AddHours(-3),1,"Old",71),new Entry(fresh,1,"New",72)};});
            Check(text.Contains("无法") && !text.Contains("Old"),"mismatched event kind rejects attribution");
            text=HealthEvents.Describe(report,delegate{return new Entry[0];});
            Check(text.Contains("无法"),"log no longer available");
            text=HealthEvents.Describe(report,delegate{throw new UnauthorizedAccessException("private path");});
            Check(!text.Contains("private path") && text.Contains("无法"),"denied log access");
            text=HealthEvents.Describe(report,delegate{return Enumerable.Repeat(error,199).Concat(new[]{power,other});});
            Check(text.Contains("Kernel-Power") && !text.Contains("Other"),"200-record limit includes ordinary errors");
            foreach(var source in new[]{null,@"C:\private", "private\nextra","c7fe7871-5d45-4abb-82c1-0123456789ab","USB\\VID_1234"})
            {
                text=HealthEvents.Describe(report,delegate{return new[]{new Entry(end,1,source,73)};});
                Check(text.Contains("ID 73") && (source==null || !text.Contains(source)),"suppress unexpected source");
            }
            report.Events=5;
            text=HealthEvents.Describe(report,delegate{return Enumerable.Range(1,5).Select(n=>new Entry(end.AddSeconds(-n),1,"Example",n));});
            Check(text.Contains("ID 4") && !text.Contains("ID 5") && text.Contains("4 条"),"bounded list");
            bool read=false;
            foreach(int count in new[]{0,-1})
            {
                report.Events=count;
                text=HealthEvents.Describe(report,delegate{read=true;return new Entry[0];});
                Check(!read && String.IsNullOrEmpty(text),"no lookup without critical events");
            }
            Console.WriteLine("Health event checks passed: "+checks);
        }
    }
}
