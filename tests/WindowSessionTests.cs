using System;
using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Threading;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace QingJian
{
    internal static class WindowSessionTests
    {
        static int n;
        static void Check(bool ok,string detail){if(!ok)throw new Exception(detail);n++;}
        static void Pump(){Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate{}));}
        static IEnumerable<T> Find<T>(DependencyObject node) where T:DependencyObject
        {
            if(node is T)yield return (T)node;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                foreach(var item in Find<T>(VisualTreeHelper.GetChild(node,i)))yield return item;
        }
        static void CheckHint(Desktop d)
        {
            double priorLeft=d.win.Left,priorTop=d.win.Top;
            d.win.Left=d.win.Top=-18000;
            Action<Button> click=b=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
            click(d.Get<Button>("ModeSwitch"));Pump();
            bool merged=false,hidden=false;
            d.win.Dispatcher.BeginInvoke(new Action(async delegate{
                var sheet=d.win.OwnedWindows.OfType<Window>().Single(x=>x.IsVisible);
                try{
                    var root=(FrameworkElement)sheet.Content;
                    var hide=Find<Button>(root).Single(x=>Object.Equals(x.Content,"隐藏  ›"));
                    for(int i=0;i<6;i++)click(hide);
                    sheet.UpdateLayout();
                    var label=Find<TextBlock>(root).Single(x=>x.Text=="首页请至少保留一个工具。");
                    merged=label.IsVisible && !label.IsHitTestVisible;
                    await System.Threading.Tasks.Task.Delay(4250);
                    hidden=!label.IsVisible;
                }finally{sheet.DialogResult=false;}
            }),DispatcherPriority.ApplicationIdle);
            click(d.Get<Button>("EditShelf"));Pump();
            Check(merged && hidden,"hidden last item shows one short tip and dismisses itself");
            Check(SafeStore.Read("home-31.txt")=="","cancel left shelf untouched");
            click(d.Get<Button>("ModeSwitch"));Pump();
            d.win.Left=priorLeft;d.win.Top=priorTop;Pump();
        }
        [STAThread] static int Main(string[] args)
        {
            try{
                SafeStore.TestRoot=Directory.CreateDirectory(Path.GetFullPath("session-"+Guid.NewGuid().ToString("N"))).FullName;
                var saved=new Rect(-1670,108,1028,711);
                var screen=new Rect(-1920,0,1920,1080);
                var record=WindowPlacement.Encode(saved,screen,true);
                var previous=Thread.CurrentThread.CurrentCulture;
                Thread.CurrentThread.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
                var state=WindowPlacement.Read(record);
                Thread.CurrentThread.CurrentCulture=previous;
                Check(state!=null && state.Maximized,"maximized position");
                Check(state.Fit(screen,856,610)==saved,"restore left monitor");
                var small=new Rect(40,0,720,510);
                Check(state.Fit(small,856,610)==small,"scaled workspace");
                var larger=new Rect(0,44,2560,1396);
                var restored=state.Fit(larger,856,610);
                Check(larger.Contains(restored) && restored.Size==saved.Size,"larger display, offset taskbar");
                foreach(string bad in new[]{"","1|2|3|4|5|6|x","0|0|NaN|720|0|0|1","0|0|1024|700|1.1|0.4|1",
                    "0|0|1024|700|0|0|1|1","0|0|1024|700|0|0|2","0|0|-10|700|0|0|1","0|0|1E9|700|0|0|0"})
                    Check(WindowPlacement.Read(bad)==null,"invalid preference");
                var partial=WindowPlacement.Read(WindowPlacement.Encode(new Rect(1800,300,980,769),new Rect(0,0,1920,1080),false));
                Check(partial.Fit(screen,856,610).Right==screen.Right,"clamp window inside desktop");
                StartupTiming.Start();
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                SafeStore.Write(WindowPlacement.FileName,WindowPlacement.Encode(
                    new Rect(100,70,985,657),SystemParameters.WorkArea,false));
                string before=SafeStore.Read(WindowPlacement.FileName);
                SafeLaunch.Enabled=true;
                var d=new Desktop();d.win.ShowActivated=false;d.win.ShowInTaskbar=false;d.win.Opacity=0;d.win.Show();Pump();
                Check(StartupTiming.Elapsed.HasValue,"first render");
                var tick=StartupTiming.Elapsed;
                Check(StartupTiming.Snapshot().Contains("工作集") && StartupTiming.Snapshot().Contains("私有内存"),"memory fields");
                var content=new DockPanel();
                content.Children.Add(new TextBlock{Text="existing body"});
                var line=new HintLine(content,d.win);
                line.Show("第一条");line.Show("替换后");
                Check(content.Children.Count==2 && ((TextBlock)content.Children[0]).Text=="替换后" && !content.Children[0].IsHitTestVisible,"one inline prompt");
                d.win.Close();Pump();
                Check(!line.Active,"no hint timer after close");
                Check(SafeStore.Read(WindowPlacement.FileName)==before,"safe startup leaves placement intact");
                SafeLaunch.Enabled=false;
                d=new Desktop();
                Check(d.win.WindowStartupLocation==WindowStartupLocation.Manual && d.win.Width==Math.Min(985,SystemParameters.WorkArea.Width),"apply placement");
                d.win.ShowActivated=false;d.win.ShowInTaskbar=false;d.win.Opacity=0;d.win.Show();Pump();
                Check(tick==StartupTiming.Elapsed,"render timestamp not overwritten");
                if(args.Contains("--ui"))CheckHint(d);
                d.win.WindowState=WindowState.Maximized;Pump();d.win.WindowState=WindowState.Minimized;Pump();
                d.win.Close();Pump();
                Check(WindowPlacement.Read(SafeStore.Read(WindowPlacement.FileName)).Maximized,"restore maximized, never minimized");
                app.Shutdown();Console.WriteLine("Window and runtime checks passed "+n);return 0;
            }catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}
