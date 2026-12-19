using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace QingJian
{
    internal static class OriginReview
    {
        // Batch only protected findings with a confirmed deletion, never all registry keys.
        internal static void Collect(IEnumerable<Finding> results,CancellationToken token,
            Func<IDictionary<string,DateTime>,CancellationToken,Dictionary<string,RegistryOrigin>> read,KeyUsageInventory apps=null)
        {
            var keys=results.Where(f=>f.Category==Category.EmptyKey && f.ProtectedKey && f.OriginSince.HasValue &&
                EmptyKeyScanner.IsApplicationPath(f.Path)).ToList();
            if(keys.Count==0)return;
            var since=new Dictionary<string,DateTime>(StringComparer.OrdinalIgnoreCase);
            foreach(var f in keys)since[f.Path]=f.OriginSince.Value;
            Dictionary<string,RegistryOrigin> data=null;
            token.ThrowIfCancellationRequested();
            try {data=read(since,token);}
            catch(OperationCanceledException){throw;}
            catch(Exception){ /* Failure cannot weaken cleanup protection. */ }
            foreach(var f in keys)
            {
                token.ThrowIfCancellationRequested();
                RegistryOrigin record;
                if(data==null || !data.TryGetValue(f.Path,out record) || record==null)
                    record=new RegistryOrigin{Level="无法确定",Description="无法读取已有的创建记录。"};
                if(record.Level=="无法确定" && f.OriginLevel=="疑似关联")
                    f.OriginDetail+="\n"+record.Description;
                else
                {
                    f.OriginLevel=record.Level;
                    f.OriginDetail=(apps==null?"":apps.InstallHint(record.Image))+record.Description;
                }
            }
        }
    }
}
