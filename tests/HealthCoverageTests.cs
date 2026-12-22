using System;
using System.IO;
using System.Threading;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
namespace QingJian
{
    internal static class HealthCoverageTests
    {
        static int n;
        static void Check(bool ok,string name){if(!ok)throw new Exception(name);n++;}
        static System.Collections.Generic.IEnumerable<T> Find<T>(DependencyObject root)where T:DependencyObject
        {
            if(root is T)yield return (T)root;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                foreach(var v in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return v;
        }
        static void Ui()
        {
            string path=Directory.CreateDirectory(Path.GetFullPath("coverage-"+Guid.NewGuid().ToString("N"))).FullName;
            SafeStore.TestRoot=Directory.CreateDirectory(Path.Combine(path,"data")).FullName;
            string folder=Directory.CreateDirectory(Path.Combine(path,"Demo")).FullName;
            string file=Path.Combine(folder,"one.txt");File.WriteAllText(file,"demo");
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            var d=new Desktop();d.win.Opacity=0;d.win.Left=-15000;d.win.Top=-15000;
            d.win.WindowStartupLocation=WindowStartupLocation.Manual;d.win.ShowInTaskbar=false;d.win.Show();d.win.UpdateLayout();
            var original=new ScanContext(new Options{Junk=false,EmptyKey=false,Leftover=false,Folder=folder},CancellationToken.None);
            original.Skip(file,"拒绝访问。");
            original.Results.Add(new Finding(Category.Junk,"example",file,"demo",4,DateTime.Now){Selected=true});
            d.ctx=original;d.Present();d.win.UpdateLayout();
            int count=0;
            bool clicked=false,done=false;
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
            timer.Tick+=delegate{
                var w=d.win.OwnedWindows.Cast<Window>().FirstOrDefault(x=>x.IsVisible);
                if(w==null)return;
                var buttons=Find<Button>(w).Where(x=>x.Content as string=="复核扫描范围").ToArray();
                if(!clicked && buttons.Length==1)
                {
                    clicked=true;
                    buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent,buttons[0]));
                }
                else if(clicked && buttons.Length==1 && Find<TextBlock>(w).Any(x=>x.Text.Contains("复核检查") || x.Text.Contains("复核未完成")))
                    done=true;
                if(done || ++count>50){timer.Stop();w.DialogResult=false;}
            };
            timer.Start();
            var log=d.Get<Button>("Log");
            log.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,log));
            timer.Stop();
            Check(clicked && done,"one visible retry button and review completed");
            Check(original==d.ctx && d.ctx.Results.Single().Selected && d.ctx.Skipped==1,"preserve results");
            Check(File.ReadAllText(file)=="demo","read only");
            d.win.Close();app.Shutdown();
        }
        [STAThread] static int Main(string[] args)
        {
            try
            {
                var ctx=new ScanContext(new Options(),CancellationToken.None);
                ctx.Skip(@"C:\Demo\secret.tmp","跳过受保护、隐藏、云端、应用、链接或过长的路径");
                ctx.Skip(@"C:\Demo\one","拒绝访问。");
                ctx.Skip(@"C:\Demo\two","文件正在使用，无法访问");
                ctx.Skip(@"C:\Demo\three","所选固定磁盘已不可用");
                ctx.Skip(@"C:\Demo\four","注册表层级超过检查范围");
                ctx.Skip(@"C:\Demo\five","Access is denied.");
                ctx.Skip(@"C:\Demo\六","文件无效");
                string note=SkipReview.Summary(ctx);
                Check(!note.Contains("Demo") && !note.Contains("secret.tmp"),"no paths in summary");
                Check(note.Contains("权限") && note.Contains("2 处") && note.Contains("占用"),"recoverable");
                Check(note.Contains("上限") && note.Contains("规则") && note.Contains("磁盘"),"scope notes");
                ctx.Skipped=3000;
                Check(SkipReview.Summary(ctx).Contains(2993.ToString("N0")),"truncated");
                var incomplete=new ScanContext(new Options(),CancellationToken.None){Cancelled=true};
                Check(SkipReview.Compare(ctx,incomplete).Contains("取消"),"cancelled");
                incomplete.Cancelled=false;incomplete.Incomplete=true;
                Check(SkipReview.Compare(ctx,incomplete).Contains("未完成"),"incomplete");
                incomplete.Incomplete=false;incomplete.Visited=3;
                Check(SkipReview.Compare(ctx,incomplete).Contains("0 处"),"comparable");
                var sampled=new ScanContext(new Options(),CancellationToken.None){Visited=3};
                sampled.Skip(@"C:\Demo\one","拒绝访问。");
                sampled.Skip(@"C:\Demo\two","拒绝访问。");
                incomplete.Skip(@"C:\Demo\two","访问受限");
                incomplete.Skip(@"C:\Demo\three","已变化");
                string change=SkipReview.Compare(sampled,incomplete);
                Check(change.Contains("仍跳过 1") && change.Contains("新增 1") && !change.Contains("Demo"),"changed paths");
                Check(!SkipReview.Compare(ctx,incomplete).Contains("新增"),"limited records");
                sampled.Cancelled=true;
                Check(!SkipReview.Compare(sampled,incomplete).Contains("新增"),"incomplete original");
                if(args.Contains("--ui"))Ui();
                Console.WriteLine("Skip review passed "+n);return 0;
            }
            catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}
