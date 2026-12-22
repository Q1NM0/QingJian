using System;
using System.IO;
using System.Reflection;
using System.Threading;

namespace QingJian
{
    internal static class LeanScanTests
    {
        static int checks;
        static void Expect(bool ok,string reason){if(!ok)throw new Exception(reason);checks++;}
        static int Main()
        {
            try
            {
                SafeStore.TestRoot=Directory.CreateDirectory(Path.GetFullPath("lean-"+Guid.NewGuid().ToString("N"))).FullName;
                var mode=new ScanControl(CancellationToken.None);
                SafeStore.Write("duration-test.txt","120");
                Expect(mode.LoadEstimate("test")==120,"old time only");
                mode.SaveEstimate("test",10000);
                var loaded=new ScanControl(CancellationToken.None);
                Expect(loaded.LoadEstimate("test")>0 && loaded.PriorCount==10000,"timing round trip");
                SafeStore.Write("duration-test.txt","-5|300");
                Expect(loaded.LoadEstimate("test")==0 && loaded.PriorCount==0,"invalid history");
                Expect(mode.LoadEstimate(null)==0 && mode.PriorCount==0,"unnamed scope");
                var window=new ScanPace();
                Expect(window.Update(0,0,1000)<0,"no evidence yet");
                Expect(window.Update(1,100,1000)==9,"observed throughput");
                double faster=window.Update(2,300,1000);
                Expect(faster>0 && faster<7,"accelerating");
                Expect(window.Update(3,310,1000)>faster,"slowing");
                Expect(window.Update(6,310,1000)<0,"stalled");
                Expect(window.Update(7,1100,1000)<0,"current scope grew");
                var digest=new ScanControl(CancellationToken.None);
                digest.BeginDigests(100);digest.Compared=10;digest.Rate(0,0);
                double old=digest.ProgressPercent;
                digest.Compared=20;digest.Rate(0,0);
                Expect(old>0 && digest.ProgressPercent>old && digest.ProgressPercent<30,"first hash progress continuous");
                digest.Paused=true;double frozen=digest.ProgressPercent;digest.Compared=21;
                Expect(digest.Rate(0,0).Contains("已暂停") && digest.ProgressPercent==frozen,"pause progress");
                digest.Paused=false;digest.Compared=100;
                Expect(digest.Rate(0,0).Contains("正在汇总") && digest.ProgressPercent==97,"end phase");
                Expect(ScanControl.LimitWorkers(4,true,false)==1 && ScanControl.LimitWorkers(4,false,true)==1 &&
                    ScanControl.LimitWorkers(2,false,false)==2,"machine and load ceiling");
                var cts=new CancellationTokenSource();
                var scan=new ScanContext(new Options(),cts.Token){UseCache=true};
                scan.BackgroundPaused=delegate{cts.Cancel();return true;};
                scan.Run();
                var memo=typeof(ScanContext).GetField("memo",BindingFlags.Instance|BindingFlags.NonPublic);
                Expect(scan.Cancelled && memo.GetValue(scan)==null,"cancelled index released");
                Expect(!File.Exists(Path.Combine(SafeStore.Data,ScanMemo.FileName)),"never store cancelled data");
                var storage=new StorageScan(StorageMode.Duplicate,CancellationToken.None);
                var paths=(System.Collections.Generic.HashSet<string>)typeof(StorageScan)
                    .GetField("seen",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(storage);
                paths.Add("dummy");
                storage.Roots.Add("D:\\");
                storage.ReleaseScratch();
                Expect(paths.Count==0 && storage.Roots.Count==1 && storage.Items.Count==0,"scratch release retains scope");
                var f=Path.Combine(SafeStore.TestRoot,"only.tmp");File.WriteAllText(f,"abc");
                var item=new FileInfo(f);
                DateTime limit=DateTime.UtcNow.AddDays(-5);
                var first=new ScanContext(new Options(),CancellationToken.None){UseCache=true};
                first.BeginFileIndex();
                ScanMemo.Key key;
                Expect(!first.SkipKnown(item,"one",limit,out key),"first lookup");
                first.StoreMiss(key); first.FinishFileIndex();
                var next=new ScanContext(new Options(),CancellationToken.None){UseCache=true};
                next.BeginFileIndex();
                Expect(!next.SkipKnown(item,"two",limit,out key),"category mismatch");
                Expect(next.SkipKnown(item,"one",limit,out key),"matching item");
                next.FinishFileIndex();
                var bulk=new ScanContext(new Options(),CancellationToken.None){UseCache=true};
                bulk.BeginFileIndex();
                for(int i=0;i<8192;i++)
                {
                    bulk.SkipKnown(item,"simulated-kind-"+i,limit,out key);bulk.StoreMiss(key);
                }
                bulk.FinishFileIndex();
                int size=SafeStore.Read(ScanMemo.FileName).Length;
                Expect(size>300000 && size<=360000,"index cap");
                var repeat=new ScanContext(new Options(),CancellationToken.None){UseCache=true};
                repeat.BeginFileIndex();
                Expect(repeat.SkipKnown(item,"simulated-kind-8191",limit,out key),"last entry");
                repeat.FinishFileIndex();
                Console.WriteLine("Lean scan checks passed "+checks);return 0;
            }catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}
