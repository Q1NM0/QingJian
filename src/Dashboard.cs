using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

namespace QingJian
{
    internal sealed class DisplaySettings
    {
        internal const string RenderFile="render-342.txt";
        internal const string LightFile="light-home-343.txt";
        internal const string ToolsFile="light-tools-345.txt";
        internal static bool ToolsEnabled { get { return SafeStore.Read(ToolsFile).Trim()!="off"; } }
        internal const string ReturnFile="return-home-344.txt";
        internal static bool ReturnEnabled { get { return SafeStore.Read(ReturnFile).Trim()!="off"; } }
        internal static bool LightEnabled { get { return SafeStore.Read(LightFile).Trim()!="off"; } }
        internal static bool SaveMemory { get { return SafeStore.Read(RenderFile).Trim()!="system"; } }
        internal bool Compact=true,Tray,Game=true,Alerts=true;
        internal int Zoom=100,Low=10,Age=30;
        internal void Save()
        {
            SafeStore.Write("display-v3.txt",String.Join("|",Compact?"True":"Hidden",Tray,Game,Alerts,Zoom,Low,Age));
        }
        internal static DisplaySettings Load()
        {
            var d=new DisplaySettings();
            string[] p=SafeStore.Read("display-v3.txt").Split('|');
            if(p.Length!=7)return d;
            // In 3.1 a saved False only meant that the tool catalog was open.
            d.Compact=p[0]!="Hidden"; d.Tray=p[1]=="True"; d.Game=p[2]!="False"; d.Alerts=p[3]!="False";
            int n;
            if(int.TryParse(p[4],out n) && new[]{90,100,110,120,130}.Contains(n))d.Zoom=n;
            if(int.TryParse(p[5],out n) && new[]{5,10,15,20}.Contains(n))d.Low=n;
            if(int.TryParse(p[6],out n) && new[]{7,15,30}.Contains(n))d.Age=n;
            return d;
        }
    }
    internal sealed partial class Desktop
    {
        DisplaySettings display=DisplaySettings.Load();
        IDisposable notification;
        DispatcherTimer monitor;
        bool monitoring,checking;
        Action noticeChanged=delegate{};
        readonly List<string> notices=new List<string>();
        DateTime lastAlert=DateTime.MinValue;
        string previousNotice="";
        bool refreshPaused;
        bool CanRefresh{get{return win.IsVisible && win.WindowState!=WindowState.Minimized;}}
        void StartRefresh()
        {
            refreshPaused=!CanRefresh;
            if(!refreshPaused)timer.Start();
        }
        void SyncRefresh()
        {
            bool visible=CanRefresh;
            if(!visible)
            {
                if(timer.IsEnabled){timer.Stop();refreshPaused=true;}
                foreach(string id in new[]{"FocusPanel","ProTools","Home","HealthPage","ResultOverview","ResultDetails","DriverPage"}){
                    var element=win.FindName(id) as FrameworkElement;
                    if(element!=null && element.HasAnimatedProperties)element.BeginAnimation(UIElement.OpacityProperty,null);
                }
                var ring=Get<System.Windows.Shapes.Ellipse>("ScoreArc");
                if(ring.HasAnimatedProperties)ring.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty,null);
            }
            else if(refreshPaused && busy){refreshPaused=false;Tick();timer.Start();}
            var meter=win.FindName("Meter") as ProgressBar;
            if(busy && meter!=null)meter.IsIndeterminate=visible && processing==0 && (ctx==null || ctx.ProgressPercent<0);
            if(driverWorking)Get<ProgressBar>("DriverMeter").IsIndeterminate=visible;
        }
        void InitPageMotion()
        {
            Motion("FocusPanel");
        }
        void Motion(string name)
        {
            // A full-window opacity animation makes the CPU redraw every pixel on each frame.
            if(!Economy.LowSpec && RenderOptions.ProcessRenderMode!=System.Windows.Interop.RenderMode.SoftwareOnly)
            {
                var panel=Get<FrameworkElement>(name);
                panel.IsVisibleChanged+=delegate{
                    if(!panel.IsVisible || win.WindowState==WindowState.Minimized || !win.IsLoaded || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)return;
                    var fade=new System.Windows.Media.Animation.DoubleAnimation(0.82,1,TimeSpan.FromMilliseconds(120)){
                        FillBehavior=System.Windows.Media.Animation.FillBehavior.Stop};
                    panel.BeginAnimation(UIElement.OpacityProperty,fade);
                };
            }
        }
        void InitDashboard()
        {
            ActionOf("ModeSwitch",delegate{SetToolsPage(!toolsOpen);});
            win.PreviewKeyDown+=delegate(object sender,System.Windows.Input.KeyEventArgs e){
                if(e.Key==System.Windows.Input.Key.Escape && toolsOpen && Get<ScrollViewer>("Overview").IsVisible && !busy)
                {SetToolsPage(false);e.Handled=true;}
            };
            win.SizeChanged+=delegate{FitDisplay();};
            LayoutTools(); FitDisplay();
        }
        bool toolsOpen;
        void SetToolsPage(bool open)
        {
            toolsOpen=open;
            LayoutTools(true);
            Get<ScrollViewer>("Overview").ScrollToTop();
        }
        void LayoutTools(bool switching=false)
        {
            Show("ProTools",toolsOpen);Show("FocusPanel",!toolsOpen);
            Show("QuickStrip",display.Compact);
            Txt("CatalogAction").Text=toolsOpen?"返回首页":"全部工具";
            Show("CatalogIcon",!toolsOpen);
            RenderShelf(switching);
        }
        void FitDisplay()
        {
            double w=win.ActualWidth>0?win.ActualWidth:win.Width;
            double h=win.ActualHeight>0?win.ActualHeight:win.Height;
            if(w<100 || h<100)return;
            double scale=Math.Min(display.Zoom/100.0,Math.Min((w-16)/865,(h-40)/566));
            var grid=(Grid)win.Content;
            var old=grid.LayoutTransform as ScaleTransform;
            if(old==null || Math.Abs(old.ScaleX-scale)>.002)grid.LayoutTransform=new ScaleTransform(scale,scale);
            bool small=h/scale<675;
            var ring=Get<Viewbox>("FocusRing");
            ring.Width=ring.Height=small?174:211;
            var strip=Get<Border>("QuickStrip");
            strip.Margin=new Thickness(0,small?22:42,0,0);
            strip.Padding=new Thickness(0,small?10:21,0,0);
        }
        void SaveDisplay()
        {
            try{display.Save();}catch(Exception e){keepSession=true;Tell("无法保存设置，仅本次运行有效。\n"+e.Message);}
            LayoutTools();FitDisplay();
            if(monitoring){SetTray();SyncMonitor();if(activeMode==2 || !display.Alerts)RefreshNotices();}
        }
        void DisplayPage()
        {
            var ui=new Sheet(this,"显示与性能",625);
            Func<string,bool,CheckBox> check=(title,on)=>{
                var box=new CheckBox{Content=title,IsChecked=on,Style=(Style)win.FindResource("Check"),
                    Padding=new Thickness(7,0,0,0),Margin=new Thickness(0,8,0,4)};
                ui.Add(box);return box;};
            Func<string,int[],int,ComboBox> choice=(title,choices,n)=>{
                var row=new DockPanel{Margin=new Thickness(0,6,0,6)};
                var values=new ComboBox{ItemsSource=choices,SelectedItem=n,Width=105,Height=30,VerticalContentAlignment=VerticalAlignment.Center};
                DockPanel.SetDock(values,Dock.Right);row.Children.Add(values);
                row.Children.Add(new TextBlock{Text=title,VerticalAlignment=VerticalAlignment.Center});
                ui.Add(row);return values;};
            Func<string,string[],int,ComboBox> pick=(caption,names,index)=>{
                var row=new DockPanel{Margin=new Thickness(0,4,0,6)};
                var values=new ComboBox{ItemsSource=names,SelectedIndex=index,Width=215,Height=33,VerticalContentAlignment=VerticalAlignment.Center};
                DockPanel.SetDock(values,Dock.Right);row.Children.Add(values);
                row.Children.Add(new TextBlock{Text=caption,VerticalAlignment=VerticalAlignment.Center,FontWeight=FontWeights.DemiBold});
                ui.Add(row);return values;};
            var runtime=pick("运行方式",new[]{"极简 · 全部手动","轻量 · 仅启动检查更新","主动提醒 · 运行时检查"},activeMode);
            var desc=ui.Note("");
            Action explain=delegate{desc.Text=new[]{
                "暂停启动更新、定时体检和自动提醒。已创建的任务可在定时体检里停用。",
                "保留启动更新偏好与已设置的定时体检。按需刷新磁盘和通知。",
                "总览显示期间每 10 分钟自动刷新。最小化后暂停，退出后停止。"}[runtime.SelectedIndex];};
            runtime.SelectionChanged+=delegate{explain();};explain();
            var scanMode=pick("扫描档位",new[]{"节能","均衡","高性能"},ScanControl.LoadMode());
            ui.Note("档位设定扫描上限。扫描时 CPU 或内存占用较高会自动降速，负载降低后恢复。");
            bool current=DisplaySettings.SaveMemory;
            var lowMemory=check("省内存绘制（重新打开轻检后生效）",current);
            ui.Note("用 CPU 绘制，省去整页淡入。如果滚动或缩放不流畅，可取消勾选，恢复系统默认绘制。");
            bool fastHome=DisplaySettings.LightEnabled;
            var light=check("轻量首页（重新打开轻检后生效）",fastHome);
            ui.Note("先显示评分和常用工具。需开启省内存绘制。使用托盘、主动提醒或自定义常用工具时直接打开完整首页。");
            bool lightTools=DisplaySettings.ToolsEnabled;
            var toolMode=check("轻量工具（重新打开轻检后生效）",lightTools);
            ui.Note("从轻量首页直接浏览和搜索工具，查看磁盘空间、空间趋势和清理记录。扫描和恢复等操作仍会加载完整界面。");
            bool release=DisplaySettings.ReturnEnabled;
            var back=check("返回轻量首页后释放内存",release);
            ui.Note("在首页停留 4 秒后生效，再次打开工具时需重新加载。频繁切换工具时可关闭。");
            var color=pick("主题色",new[]{"松石绿","深海蓝","鸢尾紫","陶土橙","自定义"},Array.IndexOf(accents,accentHex)>=0?Array.IndexOf(accents,accentHex):4);
            var input=new TextBox{Text=accentHex,Width=134,Height=30,MaxLength=7,VerticalContentAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Right};
            ui.Add(input);
            input.Visibility=color.SelectedIndex==4?Visibility.Visible:Visibility.Collapsed;
            var preview=ui.Note("自定义使用 #RRGGBB 格式，例如 #27618F。浅色会自动加深，保持文字清晰。");
            preview.Visibility=input.Visibility;
            color.SelectionChanged+=delegate{input.Visibility=preview.Visibility=color.SelectedIndex==4?Visibility.Visible:Visibility.Collapsed;};
            var compact=check("首页显示常用工具",display.Compact);
            var follow=check("跟随 Windows 深浅色",FollowWindows);
            var zoom=choice("界面和字号缩放（%）",new[]{90,100,110,120,130},display.Zoom);
            ui.Note("会根据屏幕和窗口大小限制缩放幅度。需要更大字号时可先最大化。");
            var tray=check("最小化时收进系统托盘，双击图标恢复",display.Tray);
            var game=check("游戏模式，检测到全屏游戏或演示时暂缓定时体检",display.Game);
            ui.Note("采用 Windows 全屏状态，部分无边框游戏可能无法识别。只影响自动任务，连续等待 20 分钟后跳过本次体检。");
            var alerts=check("通知中心显示磁盘和隔离区提醒",display.Alerts);
            var low=choice("剩余空间低于（%）",new[]{5,10,15,20},display.Low);
            var age=choice("隔离文件保留满多少天时提醒",new[]{7,15,30},display.Age);
            ui.Note("可在通知中心手动刷新。仅主动提醒模式定期检查，不会自动清理。");
            ui.Cancel("取消");ui.Button("保存","Main",delegate{
                if(color.SelectedIndex==4 && !ValidAccent(input.Text)){ui.Hint("请填写六位十六进制颜色，例如 #27618F。");return;}
                ui.Dialog.DialogResult=true;});
            if(!ui.Show())return;
            display.Zoom=(int)zoom.SelectedItem;display.Age=(int)age.SelectedItem;display.Low=(int)low.SelectedItem;
            display.Compact=compact.IsChecked==true;display.Tray=tray.IsChecked==true;
            display.Game=game.IsChecked==true;display.Alerts=alerts.IsChecked==true;
            try{
                if((lowMemory.IsChecked==true)!=current)
                    SafeStore.Write(DisplaySettings.RenderFile,lowMemory.IsChecked==true?"software":"system");
                if((light.IsChecked==true)!=fastHome)
                    SafeStore.Write(DisplaySettings.LightFile,light.IsChecked==true?"on":"off");
                if((back.IsChecked==true)!=release)
                    SafeStore.Write(DisplaySettings.ReturnFile,back.IsChecked==true?"on":"off");
                if((toolMode.IsChecked==true)!=lightTools)
                    SafeStore.Write(DisplaySettings.ToolsFile,toolMode.IsChecked==true?"on":"off");
                ScanControl.SaveMode(scanMode.SelectedIndex);
                SafeStore.Write("runtime-31.txt",runtime.SelectedIndex.ToString());
                activeMode=runtime.SelectedIndex;
                if(activeMode==0)StopStartupCheck();
                accentHex=color.SelectedIndex==4?input.Text.ToUpperInvariant():accents[color.SelectedIndex];
                SafeStore.Write("accent-31.txt",accentHex);
                SafeStore.Write("theme-sync-34.txt",follow.IsChecked==true?"on":"off");
                night=PreferredNight();
            }catch(Exception ex){keepSession=true;Tell("部分设置无法保存。\n"+ex.Message);}
            ApplyPalette();SaveDisplay();FillDisks();RenderScore();
        }

