using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace QingJian
{
    internal static class HardwareTests
    {
        static int checks;
        static void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Hardware test: "+label);
            checks++;
        }
        static MachineRow Engine(string name,int value)
        {
            return new MachineRow {{"Name",name},{"UtilizationPercentage",value}};
        }
        static void Synthetic()
        {
            Check(MachineHealth.DiskState(0).Contains("正常"),"healthy");
            Check(MachineHealth.DiskState(null).Contains("未知"),"unknown");
            Check(MachineHealth.DiskState(1).Contains("警告"),"warning");
            Check(MachineHealth.Sensor(new MachineRow()).Contains("未取得"),"missing sensors");
            Check(MachineHealth.Sensor(new MachineRow{{"Temperature",32},{"PowerOnHours",16}}).Contains("32 °C"),"temperature");
            Check(!MachineHealth.Sensor(new MachineRow{{"Temperature",255}}).Contains("255"),"sentinel");
            Check(MachineHealth.Battery(50000,40000).Contains("80%"),"battery estimate");
            Check(MachineHealth.Battery(0,45000).Contains("无法"),"invalid capacity");
            Check(MachineHealth.Battery(UInt32.MaxValue,UInt32.MaxValue).Contains("无法"),"unknown capacity");
            Check(MachineHealth.Activation(new List<MachineRow>()).Contains("核对"),"activation unavailable");
            Check(MachineHealth.Activation(new List<MachineRow>{new MachineRow {{"LicenseStatus",1}}}).Contains("已激活"),"activation");
            Check(!MachineHealth.Activation(new List<MachineRow>{new MachineRow {{"LicenseStatus",0}}}).Contains("已激活"),"unlicensed");
            var monitor=new MachineRow{{"Model",new ushort[]{65,66,0,67}}};
            Check(monitor.Letters("Model")=="AB","monitor letters");
            var old=new UsageSample {Idle=5,Kernel=25,User=10};
            Check(MachineHealth.Processor(old,new UsageSample{Idle=15,Kernel=40,User=15})==50,"cpu includes idle");
            Check(!MachineHealth.Processor(old,old).HasValue,"stale CPU readings");
            var a=new TaskSample{Start=1,Time=0,Pid=55};
            var b=new TaskSample{Start=1,Time=TimeSpan.TicksPerSecond,Pid=55};
            Check(MachineHealth.TaskLoad(a,b,2,2)==25,"normalize CPU");
            a.Start=2;
            Check(!MachineHealth.TaskLoad(a,b,2,2).HasValue,"reused process ID");
            Check(MachineHealth.BusiestEngine(new[]{Engine("pid_1_luid_A_eng_1",7),Engine("pid_2_luid_A_eng_1",25),
                Engine("pid_3_luid_A_eng_2",30),Engine("pid_1_luid_B_eng_1",15)})==32,"engine grouping");
            Check(MachineHealth.BusiestEngine(new MachineRow[0])==null,"missing GPU");
            Check(MachineHealth.Location(@"HKU\private\Run")=="用户注册表","startup privacy");
            string xml="<Event xmlns='urn:x'><EventData><Data Name='BootTime'>34567</Data><Data Name='bad'>x</Data></EventData></Event>";
            var values=MachineHealth.BootValues(xml);
            Check(values.Count==1 && values["BootTime"]==34567,"boot data");
            string html=MachineHealth.Html(new[]{new MachineItem("A","<b>","<script>run()</script>")},DateTime.MinValue);
            Check(!html.Contains("<script>") && html.Contains("&lt;script&gt;") && html.Contains("default-src 'none'"),"offline report");
            try {MachineHealth.Inventory(new CancellationToken(true));throw new Exception("Cancellation ignored");}
            catch(OperationCanceledException){}
            Console.WriteLine("Hardware synthetic checks passed: "+checks);
        }

        static void Live()
        {
            var watch=Stopwatch.StartNew();
            var token=CancellationToken.None;
            string summary=MachineHealth.Summary();
            Check(summary.Length>0,"summary");
            Console.WriteLine("Summary {0} ms, event access={1}",watch.ElapsedMilliseconds,!summary.Contains("无法读取"));
            watch.Restart();
            var list=MachineHealth.Inventory(token);
            Check(list.Count>0 && list.All(r=>!String.IsNullOrEmpty(r.Detail)),"inventory");
            Console.WriteLine("Configuration rows={0}, ms={1}, DXGI={2}, display modes={3}, disk temperature={4}, activation available={5}",
                list.Count,watch.ElapsedMilliseconds,MachineHealth.VideoAdapters().Count,MachineHealth.ScreenModes().Count,
                list.Any(r=>r.Detail.Contains("°C")),list.Any(r=>r.Title=="系统激活" && !r.Detail.Contains("核对")));
            var diagnostics=MachineHealth.Diagnostics(token);
            Console.WriteLine("Diagnostic rows={0}, boot records={1}, startup rows={2}",diagnostics.Count,
                diagnostics.Count(r=>r.Detail.Contains("主阶段")),MachineHealth.Startup(token).Count);
            watch.Restart();
            var first=MachineHealth.Sample(null,token);
            Thread.Sleep(450);
            var second=MachineHealth.Sample(first,token);
            Console.WriteLine("CPU={0}, RAM={1}, GPU={2}, processes={3}, ms for two samples={4}",
                second.Cpu.HasValue,second.Memory.HasValue,second.Gpu.HasValue,second.Processes.Count,watch.ElapsedMilliseconds);
            Check(second.Cpu>=0 && second.Cpu<=100 && second.Memory>=0 && second.Memory<=100,"CPU and RAM");
            Check(second.Processes.Values.Any(p=>p.Cpu.HasValue),"process CPU");
        }

        static IEnumerable<TextBlock> Texts(DependencyObject obj)
        {
            if(obj is TextBlock)yield return (TextBlock)obj;
            for(int n=0;n<VisualTreeHelper.GetChildrenCount(obj);n++)
                foreach(var tb in Texts(VisualTreeHelper.GetChild(obj,n)))yield return tb;
        }
        static void Ui()
        {
            var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
            EventManager.RegisterClassHandler(typeof(Window),FrameworkElement.LoadedEvent,
                new RoutedEventHandler(delegate(object sender,RoutedEventArgs e){var w=(Window)sender;w.Opacity=0;w.ShowInTaskbar=false;}));
            var d=new Desktop();
            d.win.ShowInTaskbar=false;d.win.ShowActivated=false;d.win.Opacity=0;
            d.win.WindowStartupLocation=WindowStartupLocation.Manual;d.win.Left=-15000;d.win.Top=-15000;
            d.win.Show();
            foreach(var method in new[]{"HardwarePage","PerformancePage","StartupPage","DiagnosticsPage"})
            {
                bool ready=false;
                var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(150)};
                var watch=Stopwatch.StartNew();
                timer.Tick+=delegate{
                    var sheet=app.Windows.OfType<Window>().FirstOrDefault(w=>w!=d.win && w.IsVisible);
                    if(sheet==null)return;
                    var text=Texts(sheet).Select(x=>x.Text).ToArray();
                    ready=method=="PerformancePage"?text.Any(x=>x.Contains("个逻辑处理器")):text.Any(x=>x.Contains("已刷新"));
                    if(ready || watch.Elapsed.TotalSeconds>35)
                    {
                        timer.Stop();
                        sheet.DialogResult=false;
                    }
                };
                timer.Start();
                typeof(Desktop).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Instance).Invoke(d,null);
                timer.Stop();
                Check(ready,method);
                Console.WriteLine(method+" loaded and closed.");
            }
            d.win.Close();app.Shutdown();
        }

        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                Synthetic();
                if(args.Contains("--live"))Live();
                if(args.Contains("--ui"))Ui();
                return 0;
            }
            catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}
