using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace QingJian
{
    // Check only the originals, receipts and payloads recognized by the existing
    // restore flow. Never treat a preview path or arbitrary .reg file as authority.
    internal sealed class RecoveryAudit
    {
        internal int Files,Keys,SessionKeys,IndexErrors,ReceiptErrors;
        internal long Bytes;
        internal readonly List<string> Failed=new List<string>();

        internal static RecoveryAudit Read(CleanupBatch batch,IEnumerable<RegistryGuard.Undo> current,bool elevated,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            batch.Preview(token);
            var audit=new RecoveryAudit();
            SafeStore.ReloadExclusions(true);
            var files=SafeStore.List(out audit.IndexErrors,token);
            foreach(var entry in files.Where(x=>x.BatchId==batch.Id))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    SafeStore.CheckRestore(entry,token);
                    audit.Files++;
                    audit.Bytes+=entry.Size;
                }
                catch(OperationCanceledException){throw;}
                catch(Exception ex){audit.Failed.Add(entry.Original+"    "+ex.Message);}
            }
            var keys=current.Where(x=>x.BatchId==batch.Id).ToList();
            var names=new HashSet<string>(keys.Select(x=>x.Original),StringComparer.OrdinalIgnoreCase);
            var confirmed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if(!elevated)try
            {
                foreach(var key in EmptyKeyRecovery.InBatch(batch.Id,token,out audit.ReceiptErrors))
                {
                    confirmed.Add(key.Original);
                    if(names.Add(key.Original))keys.Add(key);
                }
            }
            catch(OperationCanceledException){throw;}
            catch(Exception){audit.ReceiptErrors++;}
            var probe=new HistoryProbe();
            foreach(var key in keys)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    RegistryGuard.FullName(key.Original);
                    if(key.FromDisk)EmptyKeyRecovery.VerifyAgain(key);
                    string path=key.Original.Substring(5);
                    string parent=path.Substring(0,path.LastIndexOf('\\'));
                    bool machine=key.Original.StartsWith(@"HKLM\",StringComparison.Ordinal);
                    if(parent!="SOFTWARE" && !probe.Exists(machine,parent))throw new IOException("父项已不存在。");
                    if(probe.Exists(machine,path))throw new IOException("原位置已有同名项。");
                    if(!key.FromDisk && !confirmed.Contains(key.Original))audit.SessionKeys++;
                    audit.Keys++;
                }
                catch(Exception ex){audit.Failed.Add(key.Original+"    "+ex.Message);}
            }
            return audit;
        }
    }
}
