using System;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace QingJian
{
    internal static class CheckSummaryTests
    {
        static int count;
        static void Check(bool valid,string label){if(!valid)throw new InvalidOperationException(label);count++;}
        static CheckSummary Example()
        {
            var session=new ScanContext(new Options(),CancellationToken.None){Visited=7270,Skipped=173};
            var file=new Finding(Category.Junk,"busy", @"D:\Example\busy.tmp","占用中",274432,DateTime.Now);
            file.Protect("占用中","");session.Results.Add(file);
            var summary=new CheckSummary();
            var report=summary.Begin(session);
            report.Date=new DateTime(2026,2,1,10,11,0);
            report.Missing=0;report.Devices=40;report.Events=1;report.Memory=46;
            summary.Disk("C",33,"100 GB 可用");summary.Disk("D",17,"17 GB 可用");
            return summary;
        }
        static void Conditions()
        {
            var good=Example();
            Check(good.ScoreText=="95 分","score");
            Check(good.Rows().First().Name=="系统事件","prioritize event");
            Check(good.Title.Contains("1 条") && good.Title.Contains("事件"),"specific reason");
            good.Report.PowerEvents=1;
            Check(good.Title.Contains("1 次非正常关机"),"shutdown specific");
            Check(good.Rows().First().Value.Contains("41"),"shutdown ID");
            good.Report.Events=2;
            Check(!good.Title.Contains("非正常关机"),"no extrapolation to mixed events");
            good.Report.Events=1;
            var clean=good.Rows().Single(x=>x.Name=="垃圾清理");
            Check(clean.Value=="暂无推荐清理项" && clean.Detail.Contains("268 KB"),"protect occupied file");
            Check(good.Rows().Single(x=>x.Name=="磁盘空间").Value.Contains("D 盘"),"lowest free volume");
            good.Report.Missing=2;good.Report.Memory=91;
            Check(good.ScoreText=="67 分" && good.Title.Contains("3 类问题"),"multiple deductions");
            good.Report.Free=-1;
            Check(good.ScoreText=="未评分" && good.Title.Contains("未完成"),"not scored on partial");
            good.Report.Partial=true;
            Check(good.Rows().Single(x=>x.Name=="垃圾清理").Value=="暂无推荐清理项","missing disk data is not a failed file scan");
            var unfinished=new CheckSummary();
            unfinished.Begin(new ScanContext(new Options(),CancellationToken.None){Incomplete=true});
            Check(unfinished.Rows().Single(x=>x.Name=="垃圾清理").Value.Contains("未完成"),"partial scan");
            var all=Example();all.Report.Events=0;
            Check(all.ScoreText=="100 分" && all.Rows().First().Name=="垃圾清理","no deductions");
            all.MissingDisk("E");
            Check(all.ScoreText=="未评分" && all.Rows().First().Detail.Contains("E 盘") && all.Rows().First().Missing,"disconnected disk");
            var scan=new ScanContext(new Options(),CancellationToken.None);
            scan.Results.Add(new Finding(Category.Junk,"example.tmp","example.tmp","示例",2*1024*1024,DateTime.Now){Recommended=true});
            var rec=new CheckSummary();
            rec.Begin(scan);
            Check(rec.Rows().Single(x=>x.Name=="垃圾清理").Value.Contains("2 MB"),"recommended bytes");
        }
        static IEnumerable<T> All<T>(DependencyObject root) where T:DependencyObject
        {
            if(root is T)yield return (T)root;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                foreach(var c in All<T>(VisualTreeHelper.GetChild(root,i)))yield return c;
        }
        static void Capture(Window dialog,string name)
        {
            dialog.UpdateLayout();
            var root=(FrameworkElement)dialog.Content;
            var bmp=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth),(int)Math.Ceiling(root.ActualHeight),96,96,PixelFormats.Pbgra32);
            bmp.Render(root);
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using(var file=File.Create(name+".png"))encoder.Save(file);
        }
        static void Click(Button b){b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));}
        static void Inspect(Desktop d,bool partial)
        {
            var summary=Example();
            summary.Report.Partial=partial;
            summary.ScoreNotSaved=partial;
            summary.Report.PowerEvents=1;
            if(partial)summary.Report.Missing=-1;
            Exception error=null;
            bool done=false;
            d.win.Dispatcher.BeginInvoke(new Action(delegate{
                var w=Application.Current.Windows.OfType<Window>().Single(x=>x!=d.win && x.IsVisible);
                try
                {
                    w.UpdateLayout();
                    var buttons=All<Button>(w).ToList();
                    var contents=All<TextBlock>(w).Where(x=>x.IsVisible).Select(x=>x.Text).ToList();
                    Check(contents.Contains(partial?"未评分":"95 分"),"live score independent of stale disk record");
                    Check(contents.Contains("设备驱动") && contents.Contains("系统事件"),"row labels");
                    Check(contents.All(t=>!t.Contains("80 分")),"no stale text");
                    Check(!partial || contents.All(t=>!t.Contains("扣 5 分")),"no deductions on missing data");
                    Check(contents.Any(t=>t.Contains("未写入"))==partial,"storage warning when needed");
                    Check(buttons.Any(x=>Object.Equals(x.Content,"导出摘要")) && buttons.Any(x=>Object.Equals(x.Content,"驱动检测")),"preserve actions");
                    Capture(w,partial?"summary-partial":"summary-compact");
                    var disk=buttons.Single(b=>All<TextBlock>(b).Any(t=>t.Text=="磁盘空间"));
                    Click(disk); w.UpdateLayout();
                    Check(All<TextBlock>(w).Any(t=>t.IsVisible && t.Text.Contains("100 GB 可用")),"disk detail expanded");
                    if(!partial)Capture(w,"summary-expanded");
                    Click(disk);w.UpdateLayout();
                    Check(!All<TextBlock>(w).Any(t=>t.IsVisible && t.Text.Contains("100 GB 可用")),"collapse details");
                    Click(buttons.Single(b=>Object.Equals(b.Content,"查看清理结果")));
                    done=true;
                }
                catch(Exception e){error=e;w.Close();}
            }),DispatcherPriority.ApplicationIdle);
            d.HealthOverview(summary);
            if(error!=null)throw error;
            Check(done,"finish");
        }
        static void Screens()
        {
            SafeStore.TestRoot=Path.GetFullPath("report-test-"+Guid.NewGuid().ToString("N"));
            SafeStore.Write("appearance.txt","dark");
            var prior=Example().Report;
            prior.Events=4; SafeStore.Write("check-31.txt",prior.SaveText());
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            EventManager.RegisterClassHandler(typeof(Window),FrameworkElement.LoadedEvent,
                new RoutedEventHandler(delegate(object sender,RoutedEventArgs e){var w=(Window)sender;w.Opacity=0;w.ShowInTaskbar=false;}));
            var d=new Desktop();d.win.ShowActivated=false;d.win.Opacity=0;d.win.ShowInTaskbar=false;d.win.Show();
            try{
                Inspect(d,false);
                Click(d.Get<Button>("ThemeBtn"));
                Inspect(d,true);
            }
            finally{d.win.Close();app.Shutdown();}
        }
        [STAThread]
        public static int Main()
        {
            try{Conditions();Screens();Console.WriteLine("Check summary passed "+count+" checks.");return 0;}
            catch(Exception e){Console.WriteLine(e);return 1;}
        }
    }
}
