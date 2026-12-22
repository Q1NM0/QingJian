using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;

namespace QingJian
{
    // Pure comparison logic. A Windows offer is not proof of the latest OEM release.
    internal sealed class DriverChoice
    {
        public DriverOffer Offer;
        public List<DeviceDriver> Matches = new List<DeviceDriver>();
        public string Target, Reason, Block;
        public bool CanInstall { get { return String.IsNullOrEmpty(Block); } }
        public string DeviceNames { get { return Matches.Count==0 ? "设备待核对" :
            String.Join("、",Matches.Select(x=>x.Name).Distinct()); } }
        public string Current { get { return Matches.Count==0 ? "未知" :
            String.Join(" / ",Matches.Select(x=>DriverPolicy.Val(x.Version)).Distinct()); } }
        public string Info { get { return (CanInstall ? Reason : Block) + (Offer.Optional==true ? " · 可选更新" : ""); } }
        public string Recommendation
        {
            get{
                string channel=DriverCatalog.Channel(Offer.Title??"");
                if(Offer.Optional==true && !channel.Contains("测试"))channel="可选";
                return "Windows 更新    ·    "+channel+"    ·    "+
                    (!CanInstall || Matches.Count==0?"暂不建议安装，请先核对上方原因。":
                        DriverCatalog.Advice(Matches.OrderByDescending(x=>x.ProblemCode==28).First(),channel));
            }
        }
    }

