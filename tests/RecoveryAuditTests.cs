using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace QingJian
{
    internal static class RecoveryAuditTests
    {
        static int checks;
        static void Check(bool ok,string title){if(!ok)throw new Exception(title);checks++;}
        static RecoveryAudit Audit(CleanupBatch batch)
        {
            return RecoveryAudit.Read(batch,new RegistryGuard.Undo[0],false,CancellationToken.None);
        }
        static int Main()
        {
            string root=Directory.CreateDirectory(Path.GetFullPath("audit-"+Guid.NewGuid().ToString("N").Substring(0,8))).FullName;
            SafeStore.TestRoot=Path.Combine(root,"data");
            try
            {
                string original=Path.Combine(root,"sample.tmp");
                File.WriteAllText(original,"abc");
                CleanupBatch batch;
                using(batch=CleanupBatch.Begin("清理前快照",new[]{original})){
                    Check(batch.Preview().Contains(original),"inventory before change");
                    SafeStore.Put(original,3,File.GetLastWriteTimeUtc(original),"sample");
                }
                var check=Audit(batch);
                Check(check.Files==1 && check.Failed.Count==0 && check.Keys==0 && check.Bytes==3,"single verified file");
                string folder=Directory.CreateDirectory(Path.Combine(RegistryGuard.Backups,"20261222-111111-"+batch.Id)).FullName;
                string reg=Path.Combine(folder,"0001-空项.reg");
                var key=new RegistryGuard.Undo{Original=@"HKCU\SOFTWARE\AuditTest"+Guid.NewGuid().ToString("N"),BatchId=batch.Id};
                RegistryGuard.SaveCopy(reg,"Windows Registry Editor Version 5.00\r\n\r\n["+RegistryGuard.FullName(key.Original)+"]\r\n\r\n");
                EmptyKeyRecovery.Record(key,reg);
                var resumed=RecoveryAudit.Read(batch,new[]{key},false,CancellationToken.None);
                Check(resumed.Keys==1 && resumed.SessionKeys==0 && resumed.ReceiptErrors==0,"deduplicate matching session and persistent record");
                if(!EmptyKeyRecovery.IsElevated())Check(Audit(batch).Keys==1,"recognize receipt without restoring registry");
                File.AppendAllText(reg,"tamper");
                resumed=RecoveryAudit.Read(batch,new[]{key},false,CancellationToken.None);
                Check(resumed.Keys==1 && resumed.SessionKeys==1 && resumed.ReceiptErrors==1,"corrupt receipt leaves only in-memory undo");
                Check(Audit(batch).Keys==0,"reject corrupt receipt across sessions");
                int errors;
                var entry=SafeStore.List(out errors).Single();
                Check(File.Exists(entry.Payload) && !File.Exists(original),"read only");
                SafeStore.SaveExclusions(new[]{original});
                Check(Audit(batch).Failed.Count==1,"protected original");
                SafeStore.SaveExclusions(new string[0]);
                File.WriteAllText(original,"new");
                check=Audit(batch);
                Check(check.Files==0 && check.Failed.Single().Contains("同名"),"detect conflict without overwriting");
                Check(File.ReadAllText(original)=="new","preserved conflict");
                File.Delete(original);
                try{RecoveryAudit.Read(batch,new RegistryGuard.Undo[0],false,new CancellationToken(true));throw new Exception("missing cancel");}
                catch(OperationCanceledException){}
                File.WriteAllText(entry.Payload,"bad");File.SetLastWriteTimeUtc(entry.Payload,DateTime.FromFileTimeUtc(entry.Time));
                check=Audit(batch);
                Check(check.Files==0 && check.Failed.Single().Contains("校验"),"content tamper rejected");
                Check(File.ReadAllText(entry.Payload)=="bad","no mutation");
                var raw=File.ReadAllBytes(batch.FileName);
                File.WriteAllBytes(batch.FileName,raw.Take(raw.Length-1).ToArray());
                bool refused=false;
                try{Audit(batch);}catch(IOException){refused=true;}
                Check(refused,"truncated inventory rejected");
                Console.WriteLine("Recovery audit checks passed: "+checks);return 0;
            }
            catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}
