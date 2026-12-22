using System;
using System.IO;
using System.Linq;
using System.Threading;
namespace QingJian
{
    internal class RetentionTests
    {
        static int count;
        static void Test(bool ok,string label){if(!ok)throw new Exception(label);count++;}
        static int Main()
        {
            SafeStore.TestRoot=Directory.CreateDirectory(Path.GetFullPath("retention-"+Guid.NewGuid().ToString("N"))).FullName;
            try{
                var time=DateTime.UtcNow;
                var items=new[]{"2.8","2.9","3.0","3.1","3.2","3.2","3.4","4.0"}.Select((v,i)=>new UpdateHistory{
                    Version=new Version(v+".0.0"),FileName="x"+i,Setup=i==0}).ToArray();
                var stale=Housekeeping.Outdated(items,new Version("3.4.0.0"),f=>time.AddDays(f=="x1"?-30:-95),time).ToList();
                Test(stale.Count==1 && stale[0].FileName=="x2","recent copies, other type and newest two versions protected");
                SafeStore.Write("health.log","history");
                SafeStore.Write("digest-v3.dat","sample");
                SafeStore.Write(ScanMemo.FileName,"sample");
                var before=Housekeeping.Indexes();
                Test(before.Count==2 && before.Sum(x=>x.Length)==12,"indexes only");
                SafeStore.Write(ScanMemo.FileName,"changed");
                Test(Housekeeping.Clear(before,false,time)==1,"changed skipped");
                Test(SafeStore.Read("health.log")=="history" && SafeStore.Read(ScanMemo.FileName)=="changed","retained");
                Test(Housekeeping.Clear(Housekeeping.Indexes(),true,time)==0,"age");
                Test(!Housekeeping.Enabled,"explicit opt in");
                Console.WriteLine("Housekeeping checks passed "+count);return 0;
            }catch(Exception e){Console.WriteLine(e);return 1;}
        }
    }
}
