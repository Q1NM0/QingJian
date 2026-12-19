using System;
using System.IO;
using System.Threading;

namespace QingJian
{
    internal static class DeletedKeyIndexTests
    {
        const string User=@"HKCU\SOFTWARE\Google\Chrome\Extensions";
        const string Machine=@"HKLM\SOFTWARE\WOW6432Node\Google\Chrome\Extensions";
        static int checks;
        static void Check(bool pass,string reason)
        {
            if(!pass)throw new InvalidOperationException(reason);
            checks++;
        }
        static void Isolate()
        {
            SafeStore.TestRoot=Directory.CreateDirectory(Path.GetFullPath("deleted-"+Guid.NewGuid().ToString("N"))).FullName;
        }
        static RegistryGuard.Undo Backup(string path,bool receipt)
        {
            string id=Guid.NewGuid().ToString("N");
            string folder=Directory.CreateDirectory(Path.Combine(RegistryGuard.Backups,"20260103-010203-"+id)).FullName;
            string file=Path.Combine(folder,"0001-空项.reg");
            RegistryGuard.SaveCopy(file,"Windows Registry Editor Version 5.00\r\n\r\n["+RegistryGuard.FullName(path)+"]\r\n\r\n");
            var undo=new RegistryGuard.Undo{Original=path,BatchId=id};
            if(receipt)EmptyKeyRecovery.Record(undo,file);
            return undo;
        }
        static void Success(RegistryGuard.Undo undo)
        {
            string file=Path.Combine(RegistryGuard.Backups,"20260103-010203-"+undo.BatchId,"0001-空项.reg");
            SafeStore.History("注册表备份",undo.Original+"    "+file);
        }
        static void Run()
        {
            Isolate();
            string badge;
            var user=Backup(User,true);
            var index=DeletedKeyIndex.Read(CancellationToken.None);
            string note=index.Explain(User.ToUpperInvariant(),out badge);
            Check(badge=="再次出现" && note.Contains("1 次"),"evidence after one committed deletion");
            Check(index.Explain(Machine,out badge)=="","separate registry views");
            EmptyKeyRecovery.MarkDone(user);
            note=DeletedKeyIndex.Read(CancellationToken.None).Explain(User,out badge);
            Check(badge=="已还原" && note.Contains("有还原记录"),"restored by user, not attributed to software");
            var machine=Backup(Machine,false);
            SafeStore.History("准备处理",Machine);
            SafeStore.History("处理未完成",Machine);
            Check(DeletedKeyIndex.Read(CancellationToken.None).Explain(Machine,out badge)=="","backup or attempt is not a commit");
            Success(user);
            Success(machine);
            var both=DeletedKeyIndex.Read(CancellationToken.None);
            Check(both.Explain(Machine,out badge).Contains("1 次") && badge=="再次出现","successful HKLM backup");
            Check(both.Explain(User,out badge).Contains("1 次") && badge=="已还原","deduplicate receipt with log");
            Check(both.Explain(Machine.Substring(0,Machine.LastIndexOf('\\')),out badge)=="","parent is not deleted child");
            Check(both.Explain(User+@"\Other",out badge)=="","child not explicitly deleted");
            Check(both.Explain(Machine.Replace(@"WOW6432Node\",""),out badge)=="","do not collapse architecture views");
            Check(both.Explain(User.Replace("Chrome","Chrome Beta"),out badge)=="","no fuzzy matches");
            Success(machine);
            Check(DeletedKeyIndex.Read(CancellationToken.None).Explain(Machine,out badge).Contains("1 次"),"repeated identical log ignored");
            SafeStore.History("还原注册表",Machine);
            Check(DeletedKeyIndex.Read(CancellationToken.None).Explain(Machine,out badge)!="" && badge=="已还原","restore without qjr");
            Isolate();
            const string sample=@"HKCU\SOFTWARE\Example    Labs\Sample App";
            SafeStore.Write("operations.tsv",
                "2025-12-24 02:03:04\t注册表备份\t0\t"+sample+@"    D:\Previous Location\Backups\20251224-020304-01234567\0001-空项.reg"+"\r\n"+
                "2025-12-25 04:05:06\t注册表备份\t0\t"+sample+@"    D:\Previous Location\Backups\20251225-040506-fedcba98\0001-空项.reg"+"\r\n");
            note=DeletedKeyIndex.Read(CancellationToken.None).Explain(sample.ToLowerInvariant(),out badge);
            Check(note.Contains("2 次") && note.Contains("04:05:06") && badge=="再次出现","old or moved data and distinct events");
            Check(!note.Contains("Previous Location"),"no data path disclosed");
            Isolate();
            var moved=Backup(User,true);
            File.SetLastWriteTime(moved.Receipt,new DateTime(2026,2,3,12,10,41));
            SafeStore.Write("operations.tsv","2026-01-03 01:02:05\t注册表备份\t0\t"+User+
                @"    C:\Old\Backups\20260103-010203-"+moved.BatchId+@"\0001-空项.reg"+"\r\n");
            note=DeletedKeyIndex.Read(CancellationToken.None).Explain(User,out badge);
            Check(note.Contains("01:02:05") && note.Contains("1 次"),"copy timestamps must not override the original log");
            Isolate();
            string log=Path.Combine(SafeStore.Data,"operations.tsv");
            SafeStore.History("注册表备份",User+@"    D:\Test\Backups\20251224-020304-01234567\0001-卸载残留.reg");
            Check(DeletedKeyIndex.Read(CancellationToken.None).Explain(User,out badge)=="","exclude value-bearing backup");
            using(File.Open(log,FileMode.Open,FileAccess.Read,FileShare.None))
                Check(DeletedKeyIndex.Read(CancellationToken.None).Explain(User,out badge)!="" && badge=="待核实","inaccessible log");
            SafeStore.History("注册表备份",User+@"    \\example\Backups\20251224-020304-01234567\0001-空项.reg");
            Check(DeletedKeyIndex.Read(CancellationToken.None).Explain(User,out badge)!="" && badge=="待核实","do not access an untrusted log path");
            Isolate();
            var bad=Backup(User,true);
            File.AppendAllText(Path.ChangeExtension(bad.Receipt,".reg"),"changed");
            Check(DeletedKeyIndex.Read(CancellationToken.None).Explain(User,out badge)!="" && badge=="待核实","receipt and backup differ");
            Isolate();
            bad=Backup(User,true);
            File.WriteAllBytes(bad.Receipt,new byte[]{1,2,3});
            Check(DeletedKeyIndex.Read(CancellationToken.None).Explain(User,out badge)!="" && badge=="待核实","damaged receipt");
            Isolate();
            bad=Backup(User,true);
            File.WriteAllText(bad.Receipt+".done","invalid");
            Check(DeletedKeyIndex.Read(CancellationToken.None).Explain(User,out badge)!="" && badge=="待核实","invalid completion marker");
            Isolate();
            File.WriteAllBytes(Path.Combine(SafeStore.Data,"operations.tsv"),new byte[]{0xfe,0xff,0xff});
            Check(DeletedKeyIndex.Read(CancellationToken.None).Explain(User,out badge)!="" && badge=="待核实","malformed log");
            Isolate();
            using(var big=File.Create(Path.Combine(SafeStore.Data,"operations.tsv")))big.SetLength(16*1024*1024+1);
            Check(DeletedKeyIndex.Read(CancellationToken.None).Explain(User,out badge)!="" && badge=="待核实","bounded log reads");
            Check(new DeletedKeyIndex().Explain(User,out badge)=="" && badge=="","empty snapshot");
            bool stopped=false;
            try{DeletedKeyIndex.Read(new CancellationToken(true));}
            catch(OperationCanceledException){stopped=true;}
            Check(stopped,"cancellation");
        }
        static int Main()
        {
            try{Run();Console.WriteLine("Deleted key history checks passed: "+checks);return 0;}
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}
