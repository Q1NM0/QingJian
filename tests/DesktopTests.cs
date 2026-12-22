using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Threading;
using System.Windows.Input;
namespace QingJian
{
    internal static class DesktopTests
    {
        static Desktop d;
        static void Check(bool success,string label) { if(!success) throw new InvalidOperationException(label); }
        static void Pump() { d.win.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate {})); }
        static void Click(string name) { var b=d.Get<Button>(name); Check(b.IsEnabled && b.IsVisible,name); b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b)); Pump(); }
        static void Group(string name)
        {
            var b=d.Get<WrapPanel>("ToolGroups").Children.OfType<Button>().Single(x=>Object.Equals(x.Content,name));
            Check(b.IsVisible,name);b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));Pump();
        }
        static void ToggleTheme(){Click("ModeSwitch");Click("ThemeBtn");Click("ModeSwitch");}
        static MemoryStream Render(FrameworkElement root, int pixels)
        {
            int w=pixels>0?pixels:(int)Math.Ceiling(root.ActualWidth);
            int h=pixels>0?pixels:(int)Math.Ceiling(root.ActualHeight);
            DrawingVisual dv=new DrawingVisual();
            using (DrawingContext dc=dv.RenderOpen()) dc.DrawRectangle(new VisualBrush(root){Stretch=Stretch.Fill},null,new Rect(0,0,w,h));
            var bmp=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
            bmp.Render(dv);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            var ms=new MemoryStream(); png.Save(ms);
            return ms;
        }
        static void Capture(string path)
        {
            Pump(); d.win.UpdateLayout();
            File.WriteAllBytes(path+".png",Render((FrameworkElement)d.win.Content,0).ToArray());
        }
        static System.Collections.Generic.IEnumerable<T> All<T>(DependencyObject top) where T : DependencyObject
        {
            if(top is T)yield return (T)top;
            for(int j=0;j<VisualTreeHelper.GetChildrenCount(top);j++)
                foreach(T child in All<T>(VisualTreeHelper.GetChild(top,j)))yield return child;
        }
        static void CancelDialog(string button,string picture,bool danger=false)
        {
            bool checkedDialog=false;
            d.win.Dispatcher.BeginInvoke(new Action(delegate{
                var dialog=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w!=d.win && w.IsVisible);
                if(dialog==null)return;
                try
                {
                    dialog.UpdateLayout();
                    var content=(FrameworkElement)dialog.Content;
                    File.WriteAllBytes(picture+".png",Render(content,0).ToArray());
                    if(danger)
                    {
                        var confirm=All<Button>(content).Single(b=>Object.Equals(b.Content,"确认删除"));
                        Check(!confirm.IsEnabled,"registry unconfirmed");
                        var box=All<CheckBox>(content).Single(c=>c.Content.ToString().Contains("已核对所选注册表项"));
                        box.IsChecked=true;box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent,box));
                        Check(confirm.IsEnabled,"registry confirmed");
                    }
                    checkedDialog=true;
                }
                finally {dialog.DialogResult=false;}
            }),DispatcherPriority.ApplicationIdle);
            Click(button); Check(checkedDialog,"missing dialog: "+button);
        }
        static void DriverUi()
        {
            // The only real device operation is opening the local inventory. No online
            // search, elevation, license acceptance or driver installation is invoked.
            Click("DriverStart");
            DateTime until=DateTime.Now.AddSeconds(45);
            while(!d.Get<Button>("DriverRefresh").IsVisible && DateTime.Now<until){ Pump(); Thread.Sleep(15); }
            Pump();
            var rows=d.Get<ListBox>("DriverRows");
            var install=d.Get<Button>("DriverInstall");
            Check(d.Get<Grid>("DriverPage").IsVisible && d.Get<Button>("DriverSearch").IsVisible,"inventory did not finish");
            Check(!install.IsEnabled,"local inventory cannot install");
            Console.WriteLine("Driver page opened, local devices: "+rows.Items.Count);
            var local=new InventoryResult { Devices={
                new DeviceDriver {Name="示例无线网卡", ClassName="Net", Vendor="示例网络",
                    InstanceId="SIM1", HardwareIds=new[]{@"PCI\EXAMPLE"}, Version="1.0.0.0", Date=new DateTime(2024,4,1), ProblemCode=0},
                new DeviceDriver {Name="系统固件", ClassName="Firmware", Vendor="示例硬件",
                    InstanceId="SIM2", HardwareIds=new[]{@"UEFI\DEMO"}, Version="3.1.0.0", Date=new DateTime(2024,8,10), ProblemCode=0},
                new DeviceDriver {Name="蓝牙适配器", ClassName="Bluetooth", Vendor="示例硬件",
                    InstanceId="SIM3", HardwareIds=new[]{"TEST3"}, Version="1.5.2.0", Date=new DateTime(2025,5,20), ProblemCode=22},
                new DeviceDriver {Name="多媒体控制器", ClassName="MEDIA", InstanceId="SIM4", HardwareIds=new[]{"TEST4"}, ProblemCode=28},
                new DeviceDriver {Name="示例设备", InstanceId="SIM5", HardwareIds=new[]{"TEST5"}}
            }};
            var candidates=new List<DriverOffer> {
                new DriverOffer {Title="示例网络 - Net - 2.0.0.0", Id=Guid.NewGuid().ToString("D"), Revision=1,
                    ClassName="Net", Provider="示例网络", Date=new DateTime(2025,6,1), HardwareId=@"PCI\EXAMPLE",
                    Optional=true, Bytes=3390000, EulaText="仅供界面测试使用的模拟许可文本。"},
                new DriverOffer {Title="示例硬件 - Firmware - 4.0.0.0", Id=Guid.NewGuid().ToString("D"), Revision=2,
                    ClassName="Firmware", Date=new DateTime(2025,6,1), HardwareId=@"UEFI\DEMO", EulaAccepted=true}
            };
            local.Warnings.Add("partial");
            d.DisplayDriverData(local,candidates,true); Click("OfferTab");
            Check(!rows.Items.Cast<DriverRow>().Any(r=>r.Selectable),"partial inventory");
            local.Warnings.Clear();
            d.DisplayDriverData(local,candidates,false);Click("OfferTab");
            Check(!rows.Items.Cast<DriverRow>().Any(r=>r.Selectable),"partial online search");
            d.DisplayDriverData(local,candidates,true);
            d.Get<TextBlock>("DriverHeading").Text="发现 2 个候选驱动包";
            d.Get<TextBlock>("DriverSummary").Text="Windows 更新提供 2 个候选包。没有检出更新不代表已是厂商最新版。";
            Click("DeviceTab");Capture("driver-list");
            Check(rows.Items.Count==5 && ((DriverRow)rows.Items[4]).Badge=="未能核实","unknown status");
            Click("ProblemTab");
            Check(rows.Items.Count==2 && ((DriverRow)rows.Items[0]).Badge=="已禁用" && ((DriverRow)rows.Items[1]).Badge=="缺少驱动","status codes");
            Click("OfferTab"); Check(rows.Items.Count==2 && !install.IsEnabled,"no default selection");
            var choice=(DriverRow)rows.Items[0];
            var blocked=(DriverRow)rows.Items[1];
            blocked.Selected=true; Check(!blocked.Selected && !install.IsEnabled,"firmware cannot be selected");
            var check=All<CheckBox>(rows).Single(b=>b.DataContext==choice);
            check.IsChecked=true; Pump(); Check(choice.Selected && install.IsEnabled,"select driver");
            Capture("drivers");
            d.Get<TextBox>("DriverQuery").Text="Firmware"; Pump();
            Check(rows.Items.Count==1 && d.Get<TextBlock>("DriverNote").Text.Contains("1 个已选"),"hidden driver selection");
            Click("ClearDriverQuery");
            d.win.Dispatcher.BeginInvoke(new Action(delegate {
                var modal=Application.Current.Windows.OfType<Window>().Single(w=>w!=d.win && w.IsVisible);
                try
                {
                    modal.UpdateLayout();
                    var content=(FrameworkElement)modal.Content;
                    var ok=All<Button>(content).Single(b=>Object.Equals(b.Content,"确认下载并安装"));
                    var marks=All<CheckBox>(content).ToArray();
                    Check(!ok.IsEnabled && marks.Length==2,"requires terms and explicit confirmation");
                    File.WriteAllBytes("driver-review.png",Render(content,0).ToArray());
                    for(int i=0;i<marks.Length;i++)
                    {
                        marks[i].IsChecked=true;
                        marks[i].RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent,marks[i]));
                        Check(ok.IsEnabled==(i==marks.Length-1),"all confirmations required");
                    }
                }
                finally { modal.DialogResult=false; }
            }),DispatcherPriority.ApplicationIdle);
            Check(!d.ConfirmDrivers(new List<DriverChoice>{choice.Choice}),"cancel dialog");
            Click("DriverDeselect"); Check(!install.IsEnabled,"deselect driver");
            Click("DriverBack"); Check(d.Get<Grid>("Home").IsVisible,"back to cleanup");
            Console.WriteLine("Driver UI checks passed");
        }
        static void OverviewUi()
        {
            var offline=new System.Threading.Tasks.TaskCompletionSource<ReleaseFeed>();
            offline.SetException(new IOException("未能建立连接。"));
            d.CheckChannel=delegate{return offline.Task;};
            bool opened=false;
            var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(100)};
            timer.Tick+=delegate{
                var sheet=Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w!=d.win && w.IsVisible);
                if(sheet==null)return;
                if(sheet.Title.Contains("设置与更新"))
                {
                    var trigger=All<Button>(sheet).Single(b=>Object.Equals(b.Content,"检查更新"));
                    trigger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,trigger));return;
                }
                timer.Stop();
                try
                {
                    Check(sheet.Title.Contains("检查轻检更新"),"open update page");
                    var content=(FrameworkElement)sheet.Content;
                    Check(!All<Button>(content).Single(b=>Object.Equals(b.Content,"一键更新")).IsEnabled,"no installation without signature");
                    File.WriteAllBytes("update-sheet.png",Render(content,0).ToArray());opened=true;
                }
                finally{sheet.DialogResult=false;}
            };
            timer.Start();Click("About");Check(opened,"release settings");
            Click("ModeSwitch");opened=false;timer.Start();Click("QuickUpdate");Check(opened,"update shortcut");Click("ModeSwitch");
            Click("Health");
            var until=DateTime.UtcNow.AddSeconds(90);
            while(!d.Get<Grid>("HealthPage").IsVisible && DateTime.UtcNow<until){Pump();Thread.Sleep(15);}
            Check(d.Get<Grid>("HealthPage").IsVisible && !d.Get<Grid>("Results").IsVisible && SafeStore.Read("health.log").Contains("手动体检"),"inline health dashboard");
            Check(!d.win.OwnedWindows.Cast<Window>().Any(w=>w.IsVisible),"health needs no modal");
            Click("HealthCleanup");
            Check(d.Get<FrameworkElement>("ResultOverview").IsVisible,"summary after check");
            Click("ResultDone");
        }
        static void Icon()
        {
            int[] sizes={16,24,32,48,64,128,256};
            var data=sizes.Select(n=>Render(d.Get<Border>("Brand"),n).ToArray()).ToList();
            using(var b=new BinaryWriter(File.Create("QingJian.ico")))
            {
                b.Write((ushort)0);b.Write((ushort)1);b.Write((ushort)sizes.Length);int offset=6+16*sizes.Length;
                for(int i=0;i<sizes.Length;i++)
                {
                    b.Write((byte)sizes[i]);b.Write((byte)sizes[i]);b.Write((ushort)0);
                    b.Write((ushort)1);b.Write((ushort)32);b.Write((int)data[i].Length);b.Write(offset);
                    offset+=data[i].Length;
                }
                foreach(var bytes in data)b.Write(bytes);
            }
        }
        sealed class OldChrome : HistoryProbe
        {
            internal override string ReadString(bool machine,string key,string name)
            {return name=="lastrun"?(DateTime.UtcNow.AddDays(-40).ToFileTimeUtc()/10).ToString():null;}
            internal override bool Value(bool machine,string key,string name)
            {return name==Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)+@"\Google\Chrome\Application\chrome.exe";}
            internal override bool Exists(bool machine,string key){return false;}
            internal override LeftoverScanner.State DirectoryState(string path){return LeftoverScanner.State.Missing;}
        }
        static void RegistryUsage()
        {
            var ctx=new ScanContext(new Options(),CancellationToken.None){Visited=5410};
            var stamp=DateTime.UtcNow.AddDays(-2);
            var sample=new EmptyKeyReceipt{Path=@"HKCU\SOFTWARE\Skypond\EchoPad",Name="EchoPad",Publisher="Skypond",
                Registration=@"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\EchoPad",
                Location=Path.GetFullPath("missing-"+Guid.NewGuid().ToString("N")),Written=stamp.ToFileTimeUtc(),RecordedUtc=stamp.AddMinutes(1)};
            var apps=new KeyUsageInventory(new DesktopApp[0],new[]{"DemoPlayer"},true);
            var usage=new EmptyKeyUsage(apps,new[]{sample},new OldChrome());
            foreach(string path in new[]{@"HKCU\SOFTWARE\Google\Chrome\Extensions",sample.Path,@"HKCU\SOFTWARE\DemoStudio\DemoPlayer", @"HKCU\SOFTWARE\DemoBrowser\Extensions",
                @"HKLM\SOFTWARE\DemoTools\Profiles",@"HKCU\SOFTWARE\AppDataLow\Software\Example"})
            {
                var item=new Finding(Category.EmptyKey,Path.GetFileName(path),path,"无子项，也没有任何值。",null,stamp.ToLocalTime());
                ctx.Add(item);usage.Assess(item);
            }
            ctx.ApplyReviewedSelection();
            d.ctx=ctx;d.Present();Pump();
            Check(ctx.Results.Count(f=>f.Selected)==2 && ctx.Results.Single(f=>f.Selected && f.KeyEvidence!=null).Path==sample.Path,
                "only history and tracked products selected");
            Check(d.Get<TextBlock>("TableNote").Text.Contains("2 个") && d.Get<TextBlock>("TableNote").Text.Contains("历史"),"explain both types");
            Click("EmptyTab");Capture("registry-usage");
            var past=ctx.Results.Single(f=>f.Selected && f.HistoryEvidence!=null);
            var details=All<Button>(d.Get<ListBox>("Rows")).Single(b=>Object.Equals(b.Tag,"Detail") && b.DataContext==past);
            bool seen=false;
            d.win.Dispatcher.BeginInvoke(new Action(delegate{
                var dlg=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w!=d.win && w.IsVisible);
                if(dlg==null)return;
                try{
                    dlg.UpdateLayout();
                    var content=(FrameworkElement)dlg.Content;
                    seen=All<TextBlock>(content).Any(t=>t.Text.Contains("未跟踪卸载") && t.Text.Contains("Chrome"));
                    File.WriteAllBytes("history-detail.png",Render(content,0).ToArray());
                }finally{dlg.DialogResult=false;}
            }),DispatcherPriority.ApplicationIdle);
            details.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,details));Pump();
            Check(seen,"history reason in detail dialog");
            Click("None");Check(!ctx.Results.Any(f=>f.Selected),"deselect tracked key");
            Click("Suggested");Check(ctx.Results.Count(f=>f.Selected)==2 && past.Selected,"restore both recommendations");
            CancelDialog("Remove","registry-warning",true);
            Check(ctx.Operations.Count==0,"cancel tracked removal");
        }
        static void RegistryProtection()
        {
            const string target=@"HKCU\SOFTWARE\Google\Chrome\Extensions";
            var ctx=new ScanContext(new Options(),CancellationToken.None){Visited=7610};
            var stamp=DateTime.UtcNow.AddDays(-3);
            var apps=new KeyUsageInventory(new DesktopApp[0],new string[0],true);
            var protection=new EmptyKeyUsage(apps,new EmptyKeyReceipt[0],new OldChrome(),null,
                new DeletedKeyIndex(target,stamp.AddMinutes(-3).ToLocalTime(),false),
                new EmbeddedBrowser("NVIDIA App 内置的 Chromium 与本机记录的版本一致，可能使用此项，已保留。"));
            foreach(string path in new[]{target,@"HKLM\SOFTWARE\WOW6432Node\Google\Chrome",@"HKCU\SOFTWARE\Example\SkyNotes"})
            {
                var item=new Finding(Category.EmptyKey,Path.GetFileName(path),path,"无子项，也没有任何值。",null,stamp.ToLocalTime());
                ctx.Add(item);protection.Assess(item);
            }
            ctx.ApplyReviewedSelection();d.ctx=ctx;d.Present();Pump();
            Check(ctx.Results.Count(f=>f.ProtectedKey)==2 && !ctx.Results.Any(f=>f.Selected),"protected in both views");
            Check(d.Get<TextBlock>("Summary").Text.Contains("2 项已保护"),"protected count in header");
            Click("EmptyTab");Capture("protected-keys");
            var select=d.Get<CheckBox>("SelectVisible");
            select.IsChecked=true;select.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent,select));Pump();
            Check(ctx.Results.Single(f=>f.Selected).Title=="SkyNotes","select all skips protected rows");
            Click("None");
            d.Get<TextBox>("Query").Text="NVIDIA App";Pump();
            Check(d.Get<ListBox>("Rows").Items.Count==2 && !select.IsEnabled && !d.Get<Button>("Remove").IsEnabled,
                "component search and protected-only selection");
            d.Get<TextBox>("Query").Text="再次出现";Pump();
            Check(d.Get<ListBox>("Rows").Items.Count==1,"search badge");
            var detail=All<Button>(d.Get<ListBox>("Rows")).Single(b=>Object.Equals(b.Tag,"Detail"));
            bool correct=false;
            d.win.Dispatcher.BeginInvoke(new Action(delegate{
                var dlg=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w!=d.win && w.IsVisible);
                if(dlg==null)return;
                try{
                    dlg.UpdateLayout();
                    var content=(FrameworkElement)dlg.Content;
                    correct=All<TextBlock>(content).Any(t=>t.Text.Contains("再次出现") && t.Text.Contains("NVIDIA App")) &&
                        !All<Button>(content).Any(b=>Object.Equals(b.Content,"勾选此项"));
                    File.WriteAllBytes("key-protection-detail.png",Render(content,0).ToArray());
                }finally{dlg.DialogResult=false;}
            }),DispatcherPriority.ApplicationIdle);
            detail.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,detail));Pump();
            Check(correct,"show both reasons and no select action");
            Click("ClearText");Click("AllTab");
        }
        static void AutoReview()
        {
            var sample=DateTime.Now.AddDays(-14);
            var scope=new Options{Junk=false,EmptyKey=false,Leftover=false};
            var stale=new ScanContext(scope,CancellationToken.None);
            var absent=Path.GetFullPath("gone-"+Guid.NewGuid().ToString("N")+".tmp");
            stale.Add(new Finding(Category.Junk,"gone.tmp",absent,"临时文件",1,sample){Recommended=true});
            stale.Run();
            Check(!stale.Results[0].Selectable && !stale.Results[0].Selected && !stale.Results[0].Recommended,
                "vanished recommendation must be blocked before presentation");
            var cancel=new CancellationTokenSource();
            var stopped=new ScanContext(scope,cancel.Token);
            stopped.Add(new Finding(Category.Junk,"stop.tmp",absent,"临时文件",2,sample){Recommended=true});
            cancel.Cancel();stopped.Run();
            Check(stopped.Cancelled && !stopped.Results[0].Selected && !stopped.Results[0].AutoPick,"no unverified pick on cancellation");
            cancel.Dispose();
            var mixed=new ScanContext(new Options(),CancellationToken.None);
            mixed.Visited=7270;mixed.Skipped=173;
            for(int i=0;i<7;i++){
                var row=new Finding(Category.Junk,"示例缓存 "+i,@"C:\Demo\Cache\"+i+".nvph","着色器缓存，文件由着色器生成",i<4?65536:4096,sample);
                row.Protect("占用中","请关闭相关程序后重新扫描。");mixed.Add(row);
            }
            for(int i=0;i<10;i++)
            {
                mixed.Add(new Finding(Category.EmptyKey,"示例软件 "+i,@"HKCU\SOFTWARE\Demo\Item "+i,"模拟空项",null,sample));
                mixed.Results.Last().ReviewNote="该项仍为空，软件仍可能使用它，请手动核对。";
            }
            d.ctx=mixed;d.Present();Capture("no-recommendations");
            var button=d.Get<Button>("Suggested");
            var note=d.Get<TextBlock>("TableNote");
            Check(!button.IsEnabled && (string)button.Content=="暂无推荐" && !d.Get<Button>("Remove").IsEnabled,"no safe recommendation");
            Check(note.Text.Contains("7 个文件占用中") && note.Text.Contains("10 个注册表项"),"explain zero selections");
            Click("EmptyTab");
            Check(mixed.Results.Last().Badge=="仍为空","verified does not mean recommended");
            bool opened=false;
            d.win.Dispatcher.BeginInvoke(new Action(delegate{
                var w=d.win.OwnedWindows.Cast<Window>().FirstOrDefault(x=>x.IsVisible);
                if(w==null)return;
                string text=string.Join("\n",All<TextBlock>(w).Select(x=>x.Text));
                opened=text.Contains("自动核实") && text.Contains("软件仍可能使用它");
                w.DialogResult=false;
            }),DispatcherPriority.ApplicationIdle);
            var detail=All<Button>(d.Get<ListBox>("Rows")).First(b=>b.Tag as string=="Detail");
            detail.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,detail));
            Check(opened,"review evidence in detail dialog");
            Click("AllTab");
            mixed.Results.Last().Selected=true;Pump();
            Check(d.Get<Button>("Remove").IsEnabled && !button.IsEnabled,"no automatic registry selection");
            Click("None");
        }
        [STAThread]
        public static int Main()
        {
            try
            {
                SafeStore.TestRoot=Path.GetFullPath("ui-test-"+Guid.NewGuid().ToString("N").Substring(0,8));
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                EventManager.RegisterClassHandler(typeof(Window),FrameworkElement.LoadedEvent,
                    new RoutedEventHandler(delegate(object s,RoutedEventArgs e){var w=(Window)s;w.Opacity=0;w.ShowInTaskbar=false;}));
                d=new Desktop();d.win.ShowInTaskbar=false;d.win.ShowActivated=false;d.win.Opacity=0;
                d.win.WindowStartupLocation=WindowStartupLocation.Manual;d.win.Left=-15000;d.win.Top=-15000;
                d.win.Show(); Pump();
                Capture("overview"); Icon();OverviewUi();
                Check(d.Get<ScrollViewer>("Overview").IsVisible,"overview missing");
                ToggleTheme();Capture("night");
                CancelDialog("About","about-dark");Click("ModeSwitch");Group("清理");CancelDialog("Protections","protected-dark");
                Click("CleanHome");Capture("clean-dark");Click("OverviewBack");
                Click("ModeSwitch");Click("ThemeBtn");
                CancelDialog("About","about");CancelDialog("LastHealth","health-log");Group("系统");CancelDialog("Repair","repair");
                Group("清理");CancelDialog("History","history");Group("更新");CancelDialog("HelpFile","guide");Click("ModeSwitch");
                Click("CleanHome");Capture("home");
                Console.WriteLine("Start enabled: "+d.Get<Button>("Start").IsEnabled);
                Check(d.Get<Button>("Start").IsEnabled,"No default categories");
                Check(d.Get<Button>("FullStart").IsEnabled,"No drive scan button");
                CancelDialog("ChooseDrives","drives");
                CancelDialog("Recovery","recovery");CancelDialog("Prefs","settings");
                CancelDialog("Tools","tools");CancelDialog("Rules","rules");CancelDialog("Folder","folder");
                DriverUi();
                Click("OverviewBack");ToggleTheme();Click("CleanHome");
                AutoReview();
                RegistryUsage();
                RegistryProtection();
                Click("OverviewBack");ToggleTheme();Click("CleanHome");
                var test=new ScanContext(new Options(),CancellationToken.None);
                var now=DateTime.Now.AddDays(-29);
                test.Visit("a");test.Visited=5938;
                test.Add(new Finding(Category.Junk,"temp-example.tmp",@"C:\Users\Demo\AppData\Local\Temp\temp-example.tmp","临时文件",29784092,now){Recommended=true});
                test.Add(new Finding(Category.Junk,"error.log",@"C:\Windows\Temp\error.log","系统日志",840293,now));
                test.Add(new Finding(Category.Junk,"f_8ac610",@"C:\Users\Demo\AppData\Local\Microsoft\Edge\User Data\Default\Cache\Cache_Data\f_8ac610","Edge 网页缓存",47890,now));
                test.Add(new Finding(Category.Leftover,"示例程序",@"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Demo","模拟项目",null,now){InspectOnly=true});
                for(int i=0; i<50;i++)
                   test.Add(new Finding(Category.EmptyKey,"示例软件 "+i,@"HKCU\SOFTWARE\Demo\Application "+i,"模拟空项",null,now));
                d.ctx=test; d.Present();Capture("results");
                Check(test.Results.Count(f=>f.Selected)==1,"recommendations");
                Check((string)d.Get<Button>("Suggested").Content=="已选推荐" &&
                    d.Get<TextBlock>("TableNote").Text.Contains("已选中 1 项推荐"),"show active default on first scan");
                Click("EmptyTab");
                d.Get<TextBox>("Query").Text="Application 17"; Pump();
                Check(d.Get<ListBox>("Rows").Items.Count==1, "filter");
                test.Results.Single(f=>f.Title=="示例软件 17").Selected=true; Pump();
                Check(test.Results.Count(f=>f.Selected)==2,"checked");
                Check(d.Get<TextBlock>("TableNote").Text.Contains("1 个已选项"),"hidden warning");
                CancelDialog("Remove","confirmation",true);
                Check(test.Operations.Count==0,"cancel not respected");
                CancelDialog("ByKind","typepicker");CancelDialog("Log","log");
                Click("ClearText"); Click("PickedTab");
                Check(d.Get<ListBox>("Rows").Items.Count==2, "selected");
                Click("None");Check(!d.Get<Button>("Remove").IsEnabled,"no delete");
                Click("AllTab");
                Check(!test.Results.Any(f=>f.Selected) && (string)d.Get<Button>("Suggested").Content=="仅选推荐","clearing survives tab change");
                Click("Suggested");Check(test.Results.Count(f=>f.Selected)==1,"recommendations again");
                Click("Back");
                d.win.Width=856;d.win.Height=610;Pump();Thread.Sleep(100);Pump();Capture("small");
                Click("OverviewBack");Capture("overview-small");Click("CleanHome");
                Check(d.Get<ListBox>("DriverRows").ItemsSource==null,"driver page released its device list");
                Click("DriverStart");
                var readyBy=DateTime.Now.AddSeconds(45);
                while(!d.Get<Button>("DriverRefresh").IsVisible && DateTime.Now<readyBy){Pump();Thread.Sleep(15);}
                Check(d.Get<Button>("DriverRefresh").IsVisible,"refreshed devices on second visit");
                Capture("drivers-small"); Click("DriverBack");
                Check(d.ctx==null && d.Get<ListBox>("Rows").ItemsSource==null,"released overview results");
                d.ctx=test;d.Present();Capture("smallresults");
                var options=new Options{DriveRoots=new[]{@"C:\",@"D:\"}};
                var multi=new ScanContext(options,CancellationToken.None);
                options.DriveRoots[1]=@"F:\";
                foreach(var f in test.Results) multi.Add(f);
                multi.Add(new Finding(Category.Personal,"example.mp4",@"D:\Media\example.mp4","大文件（至少 100 MB）",200000000,now){Recommended=true});
                multi.Add(new Finding(Category.Junk,"tmpa43c.tmp",@"D:\Temp\tmpa43c.tmp","D 盘 Temp 临时文件，测试",195,now){DriveJunk=true,Recommended=true});
                multi.Add(new Finding(Category.Personal,"empty",@"F:\empty","空目录",null,now));
                Check(multi.Results.Count==test.Results.Count+2 && multi.Results.Count(f=>f.Selected)==1,"scope, copy, defaults");
                multi.DriveLog.Add("C 盘测试"); multi.DriveLog.Add("D 盘测试");
                d.ctx=multi;d.Present();Capture("multipage");Click("PersonalTab");
                Check(d.Get<ListBox>("Rows").Items.Count==1,"file analysis tab");
                d.SwitchLocation(@"C:\");
                Check(d.Get<ListBox>("Rows").Items.Count==0,"location filter");
                d.SwitchLocation(@"D:\");Click("AllTab");
                Check(d.Get<ListBox>("Rows").Items.Count==2,"drive includes both groups");
                Capture("drivefilter");Click("PickedTab");
                Check(d.Get<ListBox>("Rows").Items.Count==1,"picked resets location");
                d.ctx=test; d.Present();
                Console.WriteLine("UI selection tests OK");
                // Real machine. Only Scan(), never RemoveSelected().
                Click("Again"); DateTime until=DateTime.Now.AddSeconds(110);
                while(d.Get<Border>("Progress").Visibility==Visibility.Visible && DateTime.Now<until){Pump();Thread.Sleep(15);}
                Pump();
                Check(d.Get<Border>("Progress").Visibility!=Visibility.Visible && !d.ctx.Incomplete,"scan");
                Console.WriteLine("Visited {0}, Junk {1}, Empty {2}, Leftover {3}, Selected {4}, Skipped {5}",d.ctx.Visited,
                    d.ctx.Results.Count(f=>f.Category==Category.Junk), d.ctx.Results.Count(f=>f.Category==Category.EmptyKey),
                    d.ctx.Results.Count(f=>f.Category==Category.Leftover),d.ctx.Results.Count(f=>f.Selected),d.ctx.Skipped);
                Check(d.ctx.Results.All(f=>f.Selected==f.AutoPick && (!f.Selectable || !String.IsNullOrEmpty(f.ReviewNote))),"only verified results selectable");
                foreach(var key in d.ctx.Results.Where(f=>f.Category==Category.EmptyKey && f.Selectable))
                {
                    Check(key.Badge!="仍为空" && key.ReviewNote.Contains("仍为空"),"empty key needs software usage assessment");
                    if(key.Path.StartsWith(@"HKLM\"))Check(!key.AutoPick,"machine keys never picked automatically");
                }
                Console.WriteLine("Auto-review: {0} verified, {1} occupied, {2} assessed keys, {3} blocked or read-only",
                    d.ctx.Results.Count(f=>f.ReviewNote!=null),d.ctx.Results.Count(f=>f.InUse),
                    d.ctx.Results.Count(f=>f.KeyBadge!=null),d.ctx.Results.Count(f=>f.InspectOnly && !f.InUse));
                d.win.Close();app.Shutdown();return 0;
            }
            catch(Exception e) {Console.WriteLine(e);return 1;}
        }
    }
}
