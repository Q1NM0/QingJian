using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace QingJian
{
    internal static class PathUiTests
    {
        static void Check(bool ok,string label){if(!ok)throw new Exception(label);}
        static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
        {
            if(root is T)yield return (T)root;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
        }
        static void Click(Button b){Check(b.IsEnabled,"disabled");b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));}
        static void Capture(Window w,string path)
        {
            w.UpdateLayout();
            var root=(FrameworkElement)w.Content;
            var bmp=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth),(int)Math.Ceiling(root.ActualHeight),96,96,PixelFormats.Pbgra32);
            bmp.Render(root);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
            using(var f=File.Create(path))png.Save(f);
        }
        static void Classification()
        {
            string folder=@"D:\tools\QingJian",id="QingJian.15a18e90-9bbd-490e-8f85-d3e6568bdd4b";
            string exe=Path.Combine(folder,"轻检.exe"),cmd="\""+Path.Combine(folder,"卸载轻检.exe")+"\" --uninstall";
            Check(ProgramUpdate.Identify(exe,true,id,folder,cmd)==ProgramUpdate.PackageType.Installed,"custom install");
            Check(ProgramUpdate.Identify(exe,true,id,null,null)==ProgramUpdate.PackageType.NeedsRepair,"orphan receipt");
            Check(ProgramUpdate.Identify(exe,true,"other",folder,cmd)==ProgramUpdate.PackageType.NeedsRepair,"wrong owner");
            Check(ProgramUpdate.Identify(exe,false,id,folder,cmd)==ProgramUpdate.PackageType.NeedsRepair,"missing receipt");
            Check(ProgramUpdate.Identify(exe,true,id,folder,"other")==ProgramUpdate.PackageType.NeedsRepair,"invalid command");
            Check(ProgramUpdate.Identify(@"C:\other\轻检.exe",false,id,folder,cmd)==ProgramUpdate.PackageType.Portable,"other portable copy");
        }
        [STAThread] public static int Main()
        {
            try
            {
                Classification();
                var root=Directory.CreateDirectory(Path.GetFullPath("ui-path-"+Guid.NewGuid().ToString("N").Substring(0,8))).FullName;
                var dest=Path.Combine(root,"自定义 目录");
                SafeStore.TestRoot=Path.Combine(root,"original");DataLocation.Initialize();
                SafeStore.Write("health.log","history");
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                var d=new Desktop();
                // A second instance may have updated these after this window opened.
                SafeStore.Write("favorites-33.txt","Disks");
                SafeStore.Write("recent-tools-33.txt","CleanHome");
                d.win.WindowStartupLocation=WindowStartupLocation.Manual; d.win.Left=-14000;d.win.Top=-14000;
                d.win.ShowInTaskbar=false;d.win.Opacity=0;d.win.Show();d.win.UpdateLayout();
                var tick=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
                var deadline=DateTime.UtcNow.AddSeconds(12);
                int phase=0;
                Exception failure=null;
                tick.Tick+=delegate{
                    var w=d.win.OwnedWindows.OfType<Window>().FirstOrDefault(x=>x.IsVisible);
                    if(w==null)return;
                    try
                    {
                        Check(DateTime.UtcNow<deadline,"migration timeout");
                        if(phase==0)
                        {
                            Check(w.Title.Contains("设置与更新"),"settings");
                            Capture(w,Path.Combine(root,"settings.png"));
                            var block=Find<TextBlock>(w).Single(t=>t.Text=="数据存储位置");
                            var row=(DockPanel)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(block));
                            phase=1;Click(Find<Button>(row).Single());return;
                        }
                        Check(w.Title.Contains("数据存储位置"),"location page");
                        var target=Find<TextBox>(w).Single(t=>t.Name=="DataTarget");
                        var apply=Find<Button>(w).Single(b=>Object.Equals(b.Content,"迁移并切换"));
                        if(phase==1)
                        {
                            Check(target.Text==SafeStore.TestRoot && !apply.IsEnabled,"current path");
                            target.Text=dest;phase=2;Click(apply);return;
                        }
                        if(!target.IsEnabled)return;
                        Capture(w,Path.Combine(root,"path.png"));
                        Check(SafeStore.Data==dest && !apply.IsEnabled && SafeStore.Read("health.log")=="history","migrated");
                        Check(File.Exists(Path.Combine(SafeStore.TestRoot,"health.log")),"original retained");
                        phase=3;tick.Stop();w.DialogResult=false;
                    }
                    catch(Exception ex){failure=ex;tick.Stop();w.DialogResult=false;}
                };
                tick.Start();Click((Button)d.win.FindName("About"));
                if(failure!=null)throw failure;
                Check(phase==3,"did not finish");
                Click(d.Get<Button>("ModeSwitch"));
                foreach(var pair in new[]{new[]{"收藏","Disks"},new[]{"最近使用","CleanHome"}})
                {
                    Click(d.Get<WrapPanel>("ToolGroups").Children.OfType<Button>().Single(b=>Object.Equals(b.Content,pair[0])));
                    d.win.UpdateLayout();
                    Check(d.Get<Button>(pair[1]).IsVisible,"reload "+pair[0]+" from target folder");
                }
                d.win.Close();app.Shutdown();
                Console.WriteLine("Custom install classification and WPF data migration passed: "+root);return 0;
            }
            catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}
