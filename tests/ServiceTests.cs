using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace QingJian
{
    internal static class ServiceTests
    {
        static int checks;
        static void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Service test failed: "+label);
            checks++;
        }
        static void Synthetic()
        {
            var healthy=new MachineRow{{"HealthStatus",0}};
            var unknown=new MachineRow{{"HealthStatus",5}};
            var warn=new MachineRow{{"HealthStatus",1}};
            var bad=new MachineRow{{"HealthStatus",2}};
            Check(HealthAlerts.Summarize(new[]{healthy,unknown,new MachineRow()})=="","no false warning");
            var alert=HealthAlerts.Summarize(new[]{healthy,bad,warn,warn});
            Check(alert.Contains("2 块硬盘有警告") && alert.Contains("1 块硬盘状态异常"),"warning totals");
            Check(!MachineHealth.Reliability(new MachineRow()).Contains("指标 0%"),"missing counters");
            Check(!MachineHealth.Reliability(new MachineRow{{"Wear",255}}).Contains("255%"),"invalid wear");
            Check(MachineHealth.Reliability(new MachineRow{{"Wear",100},{"ReadErrorsUncorrected",5}}).Contains("备份"),"media errors");
            Check(MachineHealth.Reliability(new MachineRow{{"Temperature",76},{"TemperatureMax",70}}).Contains("散热"),"temperature warning");
            Check(MachineHealth.BatteryWear(50000,37500).Contains("25%"),"wear");
            Check(MachineHealth.BatteryWear(50000,51000).Contains("暂不"),"over nominal");
            Check(MachineHealth.BatteryWear(50000,0).Contains("无法"),"empty capacity");
            Check(MachineHealth.BatteryWear(UInt32.MaxValue,1000).Contains("无法"),"invalid capacity");
            Check(MachineHealth.EventKind("Microsoft-Windows-Kernel-Power",41)=="异常重启","power failure");
            Check(MachineHealth.EventKind("Other",1001)=="","irrelevant source");
            Check(MachineHealth.EventKind("Application Hang",1002)=="应用无响应","hang");
            Check(MachineHealth.StopCode("<Event xmlns='urn:test'><Data Name='BugcheckCode'>159</Data></Event>",41)=="0x0000009F","kernel code");
            Check(MachineHealth.StopCode("<Data Name='BugcheckCode'>0</Data>",41)=="","zero code");
            Check(MachineHealth.StopCode("<Data Name='param1'>0x000000ef (0x3)</Data>",1001)=="0x000000EF","WER code");
            Check(MachineHealth.StopCode("<Data Name='param2'>0xFFFFFFFF</Data>",1001)=="","ignore unrelated data");
            Check(MachineHealth.StopCode("<!DOCTYPE Event [<!ENTITY a '159'>]><Data Name='BugcheckCode'>&a;</Data>",41)=="","block DTD");
            Check(MachineHealth.StopCode("<invalid",1001)=="","malformed event");
            Check(!MachineHealth.UsableAddress(IPAddress.Loopback) && !MachineHealth.UsableAddress(IPAddress.IPv6Loopback),"loopback");
            Check(!MachineHealth.UsableAddress(IPAddress.Parse("169.254.25.1")),"APIPA");
            Check(!MachineHealth.UsableAddress(IPAddress.Parse("fe80::1")),"link local");
            Check(MachineHealth.UsableAddress(IPAddress.Parse("192.0.2.7")),"IPv4");
            Check(MachineHealth.UsableAddress(IPAddress.Parse("2001:db8::2")),"IPv6");
            Check(MachineHealth.LinkDiagnosis(false,true,true,true).Contains("未连接"),"down");
            Check(MachineHealth.LinkDiagnosis(true,false,true,true).Contains("地址"),"address");
            Check(MachineHealth.LinkDiagnosis(true,true,false,true).Contains("网关"),"gateway");
            Check(MachineHealth.LinkDiagnosis(true,true,true,false).Contains("DNS"),"dns");
            Check(MachineHealth.LinkDiagnosis(true,true,true,true).Contains("单独测试"),"offline checks cannot infer connectivity");
            Check(PackageUpdates.Arguments=="list --upgrade-available --source winget --disable-interactivity","query only");
            Check(PackageUpdates.CleanLine("\u001b[33mOne\u001b[0m    App\u202e")=="One    App","clean console");
            Check(PackageUpdates.CleanLine("   /")=="","ignore progress spinner");
            try{PackageUpdates.ListUpdates(new CancellationToken(true));Check(false,"cancelled query");}
            catch(OperationCanceledException){checks++;}
            var changes=AppSnapshot.Changes("对比",new[]{"ONE","one","two"},new[]{"One","three"});
            Check(changes.Contains("2 → 2") && changes.Contains("仍可见 1"),"case insensitive difference");
            Check(changes.Contains("未再检出    two") && changes.Contains("新发现    three"),"change details");
            Check(!changes.Contains("ONE"),"unchanged hidden");
            Check(MachineHealth.Location(@"HKLM\Software\Microsoft")=="计算机注册表","startup scope");
        }
        static IEnumerable<DependencyObject> Nodes(DependencyObject owner)
        {
            yield return owner;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(owner);i++)
                foreach(var child in Nodes(VisualTreeHelper.GetChild(owner,i)))yield return child;
        }
        // Opt in to local read-only checks. Do not invoke application launchers,
        // WinGet, DNS, HTTPS, cleanup or the system protection wizard.
        static void Ui()
        {
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            EventManager.RegisterClassHandler(typeof(Window),FrameworkElement.LoadedEvent,
                new RoutedEventHandler(delegate(object sender,RoutedEventArgs args){
                    var sheet=sender as Window;if(sheet!=null){sheet.ShowInTaskbar=false;sheet.Opacity=0;}
                }));
            var d=new Desktop();
            d.win.WindowStartupLocation=WindowStartupLocation.Manual;
            d.win.Top=-13000;d.win.Left=-16000;
            d.win.ShowActivated=false;d.win.Opacity=0;d.win.ShowInTaskbar=false;d.win.Show();
            foreach(string method in new[]{"MaintenanceHub","StartupPage","SoftwareUpdatesPage","AppsPage","DiskHealthPage","BatteryPage",
                "CrashPage","NetworkPage","NetworkTest","RestorePointsPage"})
            {
                bool ready=false;
                var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(180)};
                var watch=Stopwatch.StartNew();
                timer.Tick+=delegate
                {
                    var sheet=app.Windows.OfType<Window>().FirstOrDefault(w=>w!=d.win && w.IsVisible);
                    if(sheet==null)return;
                    var nodes=Nodes(sheet).ToArray();
                    if(method=="MaintenanceHub")ready=nodes.OfType<Button>().Count(x=>Convert.ToString(x.Content).Contains("打开"))==8;
                    else if(method=="NetworkTest" || method=="SoftwareUpdatesPage")ready=nodes.OfType<TextBox>().Any(x=>x.Text=="尚未联网。");
                    else ready=nodes.OfType<TextBlock>().Any(x=>x.Text.Contains(method=="AppsPage"?"个应用":"已刷新"));
                    if(ready || watch.Elapsed.TotalSeconds>25){timer.Stop();sheet.DialogResult=false;}
                };
                timer.Start();
                typeof(Desktop).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Instance).Invoke(d,null);
                timer.Stop();
                Check(ready,method);
                Console.WriteLine(method+" ready");
            }
            d.win.Close();app.Shutdown();
        }
        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                SafeStore.TestRoot=Path.Combine(Environment.CurrentDirectory,"service-tests-"+Guid.NewGuid().ToString("N"));
                Synthetic();
                if(args.Contains("--ui"))Ui();
                if(args.Contains("--local"))
                {
                    Console.WriteLine("WinGet available = "+(PackageUpdates.Client()!=null));
                    Console.WriteLine("Disk warning = "+(HealthAlerts.DiskWarning()!=""));
                }
                Console.WriteLine("Service checks passed = "+checks);
                return 0;
            }
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}
