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
    internal static class ToolLibraryTests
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

        static void Tab(string name)
        {
            var row=d.Get<WrapPanel>("ToolGroups").Children.OfType<Button>().SingleOrDefault(v=>name==v.Content as string);
            Check(row!=null && row.IsVisible,"missing tab "+name);
            row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,row));Pump();
        }
        static void Star(string name)
        {
            var toggle=d.Get<UniformGrid>("ToolTiles").Children.OfType<Grid>().SelectMany(g=>g.Children.OfType<Button>()).Single(b=>b.Tag as string=="star."+name);
            Check(toggle.IsVisible,"star");
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,toggle));Pump();
        }
        [STAThread] static int Main()
        {
            SafeStore.TestRoot=Directory.CreateDirectory(Path.GetFullPath("catalog-"+Guid.NewGuid().ToString("N"))).FullName;
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            try{
                SafeStore.Write("appearance.txt","dark");
                Open();
                var quick=d.Get<Button>("CleanHome");
                Click("ModeSwitch");
                var card=d.Get<Button>("CleanHome");
                var firstTile=d.Get<UniformGrid>("ToolTiles").Children[0];
                for(int i=0;i<3;i++){
                    Click("ModeSwitch");
                    Check(quick==d.Get<Button>("CleanHome") && quick.IsVisible && !card.IsVisible,"reuse home");
                    Click("ModeSwitch");
                    Check(card==d.Get<Button>("CleanHome") && card.IsVisible && !quick.IsVisible &&
                        firstTile==d.Get<UniformGrid>("ToolTiles").Children[0],"reuse current group");
                }
                Tab("最近使用");Check(d.Get<FrameworkElement>("LibraryEmpty").IsVisible,"initially no history");
                Click("ModeSwitch");Click("CleanHome");Click("OverviewBack");Click("ModeSwitch");
                Check(d.Get<Button>("CleanHome").IsVisible,"history refreshed after home action");
                Tab("收藏");
                Check(d.Get<FrameworkElement>("LibraryEmpty").IsVisible,"empty state");
                Tab("清理");Star("CleanHome");Shot("library-night");
                Tab("文件");Star("Disks");Tab("收藏");
                Check(d.Get<UniformGrid>("ToolTiles").Children.Count==2,"two favorites");
                Click("CleanHome");Click("OverviewBack");Click("ModeSwitch");Tab("最近使用");
                Check(d.Get<Button>("CleanHome").IsVisible,"recent via catalog");Click("CleanHome");Click("OverviewBack");
                Check(d.Get<UniformGrid>("SimpleTools").Children.Count==4,"unaffected home");
                d.win.Close();Open();d.win.Width=856;d.win.Height=610;Pump();
                Click("ModeSwitch");Tab("收藏");
                Check(d.Get<Button>("CleanHome").IsVisible && d.Get<Button>("Disks").IsVisible,"restore");
                Star("Disks");Check(!d.Get<Button>("Disks").IsVisible,"remove favorite");
                Tab("最近使用");Check(d.Get<UniformGrid>("ToolTiles").Children.Count==1,"dedup");
                Click("ClearRecent");Check(d.Get<FrameworkElement>("LibraryEmpty").IsVisible,"clear");
                Tab("收藏");Check(d.Get<Button>("CleanHome").IsVisible,"clear does not touch favorites");
                Click("ThemeBtn");Tab("文件");Shot("library-small");
                Tab("系统");
                bool aligned=false;
                d.win.Dispatcher.BeginInvoke(new Action(delegate{
                    var dlg=d.win.OwnedWindows.OfType<Window>().Single(w=>w.IsVisible);
                    var frame=(DockPanel)((Border)dlg.Content).Child;
                    aligned=frame.Children[0] is DockPanel && frame.Children[1] is WrapPanel &&
                        frame.Children[1].RenderSize.Width<=frame.ActualWidth && dlg.Title.Contains("轻检自检");
                    dlg.DialogResult=false;
                }),DispatcherPriority.ApplicationIdle);
                Click("SelfCheck");Check(aligned,"shared heading and wrapping commands");
                Click("ModeSwitch");
                var page=d.Get<FrameworkElement>("FocusPanel");
                Check(!page.HasAnimatedProperties && page.Opacity==1,"memory saving returns at full contrast");
                d.win.Close();
                SafeStore.Write(DisplaySettings.RenderFile,"system");
                Open();Click("ModeSwitch");Click("ModeSwitch");
                page=d.Get<FrameworkElement>("FocusPanel");
                if(!Economy.LowSpec && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
                    Check(page.HasAnimatedProperties,"page transition");
                System.Threading.Thread.Sleep(200);Pump();Check(page.Opacity==1,"full contrast returns");
                d.win.Close();app.Shutdown();Console.WriteLine("Tool library passed "+n);return 0;
            }catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}
