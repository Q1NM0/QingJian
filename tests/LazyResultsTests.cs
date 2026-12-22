using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace QingJian
{
    internal static class LazyResultsTests
    {
        static Desktop d;
        static int checks;
        static void Check(bool ok,string label){if(!ok)throw new Exception(label);checks++;}
        static void Pump()
        {
            d.win.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate{}));
            d.win.UpdateLayout();
        }
        static void Click(string id,bool pump=true)
        {
            var b=d.Get<Button>(id);
            Check(b.IsVisible && b.IsEnabled,id+" reachable");
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));if(pump)Pump();
        }
        // The summary must not retain an active row listener for each finding.
        static bool Listening(Finding row)
        {
            var field=typeof(Finding).GetField("PropertyChanged",BindingFlags.Instance|BindingFlags.NonPublic);
            var handler=(Delegate)field.GetValue(row);
            return handler!=null && handler.GetInvocationList().Any(x=>x.Target==d);
        }
        static ListBox Rows {get{return d.Get<ListBox>("Rows");}}
        static void Exercise()
        {
            var scan=new ScanContext(new Options(),CancellationToken.None);
            for(int i=0;i<10000;i++)
                scan.Results.Add(new Finding(Category.Junk,"item"+i,"item"+i+".tmp","模拟",1024,DateTime.Now){Recommended=i==0,Selected=i==0});
            d.ctx=scan;d.PresentResults();Pump();
            var first=scan.Results[0];
            Check(Rows.ItemsSource==null && !Listening(first),"no hidden list or desktop listener on summary");
            Check(d.Get<ItemsControl>("ResultGroups").Items.Count==2 && first.Selected,"summary groups preserve selection");
            Click("AllDetails");
            Check(Rows.Items.Count==10000 && Listening(first),"bind on demand");
            Check(Object.ReferenceEquals(Rows.ItemsSource,scan.Results),"unfiltered list reuses results");
            Click("PickedTab");first.Selected=false;
            Click("ReturnSummary",false);Pump();
            Check(!first.Selected && Rows.ItemsSource==null && !Listening(first),"pending selection refresh cannot rebind hidden rows");
            Click("AllDetails");d.Get<TextBox>("Query").Text="item9999";Pump();
            Check(Rows.Items.Count==1,"subset filter");
            scan.Results[9999].Selected=true;Click("ReturnSummary");
            Check(Rows.ItemsSource==null && d.Get<Button>("ReviewCleanup").IsVisible,"selection committed to summary");
            Click("AllDetails");
            Check(Rows.Items.Count==10000 && scan.Results[9999].Selected,"restored full view");
            Click("OverviewBack");
            Check(d.ctx==null && Rows.ItemsSource==null && !Listening(first),"home releases detail rows");
            var report=new CheckSummary();var h=report.Begin(scan);
            h.Missing=h.Events=0;h.Memory=35;report.Disk("D",50,"示例");
            d.ctx=scan;d.HealthOverview(report);Pump();
            Check(Rows.ItemsSource==null && d.Get<ItemsControl>("ResultGroups").ItemsSource==null,"no cached cleanup on health view");
            Click("HealthCleanup");
            Check(Rows.ItemsSource==null && d.Get<ItemsControl>("ResultGroups").Items.Count==2,"health opens summary only");
            Click("ResultDone");Check(d.ctx==null && !scan.Operations.Any(),"no destructive operation");
            var keys=new ScanContext(new Options(),CancellationToken.None);
            keys.Results.Add(new Finding(Category.EmptyKey,"keyA","HKCU\\Software\\sample","模拟",null,DateTime.Now){Selected=true});
            keys.Results.Add(new Finding(Category.Leftover,"keyB","HKCU\\Software\\sample2","模拟",null,DateTime.Now));
            d.ctx=keys;d.PresentResults();Pump();
            Check(d.Get<TextBlock>("ResultReason").Text.Contains("注册表") && d.Get<TextBlock>("ResultHeading").Text.Contains("1 项"),
                "registry warning retained when no file is selected");
            Click("AllDetails");Click("None");Click("ReturnSummary");
            Check(!d.Get<Button>("ReviewCleanup").IsVisible && !keys.Results.Any(x=>x.Selected),"deselect all updates summary");
            Click("AllDetails");Click("Back");
            Check(d.ctx==null && Rows.ItemsSource==null && !Listening(keys.Results[0]),"scan options release prior findings");
        }
        [STAThread]static int Main()
        {
            try{
                SafeStore.TestRoot=Directory.CreateDirectory(Path.GetFullPath("lazy-results-"+Guid.NewGuid().ToString("N"))).FullName;
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                d=new Desktop();d.win.ShowInTaskbar=false;d.win.Opacity=0;d.win.ShowActivated=false;
                d.win.WindowStartupLocation=WindowStartupLocation.Manual;d.win.Left=d.win.Top=-18000;
                d.win.Show();Pump();Exercise();
                d.win.Close();app.Shutdown();
                Console.WriteLine("Lazy results checks passed "+checks);return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
