using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace QingJian
{
    internal static class DriverSourceTests
    {
        static int n;
        static void Check(bool ok,string why){if(!ok)throw new Exception(why);n++;}
        static DeviceDriver Gpu(string name,string vendor,string version)
        {
            return new DeviceDriver{Name=name,ClassName="DISPLAY",Vendor=vendor,Version=version,
                InstanceId=@"PCI\DEMO&REV_00\123",ProblemCode=0};
        }
        static void Compare()
        {
            var nv=Gpu("NVIDIA GeForce RTX 4080","NVIDIA","32.0.15.8123");
            var intel=Gpu("Intel(R) Arc(TM) A770 Graphics","Intel","32.0.101.9000");
            var amd=Gpu("AMD Radeon RX 7900 XT","AMD","32.0.30000.1234");
            const string feed=@"{""Success"":""1"",""Name"":""GeForce%20Game%20Ready%20Driver"",""ID"":""123456"",""Version"":""621.11"",""IsWHQL"":""1"",""IsBeta"":""0"",""IsDC"":""1"",""productName"":""NVIDIA%20GeForce%20RTX%204080""}";
            var a=DriverCatalog.Parse(nv,feed,null);
            Check(a!=null && a.Message.Contains("581.23") && a.Message.Contains("621.11") && a.Message.Contains("较新"),"NVIDIA mapping");
            Check(a.Message.Contains("WHQL") && !a.Message.Contains("最新"),"do not certify installed status");
            Check(DriverCatalog.Parse(nv,feed+@"""version"":""null""",null)!=null,"query echo uses lower case");
            Check(DriverCatalog.Parse(nv,feed.Replace("4080","4080%20SUPER"),null)==null,"exact model");
            Check(DriverCatalog.Parse(nv,feed.Replace("621.11","bad"),null)==null,"bad version");
            Check(DriverCatalog.Parse(nv,feed.Replace(@"""ID""",@"""IsArchive"":""1"",""ID"""),null)==null,"archived driver");
            Check(DriverCatalog.Parse(nv,feed.Replace(@"""ID""",@"""OSName"":""Windows%207"",""ID"""),null)==null,"different OS");
            var laptop=Gpu(nv.Name+" Laptop GPU","NVIDIA",nv.Version);
            Check(DriverCatalog.Parse(laptop,feed,null)==null,"desktop mismatch");
            Check(DriverCatalog.Parse(laptop,feed.Replace("4080","4080%20Laptop%20GPU"),null)!=null,"laptop list");
            Check(DriverCatalog.Parse(nv,feed.Replace(@"""IsBeta"":""0""",@"""IsBeta"":""1"""),null).Message.Contains("测试"),"beta wins over WHQL");
            const string page="Version 32.0.101.9261 WHQL Certified\nIntel® Arc™ A770 Graphics";
            Check(DriverCatalog.Parse(intel,page,null).Message.Contains("32.0.101.9261"),"Arc page");
            Check(DriverCatalog.Parse(intel,page.Replace("A770 ","A770M "),null)==null,"mobile variant");
            const string index="<p>Adrenalin 26.12.1 WHQL (Recommended)</p>";
            const string notes="<title>AMD Software: Adrenalin Edition 26.12.1 Driver Release Notes</title><td>AMD Radeon™ RX 7900/7800 Series Graphics</td>Windows Driver Store Version 32.0.32031.5009";
            var rx=DriverCatalog.Parse(amd,index,notes);
            Check(rx.Message.Contains("32.0.32031.5009") && rx.Message.Contains("系列"),"AMD branch");
            Check(DriverCatalog.Parse(amd,index,notes.Replace("26.12.1","25.1.2"))==null,"release page mismatch");
            Check(DriverCatalog.Parse(amd,index,notes.Replace("7900","7600"))==null,"missing family");
            Check(DriverCatalog.Parse(amd,index,notes+" Windows Driver Store Version 32.0.10000.1").Message.Contains("多个"),"ambiguous branch");
            Check(DriverCatalog.Channel("24.6.1 Optional")=="可选","optional");
            Check(DriverCatalog.Channel("preview WHQL").Contains("测试"),"preview");
            Check(!DriverCatalog.Channel("Non-WHQL").Contains("正式"),"non-WHQL");
            Check(DriverCatalog.Channel("driver name").Contains("未标明"),"unknown channel");
            Check(DriverCatalog.Compare("1.10.0.0","1.9.0.0").Contains("较早"),"numeric comparison");
            Check(DriverCatalog.Compare("1.0.0.0","1.0.0.0").Contains("相同"),"equal");
            Check(!DriverCatalog.Compare("","2.0.0.0").Contains("较新"),"unavailable");
        }
        static void Review()
        {
            var old=Gpu("Example","AMD","1.0.0.0");
            var current=Gpu("Example","AMD","2.0.0.0");
            var data=new InventoryResult{Devices={current}};
            Check(DriverRecheck.State(old,"2.0.0.0",data,false).Contains("符合"),"current target");
            current.ProblemCode=43;
            Check(DriverRecheck.State(old,"2.0.0.0",data,false).Contains("代码 43"),"abnormal code");
            Check(DriverRecheck.State(old,"2.0.0.0",data,true).Contains("重启"),"restart pending");
            current.ProblemCode=0;
            Check(DriverRecheck.State(old,"3.0.0.0",data,false).Contains("不符"),"unexpected version");
            data.Devices.Clear();
            Check(DriverRecheck.State(old,"2.0.0.0",data,false).Contains("未找到"),"missing");
            data.Devices.Add(old);data.Devices.Add(current);
            Check(DriverRecheck.State(old,"2.0.0.0",data,false).Contains("不唯一"),"ambiguous ID");
            Check(DriverRecheck.ValidId(old.InstanceId) && !DriverRecheck.ValidId(old.InstanceId+"\" /MachineName bad"),"safe properties");
            Check(!DriverRecheck.ValidId(@"\\REMOTE\PCI\id") && !DriverRecheck.ValidId(""),"local only");
            string path=Path.Combine(SafeStore.TestRoot,"fake.inf");
            File.WriteAllText(path,"[Version]\r\nClass=Display\r\nDriverVer=12/02/2026,2.0.0.0");
            try{DriverInf.Compare(path,old);throw new Exception("unsigned INF accepted");}
            catch(IOException ex){Check(ex.Message.Contains("签名"),"blocked by signature check");}
            var choice=new DriverOffer{Title="Demo - Preview - 2.0.0.0",ClassName="DISPLAY",EulaAccepted=true,HardwareId="X",Id=Guid.NewGuid().ToString(),Revision=1};
            old.HardwareIds=new[]{"X"};
            Check(!DriverPolicy.Evaluate(choice,new[]{old}).CanInstall,"no previews");
            Check(DriverPolicy.Evaluate(choice,new[]{old}).Block.Contains("测试"),"preview reason");
            choice.Title="Demo - 2.0.0.0";choice.Optional=true;
            Check(DriverPolicy.Evaluate(choice,new[]{old}).Recommendation.Contains("可选"),"optional update advice");
        }
        static System.Collections.Generic.IEnumerable<T> Tree<T>(DependencyObject item) where T:DependencyObject
        {
            if(item is T)yield return (T)item;
            for(int j=0;j<VisualTreeHelper.GetChildrenCount(item);j++)
                foreach(var child in Tree<T>(VisualTreeHelper.GetChild(item,j)))yield return child;
        }
        static void TestWindow(bool online)
        {
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            var d=new Desktop();var win=d.win;
            win.WindowStartupLocation=WindowStartupLocation.Manual;win.Left=win.Top=-18000;
            win.Opacity=0;win.ShowInTaskbar=false;win.ShowActivated=false;win.Show();
            d.DisplayDriverData(new InventoryResult{Devices={Gpu("NVIDIA GeForce RTX 4080","NVIDIA","32.0.15.8123"),
                Gpu("AMD Radeon RX 7900 XT","AMD","32.0.30000.1234"),
                Gpu("Intel(R) Arc(TM) A770 Graphics","Intel","32.0.101.9000")}},new List<DriverOffer>(),false);
            var button=win.FindName("DriverSource") as Button;
            Check(button!=null,"vendor entry");
            bool done=false;Exception error=null;
            win.Dispatcher.BeginInvoke(new Action(async delegate{
                var w=win.OwnedWindows.OfType<Window>().Single(x=>x.IsVisible);
                try{
                    var content=(FrameworkElement)w.Content;
                    var choices=Tree<ComboBox>(content).Single();
                    Check(choices.Items.Count==3,"three vendors");
                    var buttons=Tree<Button>(content).Where(b=>b.IsVisible).Select(b=>b.Content as string).ToList();
                    Check(buttons.Contains("联网核对") && buttons.Contains("核对本地 INF"),"catalog and INF actions");
                    int i=0;
                    foreach(string expected in new[]{"32.0.15.8123","32.0.30000.1234","32.0.101.9000"}){
                        choices.SelectedIndex=i++;w.UpdateLayout();
                        Check(Tree<TextBlock>(w).Any(t=>t.IsVisible && t.Text.Contains(expected)),"switch device "+i);
                    }
                    choices.SelectedIndex=0;w.UpdateLayout();
                    if(online)
                    {
                        var lookup=Tree<Button>(content).Single(b=>(b.Content as string)=="联网核对");
                        lookup.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,lookup));
                        for(int j=0;j<320 && !lookup.IsEnabled;j++)await System.Threading.Tasks.Task.Delay(100);
                        w.UpdateLayout();
                        Check(lookup.IsEnabled && Tree<TextBlock>(content).Any(t=>t.Text.Contains("GeForce Game Ready")),"online button");
                        Check(Tree<Button>(content).Any(b=>b.IsVisible && (b.Content as string)=="发行说明  ↗"),"online release page");
                    }
                    var bmp=new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth),(int)Math.Ceiling(content.ActualHeight),96,96,PixelFormats.Pbgra32);
                    bmp.Render(content);
                    var image=new PngBitmapEncoder();image.Frames.Add(BitmapFrame.Create(bmp));
                    using(var output=File.Create(online?"driver-source-checked.png":"driver-source.png"))image.Save(output);
                    done=true;
                }catch(Exception ex){error=ex;}
                finally{w.DialogResult=false;}
            }),DispatcherPriority.ApplicationIdle);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
            if(error!=null)throw error;
            Check(done,"source dialog");win.Close();app.Shutdown();
        }
        static void PublicExamples()
        {
            // Example models only, even when run on a different machine.
            foreach(var sample in new[]{
                Gpu("NVIDIA GeForce RTX 4080","NVIDIA","32.0.15.8123"),
                Gpu("NVIDIA GeForce RTX 4080 Laptop GPU","NVIDIA","32.0.15.8123"),
                Gpu("AMD Radeon RX 7900 XT","AMD","32.0.30000.1234"),
                Gpu("Intel(R) Arc(TM) A770 Graphics","Intel","32.0.101.9000")})
            {
                var result=DriverCatalog.Check(sample,CancellationToken.None).GetAwaiter().GetResult();
                Check(result!=null,"catalog not matched "+sample.Vendor);
                Console.WriteLine(result.Message+"\n"+result.Page);
            }
        }
        [STAThread] static int Main(string[] args)
        {
            SafeStore.TestRoot=Directory.CreateDirectory(Path.GetFullPath("driver-source-"+Guid.NewGuid().ToString("N"))).FullName;
            bool online=args.Length==1 && args[0]=="--catalog";
            try{Compare();Review();if(online)PublicExamples();TestWindow(online);Console.WriteLine("Driver sources passed "+n);return 0;}
            catch(Exception e){Console.WriteLine(e);return 1;}
        }
    }
}
