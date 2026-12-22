using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace QingJian
{
    internal static class AppReviewTests
    {
        static int count;
        static void Check(bool ok,string why){if(!ok)throw new Exception(why);count++;}
        static IEnumerable<T> Find<T>(DependencyObject top) where T:DependencyObject
        {
            if(top is T)yield return (T)top;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(top);i++)
                foreach(var item in Find<T>(VisualTreeHelper.GetChild(top,i)))yield return item;
        }
        static void Visit(Desktop desktop,Action show,Func<Window,bool> step)
        {
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(45)};
            Exception error=null;
            int ticks=0;
            timer.Tick+=delegate{
                var page=desktop.win.OwnedWindows.Cast<Window>().FirstOrDefault();
                if(page==null)return;
                try
                {
                    if(ticks++>90)throw new TimeoutException(page.Title);
                    if(!step(page))return;
                }
                catch(Exception e){error=e;}
                timer.Stop();page.DialogResult=false;
            };
            timer.Start();show();Check(!timer.IsEnabled,"page absent");timer.Stop();
            if(error!=null)throw error;
        }
        static Button Control(Window page,string name){return Find<Button>(page).Single(b=>name.Equals(b.Content));}
        static void Hit(Window page,string name)
        {
            var b=Control(page,name);Check(b.IsEnabled,name);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
        }
        static MoveApplication Package(string drive)
        {
            return new MoveApplication{Name="TestApp",Packaged=true,Id="Folder.TestApp_1234567890123",Location=drive+@"\WindowsApps\TestApp"};
        }
        [STAThread]
        static int Main()
        {
            var root=Directory.CreateDirectory(Path.GetFullPath("apps-"+Guid.NewGuid().ToString("N").Substring(0,8))).FullName;
            SafeStore.TestRoot=Directory.CreateDirectory(Path.Combine(root,"store")).FullName;
            var local=Directory.CreateDirectory(Path.Combine(root,"profile")).FullName;
            var program=Directory.CreateDirectory(Path.Combine(root,"programs")).FullName;
            var app=new DesktopApp{Name="TestApp",Version="1",Publisher="Test Labs",
                Location=Directory.CreateDirectory(Path.Combine(program,"TestApp")).FullName,
                Key=new LeftoverScanner.Branch(false,false,false).Prefix+"TestApp"};
            string personal=Path.Combine(local,"TestApp.ini");
            File.WriteAllText(personal,"untouched");
            Directory.CreateDirectory(Path.Combine(local,"Test Labs","TestApp"));
            Directory.CreateDirectory(Path.Combine(local,"TestApp-unrelated"));
            var installed=new AppSnapshot();
            installed.Entries.Add(app);
            Func<DesktopApp,CancellationToken,RemnantReport> inspect=(a,t)=>RemnantReport.Inspect(a,installed,new[]{local},new[]{program},t);
            Check(!RemnantReport.SearchName("../bad") && !RemnantReport.SearchName("NUL") && RemnantReport.SearchName("腾讯"),"component validation");
            UninstallTrace.Remember(app);UninstallTrace.Remember(app);
            Check(UninstallTrace.Load().Single().App.Location==app.Location,"dedup and persist");
            var report=inspect(UninstallTrace.Load().Single().App,CancellationToken.None);
            Check(report.Items.Count==3 && report.Items.First().Match=="原安装位置" && report.Status.Contains("仍在"),"retained and profile entries");
            Check(report.Items.All(v=>!v.PathName.EndsWith("-unrelated")),"no partial match");
            installed.Entries.Clear();
            Check(inspect(app,CancellationToken.None).Status.Contains("未见"),"previously removed");
            bool stopped=false;
            try{inspect(app,new CancellationToken(true));}catch(OperationCanceledException){stopped=true;}
            Check(stopped,"cancellation");
            var before=Package("C:");
            var after=Package("D:");
            Check(before.Settings=="ms-settings:appsfeatures-app?Folder.TestApp_1234567890123","package URI");
            Check(before.Compare(after,@"D:\").Contains("变更到目标") && before.Compare(after,@"E:\").Contains("其他磁盘"),"destination comparison");
            Check(before.Compare(before,@"D:\").Contains("未变化") && before.Compare(null,@"D:\").Contains("未找到"),"unverified comparison");
            after.Id+="&bad";Check(after.Settings=="ms-settings:appsfeatures","URI injection");
            var metadata=Type.GetType("Windows.Management.Deployment.PackageManager, Windows.Management.Deployment, ContentType=WindowsRuntime",false);
            if(metadata!=null)Check(metadata.GetMethod("FindPackagesForUser",new[]{typeof(string)})!=null,"WinRT metadata");
            var ui=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            var desktop=new Desktop();
            desktop.win.ShowInTaskbar=false;desktop.win.Opacity=0;desktop.win.WindowStartupLocation=WindowStartupLocation.Manual;
            desktop.win.Top=desktop.win.Left=-16000;desktop.win.Show();desktop.win.UpdateLayout();
            int reads=0;var actions=new List<string>();
            Func<CancellationToken,MoveCatalog> reader=t=>{
                var c=new MoveCatalog{Drives=new[]{@"C:\",@"D:\"}.Select(v=>new KeyValuePair<string,string>(v,v)).ToArray()};
                c.Items.Add(Package(reads++==0?"C:":"D:"));
                return c;
            };
            Visit(desktop,()=>desktop.ShowAppMove(reader,actions.Add),page=>{
                if(!Control(page,"应用选项").IsEnabled)return false;
                if(actions.Count==0)
                {
                    Hit(page,"应用选项");Hit(page,"去系统移动  ↗");Hit(page,"复查位置");
                    return false;
                }
                Check(actions.SequenceEqual(new[]{before.Settings,"ms-settings:appsfeatures"}),"settings handoff");
                Check(Find<TextBlock>(page).Any(b=>b.Text.Contains("已变更到目标磁盘")),"UI verified move");
                return true;
            });
            bool clicked=false;
            Visit(desktop,()=>desktop.ShowRemnants((a,t)=>{
                var view=inspect(a,t);
                new AppLinks(a,view,new[]{program},t).Start("服务","TestService",Path.Combine(a.Location,"editor.exe"));
                return view;
            }),page=>{
                if(!clicked){Hit(page,"复查残留");clicked=true;return false;}
                if(!Control(page,"加入保护").IsEnabled)return false;
                var list=Find<ListBox>(page).First(v=>!(v is ListView));
                list.SelectedItem=list.Items.Cast<AppRemnant>().Single(v=>v.ReadOnly);
                Check(!Control(page,"加入保护").IsEnabled && !Control(page,"定位").IsEnabled,"cross-references are read-only");
                Check(Find<TextBox>(page).Any(b=>b.Text.Contains("服务") && b.Text.Contains("目录匹配")),"match evidence");
                list.SelectedItem=list.Items.Cast<AppRemnant>().Single(v=>v.PathName==personal);
                Hit(page,"加入保护");
                Check(SafeStore.IsProtected(personal) && list.Items.Count==3,"protected");
                Hit(page,"移除跟踪记录");
                Check(UninstallTrace.Load().Count==0 && SafeStore.IsProtected(personal),"forget without unprotect");
                return true;
            });
            Check(inspect(app,CancellationToken.None).Items.Count==2 && File.ReadAllText(personal)=="untouched","no modifications");
            desktop.win.Close();ui.Shutdown();
            Console.WriteLine("Application review passed "+count+"  WinRT metadata "+(metadata!=null));
            return 0;
        }
    }
}
