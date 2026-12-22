using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;

namespace QingJian
{
    internal enum Category { Junk, EmptyKey, Leftover, Personal }

    internal sealed class Options
    {
        public int MinAgeDays = 7;
        public bool DeepRegistry = false;
        public bool FullMatch;
        public string Folder = null;
        public string[] DriveRoots = null;
        public bool Duplicates = true;
        public bool SystemOnly = false;
        public bool AllReady = true;
        public bool MultiDrive { get { return DriveRoots != null; } }
        public bool OnSelectedDrive(string path)
        {
            if (DriveRoots == null) return true;
            if (String.IsNullOrEmpty(path)) return false;
            foreach (string root in DriveRoots)
                if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
        public bool Junk = true, EmptyKey = true, Leftover = true;
        public Options Copy()
        {
            var copy = (Options)MemberwiseClone();
            if (DriveRoots != null) copy.DriveRoots = (string[])DriveRoots.Clone();
            return copy;
        }
    }

    internal sealed class Finding : INotifyPropertyChanged
    {
        public Category Category { get; private set; }
        public string Title { get; private set; }
        public string Path { get; private set; }
        public string Reason { get; private set; }
        public long? Bytes { get; private set; }
        public DateTime? ModifiedLocal { get; private set; }
        public bool Recommended { get; set; }
        public bool DriveJunk { get; set; }
        public bool InspectOnly { get; set; }
        public bool Selectable { get { return !InspectOnly; } }
        internal EmptyKeyReceipt KeyEvidence;
        internal PastInstall HistoryEvidence;
        internal string KeyBadge;
        internal DateTime? OriginSince;
        internal string OriginLevel,OriginDetail;
        internal bool AutoPick { get { return Recommended && Selectable &&
            (Category==Category.Junk && !DriveJunk || Category==Category.EmptyKey && ((KeyEvidence!=null) != (HistoryEvidence!=null))); } }
        internal string ReviewNote { get; set; }
        public string Type { get { return Format.Type(Category); } }
        public string DisplayType
        {
            get
            {
                if (Category == Category.EmptyKey || Category == Category.Leftover) return Type;
                int comma = Reason.IndexOf('，');
                return comma > 0 ? Reason.Substring(0, comma) : Reason;
            }
        }
        public string Size { get { return Bytes.HasValue ? Format.Size(Bytes.Value) : "—"; } }
        public string Time { get { return ModifiedLocal.HasValue ? ModifiedLocal.Value.ToString("yyyy-MM-dd HH:mm") : "—"; } }
        string lockReason;
        public string Badge
        {
            get
            {
                if(lockReason!=null)return lockReason;
                if(InspectOnly)return "仅查看";
                if(Category==Category.EmptyKey && KeyBadge!=null)return KeyBadge;
                if(AutoPick)return "推荐";
                if(ReviewNote!=null && Category==Category.EmptyKey)return "仍为空";
                if(ReviewNote!=null && Category==Category.Leftover)return "路径缺失";
                return "需核对";
            }
        }
        internal bool InUse { get {return lockReason=="占用中";} }
        internal bool ProtectedKey {get;private set;}
        internal void PreserveKey(string badge,string note)
        {
            Protect(badge,"");
            ProtectedKey=true;
            KeyBadge=badge;
            ReviewNote=note;
        }
        internal void Protect(string badge,string note)
        {
            lockReason=badge;InspectOnly=true;Recommended=false;Selected=false;ReviewNote=null;KeyEvidence=null;HistoryEvidence=null;KeyBadge=null;
            if(!String.IsNullOrEmpty(note))Reason=Reason+"  "+note;
        }
        public string Color { get { return InspectOnly ? "#566273" : AutoPick && Category==Category.Junk ? "#087665" : "#996008"; } }
        public string BadgeBg { get { return InspectOnly ? "#EEF1F5" : AutoPick && Category==Category.Junk ? "#E1F5ED" : "#FFF3DC"; } }
        public string Risk { get { return InspectOnly || Category != Category.Junk ? "高" : Recommended && !DriveJunk ? "低" : "中"; } }
        public string Tip { get { return Path + "\n" + Reason + (String.IsNullOrEmpty(ReviewNote)?"":"\n自动核实    "+ReviewNote) + "\n" + Risk + "风险   ·   最后写入时间  " + Time; } }
        bool selected;
        public bool Selected
        {
            get { return selected; }
            set
            {
                bool next = value && Selectable;
                if (selected == next) return;
                selected = next;
                var handler = PropertyChanged;
                if (handler != null) handler(this, new PropertyChangedEventArgs("Selected"));
            }
        }
        public event PropertyChangedEventHandler PropertyChanged;

        public Finding(Category category, string title, string path, string reason, long? bytes, DateTime? modifiedLocal)
        {
            Category = category; Title = title; Path = path; Reason = reason;
            Bytes = bytes; ModifiedLocal = modifiedLocal;
        }
    }

    internal static class Format
    {
        internal static string Type(Category group)
        {
            return group == Category.Junk ? "垃圾文件" : group == Category.EmptyKey ? "空注册表项" :
                group == Category.Personal ? "文件分析" : "疑似卸载残留";
        }
        internal static string Size(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB", "PB", "EB" };
            int i = 0;
            double n = bytes;
            while (n >= 1024 && i < units.Length - 1) { i++; n /= 1024; }
            return n.ToString(i == 0 ? "N0" : "#,0.##") + " " + units[i];
        }
    }