    internal static class DriverPolicy
    {
        static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
        static readonly Regex Firmware = new Regex(@"firmware|uefi|\bbios\b|固件|韌體|microcode|system\s+f/w|固態韌體",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // WUA exposes DriverVerDate, not an authoritative numeric version. Only use an
        // explicit four-part title suffix as a hint, never as the identity of an update.
        static readonly Regex Suffix = new Regex(@"(?:^|\s+-\s+)([0-9]{1,6}(?:\.[0-9]{1,6}){3})\s*\z",
            RegexOptions.CultureInvariant);
        public static string Val(string s) { return String.IsNullOrWhiteSpace(s) ? "未知" : s.Trim(); }
        public static string Date(DateTime? time) { return time.HasValue ? time.Value.ToString("yyyy-MM-dd") : "未知"; }
        public static string Label(DeviceDriver d)
        {
            if (!d.ProblemCode.HasValue) return "设备状态未知";
            switch (d.ProblemCode.Value)
            {
                case 0: return "设备未报告错误";
                case 22: return "设备已禁用（代码 22）";
                case 28: return "未安装驱动（代码 28）";
                case 14: return "需要重启（代码 14）";
                default: return "设备报告代码 " + d.ProblemCode + "，请在设备管理器中核对";
            }
        }
        public static string Key(DriverOffer offer)
        {
            Guid id;
            if (!Guid.TryParse(offer.Id,out id) || id==Guid.Empty || offer.Revision<=0) return "";
            return id.ToString("D") + "." + offer.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        public static string Number(DriverOffer o)
        {
            Version parsed;
            string version=(o.Version??"").Trim();
            if (Version.TryParse(version,out parsed)) return version;
            var found=Suffix.Match(o.Title??"");
            return found.Success && Version.TryParse(found.Groups[1].Value,out parsed) ? found.Groups[1].Value : "";
        }
        static bool IdMatch(string[] ids,string id)
        {
            return !String.IsNullOrWhiteSpace(id) && ids!=null && ids.Contains(id.Trim(),Same);
        }
        public static DriverChoice Evaluate(DriverOffer o, IEnumerable<DeviceDriver> devices)
        {
            var c=new DriverChoice{Offer=o,Target=Number(o),Reason="Windows 提供了与此硬件匹配的驱动，请核对厂商和版本。"};
            var exact=devices.Where(d=>IdMatch(d.HardwareIds,o.HardwareId)).ToList();
            var compatible=devices.Where(d=>IdMatch(d.CompatibleIds,o.HardwareId) && !exact.Contains(d)).ToList();
            bool usedDate=false;
            c.Matches.AddRange(exact); c.Matches.AddRange(compatible);
            if (Key(o).Length==0 || String.IsNullOrWhiteSpace(o.Title))
                c.Block="更新标识不完整，请使用系统更新。";
            else if(DriverCatalog.Channel(o.Title).Contains("测试"))
                c.Block="标题提示为测试或预览版本，轻检不安装此包。";
            else if (Firmware.IsMatch(String.Join(" ",o.ClassName,o.Title,o.Model,o.HardwareId)) ||
                c.Matches.Any(d=>Firmware.IsMatch(d.ClassName+" "+d.Name+" "+d.InstanceId)))
                c.Block="可能涉及固件或 BIOS，请按设备厂商说明或通过系统更新处理。";
            else if (o.Interactive) c.Block="此驱动需要交互安装，请在 Windows 更新中处理。";
            else if (!o.EulaAccepted && String.IsNullOrWhiteSpace(o.EulaText))
                c.Block="未能读取需要确认的许可条款，请通过 Windows 更新处理。";
            else if (exact.Count==0 || compatible.Count>0)
                c.Block="只匹配到兼容标识或无法准确对应本机设备，请在系统可选更新中核对。";
            else if (exact.Any(d=>String.IsNullOrWhiteSpace(d.InstanceId) || !d.ProblemCode.HasValue || d.ProblemCode==22 || d.ProblemCode==14))
                c.Block="目标设备已禁用、待重启或状态未核实，请在设备管理器核对。";
            else if (!String.IsNullOrWhiteSpace(o.ClassName) && exact.Any(d=>d.ProblemCode!=28 &&
                !String.IsNullOrWhiteSpace(d.ClassName) && !Same.Equals(d.ClassName.Trim(),o.ClassName.Trim())))
                c.Block="候选包和已安装驱动的设备类别不同，版本可能无法直接比较。请在系统更新中核对。";
            else if (exact.Any(d=>d.Date.HasValue && o.Date.HasValue && o.Date.Value.Date<d.Date.Value.Date))
                c.Block="候选驱动日期更早，可能造成回退，请在系统更新中核对。";
            else if (exact.Any(d=>d.ProblemCode!=28 && String.IsNullOrWhiteSpace(d.Version)))
                c.Block="本机版本未能核实，请通过系统更新处理。";
            else
            {
                foreach(var d in exact)
                {
                    Version a,b;
                    if (Version.TryParse(d.Version,out a) && Version.TryParse(c.Target,out b))
                    {
                        if (b.CompareTo(a)<=0)
                        {
                            c.Block="候选版本号未高于已安装版本，请在系统更新中核对适用性。";
                            break;
                        }
                    }
                    else if (d.ProblemCode!=28 && (!o.Date.HasValue || !d.Date.HasValue || o.Date.Value.Date<=d.Date.Value.Date))
                    {
                        c.Block="版本及日期不足以确认更新方向，请在系统更新中核对。";
                        break;
                    }
                    else usedDate=true;
                }
            }
            if(c.CanInstall)
            {
                if(exact.Any(d=>d.ProblemCode==28)) c.Reason="目标设备报告缺少驱动，Windows 为此硬件提供了安装包。";
                else if(usedDate) c.Reason="候选驱动日期较新，版本号无法直接比较。";
                else c.Reason="候选版本号较高。版本信息取自更新标题或元数据，仍需核对适用性。";
            }
            return c;
        }

        public static string Conflict(IList<DriverChoice> choices)
        {
            if(choices.Count==0) return "请先选择驱动。";
            var ids=new HashSet<string>(Same);
            var targets=new HashSet<string>(Same);
            foreach(var item in choices)
            {
                if(!item.CanInstall || item.Matches.Count==0 || !ids.Add(Key(item.Offer)))
                    return "存在重复或无法验证的更新，请重新检查。";
                foreach(var device in item.Matches)
                    if(!targets.Add(device.InstanceId)) return "多个候选包指向同一设备。请先为该设备选择一个版本。";
            }
            return "";
        }

        public static bool Unchanged(DriverChoice before,DriverChoice after)
        {
            var a=before.Offer; var b=after.Offer;
            if(!before.CanInstall || !after.CanInstall || Key(a)!=Key(b) || before.Target!=after.Target ||
               !Same.Equals(a.HardwareId,b.HardwareId) || a.Title!=b.Title || a.Provider!=b.Provider ||
               a.Model!=b.Model || a.Manufacturer!=b.Manufacturer || a.ClassName!=b.ClassName || a.Date!=b.Date ||
               a.Optional!=b.Optional || a.EulaAccepted!=b.EulaAccepted || (!b.EulaAccepted && a.EulaText!=b.EulaText) ||
               before.Matches.Count!=after.Matches.Count) return false;
            foreach(var old in before.Matches)
            {
                var current=after.Matches.SingleOrDefault(d=>Same.Equals(old.InstanceId,d.InstanceId));
                if(current==null || current.Version!=old.Version || current.Date!=old.Date ||
                    current.ProblemCode!=old.ProblemCode || current.Inf!=old.Inf || current.Vendor!=old.Vendor ||
                    current.ClassName!=old.ClassName || current.Name!=old.Name) return false;
            }
            return true;
        }

        public static List<DriverChoice> Verify(IList<DriverChoice> approved,InventoryResult inventory,
            IEnumerable<DriverOffer> current,bool complete)
        {
            if(!complete) throw new InvalidOperationException("更新源返回的列表不完整，未开始安装。");
            if(!inventory.Complete) throw new InvalidOperationException("本机设备或驱动记录不完整，未开始安装。请检查设备状态。");
            string conflict=Conflict(approved);
            if(conflict.Length>0) throw new InvalidOperationException(conflict);
            var verified=new List<DriverChoice>();
            foreach(var choice in approved)
            {
                var hits=current.Where(o=>Key(o)==Key(choice.Offer)).ToList();
                if(hits.Count!=1) throw new InvalidOperationException("所选更新已变化或不再适用，请重新检查。");
                var now=Evaluate(hits[0],inventory.Devices);
                if(!Unchanged(choice,now)) throw new InvalidOperationException("设备、版本或许可信息已变化。请重新检查并确认。");
                verified.Add(now);
            }
            return verified;
        }
    }

    internal sealed class DriverBatch
    {
        public int Done,Attempted;
        public bool NeedsRestart, Stopped, Failed;
        public List<string> Messages=new List<string>();

        public static DriverBatch Run(IList<DriverChoice> tasks, bool consent, CancellationToken token,
            Action<string> progress, Func<object,bool,Action<string>,DriverInstallResult> install)
        {
            string conflict=DriverPolicy.Conflict(tasks);
            if(conflict.Length>0) throw new InvalidOperationException(conflict);
            if(!consent && tasks.Any(t=>!t.Offer.EulaAccepted))
                throw new InvalidOperationException("许可条款尚未确认。");
            var batch=new DriverBatch();
            foreach(var task in tasks)
            {
                if(token.IsCancellationRequested) { batch.Stopped=true; break; }
                var offer=task.Offer;
                string prefix=String.Format("{0}/{1}  ",batch.Done+1,tasks.Count);
                try
                {
                    if(offer.Native==null) throw new InvalidOperationException("更新对象已失效。");
                    batch.Attempted++;
                    DriverInstallResult state=install(offer.Native,consent && !offer.EulaAccepted,
                        delegate(string s){ progress(prefix+s); });
                    batch.Messages.Add(offer.Title+"    "+state.Message);
                    batch.NeedsRestart=state.RebootRequired;
                    if(state.Stopped) {batch.Stopped=true;break;}
                    if(state.Success) batch.Done++;
                    else batch.Failed=true;
                }
                catch(Exception ex) { batch.Messages.Add(offer.Title+"    "+ex.GetBaseException().Message); batch.Failed=true; }
                if(batch.NeedsRestart || batch.Failed) break;
            }
            if(batch.Done<tasks.Count) batch.Messages.Add("尚未确认安装成功    "+(tasks.Count-batch.Done)+" 项。");
            return batch;
        }
    }
}
