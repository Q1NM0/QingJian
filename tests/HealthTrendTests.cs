using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
namespace QingJian
{
    internal static class HealthTrendTests
    {
        static int n;
        static void Check(bool ok,string label){if(!ok)throw new Exception(label);n++;}
        static void Click(Button b){Check(b.IsVisible && b.IsEnabled,"click "+b.Content);b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));}
        static void Shot(Window w,string file)
        {
            w.UpdateLayout();
            var root=(FrameworkElement)w.Content;
            var bmp=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
            bmp.Render(root);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
            using(var stream=File.Create(file+".png"))png.Save(stream);
        }
        static System.Collections.Generic.IEnumerable<T> Find<T>(DependencyObject root)where T:DependencyObject
        {
            if(root is T)yield return (T)root;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                foreach(var v in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return v;
        }
        [STAThread] static int Main()
        {
            try
            {
                SafeStore.TestRoot=Directory.CreateDirectory(Path.GetFullPath("trend-"+Guid.NewGuid().ToString("N"))).FullName;
                var date=new DateTime(2026,3,1,17,0,0);
                string old="2026-03-01 14:09  ·  手动体检\t本次未评分\t维护参考分    100 / 100\n"+
                    "2026-02-27 03:00  ·  手动体检\t维护参考分    82 / 100    ·    建议关注\n"+
                    "2026-02-27 02:00  ·  手动体检\t维护参考分    90 / 100\n"+
                    "2026-02-26 03:00  ·  定时体检\t维护参考分    105 / 100";
                var week=HealthTrend.Load(date,7,old);
                Check(week.Length==7 && !week[6].HasValue && week[4]==82 && !week[3].HasValue,"recover only valid scores");
                var report=new CheckReport{Missing=0,Events=1,Memory=55,Free=32};
                report.Date=date.AddDays(-30);HealthTrend.Save(report);
                report.Date=date.AddDays(-29);HealthTrend.Save(report);
                report.Date=date.AddDays(-6);HealthTrend.Save(report);
                report.Date=date;HealthTrend.Save(report);report.Events=0;HealthTrend.Save(report);
                report.Partial=true;report.Free=1;HealthTrend.Save(report);
                week=HealthTrend.Load(date,7,old);
                Check(week[0]==95 && week[6]==100 && week[4]==82,"last complete day wins");
                Check(HealthTrend.Load(date,30,old)[0]==95 && HealthTrend.Load(date,30,old).Count(x=>x.HasValue)==4,"rolling month");
                report.Partial=false;report.Free=45;
                for(int i=29;i>=0;i--){if(i==8 || i==3)continue;report.Date=DateTime.Today.AddDays(-i);report.Events=i%3;HealthTrend.Save(report);}
                SafeStore.Write("health.log",DateTime.Now.ToString("yyyy-MM-dd HH:mm")+"  ·  手动体检\t维护参考分    100 / 100    ·    正常");
                SafeStore.Write("appearance.txt","dark");
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                var d=new Desktop();d.win.Opacity=0;d.win.Left=-15000;d.win.Top=-15000;
                d.win.WindowStartupLocation=WindowStartupLocation.Manual;d.win.ShowInTaskbar=false;d.win.Show();d.win.UpdateLayout();
                Click(d.Get<Button>("ModeSwitch"));d.win.UpdateLayout();
                bool done=false;
                d.win.Dispatcher.BeginInvoke(new Action(delegate{
                    var w=d.win.OwnedWindows.Cast<Window>().First(x=>x.IsVisible);
                    try{
                        Check(Find<TextBlock>(w).Any(t=>t.Text.Contains("近 7 天")),"week");
                        Shot(w,"trend-7");
                        Click(Find<Button>(w).Single(x=>x.Content as string=="30 天"));
                        Check(Find<TextBlock>(w).Any(t=>t.Text.Contains("近 30 天")),"month");
                        Shot(w,"trend-30");
                        done=true;
                    }finally{w.DialogResult=false;}
                }),DispatcherPriority.ApplicationIdle);
                Click(d.Get<Button>("LastHealth"));Check(done,"trend render");
                d.win.Close();app.Shutdown();Console.WriteLine("Health trend passed "+n);return 0;
            }
            catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}
