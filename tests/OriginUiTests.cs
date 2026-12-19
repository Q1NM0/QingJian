using System;
using System.Threading;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace QingJian
{
    internal static class OriginUiTests
    {
        const string Path=@"HKCU\SOFTWARE\Google\Chrome\Extensions";
        static int checks;
        static void Check(bool ok,string name){if(!ok)throw new Exception(name);checks++;}
        static Finding Sample()
        {
            return new Finding(Category.EmptyKey,"Extensions",Path,"没有子项，也没有任何值。",null,new DateTime(2026,1,12,10,24,56));
        }
        static void History()
        {
            var a=new DesktopApp{Name="示例工具",Location=@"D:\Apps\Example"};
            var b=new DesktopApp{Name="共享组件",Location=@"D:\Apps\Example\Tools"};
            var mapped=new KeyUsageInventory(new[]{a,b},new string[0],true);
            Check(mapped.InstallHint(@"D:\Apps\Example\bin\app.exe").Contains(a.Name),"unique registered directory");
            Check(mapped.InstallHint(@"D:\Apps\Example\Tools\agent.exe")=="","ambiguous parent");
            Check(mapped.InstallHint(@"D:\Apps\Example2\app.exe")=="","directory boundary");
            Check(mapped.InstallHint(@"D:\Apps\Example\..\app.exe")=="","no traversal");
            var deleted=new DateTime(2026,1,12,10,21,30);
            var record=new DeletedKeyIndex(Path,deleted,false);
            var f=Sample();
            var inventory=new KeyUsageInventory(new DesktopApp[0],new string[0],true);
            var usage=new EmptyKeyUsage(inventory,new EmptyKeyReceipt[0],null,null,record,
                new EmbeddedBrowser("NVIDIA App 内置的 Chromium 版本与本机记录一致。",true));
            usage.Assess(f);
            Check(f.ProtectedKey && f.Badge=="再次出现","preserve protection");
            Check(f.OriginSince==deleted,"use the successful deletion time");
            Check(f.OriginLevel=="疑似关联","component is a hint");
            Check(!f.Selected && !f.Selectable,"never selectable");
            var other=Sample();
            var restored=new EmptyKeyUsage(inventory,new EmptyKeyReceipt[0],null,null,new DeletedKeyIndex(Path,deleted,true));
            restored.Assess(other);
            Check(!other.OriginSince.HasValue,"restore has no lookup");
            int calls=0;
            OriginReview.Collect(new[]{f,other},CancellationToken.None,delegate(IDictionary<string,DateTime> times,CancellationToken ct) {
                calls++;
                Check(times.Count==1 && times[Path]==deleted,"one lookup per exact key");
                return new Dictionary<string,RegistryOrigin>{{Path,new RegistryOrigin{Level="已确认",Description="Sysmon · 例子.exe"}}};
            });
            Check(calls==1 && f.OriginLevel=="已确认" && f.OriginDetail.Contains("例子.exe"),"stronger evidence");
            Check(other.OriginLevel==null && other.Badge=="已还原","exclude restored path");
            Check(!f.Selectable && f.Badge=="再次出现","attribution cannot unlock");
            var missing=Sample();usage.Assess(missing);
            OriginReview.Collect(new[]{missing},CancellationToken.None,delegate{throw new UnauthorizedAccessException();});
            Check(missing.OriginLevel=="疑似关联" && missing.OriginDetail.Contains("无法"),"no false positive on denial");
        }
        static Process Launch(string args)
        {
            return Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,args){
                UseShellExecute=false,CreateNoWindow=true});
        }
        static void Simulate(string path,CancellationToken token,Action ready,Action<string,int,DateTime> hit)
        {
            if(path.EndsWith(@"\Starting",StringComparison.Ordinal)){
                if(!token.WaitHandle.WaitOne(2200))throw new TimeoutException();
                return;
            }
            ready();
            if(path==Path)hit(@"C:\Example\Browser.exe",215,new DateTime(2026,1,12,11,23,5));
            if(!token.WaitHandle.WaitOne(5000))throw new TimeoutException();
        }
        static void Transport()
        {
            int ready=0;
            var actual=TraceHost.Observe(Path,5,CancellationToken.None,()=>ready++,Launch);
            Check(ready==1 && actual.Image==@"C:\Example\Browser.exe" && actual.Pid==215 && actual.When.Second==5,"one exact result");
            using(var stop=new CancellationTokenSource(7000))
            {
                var cancelled=TraceHost.Observe(Path+@"\临时项",10,stop.Token,delegate{ready++;stop.Cancel();},Launch);
                Check(cancelled==null && ready==2,"stop acknowledged");
            }
            foreach(int n in new[]{0,-1,3,31,60})
            {
                try{TraceHost.Observe(Path,n,CancellationToken.None,delegate{},delegate{throw new Exception("invalid launch");});throw new Exception("duration");}
                catch(ArgumentException){checks++;}
            }
            Check(!TraceHost.Allowed(@"HKLM\SYSTEM\CurrentControlSet",30) &&
                !TraceHost.Allowed(Path+"\nTest",5) && TraceHost.Allowed(Path,30),"trace target validation");
            using(var stop=new CancellationTokenSource(700)){
                var hit=TraceHost.Observe(Path+@"\Starting",5,stop.Token,()=>ready++,Launch);
                Check(hit==null && ready==2,"cancellation while waiting for ready");
            }
        }
        static IEnumerable<T> Nodes<T>(DependencyObject top) where T:DependencyObject
        {
            if(top is T)yield return (T)top;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(top);i++)
                foreach(var child in Nodes<T>(VisualTreeHelper.GetChild(top,i)))yield return child;
        }
        static void Snap(FrameworkElement content,string file)
        {
            var bitmap=new RenderTargetBitmap((int)content.ActualWidth,(int)content.ActualHeight,96,96,PixelFormats.Pbgra32);
            bitmap.Render(content);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
            using(var s=System.IO.File.Create(file+".png"))png.Save(s);
        }
        static void Pages()
        {
            SafeStore.TestRoot=System.IO.Path.GetFullPath("origin-test-"+Guid.NewGuid().ToString("N"));
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            EventManager.RegisterClassHandler(typeof(Window),FrameworkElement.LoadedEvent,
                new RoutedEventHandler(delegate(object sender,RoutedEventArgs e){var w=(Window)sender;w.Opacity=0;w.ShowInTaskbar=false;}));
            var d=new Desktop();d.win.ShowActivated=false;d.win.Opacity=0;d.win.ShowInTaskbar=false;d.win.Show();
            int launches=0;
            d.LaunchTrace=delegate(string args){Interlocked.Increment(ref launches);return Launch(args);};
            var f=Sample();
            f.PreserveKey("再次出现","删除后同一路径再次出现，已保护。");
            f.OriginLevel="无法确定";f.OriginDetail="最近 7 天内未查到能确认此次重建的记录。";
            var watch=Stopwatch.StartNew();
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
            int step=0;
            Exception error=null;
            timer.Tick+=delegate{
                var active=app.Windows.OfType<Window>().FirstOrDefault(w=>w!=d.win && w.IsVisible);
                try{
                    if(watch.Elapsed.TotalSeconds>12)throw new TimeoutException("step "+step);
                    if(active==null)return;
                    active.UpdateLayout();var content=(FrameworkElement)active.Content;
                    var buttons=Nodes<Button>(content).ToList();
                    Action<string> click=delegate(string title){
                        var button=buttons.Single(b=>Object.Equals(b.Content,title));
                        Check(button.IsEnabled,"enabled "+title);button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));};
                    var words=String.Join(" ",Nodes<TextBlock>(content).Select(t=>t.Text));
                    if(step==0){
                        Check(words.Contains("无法确定") && launches==0,"initial evidence");
                        step++;click("追踪来源");
                    }else if(step==1 && active.Title.Contains("追踪")){
                        Check(words.Contains("5 分钟") && words.Contains("10 分钟") && words.Contains("30 分钟"),"choose duration");
                        Snap(content,"origin-start");step++;click("10 分钟");click("开始追踪");
                    }else if(step==2 && words.Contains("已确认")){
                        Check(launches==1 && words.Contains("Browser.exe"),"confirmed during trace");
                        Snap(content,"origin-confirmed");step++;active.Close();
                    }else if(step==3 && active.Title.Contains("项目详情")){
                        Check(words.Contains("已确认") && words.Contains("Browser.exe"),"result retained");
                        Snap(content,"origin-detail");step++;active.Close();
                    }
                }catch(Exception ex){timer.Stop();error=ex;if(active!=null)active.Close();}
            };
            timer.Start();
            d.Details(f);
            if(step==3)d.Details(f);
            timer.Stop();
            if(error!=null)throw error;
            Check(step==4 && !f.Selectable && f.OriginLevel=="已确认","confirmed evidence in retained finding");
            foreach(bool manual in new[]{true,false})
            {
                Process worker=null;
                d.LaunchTrace=delegate(string a){var p=Launch(a);worker=Process.GetProcessById(p.Id);return p;};
                var other=new Finding(Category.EmptyKey,"Other",Path+@"\Other","测试",null,DateTime.Now);
                var tick=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(90)};
                int state=0;watch.Restart();
                tick.Tick+=delegate{
                    var page=app.Windows.OfType<Window>().FirstOrDefault(w=>w!=d.win && w.IsVisible);
                    if(page==null)return;
                    try{
                        if(watch.Elapsed.TotalSeconds>10)throw new TimeoutException("stop "+state);
                        var buttons=Nodes<Button>(page).ToList();
                        var title=String.Join(" ",Nodes<TextBlock>(page).Select(t=>t.Text));
                        Action<string> press=delegate(string label){
                            var button=buttons.Single(b=>Object.Equals(b.Content,label));
                            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
                        };
                        if(state==0){state++;press("30 分钟");press("开始追踪");}
                        else if(state==1 && title.Contains("正在追踪") && title.Contains("剩余")){
                            state++;
                            if(manual)press("停止追踪");else page.Close();
                        }
                        else if(state==2 && manual && title.Contains("已停止")){state++;page.Close();}
                    }catch(Exception x){error=x;page.Close();}
                };
                tick.Start();d.TracePage(other,d.win);tick.Stop();
                if(error!=null)throw error;
                Check(worker!=null && worker.WaitForExit(3500),"worker exits on stop or close");
                worker.Dispose();
                Check(state==(manual?3:2) && other.OriginLevel==null,"no invented source");
            }
            d.win.Close();app.Shutdown();
        }
        [STAThread]
        static void Main(string[] args)
        {
            if(args.Length!=0){TraceHost.Worker(args,Simulate);return;}
            try{
                History();
                Transport();
                Pages();
                Console.WriteLine("Origin UI tests passed "+checks);
            }catch(Exception e){Console.WriteLine(e.GetType().Name+" "+e.Message+" after "+checks);Environment.ExitCode=1;}
        }
    }
}
