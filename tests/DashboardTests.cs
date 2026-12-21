using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace QingJian
{
    internal static class DashboardTests
    {
        static int count;
        static void Check(bool ok,string reason){if(!ok)throw new Exception(reason);count++;}
        static void Click(Desktop d,string id)
        {
            var b=d.Get<Button>(id);Check(b.IsEnabled && b.IsVisible,id);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
        }
        [STAThread] static int Main()
        {
            try
            {
                SafeStore.TestRoot=Directory.CreateDirectory(Path.GetFullPath("dashboard-"+Guid.NewGuid().ToString("N"))).FullName;
                var d=DisplaySettings.Load();
                Check(d.Compact && !d.Tray && d.Game && d.Alerts && d.Zoom==100 && d.Low==10 && d.Age==30,"defaults");
                d.Zoom=120; d.Low=5;d.Age=15;d.Compact=true;d.Alerts=false;d.Save();var loaded=DisplaySettings.Load();
                Check(loaded.Compact && !loaded.Alerts && loaded.Zoom==120 && loaded.Low==5 && loaded.Age==15,"round trip");
                SafeStore.Write("display-v3.txt","no|no|no|no|500|-1|9");loaded=DisplaySettings.Load();
                Check(loaded.Age==30 && loaded.Zoom==100 && loaded.Low==10,"unknown options");
                var time=DateTime.UtcNow;
                var sample=new[]{
                    new SafeStore.Entry{Original=@"C:\a",Stored=time.AddDays(-30)},
                    new SafeStore.Entry{Original=@"D:\b",Stored=time.AddDays(-7)},
                    new SafeStore.Entry{Original=@"D:\c",Stored=time.AddDays(-17)},
                    new SafeStore.Entry{Original=@"D:\d",Stored=time.AddDays(-7).AddSeconds(1)}};
                Check(Desktop.MatchVault(sample,null,0,time).Count()==4,"reset");
                Check(Desktop.MatchVault(sample,null,7,time).Count()==3,"week");
                Check(Desktop.MatchVault(sample,@"d:\",15,time).Single()==sample[2],"drive and age");
                Check(!Desktop.MatchVault(sample,@"D:\",30,time).Any(),"empty view");
                Check(Desktop.MatchVault(sample,null,30,time).Single()==sample[0],"boundary");
                var p=Path.GetFullPath("sample");
                var scan=new StorageScan(StorageMode.Space,CancellationToken.None);
                Check(!FolderHistory.Store(p,scan),"empty scan");
                scan.Roots.Add(p);scan.Sizes.Add("",1024);scan.Sizes.Add(p+@"\demo",2048);
                Check(FolderHistory.Store(p,scan),"first");
                scan.Sizes[""]=2048;scan.Sizes.Remove(p+@"\demo");scan.Sizes.Add(p+@"\new",7000);
                Check(FolderHistory.Store(p.ToUpperInvariant(),scan),"second");
                var rows=FolderHistory.Load();
                Check(rows.Count==2 && rows[1].Sizes[""]==1024 && rows[0].Sizes[""]==2048,"same base");
                var delta=rows[0].Compare(rows[1]);
                Check(delta.Contains("增加") && delta.Contains("减少") && delta.Contains("本层文件") && delta.Contains("demo") && delta.Contains("new"),"delta");
                Check(FolderHistory.Store(p,scan) && FolderHistory.Load().Count==2,"retention");
                scan.Limited=true;
                Check(!FolderHistory.Store(p,scan),"ignore truncated");
                SafeStore.Write("disks-v3.tsv","x\t3\t4\t7\nZ:\\\t-1\t0\t5\nZ:\\\t5\t8\t1");
                Check(Capacity.Load().Count==0,"invalid samples");
                var samples=new[]{new Capacity{Free=1024,Time=time.AddHours(-5)},new Capacity{Free=512,Time=time}};
                Check(Capacity.Step(samples).Contains("减少"),"free diff");
                var root=Directory.CreateDirectory(Path.Combine(SafeStore.Data,"Backups")).FullName;
                File.WriteAllBytes(Path.Combine(root,"demo.tmp"),new byte[123]);
                long bytes=0;int errors=0;
                Desktop.CountData(SafeStore.Data,(kind,n)=>{if(kind=="快照与备份")bytes+=n;},CancellationToken.None,ref errors);
                Check(bytes==123 && errors==0,"backup category");
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                const string previous="False|False|True|False|120|10|30";
                SafeStore.Write("display-v3.txt",previous);
                var main=new Desktop();
                main.win.WindowStartupLocation=WindowStartupLocation.Manual;main.win.Top=main.win.Left=-20000;
                main.win.ShowInTaskbar=false;main.win.Opacity=0;main.win.ShowActivated=false;
                main.EnableDashboardMonitoring();main.win.Show();main.win.UpdateLayout();
                Check(main.Get<FrameworkElement>("SimpleTools").IsVisible && !main.Get<FrameworkElement>("ProTools").IsVisible,"compact");
                Check(DisplaySettings.Load().Compact && DisplaySettings.Load().Zoom==120,"old preferences");
                Click(main,"ModeSwitch");main.win.UpdateLayout();
                Check(main.Get<FrameworkElement>("ProTools").IsVisible,"tools");
                Click(main,"ModeSwitch");main.win.UpdateLayout();
                Check(main.Get<FrameworkElement>("SimpleTools").IsVisible && SafeStore.Read("display-v3.txt")==previous,"catalog preserves preferences");
                Click(main,"ModeSwitch");main.win.UpdateLayout();
                foreach(string id in new[]{"Appearance","Inbox","Growth","DiskTrend","Slim","MaintenanceHubBtn","UpdateTools"})
                {
                    string group=id=="Growth"?"文件":id=="Slim"?"清理":id=="MaintenanceHubBtn"?"系统":id=="UpdateTools"?"更新":null;
                    if(group!=null){
                        var option=main.Get<WrapPanel>("ToolGroups").Children.OfType<Button>().Single(x=>(string)x.Content==group);
                        option.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,option));main.win.UpdateLayout();
                    }
                    bool opened=false;
                    main.win.Dispatcher.BeginInvoke(new Action(delegate{
                        var dlg=main.win.OwnedWindows.Cast<Window>().FirstOrDefault(w=>w.IsVisible);
                        if(dlg!=null){opened=true;dlg.DialogResult=false;}
                    }),DispatcherPriority.ApplicationIdle);
                    Click(main,id);Check(opened,"missing dialog "+id);
                }
                main.win.Close();app.Shutdown();
                Console.WriteLine("Dashboard checks passed: "+count);return 0;
            }
            catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}