        [DllImport("shell32.dll")]
        static extern int SHQueryUserNotificationState(out int state);
        internal static bool FullScreenGame()
        {
            try{int state;return SHQueryUserNotificationState(out state)==0 && (state==3 || state==4);}
            catch{return false;}
        }
        static Func<bool> ScheduledPause()
        {
            if(!DisplaySettings.Load().Game)return null;
            long next=0,start=0;
            bool paused=false;
            var sw=System.Diagnostics.Stopwatch.StartNew();
            return delegate{
                var now=sw.ElapsedMilliseconds;
                if(now<next)return paused;
                next=now+2500;
                bool active=FullScreenGame();
                if(!paused && active)start=now;
                if(active && now-start>=1200000)throw new OperationCanceledException("全屏持续 20 分钟，跳过本次体检。");
                return paused=active;
            };
        }
        internal static int RuntimeMode()
        {
            string mode=SafeStore.Read("runtime-31.txt").Trim();
            return mode=="0"?0:mode=="2"?2:1;
        }
        internal static bool ManualMode{get{return RuntimeMode()==0;}}
        int activeMode=RuntimeMode();
        internal bool MonitorActive{get{return monitor!=null && monitor.IsEnabled;}}
        void SyncMonitor()
        {
            if(monitor==null)return;
            bool enable=monitoring && activeMode==2 && win.WindowState!=WindowState.Minimized && Get<ScrollViewer>("Overview").IsVisible;
            if(enable && !monitor.IsEnabled)monitor.Start();
            else if(!enable && monitor.IsEnabled)monitor.Stop();
        }
        internal void EnableDashboardMonitoring()
        {
            win.Loaded+=delegate{
                monitoring=true;SetTray();
                monitor=new DispatcherTimer{Interval=TimeSpan.FromMinutes(10)};
                monitor.Tick+=delegate{
                    if(monitoring && activeMode==2 && !busy && !driverWorking && win.IsEnabled &&
                       win.WindowState!=WindowState.Minimized && !(display.Game && FullScreenGame())){
                        FillDisks();RefreshNotices();
                    }
                };
                SyncMonitor();
            };
            win.ContentRendered+=FirstDashboard;
            win.StateChanged+=delegate{
                if(notification!=null && win.WindowState==WindowState.Minimized)win.Hide();
                SyncMonitor();
            };
            Get<ScrollViewer>("Overview").IsVisibleChanged+=delegate{SyncMonitor();};
            win.Closed+=delegate{win.ContentRendered-=FirstDashboard;monitoring=false;SyncMonitor();ReleaseTray();};
        }
        void FirstDashboard(object sender,EventArgs args)
        {
            win.ContentRendered-=FirstDashboard;
            if(activeMode!=0 && CanRefresh && Get<ScrollViewer>("Overview").IsVisible)FillDisks();
            if(activeMode==2 && MonitorActive)RefreshNotices();
        }
        void ReleaseTray()
        {
            var active=notification;
            notification=null;
            if(active!=null)DisposeIcon(active);
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void DisposeIcon(IDisposable active)
        {
            var icon=(Forms.NotifyIcon)active;
            icon.Visible=false;
            if(icon.ContextMenu!=null)icon.ContextMenu.Dispose();
            if(icon.Icon!=null)icon.Icon.Dispose();
            icon.Dispose();
        }
        void ShowDesktop()
        {
            win.Show();if(win.WindowState==WindowState.Minimized)win.WindowState=WindowState.Normal;win.Activate();
        }
        void SetTray()
        {
            if(!display.Tray){ReleaseTray();return;}
            if(notification==null)CreateTray();
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void CreateTray()
        {
            try
            {
                var trayIcon=new Forms.NotifyIcon{Text="轻检 3.4.5",Icon=System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location)};
                notification=trayIcon;
                trayIcon.ContextMenu=new Forms.ContextMenu();
                trayIcon.ContextMenu.MenuItems.Add("打开轻检",delegate{ShowDesktop();});
                trayIcon.ContextMenu.MenuItems.Add("通知中心",delegate{ShowDesktop();if(win.IsEnabled && !busy && !driverWorking)InboxPage();});
                trayIcon.ContextMenu.MenuItems.Add("退出",delegate{ShowDesktop();if(win.IsEnabled && win.OwnedWindows.Count==0)win.Close();});
                trayIcon.DoubleClick+=delegate{ShowDesktop();};
                trayIcon.BalloonTipClicked+=delegate{ShowDesktop();};
                trayIcon.Visible=true;
            }
            catch{ReleaseTray();Tell("无法使用系统托盘，将使用普通最小化。");}
        }
        internal static IEnumerable<SafeStore.Entry> MatchVault(IEnumerable<SafeStore.Entry> source,string drive,int age,DateTime now)
        {
            return source.Where(e=>(drive==null || e.Original.StartsWith(drive,StringComparison.OrdinalIgnoreCase))
                && (age==0 || e.Stored<=now.AddDays(-age)));
        }
        async void RefreshNotices()
        {
            if(checking || !monitoring)return;
            if(!display.Alerts){notices.Clear();RefreshToolsText();Show("AlertNotice",false);noticeChanged();return;}
            if(win.WindowState==WindowState.Minimized)return;
            checking=true;noticeChanged();
            var days=display.Age;var low=display.Low;
            var result=new List<string>();
            try
            {
                await Task.Run(delegate{
                    foreach(string root in DiskCatalog.ReadyRoots())
                    {
                        try
                        {
                            var disk=new DriveInfo(root);
                            long bytes=disk.AvailableFreeSpace;
                            if(bytes<disk.TotalSize*(low/100.0))result.Add(root[0]+" 盘可用 "+Format.Size(bytes)+"，低于 "+low+"%。");
                        }
                        catch(IOException){}catch(UnauthorizedAccessException){}
                    }
                    int errors;
                    var old=MatchVault(SafeStore.List(out errors),null,days,DateTime.UtcNow).ToList();
                    if(old.Count>0)result.Add("隔离满 "+days+" 天的文件有 "+old.Count+" 个，共 "+Format.Size(old.Sum(x=>x.Size))+"。请核对后再决定是否清理。");
                    if(errors>0)result.Add("隔离区有 "+errors+" 项未能读取，请核对磁盘和权限。");
                    var warning=HealthAlerts.DiskWarning();
                    if(!String.IsNullOrWhiteSpace(warning))result.Add(warning);
                });
            }
            catch{result.Add("部分状态暂时无法读取，请稍后重试。");}
            finally{checking=false;PlanReturn();}
            if(!monitoring)return;
            if(!display.Alerts || display.Low!=low || display.Age!=days){RefreshNotices();return;}
            notices.Clear();notices.AddRange(result);
            RefreshToolsText();
            Btn("AlertNotice").Content=notices.Count==0?"通知":"通知 "+notices.Count;
            Show("AlertNotice",notices.Count!=0);
            noticeChanged();
            string summary=String.Join("\n",notices);
            if(activeMode==2 && win.WindowState!=WindowState.Minimized && notification!=null && summary!="" && summary!=previousNotice && (DateTime.UtcNow-lastAlert).TotalHours>=2)
            {
                try{((Forms.NotifyIcon)notification).ShowBalloonTip(7000,"轻检  ·  "+notices.Count+" 条提醒",notices[0],Forms.ToolTipIcon.Info);}
                catch{}
                lastAlert=DateTime.UtcNow;
            }
            previousNotice=summary;
        }
        void InboxPage()
        {
            if(activeMode!=2)RefreshNotices();
            var ui=new Sheet(this,"通知中心",590);
            var header=ui.Note("",true);
            var body=ui.Note("");
            ui.Row("磁盘与文件","查看剩余容量及占用排行。",SpacePage);
            ui.Row("文件隔离区","筛选已保留 7、15 或 30 天的文件。",VaultPage);
            ui.Row("硬盘健康","查看 Windows 报告的磁盘状态。",DiskHealthPage);
            ui.Row("显示与性能","设置通知阈值、游戏模式和托盘。",DisplayPage);
            ui.Cancel();var refresh=ui.Button("刷新","Main",RefreshNotices);
            Action update=delegate{
                header.Text=!display.Alerts?"已关闭状态提醒。":checking?"正在检查本机状态…":
                    notices.Count==0?"暂时没有需要处理的提醒。":"当前有 "+notices.Count+" 条提醒。";
                body.Text=String.Join("\n",notices.Select(s=>"•  "+s));
                body.Visibility=notices.Count>0?Visibility.Visible:Visibility.Collapsed;
                refresh.IsEnabled=display.Alerts && !checking;
            };
            noticeChanged+=update;
            try{update();ui.Show();}finally{noticeChanged-=update;}
        }
    }
}
