using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace QingJian
{
    // Synthetic inputs only. Buttons opening destructive actions are never accepted.
    internal static class ResultOverviewTests
    {
        static Desktop d;
        static int checks;
        static void Check(bool condition,string name){if(!condition)throw new Exception(name);checks++;}
        static void Pump()
        {
            d.win.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate{}));
            d.win.UpdateLayout();
        }
        static void Click(string name)
        {
            var b=d.Get<Button>(name);
            Check(b.IsEnabled && b.IsVisible,name+" reachable");
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));Pump();
        }
        static void Capture(string name)
        {
            Pump();
            CaptureWindow((FrameworkElement)d.win.Content,name);
        }
        static void CaptureWindow(FrameworkElement root,string name)
        {
            var bitmap=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
            bitmap.Render(root);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using(var stream=File.Create(name+".png"))png.Save(stream);
        }
        static void Present(ScanContext scan)
        {
            d.ctx=scan;d.PresentResults();Pump();
        }
        static Finding Row(Category type,string name,long? bytes)
        {
            return new Finding(type,name,type==Category.Junk?@"C:\Example\Temp\"+name:
                @"HKCU\SOFTWARE\Example\"+name,"用于模拟的检查结果",bytes,DateTime.Now.AddDays(-10));
        }
        static string Title {get{return d.Get<TextBlock>("ResultHeading").Text;}}
        static IEnumerable<T> Visuals<T>(DependencyObject root) where T:DependencyObject
        {
            if(root is T)yield return (T)root;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                foreach(var child in Visuals<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
        }
        static ItemsControl Groups {get{return d.Get<ItemsControl>("ResultGroups");}}
        static ListBox Rows {get{return d.Get<ListBox>("Rows");}}
        static void Group(string text)
        {
            var button=Visuals<Button>(Groups).Single(b=>Visuals<TextBlock>(b).Any(t=>t.Text==text));
            Check(button.IsVisible && button.IsEnabled,"visible group "+text);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));Pump();
            Check(Rows.IsVisible && !Groups.IsVisible,"open original list");
        }
        static void NoRecommendations()
        {
            var data=new ScanContext(new Options(),CancellationToken.None){Visited=7270,Skipped=173};
            for(int i=0;i<7;i++)
            {
                var f=Row(Category.Junk,"cache"+i,i<4?65536:4096);
                f.Protect("占用中","文件正在使用。");data.Results.Add(f);
            }
            for(int i=0;i<10;i++)
            {
                var f=Row(Category.EmptyKey,"Example"+i,null);
                if(i<7)f.PreserveKey(i<6?"再次出现":"组件保护","已保护。");
                data.Results.Add(f);
            }
            Present(data);
            Check(Title=="这次不用清理","show conclusion first");
            Check(d.Get<TextBlock>("ResultScope").Text.Contains("173"),"skips remain visible");
            Check(!d.Get<Button>("ReviewCleanup").IsVisible && !d.Get<Button>("Remove").IsVisible,"no delete for empty selection");
            Check(Groups.Items.Count==2,"two groups");
            Check(Visuals<TextBlock>(Groups).Any(t=>t.Text.Contains("7 个文件")&&t.Text.Contains("268 KB")),"occupied sizes");
            Check(Visuals<TextBlock>(Groups).Any(t=>t.Text.Contains("10 个")&&t.Text.Contains("6 项再次出现")),"protected reasons");
            Capture("result-compact-empty");
            Group("文件正在使用");
            Check(Rows.Items.Count==7 && !d.Get<CheckBox>("SelectVisible").IsEnabled,"all occupied");
            Click("ReturnSummary");
            Group("注册表项建议保留");
            Check(Rows.Items.Count==10 && Rows.Items.Cast<Finding>().All(f=>f.Category==Category.EmptyKey),"registry only");
            Click("AllTab");Check(Rows.Items.Count==17,"regular tabs leave scoped list");
            Click("ReturnSummary");
            Click("AllDetails");Check(Rows.Items.Count==17,"all details");
        }
        static string Reason {get{return d.Get<TextBlock>("ResultReason").Text;}}
        static void Decisions()
        {
            var data=new ScanContext(new Options(),CancellationToken.None){Visited=6308};
            var file=Row(Category.Junk,"old.tmp",1048576);
            file.Recommended=true;file.Selected=true;
            var review=Row(Category.Junk,"data.log",4096);
            var registry=Row(Category.EmptyKey,"Demo",null);
            var blocked=new Finding(Category.Junk,"locked",Path.Combine(SafeStore.TestRoot,"locked"),"示例",1048576,DateTime.Now.AddDays(-10));
            blocked.Protect("占用中","正在使用");
            data.Results.AddRange(new[]{file,review,registry,blocked});
            Present(data);
            Check(Title.Contains("1 项") && Title.Contains("1 MB"),"only selected bytes");
            Check(Reason.Contains("推荐") && d.Get<Button>("ReviewCleanup").IsVisible,"can review selected only");
            Check(d.Get<Button>("RetryOccupied").IsVisible,"offer occupied-only recheck");
            Capture("result-compact-choice");
            d.win.Height=610;d.win.Width=856;Pump();
            var action=d.Get<Button>("ReviewCleanup");
            var area=d.Get<Grid>("Results");
            Check(action.TranslatePoint(new Point(0,action.ActualHeight),area).Y<=area.ActualHeight,"action visible without scrolling");
            Check(d.Get<ScrollViewer>("ResultScroll").ScrollableHeight<1,"four groups fit at minimum size");
            Capture("result-compact-small");
            bool confirmed=false;
            d.win.Dispatcher.BeginInvoke(new Action(delegate{
                var w=d.win.OwnedWindows.OfType<Window>().FirstOrDefault(x=>x.IsVisible);
                if(w==null)return;
                w.UpdateLayout();
                confirmed=w.Title.Contains("确认删除") && Visuals<Button>(w).Any(x=>Object.Equals(x.Content,"确认删除"))
                    && Visuals<TextBlock>(w).Any(x=>x.Text.Contains("先保存工作"))
                    && !Visuals<TextBlock>(w).Any(x=>x.Text.Contains("在当前筛选范围外"));
                w.DialogResult=false;
            }),DispatcherPriority.ApplicationIdle);
            Click("ReviewCleanup");
            Check(confirmed && file.Selected && data.Operations.Count==0,"review opens existing confirmation; cancellation preserves data");
            Group("建议清理");
            Check(Rows.Items.Count==1 && Rows.Items[0]==file,"recommendations alone");
            Click("None");Click("ReturnSummary");
            Check(!d.Get<Button>("ReviewCleanup").IsVisible && Title.Contains("推荐") && !file.Selected,"manual deselect preserved");
            Group("注册表项建议保留");
            registry.Selected=true;
            Click("ReturnSummary");
            Check(Reason.Contains("手动") && Reason.Contains("注册表") && !file.Selected && registry.Selected,"manual selection shown");
            Group("文件正在使用");
            Check(Rows.Items.Count==1 && Rows.Items[0]==blocked,"only occupied files");
            Check(d.Get<TextBlock>("TableNote").Text.Contains("不在当前列表"),"selected elsewhere visible");
            Click("PickedTab");
            Check(Rows.Items.Count==1 && Rows.Items[0]==registry,"picked tab clears group");
            Click("ReturnSummary");
            Click("AllDetails");
            Check(registry.Selected && !file.Selected && Rows.Items.Count==4,"selection roundtrip");
            Click("ReturnSummary");
            Click("RetryOccupied");
            var until=DateTime.UtcNow.AddSeconds(5);
            while(d.Get<Border>("Progress").IsVisible && DateTime.UtcNow<until){Pump();Thread.Sleep(10);}
            Check(!d.Get<Button>("RetryOccupied").IsVisible && registry.Selected && !file.Selected,"preserve unrelated selection");
            Check(data.Results.Count==4 && !data.Results.Last().Selectable && !data.Results.Last().InUse,"missing file remains protected");
            Check(d.Get<TextBlock>("ResultScope").Text.Contains("复查 1"),"outcome visible");
        }
        static void Planner()
        {
            var data=new ScanContext(new Options(),CancellationToken.None);
            foreach(int i in new[]{2,10,1})
                data.Results.Add(new Finding(Category.Junk,"tmp"+i,@"D:\Temp\Example"+i+".tmp","临时文件，样例",
                    i*1048576L,DateTime.Now.AddDays(-15)){Recommended=i!=10,ReviewNote="核实",Selected=i==10});
            Present(data);
            for(int step=0;step<2;step++)
            {
                bool seen=false;
                d.win.Dispatcher.BeginInvoke(new Action(delegate{
                    var w=d.win.OwnedWindows.OfType<Window>().FirstOrDefault(x=>x.IsVisible);
                    if(w==null)return;
                    try{
                        w.UpdateLayout();
                        var input=Visuals<TextBox>(w).Single(x=>x.Name=="SpaceTarget");
                        input.Text="2";
                        var b=Visuals<Button>(w).Single(x=>x.Content as string=="生成方案");
                        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
                        w.UpdateLayout();
                        var save=Visuals<Button>(w).Single(x=>x.Content as string=="仅勾选方案");
                        var txt=String.Join(" ",Visuals<TextBlock>(w).Select(y=>y.Text));
                        seen=save.IsEnabled && txt.Contains("2 MB") && txt.Contains("0 B") && txt.Contains("原勾选");
                        CaptureWindow((FrameworkElement)w.Content,"cleanup-planner");
                        if(step==1)save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,save));
                    }finally{if(w.IsVisible)w.DialogResult=false;}
                }),DispatcherPriority.ApplicationIdle);
                Click("PreviewCleanup");
                Check(seen && data.Results.Single(f=>f.Selected).Title==(step==0?"tmp10":"tmp2") && !data.Operations.Any(),
                    step==0?"preview and cancel unchanged":"apply plan only selects");
            }
        }
        static void Guidance()
        {
            var data=new ScanContext(new Options(),CancellationToken.None){Visited=350};
            for(int i=0;i<3;i++)data.Results.Add(new Finding(Category.Junk,"示例"+i,"sample"+i,
                "Edge 网页缓存，至少 7 天未修改",45*1048576L,DateTime.Now.AddDays(-10-i)));
            data.Results.Add(new Finding(Category.Junk,"图形缓存","sample3","NVIDIA 着色器缓存，至少 7 天未修改",22*1048576L,DateTime.Now.AddDays(-16)));
            data.Results.Add(new Finding(Category.Junk,"日志","sample4","系统临时目录中的日志，至少 7 天未修改",530L,DateTime.Now.AddDays(-10)));
            CleanupInsights.Record(data.Results.Take(1),DateTime.UtcNow.AddDays(-11));
            Present(data);
            var advice=d.Get<Button>("CleanupAdvice");
            Check(advice!=null && advice.IsVisible,"cleanup advice in overview");
            bool complete=false;
            d.win.Dispatcher.BeginInvoke(new Action(delegate{
                var w=d.win.OwnedWindows.OfType<Window>().FirstOrDefault(x=>x.IsVisible);
                if(w==null)return;
                w.UpdateLayout();
                string copy=String.Join(" ",Visuals<TextBlock>(w).Select(y=>y.Text));
                complete=copy.Contains("Edge") && copy.Contains("135 MB") && copy.Contains("45 MB") &&
                    copy.Contains("清理后") && copy.Contains("下载") && copy.Contains("排查") && copy.Contains("卡顿");
                CaptureWindow((FrameworkElement)w.Content,"cleanup-guidance");
                w.DialogResult=false;
            }),DispatcherPriority.ApplicationIdle);
            Click("CleanupAdvice");
            Check(complete && data.Results.All(x=>!x.Selected),"impact and recurring cache advice never changes selection");
        }
        static void EdgeCases()
        {
            var data=new ScanContext(new Options(),CancellationToken.None){Cancelled=true};
            Present(data);Check(Title.Contains("停止"),"interrupted");
            data.Cancelled=false;data.Incomplete=true;Present(data);
            Check(Title.Contains("未完成"),"incomplete");
            data.Incomplete=false;data.Skipped=2;Present(data);
            Check(Title.Contains("未能"),"no successful checks");
            data.Visited=13;data.Skipped=0;Present(data);
            Check(!Groups.IsVisible && !d.Get<Button>("ReviewCleanup").IsVisible,"zero items");
            data.Operations.Add("未完成    示例项目");Present(data);d.ShowResultOverview(true);
            Check(Title.Contains("未完成"),"operation failure");
            var multi=new ScanContext(new Options{DriveRoots=new[]{@"C:\"}},CancellationToken.None);
            var personal=Row(Category.Personal,"report.txt",2147483648L);personal.InspectOnly=true;
            multi.Results.Add(personal);Present(multi);
            Group("大文件与重复文件");
            Check(Rows.Items.Count==1 && !d.Get<CheckBox>("SelectVisible").IsEnabled,"read-only findings");
            Check(d.Get<TextBlock>("TableNote").Text.Contains("仅供查看"),"read-only notice");
            var folder=new ScanContext(new Options{Junk=false,EmptyKey=false,Leftover=false,Folder=@"C:\Example"},CancellationToken.None);
            folder.Results.Add(personal);Present(folder);
            Check(Rows.IsVisible && !d.Get<Button>("ReturnSummary").IsVisible,"analysis goes straight to details");
        }
        static void Effects()
        {
            var data=new ScanContext(new Options(),CancellationToken.None){Visited=100};
            var done=Row(Category.Junk,"sample.tmp",5*1048576L);
            var failed=Row(Category.Junk,"saved.tmp",1024);
            var stopped=Row(Category.Junk,"stopped.tmp",1024);
            data.Results.AddRange(new[]{done,failed,stopped});
            Present(data);
            var result=new Desktop.Outcome{Review=new RemovalReview(),Comparison=new VolumeDelta(new string[0])};
            result.Done.Add(done);
            result.Failed.Add("saved.tmp    正在使用，已保留。");
            bool complete=false;
            d.win.Dispatcher.BeginInvoke(new Action(delegate{
                var w=d.win.OwnedWindows.OfType<Window>().FirstOrDefault(x=>x.IsVisible);
                if(w==null)return;
                w.UpdateLayout();
                string copy=String.Join(" ",Visuals<TextBlock>(w).Select(y=>y.Text));
                complete=copy.Contains("成功 1") && copy.Contains("失败 1") && copy.Contains("未执行 1") &&
                    copy.Contains("5 MB") && copy.Contains("释放 0 B") && Visuals<TextBox>(w).Any(x=>x.Text.Contains("正在使用"));
                CaptureWindow((FrameworkElement)w.Content,"cleanup-effects");
                w.DialogResult=false;
            }),DispatcherPriority.ApplicationIdle);
            d.ApplyCleanupResult(result,1);
            Check(complete,"effect report with failures");
            Check(data.Operations[0].Contains("成功 1") && data.Results.Count==2 && data.Results[0]==failed,"summary retained");
            var success=new Desktop.Outcome{Review=new RemovalReview(),Comparison=new VolumeDelta(new string[0])};
            success.Done.Add(failed);
            complete=false;
            d.win.Dispatcher.BeginInvoke(new Action(delegate{
                var w=d.win.OwnedWindows.OfType<Window>().FirstOrDefault(x=>x.IsVisible);
                if(w==null)return;
                w.UpdateLayout();
                var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(420)};
                timer.Tick+=delegate{
                    timer.Stop();
                    var mark=Visuals<System.Windows.Shapes.Path>(w).FirstOrDefault(p=>p.StrokeDashArray!=null && p.StrokeDashArray.Count==2);
                    complete=Visuals<TextBlock>(w).Any(t=>t.Text=="处理完成") && mark!=null && mark.StrokeDashOffset==0;
                    CaptureWindow((FrameworkElement)w.Content,"cleanup-complete");
                    w.DialogResult=false;
                };
                timer.Start();
            }),DispatcherPriority.ApplicationIdle);
            d.ApplyCleanupResult(success,0);
            Check(complete,"success marker only on complete report");
            using(var selected=CleanupBatch.Begin("预检",new[]{"synthetic"}))
            {
                var audit=new RecoveryAudit{Files=1,Bytes=500,Keys=2,SessionKeys=1};
                audit.Failed.Add("sample.tmp    原位置已有同名文件或目录。");
                complete=false;
                d.win.Dispatcher.BeginInvoke(new Action(delegate{
                    var w=d.win.OwnedWindows.OfType<Window>().FirstOrDefault(x=>x.IsVisible);
                    if(w==null)return;
                    w.UpdateLayout();
                    complete=Visuals<TextBlock>(w).Any(t=>t.Text.Contains("通过检查    1 个文件")) &&
                        Visuals<TextBox>(w).Any(t=>t.Text.Contains("已有同名"));
                    CaptureWindow((FrameworkElement)w.Content,"recovery-audit");
                    w.DialogResult=false;
                }),DispatcherPriority.ApplicationIdle);
                d.ShowRecoveryAudit(selected,audit,false);
                Check(complete,"read-only restoration checks and conflicts");
            }
        }
        [STAThread]
        static int Main()
        {
            try
            {
                SafeStore.TestRoot=Path.GetFullPath("compact-results-"+Guid.NewGuid().ToString("N"));
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                d=new Desktop();d.win.Opacity=0;d.win.ShowInTaskbar=false;d.win.ShowActivated=false;
                d.win.WindowStartupLocation=WindowStartupLocation.Manual;d.win.Top=-12000;d.win.Left=-12000;
                d.win.Show();Pump();
                SwitchTheme();
                NoRecommendations();
                Click("OverviewBack");SwitchTheme();
                Decisions();
                Planner();
                Guidance();
                Effects();
                EdgeCases();
                d.win.Close();app.Shutdown();
                Console.WriteLine("Result overview checks passed: "+checks);return 0;
            }
            catch(Exception e){Console.WriteLine(e.Message);return 1;}
        }
        static void SwitchTheme()
        {
            if(!d.Get<Button>("ThemeBtn").IsVisible)Click("ModeSwitch");
            Click("ThemeBtn");
        }
    }
}
