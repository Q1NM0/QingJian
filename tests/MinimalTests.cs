using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace QingJian
{
    internal static class MinimalTests
    {
        static int count,requests;
        static Desktop d;
        static void Check(bool ok,string reason){if(!ok)throw new Exception(reason);count++;}
        static void Pump()
        {
            Dispatcher.CurrentDispatcher.Invoke(new Action(delegate{}),DispatcherPriority.ApplicationIdle);
        }
        static void Open()
        {
            d=new Desktop();d.win.ShowInTaskbar=false;d.win.ShowActivated=false;d.win.Opacity=0;
            d.win.WindowStartupLocation=WindowStartupLocation.Manual;d.win.Top=d.win.Left=-20000;
            d.EnableDashboardMonitoring();
            if(Desktop.ManualMode){
                d.CheckChannel=delegate{Interlocked.Increment(ref requests);throw new Exception("Unexpected automatic request");};
                d.EnableStartupUpdateCheck();
            }
            d.win.Show();Pump();d.win.UpdateLayout();
        }
        static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
        {
            if(root is T)yield return (T)root;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                foreach(var c in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return c;
        }
        static void Click(Button b)
        {
            Check(b.IsEnabled && b.IsVisible,b.Name+" hidden/disabled");
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
        }
        static void Click(Window w,string title)
        {
            Click(Find<Button>(w).Single(b=>b.Content as string==title));
        }
        static void Dialog(string name,Action<Window> act)
        {
            Exception error=null;bool opened=false;
            d.win.Dispatcher.BeginInvoke(new Action(delegate{
                var w=d.win.OwnedWindows.OfType<Window>().SingleOrDefault(x=>x.IsVisible);
                if(w==null)return;
                opened=true;
                try{act(w);}catch(Exception ex){error=ex;}
                finally{if(w.IsVisible)w.DialogResult=false;}
            }),DispatcherPriority.ApplicationIdle);
            Click(d.Get<Button>(name));Pump();Check(opened,name);
            if(error!=null)throw error;
        }
        static void Run()
        {
            SafeStore.TestRoot=Directory.CreateDirectory(Path.GetFullPath("minimal-"+Guid.NewGuid().ToString("N"))).FullName;
            Check(Desktop.RuntimeMode()==1 && ScanControl.LoadMode()==1,"default options");
            var data=new CheckReport{Missing=2,Memory=95,Events=8,Free=4,Devices=12,Files=34,Keys=2,Bytes=8589934592L};
            var saved=CheckReport.Parse(data.SaveText());
            Check(saved.Complete && saved.Score==15 && saved.Bytes==data.Bytes,"score roundtrip");
            Check(saved.Title.Contains("磁盘") && saved.Advice().Contains("驱动"),"priority");
            Check(!saved.ExportText().Contains(@":\") && !saved.ExportText().Contains(SafeStore.TestRoot),"private summary");
            data.Partial=true;Check(!CheckReport.Parse(data.SaveText()).Complete && data.ExportText().Contains("未评分"),"partial");
            Check(CheckReport.Parse(saved.SaveText()+"|private")==null && CheckReport.Parse("abc")==null,"invalid");
            Check(!Desktop.ValidAccent("#ABCDEG") && Desktop.ValidAccent("#FFFFFF"),"custom color");
            new DisplaySettings{Alerts=false}.Save();Open();
            var shelf=d.Get<UniformGrid>("SimpleTools");
            Check(!d.MonitorActive && shelf.Children.Count==6 && !d.Get<UIElement>("ScoreArc").IsVisible,"quiet");
            Dialog("GlobalSearch",w=>{
                var query=Find<TextBox>(w).Single();var list=Find<ListBox>(w).Single();
                Check(list.Items.Count>=40,"tools");
                query.Text="xyzmissing";Check(list.Items.Count==0 && !Find<Button>(w).Single(b=>b.Content as string=="打开").IsEnabled,"no match");
                query.Text="steam";Check(list.Items.Count==1 && list.SelectedItem.ToString().Contains("游戏缓存"),"search");
                query.Text="垃圾 清理";Check(list.SelectedItem.ToString().Contains("垃圾清理"),"multi word");
                Click(w,"打开");
            });
            Check(d.Get<Grid>("Home").IsVisible && !d.Get<ScrollViewer>("Overview").IsVisible,"navigated");
            Click(d.Get<Button>("OverviewBack"));Pump();
            Dialog("EditShelf",w=>{
                var left=Find<ListBox>(w).First();left.SelectedIndex=1;Click(w,"上移");left.SelectedIndex=2;Click(w,"隐藏  ›");
                Check(left.Items.Count==5,"hide");
                Click(w,"保存");
            });
            Check(shelf.Children.Count==5 && shelf.Children[0]==d.Get<Button>("Slim"),"order");
            Dialog("Appearance",w=>{
                var picks=Find<ComboBox>(w).ToList();
                picks[0].SelectedIndex=0;picks[1].SelectedIndex=2;picks[2].SelectedIndex=4;
                Find<TextBox>(w).Single(x=>x.MaxLength==7).Text="#FFFFFF";Click(w,"保存");
            });
            Check(Desktop.ManualMode && ScanControl.LoadMode()==2 && !d.MonitorActive,"manual");
            d.win.Close();SafeStore.Write("check-31.txt",saved.SaveText());Open();Pump();
            Check(!d.MonitorActive && requests==0 && d.Get<TextBlock>("ScoreLabel").Text=="15","manual relaunch and score");
            Check(d.Get<UniformGrid>("SimpleTools").Children.Count==5 && d.AccentColor(true).R<124,"contrast & saved customization");
            Click(d.Get<Button>("ThemeBtn"));Pump();Check(d.AccentColor(false).R>d.AccentColor(true).R,"night");
            Dialog("EditShelf",w=>{Click(w,"恢复默认");Click(w,"保存");});
            Check(d.Get<UniformGrid>("SimpleTools").Children.Count==6,"reset");
            Dialog("Appearance",w=>{Find<ComboBox>(w).First().SelectedIndex=2;Click(w,"保存");});
            Check(d.MonitorActive,"monitor opt in");
            d.win.WindowState=WindowState.Minimized;Pump();Check(!d.MonitorActive,"minimized");
            d.win.WindowState=WindowState.Normal;Pump();Check(d.MonitorActive,"restore");
            Click(d.Get<Button>("CleanHome"));Pump();Check(!d.MonitorActive,"pause on other pages");
            Click(d.Get<Button>("OverviewBack"));Pump();Check(d.MonitorActive,"back");
            bool closed=false;d.win.Closed+=delegate{closed=true;};
            string folder=Directory.CreateDirectory(Path.Combine(SafeStore.TestRoot,"empty")).FullName;
            d.RunScan(folder);d.win.Close();
            var end=DateTime.UtcNow.AddSeconds(8);while(!closed && DateTime.UtcNow<end){Pump();Thread.Sleep(10);}
            Check(closed && !d.MonitorActive,"closed after scan cancellation");
        }
        [STAThread] static int Main()
        {
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            try{Run();Console.WriteLine("Minimal UI checks passed: "+count);return 0;}
            catch(Exception ex){Console.WriteLine(ex);return 1;}
            finally{app.Shutdown();}
        }
    }
}
