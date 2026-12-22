using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace QingJian
{
    internal enum HealthMetric { Disk, Drivers, Events, Memory, Cleanup }

    // Compare score categories, never infer fixes to specific devices or causes from a score change.
    internal static class HealthReview
    {
        internal static string Level(CheckReport r)
        {
            if(!r.Complete)return "检查未完成";
            if(r.Free<5 || r.Missing>0 || r.Memory>=95 || r.Events>1)return "需要处理";
            return r.Score<100?"建议关注":"正常";
        }
        internal static IEnumerable<HealthMetric> Plan(CheckReport r)
        {
            if(r.Free<0 || r.DiskLoss>0 || r.DiskIncomplete)yield return HealthMetric.Disk;
            if(r.Missing<0 || r.DeviceLoss>0)yield return HealthMetric.Drivers;
            if(r.Events<0 || r.EventLoss>0)yield return HealthMetric.Events;
            if(r.Memory<0 || r.MemoryLoss>0)yield return HealthMetric.Memory;
        }
        internal static string Name(HealthMetric m)
        {
            switch(m)
            {
                case HealthMetric.Disk:return "磁盘空间";
                case HealthMetric.Drivers:return "设备驱动";
                case HealthMetric.Events:return "系统事件";
                case HealthMetric.Memory:return "内存占用";
                default:return "垃圾清理";
            }
        }
        internal static string Compare(CheckReport previous,CheckReport current)
        {
            if(previous==null || previous.Date.ToUniversalTime()>=current.Date.ToUniversalTime())return "";
            if(!previous.Complete || !current.Complete)return "有一次检查未完成，暂不比较评分。";
            var before=Plan(previous).ToArray();
            var after=Plan(current).ToArray();
            var added=after.Except(before).Select(Name).ToArray();
            var removed=before.Except(after).Select(Name).ToArray();
            int delta=current.Score-previous.Score;
            var result=new List<string>{"较上次"+(delta==0?"评分不变":(delta>0?"提高 ":"降低 ")+Math.Abs(delta)+" 分")};
            if(added.Length>0)result.Add("新增扣分项    "+String.Join("、",added));
            if(removed.Length>0)result.Add("已解决的扣分项    "+String.Join("、",removed));
            if(previous.Events>0 && current.Events>0 && previous.Events!=current.Events)
                result.Add("关键事件    "+previous.Events+" → "+current.Events+" 条");
            if(previous.Missing>0 && current.Missing>0 && previous.Missing!=current.Missing)
                result.Add("缺少驱动    "+previous.Missing+" → "+current.Missing+" 台");
            if(previous.DiskLoss>0 && current.DiskLoss>0 && previous.Free!=current.Free)
                result.Add("最低可用空间    "+previous.Free+"% → "+current.Free+"%");
            if(previous.MemoryLoss>0 && current.MemoryLoss>0 && previous.Memory!=current.Memory)
                result.Add("内存占用    "+previous.Memory+"% → "+current.Memory+"%");
            return String.Join("    ·    ",result);
        }
        internal static string Expiry(CheckReport report,DateTime nowUtc)
        {
            if(report.Events<=0 || !report.LastEventUtc.HasValue)return "";
            return Expiry(report.LastEventUtc.Value,report.Events,nowUtc);
        }
        internal static string Expiry(DateTime stamp,int count,DateTime nowUtc)
        {
            if(stamp.Kind!=DateTimeKind.Utc || stamp>nowUtc || stamp>DateTime.MaxValue.AddHours(-25))return "";
            DateTime end=stamp.AddHours(24);
            if(end<nowUtc)return "本次记录已超过 24 小时，可重新体检查看最新评分。";
            // Inclusive lower bound: even an event on the minute must be older than 24 h.
            return "预计 "+end.AddMinutes(1).ToLocalTime().ToString("MM-dd HH:mm",CultureInfo.InvariantCulture)+
                " 后重新体检，"+(count==1?"这条记录":"这 "+count+" 条记录")+"将不再扣分。";
        }

        static string Value(HealthMetric metric,CheckReport sample)
        {
            switch(metric)
            {
                case HealthMetric.Disk:return sample.Free<0?null:"最低可用 "+sample.Free+"%";
                case HealthMetric.Drivers:return sample.Missing<0?null:sample.Missing+" 台缺少驱动";
                case HealthMetric.Events:return sample.Events<0?null:"近 24 小时 "+sample.Events+" 条关键事件";
                default:return sample.Memory<0?null:"已使用 "+sample.Memory+"%";
            }
        }
        internal static string Retry(CheckReport original,CancellationToken token,Action<HealthMetric,CheckReport,CancellationToken> read)
        {
            var rows=new List<string>();
            foreach(var metric in Plan(original))
            {
                token.ThrowIfCancellationRequested();
                var sample=new CheckReport();
                string value=null;
                try{read(metric,sample,token);value=Value(metric,sample);}
                catch(OperationCanceledException){throw;}
                catch(Exception){ }
                token.ThrowIfCancellationRequested();
                rows.Add(Name(metric)+"    "+(value==null?"未能复查":value+(Plan(sample).Contains(metric)?"，仍需关注":"，当前正常")));
                if(metric==HealthMetric.Events && value!=null && sample.Events>0)
                {
                    string expiry=Expiry(sample,DateTime.UtcNow);
                    if(expiry.Length>0)rows.Add(expiry);
                }
            }
            return String.Join("\n",rows);
        }
    }

    internal static partial class MachineHealth
    {
        // No scan context, traversal, stored score changes, network search or scheduled task.
        internal static void CheckOne(HealthMetric metric,CheckReport sample,CancellationToken token)
        {
            switch(metric)
            {
                case HealthMetric.Disk:
                    int free=101;
                    foreach(string root in DiskCatalog.ReadyRoots())
                    {
                        token.ThrowIfCancellationRequested();
                        var drive=new DriveInfo(root);
                        free=Math.Min(free,(int)Math.Floor(100.0*drive.AvailableFreeSpace/Math.Max(1,drive.TotalSize)));
                    }
                    if(free<=100)sample.Free=free;
                    break;
                case HealthMetric.Drivers:
                    var inventory=DriverInventory.Read(token);
                    if(inventory.Complete && inventory.Devices.Count>0)sample.Missing=inventory.Devices.Count(x=>x.ProblemCode==28);
                    break;
                case HealthMetric.Memory:
                    double? load;
                    ReadMemory(out load);
                    if(load.HasValue)sample.Memory=(int)Math.Floor(load.Value);
                    break;
                case HealthMetric.Events:
                    var log=ReadIssues("System",token,sample.Date);
                    if(log.Available){sample.Events=log.Critical;sample.LastEventUtc=log.LastEventUtc;}
                    break;
            }
        }
    }
}
