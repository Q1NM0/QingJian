using System;
using System.Linq;
using System.Threading;
using System.Collections.Generic;

namespace QingJian
{
    internal static class HealthReviewTests
    {
        static int count;
        static void Check(bool ok,string why){if(!ok)throw new Exception(why);count++;}
        static void Run()
        {
            var now=new DateTime(2026,1,2,3,4,5,DateTimeKind.Utc);
            var old=new CheckReport{Free=3,Missing=0,Memory=30,Events=0,Date=now.AddDays(-2)};
            var cur=new CheckReport{Free=40,Missing=0,Memory=38,Events=1,PowerEvents=1,Date=now};
            Check(HealthReview.Level(cur)=="建议关注","single event");
            Check(HealthReview.Level(old)=="需要处理","severe disk pressure");
            string diff=HealthReview.Compare(old,cur);
            Check(diff.Contains("新增") && diff.Contains("系统事件") && diff.Contains("已解决") && diff.Contains("磁盘空间"),"changed issues");
            Check(diff.Contains("25 分"),"score change");
            Check(HealthReview.Compare(null,cur)=="","first check");
            Check(HealthReview.Compare(cur,old)=="","stale time");
            var same=new CheckReport{Date=old.Date,Free=30,Missing=0,Memory=40,Events=3};
            Check(HealthReview.Compare(same,cur).Contains("3 → 1"),"changes in a continuing issue");
            cur.Memory=-1;
            Check(!HealthReview.Compare(old,cur).Contains("已解决") && HealthReview.Level(cur)=="检查未完成","missing data not resolved");
            cur.Memory=38;
            Check(HealthReview.Expiry(cur,now)=="","no fabricated expiry");
            cur.LastEventUtc=now.AddMinutes(-60);
            string end=cur.LastEventUtc.Value.AddHours(24).AddMinutes(1).ToLocalTime().ToString("MM-dd HH:mm");
            Check(HealthReview.Expiry(cur,now).Contains(end),"24 hours from actual event");
            Check(HealthReview.Expiry(cur,now.AddHours(23)).Contains(end),"inclusive equality");
            Check(HealthReview.Expiry(cur,now.AddHours(23).AddSeconds(1)).Contains("已超过"),"past window");
            cur.Events=5;
            Check(!HealthReview.Expiry(cur,now).Contains("满分"),"no guaranteed points");
            string before=cur.SaveText();
            var calls=new List<HealthMetric>();
            string review=HealthReview.Retry(cur,CancellationToken.None,(m,data,t)=>{
                calls.Add(m);data.Events=0;
            });
            Check(calls.SequenceEqual(new[]{HealthMetric.Events}),"only check event log");
            Check(review.Contains("系统事件") && review.Contains("正常"),"issue no longer reproduced");
            Check(cur.SaveText()==before && cur.Date==now,"preserve date and result");
            cur.Memory=96;cur.Missing=-1;
            calls.Clear();
            review=HealthReview.Retry(cur,CancellationToken.None,(m,data,t)=>{
                calls.Add(m);
                if(m==HealthMetric.Drivers)throw new UnauthorizedAccessException("secret");
                if(m==HealthMetric.Memory)data.Memory=92;
                if(m==HealthMetric.Events)data.Events=2;
            });
            Check(calls.Count==3 && !calls.Contains(HealthMetric.Disk),"skip healthy disks");
            Check(review.Contains("92%") && review.Contains("2 条") && review.Contains("未能") && !review.Contains("secret"),"partial outcomes");
            bool cancelled=false;
            try{HealthReview.Retry(cur,new CancellationToken(true),(m,data,t)=>{throw new Exception();});}
            catch(OperationCanceledException){cancelled=true;}
            Check(cancelled,"cancel");
            cur.Memory=42;cur.Missing=0;cur.Events=0;
            Check(HealthReview.Level(cur)=="正常" && !HealthReview.Plan(cur).Any(),"no retry when healthy");
            cur.Memory=90;cur.Free=9;
            Check(HealthReview.Plan(cur).OrderBy(x=>x).SequenceEqual(new[]{HealthMetric.Disk,HealthMetric.Memory}.OrderBy(x=>x)),"memory and disk only");
        }
        static int Main()
        {
            try{Run();Console.WriteLine("Health review passed "+count+" checks.");return 0;}
            catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
