using System;
using System.Collections.Generic;
using System.Threading;

namespace QingJian
{
    // Read-only checks run on the scan worker. Cleanup independently repeats its checks on confirmation.
    internal static class ScanReview
    {
        internal delegate bool Eligibility(Finding item,int days,out bool recommended);
        internal static void Verify(ScanContext context)
        {
            Verify(context,Recycle.Eligible);
        }
        internal static void Verify(ScanContext context,Eligibility eligible)
        {
            context.Checkpoint();
            if(!context.Options.Junk && !context.Options.EmptyKey && !context.Options.Leftover)return;
            bool filesReady=false;
            EmptyKeyUsage usage=null;
            HashSet<string> ignored=null;
            if(context.Options.Junk)
            {
                try {SafeStore.ReloadExclusions(true);filesReady=true;}
                catch(Exception){context.Skip("保护名单","无法核实文件保护状态，已禁止勾选文件。");}
            }
            if(context.Options.EmptyKey || context.Options.Leftover)
            {
                try {ignored=RegistryIgnore.Load(true);}
                catch(Exception){context.Skip("忽略名单","无法核实注册表忽略状态，已禁止勾选注册表项。");}
            }
            foreach(var item in context.Results)
            {
                context.Checkpoint();
                if(item.InspectOnly || item.Category==Category.Personal)continue;
                item.ReviewNote=null;
                try
                {
                    if(item.Category==Category.Junk)
                    {
                        if(!filesReady)item.Protect("未通过","保护名单无法读取，已跳过。");
                        else if(SafeStore.IsProtected(item.Path) || SafeStore.Important(item.Path,true))
                            item.Protect("已保护","文件受保护，已跳过。");
                        else VerifyFile(item,context.Options.MinAgeDays,eligible);
                    }
                    else if(ignored==null)item.Protect("未通过","忽略名单无法读取，已跳过。");
                    else if(ignored.Contains(item.Path))item.Protect("已忽略","该项已加入忽略名单。");
                    else if(item.Category==Category.EmptyKey && EmptyKeyScanner.CanRemove(item))
                    {
                        if(usage==null)
                        {
                            context.Stage("核对空项与软件的关联");
                            usage=EmptyKeyUsage.Read(context.Token);
                        }
                        usage.Assess(item);
                    }
                    else if(item.Category==Category.Leftover && LeftoverScanner.CanRemove(item))
                        item.ReviewNote="登记信息未变，相关路径仍然缺失。请核实软件是否确已卸载。";
                    else
                        item.Protect("未通过","登记信息已变化或无法确认，已跳过。");
                }
                catch(OperationCanceledException){throw;}
                catch(Exception){item.Protect("未通过","未能核实当前状态，已跳过。");}
            }
            if(usage!=null)
            {
                context.OriginApps=usage.Inventory;
                OriginReview.Collect(context.Results,context.Token,RegistryOrigin.Read,usage.Inventory);
            }
        }
        // Prepare detached candidates so cancellation never leaves a partially updated list.
        internal static Dictionary<Finding,Finding> RetryOccupied(ScanContext context,CancellationToken token,Eligibility eligible)
        {
            token.ThrowIfCancellationRequested();
            var changes=new Dictionary<Finding,Finding>();
            if(context.Options.Folder!=null || !context.Options.Junk)return changes;
            SafeStore.ReloadExclusions(true);
            foreach(var old in context.Results)
            {
                token.ThrowIfCancellationRequested();
                if(old.Category!=Category.Junk || !old.InUse)continue;
                string reason=old.Reason;
                int end=reason.IndexOf("  文件",StringComparison.Ordinal);
                if(end>0)reason=reason.Substring(0,end);
                var item=new Finding(Category.Junk,old.Title,old.Path,reason,old.Bytes,old.ModifiedLocal){DriveJunk=old.DriveJunk};
                try
                {
                    if(!context.Options.OnSelectedDrive(item.Path) || SafeStore.IsProtected(item.Path) || SafeStore.Important(item.Path,true))
                        item.Protect("已保护","当前扫描范围或保护设置已变化，已保留。");
                    else VerifyFile(item,context.Options.MinAgeDays,eligible,true);
                }
                catch(OperationCanceledException){throw;}
                catch(Exception){item.Protect("未通过","无法再次核实文件，已保留。");}
                changes.Add(old,item);
            }
            token.ThrowIfCancellationRequested();
            return changes;
        }
        static void VerifyFile(Finding item,int days,Eligibility eligible,bool retry=false)
        {
            bool recommended,busy;
            if(!eligible(item,days,out recommended) || (item.Recommended && !recommended))
                item.Protect("未通过","文件可能已变化、不可访问或不再符合清理规则。");
            else if(!SafeStore.CheckSnapshot(item,out busy))
            {
                if(busy)item.Protect("占用中","文件正在使用。请关闭相关程序后复查。");
                else item.Protect("未通过","无法确认文件未变化且没有其他链接，已跳过。");
            }
            else
            {
                if(retry)item.Recommended=recommended && !item.DriveJunk;
                item.ReviewNote="文件符合扫描规则，大小与写入时间未变，核实时未发现占用或其他硬链接。"+
                    (item.AutoPick?"符合推荐条件。":"请确认用途后手动选择。");
            }
        }
    }
}
