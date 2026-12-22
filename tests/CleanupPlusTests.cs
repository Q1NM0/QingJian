using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;

namespace QingJian
{
    // Only the temporary fixture directories are scanned. No cleanup, registry or shell writes.
    internal static class CleanupPlusTests
    {
        static int count;
        static readonly DateTime now=DateTime.UtcNow;
        static readonly string root=Path.GetFullPath("cleanup-plus-"+Guid.NewGuid().ToString("N"));
        static readonly string local=Path.Combine(root,"Local");
        static string Create(string name)
        {
            string path=Path.Combine(local,"Temp",name);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path,"old");
            File.SetCreationTimeUtc(path,now.AddDays(-15));
            File.SetLastWriteTimeUtc(path,now.AddDays(-12));
            return path;
        }
        static void Check(bool ok,string message)
        {
            if(!ok)throw new Exception(message);
            count++;
        }
        static bool Verify(Finding f,int days,out bool suggest)
        {
            return FileScanner.Recheck(f,days,out suggest,local,null,now);
        }
        static void Retry()
        {
            string path=Create("busy.tmp");
            string keep=Create("keep.tmp");
            var c=new ScanContext(new Options {EmptyKey=false,Leftover=false},CancellationToken.None);
            Finding locked,chosen;
            using(File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None))
            {
                FileScanner.ScanAt(c,local,null,now);
                ScanReview.Verify(c,Verify);
                c.ApplyReviewedSelection();
                locked=c.Results.Single(f=>f.Path==path);
                chosen=c.Results.Single(f=>f.Path==keep);
                Check(locked.InUse && !locked.Selected && chosen.Selected,"locked fixture");
                var held=ScanReview.RetryOccupied(c,CancellationToken.None,Verify);
                Check(held.Count==1 && held[locked].InUse && !held[locked].Selectable,"busy remains blocked");
            }
            var result=ScanReview.RetryOccupied(c,CancellationToken.None,Verify);
            Check(result.Count==1 && result.ContainsKey(locked),"only occupied files");
            Check(result[locked].AutoPick && !result[locked].Selected && !result[locked].InUse,"eligible again, explicit choice required");
            Check(chosen.Selected && locked.InUse && File.ReadAllText(path)=="old","original rows and files unchanged until commit");
            c.Options.DriveRoots=new string[0];
            Check(!ScanReview.RetryOccupied(c,CancellationToken.None,Verify)[locked].Selectable,"drive excluded after scan");
            c.Options.DriveRoots=null;
            locked.DriveJunk=true;
            Check(!ScanReview.RetryOccupied(c,CancellationToken.None,Verify)[locked].AutoPick,"drive temp files never promoted");
            locked.DriveJunk=false;
            SafeStore.Write("exclude.txt",path);
            Check(ScanReview.RetryOccupied(c,CancellationToken.None,Verify)[locked].Badge=="已保护","new protection respected");
            SafeStore.Write("exclude.txt","");
            File.AppendAllText(path,"different");
            var stale=ScanReview.RetryOccupied(c,CancellationToken.None,Verify)[locked];
            Check(!stale.Selectable && !stale.InUse && !stale.Selected,"stale copy blocked");
            try{ScanReview.RetryOccupied(c,new CancellationToken(true),Verify);throw new Exception("cancel ignored");}
            catch(OperationCanceledException){count++;}
        }
        static Finding Cache(string label,long mb,int days)
        {
            return new Finding(Category.Junk,"private.tmp",Path.Combine(root,"private.tmp"),label+"，至少 7 天未修改",mb*1048576,now.AddDays(-days).ToLocalTime());
        }
        static void CacheSources()
        {
            var rows=new[]{Cache("Edge 网页缓存",40,10),Cache("Edge 网页缓存",40,11),Cache("Edge 图形缓存",30,12),
                           Cache("NVIDIA 着色器缓存",58,10),Cache("NVIDIA 着色器缓存",70,10),Cache("unknown private 缓存",90,8)};
            var sources=CleanupInsights.Sources(rows,now);
            var edge=sources.Single(f=>f.Name=="Edge");
            Check(sources.Count==2 && edge.Days==3 && edge.Bytes==110*1048576L && edge.Frequent,"known applications and large recurring writes");
            Check(!sources.Single(f=>f.Name=="NVIDIA").Frequent,"one day cannot establish frequency");
            Check(edge.After==0,"no prior cleanup proof");
            CleanupInsights.Record(new[]{rows[0],rows[5]},now.AddDays(-11));
            var record=SafeStore.Read("cache-cleaned-33.txt");
            Check(!record.Contains("private") && !record.Contains(root),"no paths or unknown labels");
            var again=CleanupInsights.Sources(rows,now).Single(f=>f.Name=="Edge");
            Check(again.After==40*1048576L,"strictly newer writes only");
            Check(CleanupInsights.Sources(rows,now).Single(f=>f.Name=="Edge").After==again.After,"no duplicates when rescanning");
            var sameProduct=Cache("Edge 图形缓存",111,8);
            Check(CleanupInsights.Sources(new[]{sameProduct},now)[0].After==0,"same application but different category");
            Check(CleanupInsights.Sources(rows,now.AddDays(100)).All(x=>x.After==0 && !x.Frequent),"expired time window");
            Check(CleanupInsights.Sources(new[]{Cache("Edge 网页缓存",130,-2)},now)[0].After==0,"future writes excluded");
            SafeStore.Write("cache-cleaned-33.txt","Edge 网页缓存|bad\nEdge 网页缓存|9223372036854775807");
            Check(CleanupInsights.Sources(rows,now).All(x=>x.After==0),"corrupt cache receipts cannot invent repeated writes");
        }
        static void Advice()
        {
            var shader=Cache("NVIDIA 着色器缓存",137,15);
            var web=Cache("Edge 网页缓存",27,15);
            var trace=Cache("用户临时目录中的日志",4,15);
            var dev=Cache("Visual Studio 组件模型缓存",1,15);
            var key=new Finding(Category.EmptyKey,"Example","Example","",null,now);
            Check(CleanupInsights.Impact(shader).Contains("卡顿"),"graphics impact");
            Check(CleanupInsights.Impact(web).Contains("下载"),"browser impact");
            Check(CleanupInsights.Impact(trace).Contains("排查"),"diagnostics impact");
            Check(CleanupInsights.Impact(dev).Contains("组件"),"developer cache");
            Check(CleanupInsights.Impact(key).Contains("注册表"),"registry impact");
            var report=CleanupInsights.Report(new[]{shader,key},2,1,true);
            Check(report.Contains("成功 2") && report.Contains("失败 2") && report.Contains("未执行 1"),"exact outcomes");
            Check(report.Contains("隔离区") && report.Contains("137 MB") && report.Contains("释放 0 B"),"not released on quarantine");
            Check(CleanupInsights.Report(new[]{web},0,0,false).Contains("回收站"),"recycled amount separated");
            var volumes=new[]{new VolumeDelta.Measurement{Before=10000,After=13072,Capacity=100000},
                new VolumeDelta.Measurement{Before=80000,After=78976,Capacity=100000}};
            Check(CleanupInsights.NetSpace(volumes).Contains("净增加 2 KB"),"observed net space separate from successful file bytes");
            volumes[1].After=70000;
            Check(CleanupInsights.NetSpace(volumes).Contains("净减少"),"other writes do not become negative release");
            volumes[1].After=-1;
            Check(CleanupInsights.NetSpace(volumes).Contains("无法"),"no fabricated release on missing drive");
            Check(CleanupInsights.NetSpace(new VolumeDelta.Measurement[0]).Contains("无法"),"no readings");
        }
        static int Main()
        {
            try
            {
                SafeStore.TestRoot=Directory.CreateDirectory(Path.Combine(root,"settings")).FullName;
                Retry();
                CacheSources();
                Advice();
                Console.WriteLine("Cleanup Plus checks passed: "+count);return 0;
            }
            catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
