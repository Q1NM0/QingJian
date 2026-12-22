using System;
using System.IO;
using System.Linq;
using System.Threading;
namespace QingJian
{
    internal static class IncrementalTests
    {
        static int count;
        static void Check(bool value,string label){if(!value)throw new Exception(label);count++;}
        static ScanContext Scan(string local,DateTime now,bool enabled=true)
        {
            var c=new ScanContext(new Options{MinAgeDays=7},CancellationToken.None){UseCache=enabled};
            c.BeginFileIndex();
            FileScanner.ScanAt(c,local,null,now);
            c.FinishFileIndex();return c;
        }
        static int Main()
        {
            try{
                string root=Directory.CreateDirectory(Path.GetFullPath("rescan-"+Guid.NewGuid().ToString("N"))).FullName;
                SafeStore.TestRoot=Path.Combine(root,"data");
                var temp=Directory.CreateDirectory(Path.Combine(root,"Temp")).FullName;
                var file=Path.Combine(temp,"demo.tmp");
                File.WriteAllText(file,"abc");
                var now=DateTime.UtcNow.AddDays(2);
                var a=Scan(root,now);
                Check(a.Results.Count==0 && a.ReusedFiles==0,"first pass");
                var b=Scan(root,now);Check(b.ReusedFiles==1 && b.Results.Count==0,"unchanged");
                File.WriteAllText(file,"longer");
                Check(Scan(root,now).ReusedFiles==0,"changed");
                Check(Scan(root,now,false).ReusedFiles==0,"full opt out");
                var old=Scan(root,now.AddDays(10));Check(old.Results.Count==1 && old.ReusedFiles==0,"age boundary");
                var next=Scan(root,now.AddDays(10));Check(next.Results.Count==1 && next.Results[0].Title=="demo.tmp","live candidate");
                for(int i=0;i<7;i++)Scan(root,now);
                Check(!SafeStore.Read(ScanMemo.FileName).Contains("demo.tmp"),"no raw names");
                SafeStore.Write(ScanMemo.FileName,"truncated");
                Check(Scan(root,now).ReusedFiles==0,"bad cache");
                int full=0;
                for(int i=0;i<6;i++)if(Scan(root,now).ReusedFiles==0)full++;
                Check(full==1,"periodic full pass");
                Console.WriteLine("Incremental checks passed "+count);return 0;
            }catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}