    internal sealed partial class ScanContext : ScanControl
    {
        internal KeyUsageInventory OriginApps;
        public readonly Options Options;
        public readonly List<Finding> Results = new List<Finding>();
        public readonly List<string> Skips = new List<string>();
        public readonly List<string> Operations = new List<string>();
        public readonly List<string> DriveLog = new List<string>();
        HashSet<string> seen;
        HashSet<string> ignored;
        public volatile string Label = "准备检查";
        public volatile int Visited, Skipped, Found;
        public readonly DateTime Start = DateTime.Now;
        public bool Cancelled, Incomplete;
        public ScanContext(Options options, CancellationToken token) : base(token)
        {
            Options = options.Copy();
        }
        public void Visit(string path)
        {
            Checkpoint();
            Visited++;
        }
        public void Stage(string label)
        {
            Checkpoint();
            Label = label;
        }
        public void Skip(string path, string reason)
        {
            Skipped++;
            if (Skips.Count < 2000) Skips.Add(reason + "    " + path);
        }
        public void Add(Finding item)
        {
            Checkpoint();
            if ((item.Category == Category.Junk || item.Category == Category.Personal) && (!Options.OnSelectedDrive(item.Path) || SafeStore.IsProtected(item.Path))) return;
            if (item.Category==Category.EmptyKey || item.Category==Category.Leftover)
            {
                if(ignored==null)ignored=RegistryIgnore.Load();
                if(ignored.Contains(item.Path))return;
            }
            if(seen==null)
            {
                seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var existing in Results)seen.Add(existing.Path);
            }
            if (!seen.Add(item.Path)) return;
            if (item.Category != Category.Junk || item.DriveJunk) item.Recommended = false;
            if (item.Category==Category.EmptyKey) {item.KeyEvidence=null;item.HistoryEvidence=null;item.KeyBadge=null;item.ReviewNote=null;}
            if (item.Category == Category.Junk && SafeStore.Important(item.Path,true))
            {
                item.Protect("已保护","可能是文档、存档或其他重要资料，已自动保护。");
            }
            else if(item.Category==Category.Junk && SafeStore.InUse(item.Path))
                item.Protect("占用中","文件可能正在使用。请关闭相关程序后复查。");
            if (item.Category == Category.Personal) item.InspectOnly = true;
            if (!item.ModifiedLocal.HasValue) item.InspectOnly = true;
            item.Selected = item.AutoPick;
            Results.Add(item);
            Found++;
        }
        public void Run()
        {
            try
            {
                BeginFileIndex();
                if (Options.Junk) RunPart("检查垃圾文件", FileScanner.Scan);
                if (Options.Junk) RunPart("检查应用与开发工具缓存", AppCacheScanner.Scan);
                FinishFileIndex();
                if (Options.Junk && Options.MultiDrive)
                    RunPart("检查各盘临时目录", delegate(ScanContext c) { DriveJunkScanner.Scan(c, Options.DriveRoots); });
                if (Options.Leftover) RunPart("查找卸载残留", LeftoverScanner.Scan);
                if (Options.EmptyKey) RunPart("检查空注册表项", EmptyKeyScanner.Scan);
                if (!String.IsNullOrEmpty(Options.Folder)) RunPart("分析所选文件夹", delegate(ScanContext c) { FolderScanner.Scan(c, Options.Folder); });
                else if (Options.MultiDrive)
                    RunPart("分析所选磁盘", delegate(ScanContext c) { FolderScanner.ScanDrives(c, Options.DriveRoots, Options.Duplicates); });
                if(Results.Count>0 && Options.Folder==null)
                    RunPart("正在核实清理项目", ScanReview.Verify);
            }
            catch (OperationCanceledException) { Cancelled = true; }
            finally
            {
                // A cancellation or a nested failure can bypass FinishFileIndex.
                // Never commit partial data or retain its buffers in the results page.
                if(memo!=null){memo.Dispose();memo=null;}
                seen=null;ignored=null;
                ApplyReviewedSelection();
            }
            Results.Sort(delegate(Finding a, Finding b) {
                int c = b.Recommended.CompareTo(a.Recommended);
                if (c == 0) c = a.Category.CompareTo(b.Category);
                if (c == 0) c = Nullable.Compare(b.Bytes, a.Bytes);
                if (c == 0) c = StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path);
                return c;
            });
        }
        // Apply this once before presenting results, never on filter or tab changes.
        internal void ApplyReviewedSelection()
        {
            foreach(var item in Results)
            {
                if(item.HistoryEvidence!=null && (Cancelled || Incomplete))
                    item.Protect("需重扫","扫描未完成，请重新核实历史遗留项。");
                else if(item.Selectable && String.IsNullOrEmpty(item.ReviewNote))
                    item.Protect("未核实","未完成自动核实，请重新扫描。");
                item.Selected=item.AutoPick;
            }
        }
        void RunPart(string label, Action<ScanContext> scanner)
        {
            Stage(label);
            try { scanner(this); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Incomplete = true;
                Skip(label, "未能完成此分类 · " + ex.Message);
            }
        }
    }
}
