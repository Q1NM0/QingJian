using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace QingJian
{
    // Reappearance or component use takes precedence over both kinds of recommendation.
    internal sealed class EmptyKeyUsage
    {
        static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
        readonly KeyUsageInventory inventory;
        internal KeyUsageInventory Inventory {get{return inventory;}}
        readonly Dictionary<string,EmptyKeyReceipt> receipts=new Dictionary<string,EmptyKeyReceipt>(Same);
        readonly HistoryProbe probe;
        readonly DateTime checkedUtc;
        readonly DeletedKeyIndex removed;
        readonly Lazy<EmbeddedBrowser> component;
        internal EmptyKeyUsage(KeyUsageInventory apps,IEnumerable<EmptyKeyReceipt> records,HistoryProbe history=null,DateTime? now=null,
            DeletedKeyIndex deleted=null,EmbeddedBrowser browser=null,CancellationToken? live=null)
        {
            inventory=apps;
            probe=history;checkedUtc=now??DateTime.UtcNow;
            removed=deleted??new DeletedKeyIndex();
            component=new Lazy<EmbeddedBrowser>(()=>browser??(live.HasValue?apps.Browser(live.Value):new EmbeddedBrowser("")));
            foreach(var record in records)
                receipts[record.Path]=receipts.ContainsKey(record.Path)?null:record;
        }
        internal static EmptyKeyUsage Read(CancellationToken token,DeletedKeyIndex deleted=null)
        {
            return new EmptyKeyUsage(KeyUsageInventory.Read(token),EmptyKeyReceipt.Load(),new HistoryProbe(),
                null,deleted??DeletedKeyIndex.Read(token),null,token);
        }
        internal string Protection(string path,out string badge)
        {
            string why=removed.Explain(path,out badge);
            if(!EmbeddedBrowser.Applies(path))return why;
            string engine=component.Value.Explain(path);
            if(String.IsNullOrEmpty(engine))
            {
                if(inventory.Complete || !String.IsNullOrEmpty(why))return why;
                badge="待核实";
                return "无法完整核实内置浏览器组件，已保留此项。";
            }
            if(!String.IsNullOrEmpty(why))return why+"\n"+engine;
            badge=component.Value.Inconclusive?"待核实":"组件保护";
            return engine;
        }
        static bool SystemArea(string path)
        {
            return path.Split('\\').Skip(2).Any(p=>Same.Equals(p,"AppDataLow") || Same.Equals(p,"QingJian") ||
                Same.Equals(p,"Microsoft") || Same.Equals(p,"Policies") || Same.Equals(p,"Windows") ||
                Same.Equals(p,"WOW6432Node") || Same.Equals(p,"WOWAA32Node"));
        }
        static string ProductPath(string publisher,string name)
        {
            if(!UpgradeBackup.Component(publisher) || !UpgradeBackup.Component(name) || Same.Equals(publisher,name))return null;
            string path=@"HKCU\SOFTWARE\"+publisher+@"\"+name;
            return EmptyKeyScanner.IsApplicationPath(path) && !SystemArea(path)?path:null;
        }
        // The containing directory must still be reachable. An inaccessible or disconnected
        // drive must never be interpreted as a missing installation.
        static bool DirectoryGone(string path)
        {
            try
            {
                if(!UpgradeBackup.LocalSyntax(path) || path.Length<=3 || SafeStore.IsProtected(path))return false;
                UpgradeBackup.RequireLocal(Path.GetDirectoryName(path),true);
                try{File.GetAttributes(path);}
                catch(FileNotFoundException){return true;}
            }
            catch(Exception){return false;}
            return false;
        }

        internal sealed class Pending
        {
            internal DesktopApp App;
            internal string Path;
            internal DateTime Started;
        }
        internal static Pending Begin(DesktopApp app,CancellationToken token)
        {
            try
            {
                string path=ProductPath(app.Publisher,app.Name);
                if(path==null || String.IsNullOrEmpty(app.Location) || RegistryIgnore.Load(true).Contains(path))return null;
                var apps=KeyUsageInventory.Read(token);
                return Begin(app,apps,EmptyKeyScanner.Product(path),DateTime.UtcNow);
            }
            catch(OperationCanceledException){throw;}
            catch(Exception){return null;}
        }
        internal static Pending Begin(DesktopApp app,KeyUsageInventory apps,EmptyKeyScanner.ProductKey key,DateTime now)
        {
            string path=ProductPath(app.Publisher,app.Name);
            if(path==null || key==null || key.Empty || key.Written<=0 || key.Written>now.ToFileTimeUtc() ||
                !Same.Equals(key.InstallLocation,app.Location) || !UpgradeBackup.LocalSyntax(app.Location) ||
                app.Location.Length<=3 || SafeStore.IsProtected(app.Location) ||
                !apps.IsUniqueInstalled(app.Key,app.Publisher,app.Name,app.Location))return null;
            UpgradeBackup.RequireLocal(app.Location,true);
            return new Pending{App=app,Path=path,Started=now};
        }
        internal static EmptyKeyReceipt Match(Pending before,EmptyKeyScanner.ProductKey after,KeyUsageInventory current,DateTime now)
        {
            if(before==null || after==null || !after.Empty || before.Started<now.AddHours(-2) ||
                after.Written<=before.Started.ToFileTimeUtc() || after.Written>now.ToFileTimeUtc())return null;
            var app=before.App;
            if(!Same.Equals(before.Path,ProductPath(app.Publisher,app.Name)) ||
                current.HasConflict(app.Key,app.Publisher,app.Name,app.Location) ||
                current.Association(before.Path)!="" || !DirectoryGone(app.Location))return null;
            return new EmptyKeyReceipt{Path=before.Path,Registration=app.Key,Name=app.Name,Publisher=app.Publisher,
                Location=app.Location,Written=after.Written,RecordedUtc=now};
        }
        internal static bool Complete(Pending before,CancellationToken token)
        {
            if(before==null)return false;
            try
            {
                var current=KeyUsageInventory.Read(token);
                var record=Match(before,EmptyKeyScanner.Product(before.Path),current,DateTime.UtcNow);
                if(record==null || RegistryIgnore.Load(true).Contains(record.Path))return false;
                token.ThrowIfCancellationRequested();
                EmptyKeyReceipt.Remember(record);
                return true;
            }
            catch(OperationCanceledException){throw;}
            catch(Exception){return false;}
        }

        EmptyKeyReceipt Confirmed(Finding item)
        {
            EmptyKeyReceipt r;
            if(!item.Selectable || item.Category!=Category.EmptyKey || !item.ModifiedLocal.HasValue ||
                !receipts.TryGetValue(item.Path,out r) || r==null || !inventory.Complete ||
                !Same.Equals(ProductPath(r.Publisher,r.Name),item.Path) ||
                r.Written!=item.ModifiedLocal.Value.ToFileTime() || r.RecordedUtc<DateTime.UtcNow.AddDays(-90) ||
                r.RecordedUtc>DateTime.UtcNow || r.Written>r.RecordedUtc.ToFileTimeUtc() ||
                inventory.HasConflict(r.Registration,r.Publisher,r.Name,r.Location) ||
                inventory.Association(item.Path)!="" || !DirectoryGone(r.Location))return null;
            return r;
        }
        internal void Assess(Finding item)
        {
            item.KeyEvidence=null;
            item.HistoryEvidence=null;
            item.Recommended=false;
            item.OriginSince=removed.LastRemoval(item.Path);
            item.OriginLevel=null;
            item.OriginDetail=null;
            string badge;
            string protection=Protection(item.Path,out badge);
            if(!String.IsNullOrEmpty(protection))
            {
                item.PreserveKey(badge,"该项仍为空。"+protection);
                if(badge!="已还原" && EmbeddedBrowser.Applies(item.Path) && component.Value.MatchedVersion)
                {
                    item.OriginLevel="疑似关联";
                    item.OriginDetail="组件版本吻合，无法仅凭版本确定创建者。";
                }
                return;
            }
            string reason,association=inventory.Association(item.Path);
            PastInstall.Result past;
            if(item.Path.StartsWith(@"HKCU\",StringComparison.Ordinal) && SystemArea(item.Path))
            {
                item.KeyBadge="系统相关";
                reason="属于系统或兼容性配置范围。空项也可能用于标记状态，建议保留。";
            }
            else if(!item.Path.StartsWith(@"HKCU\SOFTWARE\",StringComparison.Ordinal))
            {
                item.KeyBadge="本机共享";
                reason="本机范围的配置可能由其他用户或组件共用。"+association+"不自动勾选。";
            }
            else if(association!="")
            {
                item.KeyBadge="有关联";
                reason=association+"名称匹配只是一条线索，不能证明程序正在读取该项。";
            }
            else if(!inventory.Complete)
            {
                item.KeyBadge="待核实";
                reason="部分软件或进程信息无法读取，不能判断是否仍在使用。";
            }
            else if((item.KeyEvidence=Confirmed(item))!=null)
            {
                item.Recommended=true;
                item.KeyBadge="卸载遗留";
                reason="轻检跟踪卸载时核对过此项的安装目录。卸载后该项由有值变空，原登记和目录已消失，写入时间未再改变，未发现同名软件或进程。已自动勾选，删除前仍需确认。";
            }
            else if(!receipts.ContainsKey(item.Path) &&
                (past=PastInstall.Inspect(item,inventory,probe,checkedUtc))!=null)
            {
                item.HistoryEvidence=past.Proof;
                item.Recommended=past.Proof!=null;
                item.KeyBadge=past.Badge;
                reason=past.Note;
            }
            else
            {
                item.KeyBadge="未见关联";
                reason=receipts.ContainsKey(item.Path)?"卸载记录与当前状态无法完全对应，已取消推荐。":
                    "未发现匹配的软件登记或进程。缺少卸载前后的完整证据，仍可能被便携程序或其他组件使用。";
            }
            item.ReviewNote="该项仍为空。"+reason;
        }
        internal bool AllowsRemoval(Finding item)
        {
            if(!item.Selected || item.Category!=Category.EmptyKey || !item.Selectable || item.ProtectedKey)return false;
            if(item.Recommended || item.KeyEvidence!=null || item.HistoryEvidence!=null)
                return item.AutoPick && StillMatches(item);
            string badge;
            return String.IsNullOrEmpty(Protection(item.Path,out badge));
        }
        internal bool StillMatches(Finding item)
        {
            string badge;
            if(!String.IsNullOrEmpty(Protection(item.Path,out badge)))return false;
            if(item.HistoryEvidence!=null)
            {
                if(item.KeyEvidence!=null || !item.AutoPick || SystemArea(item.Path) ||
                    receipts.ContainsKey(item.Path) || inventory.Association(item.Path)!="")return false;
                var freshHistory=PastInstall.Inspect(item,inventory,probe,checkedUtc);
                return freshHistory!=null && item.HistoryEvidence.SameAs(freshHistory.Proof);
            }
            var prior=item.KeyEvidence;
            var fresh=Confirmed(item);
            return prior!=null && fresh!=null && prior.Written==fresh.Written && prior.RecordedUtc==fresh.RecordedUtc &&
                Same.Equals(prior.Registration,fresh.Registration) && Same.Equals(prior.Location,fresh.Location);
        }
    }
}
