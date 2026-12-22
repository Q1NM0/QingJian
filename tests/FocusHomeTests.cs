using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace QingJian
{
    internal static class FocusHomeTests
    {
        static int n;
        static void Check(bool ok,string msg){if(!ok)throw new Exception(msg);n++;}
        static Desktop d;
        static void Pump(){d.win.UpdateLayout();Dispatcher.CurrentDispatcher.Invoke(new Action(delegate{}),DispatcherPriority.ApplicationIdle);}
        static void Click(string name)
        {
            var b=d.Get<Button>(name);
            Check(b!=null && b.IsVisible && b.IsEnabled,"unavailable "+name);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));Pump();
        }
        static void Shot(string name)
        {
            System.Threading.Thread.Sleep(420);
            Pump();
            var root=(FrameworkElement)d.win.Content;
            var frame=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
            var v=new DrawingVisual();
            using(var dc=v.RenderOpen())dc.DrawRectangle(new VisualBrush(root),null,new Rect(0,0,root.ActualWidth,root.ActualHeight));
            frame.Render(v);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(frame));
            using(var output=File.Create(name+".png"))png.Save(output);
        }
        static void Open()
        {
            d=new Desktop();d.win.WindowStartupLocation=WindowStartupLocation.Manual;d.win.Top=d.win.Left=-20000;
            d.win.Opacity=0;d.win.ShowInTaskbar=false;d.win.ShowActivated=false;d.win.Show();Pump();
        }
        static void Dialog(string name,string title)
        {
            bool appeared=false;
            d.win.Dispatcher.BeginInvoke(new Action(delegate{
                var w=d.win.OwnedWindows.Cast<Window>().FirstOrDefault(x=>x.IsVisible);
                if(w!=null){appeared=w.Title.Contains(title);w.DialogResult=false;}
            }),DispatcherPriority.ApplicationIdle);
            Click(name);Check(appeared,title);
        }
        static void Layout()
        {
            SafeStore.TestRoot=Path.GetFullPath("focus-test-"+Guid.NewGuid().ToString("N"));
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            EventManager.RegisterClassHandler(typeof(Window),FrameworkElement.LoadedEvent,
                new RoutedEventHandler(delegate(object s,RoutedEventArgs e){var w=(Window)s;w.Opacity=0;w.ShowInTaskbar=false;}));
            SafeStore.Write("display-v3.txt","False|False|True|True|100|10|30");
            SafeStore.Write("appearance.txt","dark");
            SafeStore.Write("check-31.txt",new CheckReport{Events=1,PowerEvents=1,Missing=0,Memory=29,Free=65,
                Date=new DateTime(2026,12,20,1,7,0)}.SaveText());
            Open();
            var shelf=d.Get<UniformGrid>("SimpleTools");
            Check(shelf.IsVisible && String.Join(",",shelf.Children.OfType<Button>().Select(b=>b.Name))==
                "CleanHome,Disks,DriveUpdates,Snapshots","four frequent tools on upgrade");
            Check(!d.Get<Button>("QuickUpdate").IsVisible && !d.Get<Button>("GlobalSearch").IsVisible,"compact header");
            Check(d.Get<TextBlock>("CheckTitle").Text.Contains("非正常关机"),"plain cause");
            Shot("focus-night");
            Dialog("CheckReason","体检评分明细");Dialog("Disks","磁盘空间");
            Click("ModeSwitch");Check(!shelf.IsVisible && d.Get<UIElement>("ProTools").IsVisible,"catalog");
            Shot("focus-catalog");
            Dialog("GlobalSearch","搜索工具");Dialog("EditShelf","自定义");
            Click("ThemeBtn");Click("ModeSwitch");Shot("focus-day");
            d.win.Width=856;d.win.Height=610;Pump();Shot("focus-small");
            Check(d.Get<ScrollViewer>("Overview").ScrollableHeight<1,"no scroll at minimum size");
            Click("CleanHome");Check(d.Get<Grid>("Home").IsVisible,"cleanup");Click("OverviewBack");d.win.Close();
            SafeStore.Write("home-31.txt","Apps|MapView|DriveUpdates|CleanHome|Slim|Snapshots");
            SafeStore.Write("check-31.txt","");
            Open();
            Check(d.Get<UniformGrid>("SimpleTools").Children.Count==6 && !d.Get<UIElement>("ScoreArc").IsVisible,"custom tools survive");
            Shot("focus-first");d.win.Close();app.Shutdown();
        }
        [STAThread]
        static int Main()
        {
            try{
                var report=new CheckReport{Events=1,Missing=0,Memory=29,Free=65,Date=new DateTime(2026,12,20,1,7,0)};
                string old=report.SaveText();
                Check(old.Split('|').Length==12 && !CheckReport.Parse(old).HomeStatus.Contains("关机"),"never infer a shutdown from count");
                report.PowerEvents=1;
                Check(CheckReport.Parse(report.SaveText()).HomeStatus.Contains("1 次非正常关机"),"explain power event");
                Check(CheckReport.Parse(old+"|41=2")==null,"impossible event type count");
                report.PowerEvents=0;
                Check(CheckReport.Parse(report.SaveText()).HomeStatus.Contains("1 条系统关键事件"),"generic events");
                report.Free=3;Check(report.HomeStatus.Contains("3%"),"disk first");
                report.Partial=true;Check(report.HomeStatus.Contains("未评分"),"no score on partial");
                Layout();
                Console.WriteLine("Focus home checks passed: "+n);return 0;
            }catch(Exception ex){Console.WriteLine(ex.GetType().Name+" "+ex.Message);return 1;}
        }
    }
}
