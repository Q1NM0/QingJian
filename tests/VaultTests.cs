using System;
using System.IO;
using System.Linq;
namespace QingJian
{
    internal static class VaultTests
    {
        static void Check(bool yes,string text){if(!yes)throw new Exception(text);}
        static void Block(Action task){try{task();}catch{return;}throw new Exception("unexpected success");}
        static void Main()
        {
            string here=Path.GetFullPath("沙箱-"+Guid.NewGuid().ToString("N").Substring(0,8));
            Directory.CreateDirectory(here);
            SafeStore.TestRoot=Path.Combine(here,"data");
            string a=Path.Combine(here,"原文件.txt");File.WriteAllText(a,"first");
            var original=File.GetLastWriteTimeUtc(a);
            SafeStore.SaveExclusions(new[]{a});
            Check(SafeStore.IsProtected(a) && !SafeStore.IsProtected(a+".2"),"exact");
            Block(()=>SafeStore.Put(a,5,original,"protected"));
            SafeStore.SaveExclusions(new[]{here});
            Check(SafeStore.IsProtected(a) && !SafeStore.IsProtected(here+"s"),"subtree");
            SafeStore.SaveExclusions(new string[0]);
            Block(()=>SafeStore.Put(a,6,original,"changed"));
            using(File.OpenRead(a))Block(()=>SafeStore.Put(a,5,original,"locked"));
            SafeStore.Put(a,5,original,"普通文件");
            int errors;
            var e=SafeStore.List(out errors).Single();
            Check(!File.Exists(a)&&e.Original==a&&errors==0,"isolated");
            File.WriteAllText(a,"other");
            Block(()=>SafeStore.Finish(e,false));
            Check(File.ReadAllText(a)=="other" && File.Exists(e.Payload),"never overwrite");
            File.Delete(a);
            SafeStore.Finish(e,false);
            Check(File.ReadAllText(a)=="first","restored");
            SafeStore.Put(a,5,File.GetLastWriteTimeUtc(a),"测试释放");
            e=SafeStore.List(out errors).Single();
            SafeStore.Finish(e,true);
            Check(SafeStore.List(out errors).Count==0 && !File.Exists(e.Payload) && SafeStore.Read("operations.tsv").Contains("彻底清理"),"purge");
            File.WriteAllText(a,"first");
            SafeStore.Put(a,5,File.GetLastWriteTimeUtc(a),"测试篡改");
            e=SafeStore.List(out errors).Single();
            File.WriteAllText(e.Payload,"other");File.SetLastWriteTimeUtc(e.Payload,DateTime.FromFileTimeUtc(e.Time));
            Block(()=>SafeStore.Finish(e,false));Block(()=>SafeStore.Finish(e,true));
            Check(File.Exists(e.Payload),"tampered");
            Console.WriteLine("Vault checks passed on synthetic files only");
        }
    }
}
