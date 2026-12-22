using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
namespace QingJian
{
    internal static class CleanupPlanTests
    {
        static int checks;
        static void Check(bool ok,string label){if(!ok)throw new Exception(label);checks++;}
        static Finding Temp(string title,long mb)
        {
            return new Finding(Category.Junk,title,title,"临时文件，满足条件",mb*1048576,DateTime.Now.AddDays(-8)){Recommended=true,ReviewNote="已核实"};
        }
        static int Main()
        {
            SafeStore.TestRoot=Directory.CreateDirectory(Path.GetFullPath("plan-"+Guid.NewGuid().ToString("N"))).FullName;
            try{
                var one=Temp(@"C:\Temp\one.tmp",1);var two=Temp(@"C:\Temp\two.tmp",2);
                var three=Temp(@"D:\Temp\three.tmp",9);var high=Temp(@"C:\Temp\high.tmp",42);
                high.Recommended=false;high.Selected=true;
                var unverified=Temp(@"C:\Temp\old.tmp",8);unverified.ReviewNote=null;
                var blocked=Temp(@"C:\Temp\busy.tmp",6);blocked.Protect("占用中","请关闭程序");
                var key=new Finding(Category.EmptyKey,"test",@"HKCU\SOFTWARE\Demo","无值",null,DateTime.Now);
                var set=new[]{one,two,three,high,unverified,blocked,key};
                var plan=CleanupPlan.Build(set,"C:",2*1048576);
                Check(plan.SequenceEqual(new[]{two}),"minimum number on selected drive");
                Check(CleanupPlan.Build(set,"C:",3*1048576).SequenceEqual(new[]{two,one}),"only verified recommendations");
                Check(CleanupPlan.Build(set,"C:",100*1048576).Count==2,"shortfall keeps exclusions");
                Check(CleanupPlan.Build(set,"D:",1).Single()==three,"drive filter");
                Check(!one.Selected && !two.Selected && high.Selected,"preview does not select");
                Check(CleanupPlan.Safety(blocked).Contains("占用"),"locked");
                Check(CleanupPlan.Safety(key).Contains("注册表"),"registry");
                Check(CleanupPlan.Safety(one).Contains("90") && CleanupPlan.Safety(one).Contains("核实"),"explain score");
                SafeStore.SaveExclusions(new[]{two.Path});
                Check(CleanupPlan.Build(set,"C:",2*1048576).SequenceEqual(new[]{one}),"respect protection added after scanning");
                Check(CleanupPlan.Safety(two).Contains("保护"),"avoid stale high rating");
                SafeStore.SaveExclusions(new string[0]);
                Check(CleanupPlan.Build(new[]{one,one,two},"C:",9*1048576).Count==2,"same file counted once");
                long target;
                Check(CleanupPlan.Parse("2.5",1,out target) && target==2684354560L,"decimal GB");
                foreach(var invalid in new[]{"0","-5","NaN","99.99.99","1E6","1,2","99999999999"})
                    Check(!CleanupPlan.Parse(invalid,0,out target),"reject "+invalid);
                var rows=new[]{one,two,
                    new Finding(Category.Junk,"1","1","Edge 网页缓存，样例",4*1048576L,DateTime.Now),
                    new Finding(Category.Junk,"2","2","Edge 图形缓存，样例",2*1048576L,DateTime.Now),
                    new Finding(Category.Personal,"p","p","个人文件",100L*1048576,DateTime.Now)};
                var sources=CleanupPlan.Rank(rows);
                Check(sources.Length==2 && sources[0].Contains("Edge") && sources[0].Contains("6 MB") && sources[1].Contains("3 MB"),"combined ranking for a product");
                foreach(string path in new[]{@"C:\Temp\Login Data.tmp",@"D:\Cache\keep.1pux.tmp",@"D:\.ssh\config.tmp",
                    @"C:\Temp\savedata.srm.tmp",@"D:\Temp\profile.kdb.cache",@"D:\Steam\userdata\123\state.dat",
                    @"C:\Temp\文件.docx.temp.tmp.tmp.tmp.tmp",@"D:\WeChat Files\x\Msg\Cache\photo.tmp"})
                    Check(SafeStore.Important(path,true),"always protected "+path);
                Check(!SafeStore.Important(@"C:\Temp\sample.tmp",true),"normal ephemeral file");
                Console.WriteLine("Cleanup plan checks passed: "+checks);return 0;
            }catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}
