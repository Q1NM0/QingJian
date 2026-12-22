using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly: AssemblyTitle("轻检")]
[assembly: AssemblyDescription("电脑维护助手")]
[assembly: AssemblyProduct("轻检")]
[assembly: AssemblyVersion("3.4.5.0")]
[assembly: System.Runtime.InteropServices.ComVisible(false)]

namespace QingJian
{
    internal sealed partial class Desktop
    {
        [STAThread]
        static void Main(string[] args)
        {
            StartupTiming.Start();
            if(args.Length>0 && args[0]==HomeReturn.Switch)
            {
                // A failed handoff must leave the existing window alone.
                try{
                    if(!HomeReturn.Valid(args))return;
                    DataLocation.Initialize();
                    HomeReturn.Resume(new Application { ShutdownMode=ShutdownMode.OnMainWindowClose },args);
                }catch{}
                return;
            }
            if(args.Length>0 && args[0]==TraceHost.Switch)
            {
                if(Admin())TraceHost.Worker(args,RegistryTrace.Run);
                return;
            }
            try
            {
                bool scheduled=args.Length==1 && args[0]=="--scheduled-health";
                SafeLaunch.Enabled=(args.Length==1 && args[0]=="--safe-mode") ||
                    (args.Length==0 && GetKeyState(0x10)<0);
                try{DataLocation.Initialize();}
                catch(IOException error)
                {
                    if(scheduled)return;
                    if(args.Length!=0)throw;
                    string warning=error.Message+"\n\n请先检查原数据盘是否已连接，再重新打开轻检。"+
                        "\n也可以切回默认位置。切回后会使用默认目录中的数据，不会覆盖或合并原目录，部分设置和记录可能不同。"+
                        "\n\n现在切回默认位置吗？选择“否”将退出轻检。";
                    if(MessageBox.Show(warning,"轻检 · 数据目录不可用",MessageBoxButton.YesNo,MessageBoxImage.Warning,
                        MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                    DataLocation.RecoverDefault();
                }
                if(scheduled){if(!ManualMode)Scheduled();return;}
                var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                if(args.Length==0 && !SafeLaunch.Enabled && LightHome.TryStart(app))
                {
                    app.Run();
                    return;
                }
                var desktop = new Desktop();
                if (args.Length > 0 && args[0] == "--driver-review")
                {
                    desktop.DriverRequest(args.Skip(1));
                    desktop.win.Loaded += delegate { desktop.OpenDriverPage(true); };
                }
                else
                {
                    string package=args.Length==2 && args[0]=="--offline-update"?args[1]:
                        (args.Length==1 && args[0].EndsWith(".qjupdate",StringComparison.OrdinalIgnoreCase)?args[0]:null);
                    if(package!=null)desktop.EnableOfflineImport(package);
                    else if(!ManualMode)desktop.EnableStartupUpdateCheck();
                    desktop.EnableDashboardMonitoring();
                }
                app.Run(desktop.win);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.GetBaseException().Message, "轻检 · 运行出错", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        internal readonly Window win;
        readonly Options opt = new Options();
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Economy.LowSpec?250:110) };
        internal ScanContext ctx;
        CancellationTokenSource cancel;
        bool busy, batch, closeAfterCheck, checkingFiles;
        int tab;
        List<Finding> shown = new List<Finding>();
        const int Picked = 5;
        readonly string[] tabNames = { "AllTab", "JunkTab", "EmptyTab", "LeftTab", "PersonalTab", "PickedTab" };
        readonly string[] filters = { "全部", "垃圾文件", "空注册表项", "卸载残留", "文件分析", "已选" };
        internal T Get<T>(string name) where T:class { return (T)ResolveControl(name); }
        Button Btn(string id) { return Get<Button>(id); }
        TextBlock Txt(string id) { return Get<TextBlock>(id); }
        CheckBox Box(string id) { return Get<CheckBox>(id); }
        void Show(string id,bool show)
        {
            var element=show?Get<UIElement>(id):win.FindName(id) as UIElement;
            if(element!=null)element.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        }
        static Brush Paint(string color) { return Tint(color); }
        void ActionOf(string id, Action act) { Btn(id).Click += delegate { act(); }; }
        ListBox Rows { get { return Get<ListBox>("Rows"); } }
        TextBox Search { get { return Get<TextBox>("Query"); } }

        internal Desktop()
        {
            // Select the renderer before WPF creates its first window surface.
            RenderOptions.ProcessRenderMode=DisplaySettings.SaveMemory ?
                System.Windows.Interop.RenderMode.SoftwareOnly : System.Windows.Interop.RenderMode.Default;
            night=PreferredNight();
            win=(Window)Application.LoadComponent(new Uri("/Shell.xaml",UriKind.Relative));
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(win.Dispatcher));
            Rect area = SystemParameters.WorkArea;
            win.MinHeight = Math.Min(win.MinHeight, area.Height);
            win.MinWidth = Math.Min(win.MinWidth, area.Width);
            win.Height = Math.Min(area.Height, win.Height);
            win.Width = Math.Min(area.Width, win.Width);
            if (area.Width < 852 || area.Height < 605)
            {
                double scale = Math.Min(area.Width / 865, area.Height / 625);
                ((Grid)win.Content).LayoutTransform = new ScaleTransform(scale, scale);
            }
            if (area.Height < 735) win.WindowState = WindowState.Maximized;
            InitWindowSession();
            win.Closing += delegate(object sender, CancelEventArgs e) {
                if (driverWorking)
                {
                    e.Cancel = true;
                    if(!driverInstalling)closeAfterCheck=true;
                    StopDriverTask();
                    return;
                }
                if (!busy) return;
                if(checkingFiles)closeAfterCheck=true;
                if (cancel != null) cancel.Cancel();
                e.Cancel = true;
            };
            ActionOf("Prefs", Preferences);ActionOf("Recovery", Recovery);ActionOf("Tools", Toolbox);
            ActionOf("DriverStart",delegate{OpenDriverPage(false);});
            InitOverview();
            InitPageMotion();
            InitShell();
            timer.Tick+=delegate{Tick();};
        }
        void InitScanHome()
        {
            ActionOf("Start",Scan);
            ActionOf("FullStart",delegate{RunScan(null,true);});
            ActionOf("ChooseDrives",ChooseDrives);
            foreach(string id in new[]{"Junk","Empty","Left"})Box(id).Click+=delegate{ReadScope();};
            ActionOf("Rules",Rules); ActionOf("Bin",OpenBin); ActionOf("Storage",Toolbox); ActionOf("Folder",Folder);
            ReadScope();
        }
        void InitResultActions()
        {
            ActionOf("Again",delegate{RunScan(ctx.Options.Folder,ctx.Options.MultiDrive,false,ctx.Options.SystemOnly);});
            ActionOf("Back", ToHome);
            ActionOf("DiskFilter", ChooseLocation);
            ActionOf("Suggested", delegate { Pick(ctx.Results, f => f.AutoPick); });
            ActionOf("ByKind", PickByType);
            ActionOf("None", delegate { Pick(ctx.Results, f => false); });
            ActionOf("Remove", RemoveSelected); ActionOf("IgnoreChosen",IgnoreSelection);
            ActionOf("Log", ShowLog); ActionOf("Export", Export);
            ActionOf("ClearText", delegate { Search.Clear(); });
            Search.TextChanged += delegate {
                Show("SearchHint", Search.Text.Length == 0);
                Show("ClearText", Search.Text.Length != 0);
                if (!batch && ctx != null && !busy) Filter();
            };
            for (int i = 0; i < tabNames.Length; i++)
            {
                int choice = i;
                ActionOf(tabNames[i], delegate {
                    tab = choice;
                    if (choice == Picked || choice == 2 || choice == 3) location = null;
                    if (choice == Picked && Search.Text.Length > 0) Search.Clear();
                    else Filter();
                });
            }
            Box("SelectVisible").Click += delegate {
                bool target = Box("SelectVisible").IsChecked == true;
                Pick(shown, f => target);
            };
            Rows.AddHandler(Button.ClickEvent, new RoutedEventHandler(delegate(object s, RoutedEventArgs e) {
                var button = e.OriginalSource as Button;
                if (button != null && (string)button.Tag == "Detail") Details((Finding)button.DataContext);
            }));
            Rows.MouseDoubleClick += delegate(object s, MouseButtonEventArgs e) {
                DependencyObject src = e.OriginalSource as DependencyObject;
                while (src != null && !(src is ListBoxItem))
                {
                    if (src is System.Windows.Controls.Primitives.ButtonBase) return;
                    src = VisualTreeHelper.GetParent(src);
                }
                if (src != null) Details((Finding)((ListBoxItem)src).DataContext);
            };
            Rows.PreviewKeyDown += delegate(object s, KeyEventArgs e) {
                Finding item = Rows.SelectedItem as Finding;
                if (item == null || e.OriginalSource is System.Windows.Controls.Primitives.ButtonBase) return;
                if (e.Key == Key.Space) { e.Handled = true; item.Selected = !item.Selected; }
                if (e.Key == Key.Enter) { e.Handled = true; Details(item); }
            };
        }

        void ReadScope()
        {
            opt.Junk = Box("Junk").IsChecked == true;
            opt.EmptyKey = Box("Empty").IsChecked == true;
            opt.Leftover = Box("Left").IsChecked == true;
            int n = new[] { opt.Junk, opt.EmptyKey, opt.Leftover }.Count(b => b);
            Txt("ScopeCount").Text = n > 0 ? "已选 " + n + " 类" : "仅分析磁盘文件";
            Txt("AgeHint").Text = "至少 " + opt.MinAgeDays + " 天未修改";
            Txt("RegHint").Text = opt.DeepRegistry ? "深入检查" : "常规检查";
            Btn("Start").IsEnabled = n > 0;
        }

        void ReleaseScanView()
        {
            if(busy || ctx==null)return;
            resultProcessingIncomplete=false;
            DetachResultRows();
            var groups=win.FindName("ResultGroups") as ItemsControl;
            if(groups!=null)groups.ItemsSource=null;
            ctx=null;
        }
        void ToHome()
        {
            ReleaseScanView();
            if(OnScreen("DriverPage")){ReleaseDriverRows();Show("DriverPage",false);Show("DriverNav",false);Overview(false);}
            Show("Results", false); Show("Home", true);
            ReadScope(); UpdateDrives();
        }

        void Working(string title, string subtitle, bool interruptible)
        {
            busy = true;
            Btn("OverviewBack").IsEnabled=false;
            EnableScanPages(false);
            Get<UIElement>("Toolbar").IsEnabled = false;
            var meter = Get<ProgressBar>("Meter");
            meter.IsIndeterminate = CanRefresh;
            Txt("Status").Text = title; Txt("Phase").Text = subtitle;
            Show("Stop", interruptible); Btn("Stop").IsEnabled = true;
            Show("Progress", true);
        }

        void Idle()
        {
            timer.Stop();refreshPaused=false;Get<ProgressBar>("Meter").IsIndeterminate = false;
            if (cancel != null) { cancel.Dispose(); cancel = null; }
            busy = false;
            Btn("OverviewBack").IsEnabled=true;
            EnableScanPages(true);
            Get<UIElement>("Toolbar").IsEnabled = true;
            Show("Progress", false);
        }

        volatile int handled;
        int estimateSeconds;
        int processing;
        void Tick()
        {
            if (processing > 0)
            {
                Get<ProgressBar>("Meter").Value = 100.0 * handled / processing;
                Txt("Phase").Text = String.Format("已处理 {0:N0} / {1:N0} 项", handled, processing);
            }
            else
            {
                Txt("Status").Text = (ctx.Paused ? "已暂停 · " : "正在检查 · ") + ctx.Label;
                Txt("Phase").Text = String.Format("已检查 {0:N0} 处     ·     发现 {1:N0} 项     ·     跳过 {2:N0} 处", ctx.Visited, ctx.Found, ctx.Skipped);
                Txt("ScanRate").Text=ctx.Rate(ctx.Visited,estimateSeconds);
                if(ctx.ProgressPercent>=0)
                {
                    Get<ProgressBar>("Meter").IsIndeterminate=false;
                    Get<ProgressBar>("Meter").Value=ctx.ProgressPercent;
                }
            }
        }

        internal void Scan() { RunScan(null); }
        internal async void RunScan(string folder, bool full = false,bool health=false,bool systemOnly=false)
        {
            if (busy || driverWorking) return;
            if(OnScreen("DriverPage"))ToHome();
            Overview(false);
            ReadScope();
            if (!health && !full && folder == null && !Btn("Start").IsEnabled) {ToHome();return;}
            Options config = folder == null ? opt.Copy() : new Options { Folder = folder, Junk = false, EmptyKey = false, Leftover = false };
            if(health)config.Junk=config.EmptyKey=config.Leftover=true;
            if(systemOnly)
            {
                if(!DiskCatalog.IsReady(systemRoot)){Tell("系统盘不可用。");ToHome();return;}
                config.SystemOnly=true;config.AllReady=false;config.DriveRoots=new[]{systemRoot};
                config.Junk=true;config.EmptyKey=config.Leftover=config.Duplicates=false;
            }
            else if (full)
            {
                string[] ready = UpdateDrives();
                if (ready.Length == 0)
                {
                    Tell("没有可用的已选本地固定磁盘。请检查磁盘连接，或在「选择磁盘」中重新选择。");
                    return;
                }
                config.AllReady = preferred == null;
                config.DriveRoots = ready;
            }
            processing = 0;
            cancel = new CancellationTokenSource();
            ReleaseScanView();
            ctx = new ScanContext(config, cancel.Token);
            ctx.UseCache = true;
            string estimateKey=folder!=null?null:health?"health":systemOnly?"system":full?"full-"+String.Concat(config.DriveRoots.Select(x=>x[0])):"quick";
            estimateSeconds=ctx.LoadEstimate(estimateKey);
            if (full && preferred != null && !systemOnly)
            {
                foreach (string root in preferred.Except(config.DriveRoots, StringComparer.OrdinalIgnoreCase))
                {
                    ctx.DriveLog.Add(root + "　已选磁盘未就绪，未扫描");
                    ctx.Skip(root, "已选磁盘当前不可用");
                    ctx.Incomplete = true;
                }
            }
            Btn("Stop").Content = "停止扫描";
            checkingFiles=true;
            Working("正在检查这台电脑", "仅在本机读取信息", true);
            var pause=Btn("PauseScan");
            RoutedEventHandler toggle=delegate {
                ctx.Paused=!ctx.Paused;
                pause.Content=ctx.Paused?"继续扫描":"暂停扫描";
                Tick();
            };
            pause.Click+=toggle;
            pause.Content="暂停扫描";
            Show("PauseScan",true);
            Show("ScanRate",true);
            Tick();
            StartRefresh();
            string summary=null;
            var report=health?new CheckSummary():null;
            try
            {
                await Task.Run((Action)ctx.Run);
                Show("PauseScan",false);
                ctx.Paused=false;
                if(health && !ctx.Cancelled)
                {
                    summary=await Task.Run(()=>HealthResult(ctx,report));
                    if(report.Report.Complete && !SafeLaunch.Enabled)await Task.Run(()=>Housekeeping.AfterCheck(ctx));
                    try {StoreHealth(summary,"手动体检");}catch(Exception){report.HistoryNotSaved=true;}
                }
                if(estimateKey!=null && !ctx.Cancelled && !ctx.Incomplete)
                {
                    ctx.SaveEstimate(estimateKey,ctx.Visited);
                }
            }
            catch(OperationCanceledException){ctx.Cancelled=true;}
            catch (Exception ex) { ctx.Incomplete = true; ctx.Skip("扫描任务", ex.Message); }
            finally { checkingFiles=false;pause.Click-=toggle; Show("PauseScan",false); Show("ScanRate",false); Idle(); }
            if(closeAfterCheck){closeAfterCheck=false;win.Close();return;}
            if(summary!=null)HealthOverview(report);
            else PresentResults();
        }

        bool IsFileAnalysis()
        {
            var o=ctx.Options;
            return o.Folder!=null || (o.MultiDrive && !o.Junk && !o.EmptyKey && !o.Leftover);
        }

        internal void PresentResults()
        {
            if(IsFileAnalysis()){Present();return;}
            Overview(false);
            Show("Home",false);
            Show("Results",true);
            ShowResultOverview();
        }

        // Only a visible detail list needs item-level selection notifications.
        // Keep a reference to the bound collection so replacing ctx cannot
        // leave handlers attached to the previous check.
        List<Finding> detailRows;
        void DetachResultRows()
        {
            if(detailRows==null)return;
            var previous=detailRows;
            detailRows=null;
            Rows.ItemsSource=null;
            var changed=new PropertyChangedEventHandler(Changed);
            foreach(var row in previous)row.PropertyChanged-=changed;
            shown=new List<Finding>();
            resultGroup=null;
            tab=0;
            location=null;
            Search.Clear();
        }

        internal void Present()
        {
            PresentDetails(null);
        }

        void PresentDetails(ResultGroup group)
        {
            DetachResultRows();
            Overview(false);
            batch = true;
            resultGroup=group;
            tab = group==null?0:GroupTab;
            location = null;
            Search.Clear();
            batch = false;
            detailRows=ctx.Results;
            var changed=new PropertyChangedEventHandler(Changed);
            foreach (var item in detailRows)item.PropertyChanged+=changed;
            Show("Home", false); Show("Results", true);
            bool personal = IsFileAnalysis();
            Show("ReturnSummary",!personal);
            Show("ResultOverview",false);
            Show("ResultDetails",true);
            Show("DiskFilter",ctx.Options.MultiDrive);
            Show("SelectVisible", !personal);
            Show("IgnoreChosen",!personal);Show("Remove", !personal); Show("None", !personal); Show("Suggested", !personal);
            Show("PickedTab", !personal);
            Show("ByKind", !personal && ctx.Options.Junk);
            Btn("ByKind").IsEnabled = ctx.Results.Any(f => f.Category == Category.Junk && f.Selectable);
            Btn("Again").Content = ctx.Options.Folder != null ? "重新分析" : "重新扫描";
            string heading = ctx.Cancelled ? "扫描已停止" : ctx.Incomplete ? "部分扫描未完成" :
                ctx.Operations.Count != 0 ? "处理结束" : ctx.Options.MultiDrive ? "磁盘扫描完成" : "扫描完成";
            int count = ctx.Results.Count;
            if (personal && ctx.Visited == 0 && ctx.Skipped > 0) heading = "未能检查所选目录";
            int protectedKeys=ctx.Results.Count(f=>f.ProtectedKey);
            resultHeading = heading + (count == 0 ? (ctx.Skipped > 0 ? "，请查看检查记录" : "，当前没有待核对项") :
                (count>protectedKeys?"，共 "+count.ToString("N0")+" 项":"")+
                (protectedKeys>0?"，"+protectedKeys.ToString("N0")+" 项已保护":""));
            Txt("SummaryLine").Text = String.Format("检查 {0:N0} 处    ·    文件合计 {1}    ·    跳过 {2:N0} 处", ctx.Visited, Format.Size(ctx.Results.Sum(f => f.Bytes ?? 0)), ctx.Skipped);
            if (ctx.Options.MultiDrive)
            {
                string drives = DriveNames(ctx.Options.DriveRoots);
                Txt("SummaryLine").Text = (drives.Length > 19 ? ctx.Options.DriveRoots.Length + " 个磁盘" : drives) + "    ·    " + Txt("SummaryLine").Text;
                Txt("SummaryLine").ToolTip = "所选磁盘    " + drives + "\n文件合计包含仅查看的文件，不代表可释放空间。分盘进度请看检查记录。";
            }
            else Txt("SummaryLine").ToolTip = personal ? ctx.Options.Folder : "文件合计为全部扫描结果中的文件大小。文件移到回收站后仍占用磁盘空间。";
            Btn("Log").Content = ctx.Operations.Count > 0 ? "操作与检查记录  ›" : "检查记录  ›";
            bool[] active = { true, ctx.Options.Junk, ctx.Options.EmptyKey, ctx.Options.Leftover, ctx.Options.MultiDrive && !personal };
            for (int i = 0; i < Picked; i++)
            {
                int total = (i == 0 ? count : ctx.Results.Count(f => (int)f.Category == i - 1));
                Btn(tabNames[i]).Content = (personal && i == 0 ? "文件分析" : filters[i]) + "  " + total.ToString("N0");
                Show(tabNames[i], active[i]);
            }
            Filter();
        }

        static bool Has(string text, string q) { return text.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0; }
        void Filter()
        {
            // A deferred refresh of the Selected tab may run after navigation.
            if (ctx == null || detailRows!=ctx.Results) return;
            string q = Search.Text.Trim();
            Txt("Summary").Text=tab==GroupTab?resultGroup.Title+"    ·    "+resultGroup.Count.ToString("N0")+" 项":resultHeading;
            Btn("DiskFilter").Content = location == null ? "全部位置  ▾" : location.Substring(0,1) + " 盘  ▾";
            shown = tab==0 && location==null && q=="" ? detailRows : detailRows.Where(f =>
                (tab == GroupTab ? ResultPartFor(f)==resultGroup.Part :
                    tab == 0 || tab == Picked && f.Selected || tab < Picked && tab == 1 + (int)f.Category) &&
                (location == null || f.Path.StartsWith(location,StringComparison.OrdinalIgnoreCase)) &&
                (q == "" || Has(f.Title, q) || Has(f.Path, q) || Has(f.Reason, q) || Has(f.Type, q) ||
                    Has(f.Badge,q) || Has(f.ReviewNote??"",q) || Has(f.OriginLevel??"",q) || Has(f.OriginDetail??"",q))).ToList();
            for (int i = 0; i < tabNames.Length; i++)
            {
                Button b = Btn(tabNames[i]);
                b.Background = i == tab ? Paint("#D5EFE7") : Brushes.Transparent;
                b.Foreground = i == tab ? Paint("#006651") : Paint("#425E6A");
                b.FontWeight = i == tab ? FontWeights.DemiBold : FontWeights.Normal;
            }
            Rows.ItemsSource = shown;
            if (shown.Count > 0) Rows.ScrollIntoView(shown[0]);
            Txt("NoRows").Text = shown.Count > 0 ? "" : q != "" ? "没有匹配的项目，请尝试其他关键词。" :
                tab == Picked ? "尚未勾选项目。" : "在已检查的范围内没有发现此类项目。";
            Txt("NoRows").IsHitTestVisible = false;
            UpdateCount();
        }

        void Changed(object sender, PropertyChangedEventArgs args)
        {
            if (batch) return;
            if (tab == Picked) win.Dispatcher.BeginInvoke((Action)Filter, DispatcherPriority.Background);
            else UpdateCount();
        }

        void Pick(IEnumerable<Finding> targets, Func<Finding, bool> mark)
        {
            batch = true;
            foreach (Finding item in targets) item.Selected = mark(item);
            batch = false;
            if(detailRows==null)return;
            if (tab == Picked) Filter(); else UpdateCount();
        }

        void UpdateCount()
        {
            int count = 0, visibleCount = 0, eligible = 0, recommended = 0, selectedRecommended = 0;
            int inUse=0,registry=0,tracked=0,historical=0,recent=0,protectedKeys=0,returned=0;
            long bytes = 0;
            foreach (var f in ctx.Results)
            {
                if (f.AutoPick) { recommended++; if(f.Selected) selectedRecommended++; }
                if (f.Category==Category.EmptyKey && f.AutoPick)
                {
                    if(f.HistoryEvidence!=null)historical++;
                    else tracked++;
                }
                if(f.KeyBadge=="近期变动")recent++;
                if(f.ProtectedKey)protectedKeys++;
                if(f.KeyBadge=="再次出现")returned++;
                if (f.InUse) inUse++;
                if (f.Category==Category.EmptyKey || f.Category==Category.Leftover) registry++;
                if (f.Selected) { count++; bytes += f.Bytes ?? 0; }
            }
            foreach (var f in shown)
            {
                if (f.Selected) visibleCount++;
                if (f.Selectable) eligible++;
            }
            Btn("PickedTab").Content = "已选  " + count.ToString("N0");
            Btn("IgnoreChosen").IsEnabled = Btn("Remove").IsEnabled = Btn("None").IsEnabled = count > 0;
            bool onlyRecommended = recommended>0 && count==recommended && selectedRecommended==recommended;
            var suggested=Btn("Suggested");
            suggested.IsEnabled=recommended>0;
            suggested.Content=onlyRecommended?"已选推荐":recommended>0?"仅选推荐":"暂无推荐";
            suggested.Style=(Style)win.FindResource(onlyRecommended?"Main":"Link");
            suggested.ToolTip=recommended==0?"没有符合自动勾选条件的项目。":onlyRecommended?
                "已选中全部推荐项。可取消勾选，删除前仍需确认。":
                "只保留 "+recommended.ToString("N0")+" 项推荐，取消其他手动勾选。";
            Box("SelectVisible").IsEnabled = eligible > 0;
            Box("SelectVisible").IsChecked = eligible > 0 && eligible == visibleCount;
            Txt("Selection").Text = "已选 " + count.ToString("N0") + " 项" + (bytes > 0 ? "   ·   " + Format.Size(bytes) : "");
            bool hidden = count > visibleCount;
            int keyCount=tracked+historical;
            string keyInfo=keyCount+" 个空项（历史遗留 "+historical+"，跟踪卸载 "+tracked+"）";
            string hold=recent>0?recent+" 个空项近期有变动。点「详情」查看复查时间。":"";
            string preserved=protectedKeys+" 个空项已保护"+(returned>0?"，其中 "+returned+" 个删除后再次出现":"")+"。点「详情」查看原因。";
            Txt("TableNote").Foreground = Paint(hidden ? "#9A550C" : "#546E7A");
            Txt("TableNote").Text = hidden ? "有 " + (count - visibleCount).ToString("N0") + " 个已选项不在当前列表中。删除前请查看「已选」。" :
                tab == 2 ? (keyCount>0?"推荐 "+keyInfo+"。点「详情」核对依据。":protectedKeys>0?preserved:recent>0?hold:"暂无推荐空项。点击「详情」查看软件关联和保留原因。") :
                tab == 3 ? "程序更新或搬迁也可能导致路径失效，请先核对。" :
                onlyRecommended ? "已选中 "+recommended.ToString("N0")+" 项推荐"+(keyCount>0?"，含 "+keyInfo+"。":"，均已自动核实。")+"删除前请核对。" :
                count>0 ? "已自定义勾选。请在「已选」中核对文件和注册表项。" :
                recommended>0 ? "当前未勾选。点击「仅选推荐」可恢复 "+recommended.ToString("N0")+" 项推荐。" :
                ctx.Results.Count==0 ? "本次没有可勾选的项目。" :
                "暂无推荐项。"+(inUse>0?inUse.ToString("N0")+" 个文件占用中。":"")+
                    (protectedKeys>0?preserved:recent>0?hold:registry>0?registry.ToString("N0")+" 个注册表项未满足推荐条件。点击「详情」查看依据。":"点击「详情」查看核实依据。");
            if (!hidden && ctx.Options.MultiDrive && (tab == 4 || (tab==GroupTab && resultGroup.Part==ResultPart.Personal)))
                Txt("TableNote").Text = "文件分析仅供查看。点击「详情」定位文件或核对重复文件的参照路径。";
            if (ctx.Options.Folder != null || (ctx.Options.MultiDrive && !ctx.Options.Junk && !ctx.Options.EmptyKey && !ctx.Options.Leftover))
            {
                Txt("TableNote").Text = "文件分析仅供查看。点击「详情」可定位文件，重复项会标明参照文件。";
                Txt("Selection").Text = (ctx.Options.MultiDrive ? "磁盘文件" : "当前文件夹") + "  ·  " + shown.Count.ToString("N0") + " 项";
            }
        }
    }
}
