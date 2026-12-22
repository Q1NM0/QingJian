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
    internal static class ShellTests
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


        [STAThread] static int Main()
        {
            SafeStore.TestRoot=Directory.CreateDirectory(Path.GetFullPath("shell-"+Guid.NewGuid().ToString("N"))).FullName;
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            try{
                SafeStore.Write("appearance.txt","dark");
                SafeStore.Write("home-31.txt","Disks");
                SafeStore.Write("runtime-31.txt","2");
                SafeLaunch.Enabled=true;
                Check(Desktop.ManualMode && SafeStore.Read("appearance.txt")=="","temporary preferences");
                SafeStore.Write("appearance.txt","light");
                Open();
                Check(d.win.WindowStyle==WindowStyle.None && d.Get<FrameworkElement>("SafeFlag").IsVisible,"frameless safe window");
                Check(d.Get<UniformGrid>("SimpleTools").Children.Count==4,"default shelf in safe mode");
                Click("CaptionClose");
                SafeLaunch.Enabled=false;Check(SafeStore.Read("appearance.txt")=="dark" && Desktop.RuntimeMode()==2,"original preferences preserved");
                Open();Check(d.Get<UniformGrid>("SimpleTools").Children.Count==1,"saved home");
                Check(d.win.FindName("HelpFile")==null,"lazy tools");
                Click("ModeSwitch");Check(d.Get<Button>("ToolView").IsVisible,"mode control");
                Click("ToolView");Check(d.Get<FrameworkElement>("StarterTips").IsVisible,"beginner mode");
                Shot("new-tools-starter");Click("ToolView");
                Check(!d.Get<FrameworkElement>("StarterTips").IsVisible,"full mode");
                Check(d.ReorderTile("Slim","CleanHome"),"move within group");
                Check(!d.ReorderTile("Slim","Disks"),"reject cross-group drag");
                Click("ModeSwitch");Shot("new-shell");
                Click("CaptionClose"); Open();Click("ModeSwitch");
                var tile=(Grid)d.Get<UniformGrid>("ToolTiles").Children[0];
                Check(((Button)tile.Children[0]).Name=="Slim","order retained");
                Click("CaptionClose");
                app.Shutdown();Console.WriteLine("Shell checks passed "+n);return 0;
            }catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}
