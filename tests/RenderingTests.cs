using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace QingJian
{
    internal static class RenderingTests
    {
        static int count;
        static void Check(bool value,string message){if(!value)throw new Exception(message);count++;}
        static IEnumerable<T> Tree<T>(DependencyObject node) where T:DependencyObject
        {
            if(node is T)yield return (T)node;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                foreach(var child in Tree<T>(VisualTreeHelper.GetChild(node,i)))yield return child;
        }
        static void Click(Button button){button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));}
        static Desktop Open(RenderMode mode)
        {
            var d=new Desktop();
            Check(RenderOptions.ProcessRenderMode==mode,"render mode before first window "+mode);
            var w=d.win;
            w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=w.Top=-16000;
            w.ShowActivated=false;w.ShowInTaskbar=false;w.Opacity=0;
            w.Show();w.UpdateLayout();
            Click(d.Get<Button>("ModeSwitch"));w.UpdateLayout();
            Check(d.Get<Button>("Appearance").IsVisible,"settings reachable");
            if(mode==RenderMode.SoftwareOnly)
                Check(!d.Get<FrameworkElement>("ProTools").HasAnimatedProperties,"no full panel fade");
            return d;
        }
        static void Change(Desktop d,bool prior,bool save)
        {
            Exception failure=null;bool visited=false;
            d.win.Dispatcher.BeginInvoke(new Action(delegate{
                var w=d.win.OwnedWindows.OfType<Window>().Single(x=>x.IsVisible);
                try{
                    var box=Tree<CheckBox>(w).Single(x=>x.Content.ToString().Contains("省内存绘制"));
                    var light=Tree<CheckBox>(w).Single(x=>x.Content.ToString().StartsWith("轻量首页"));
                    var back=Tree<CheckBox>(w).Single(x=>x.Content.ToString().Contains("释放内存"));
                    var tools=Tree<CheckBox>(w).Single(x=>x.Content.ToString().StartsWith("轻量工具"));
                    Check(tools.IsChecked==prior && tools.IsEnabled,"light tools preference");
                    tools.IsChecked=!prior;
                    Check(back.IsChecked==prior && back.IsEnabled,"return home preference");
                    back.IsChecked=!prior;
                    Check(light.IsChecked==prior && light.IsEnabled,"light home preference");
                    light.IsChecked=!prior;
                    Check(box.IsChecked==prior && box.IsEnabled,"saved render preference");
                    box.IsChecked=!prior;
                    Click(Tree<Button>(w).Single(x=>Object.Equals(x.Content,save?"保存":"取消")));
                    visited=true;
                }catch(Exception ex){failure=ex;}
                finally{if(w.IsVisible)w.DialogResult=false;}
            }),DispatcherPriority.ApplicationIdle);
            Click(d.Get<Button>("Appearance"));
            if(failure!=null)throw failure;
            Check(visited,"dialog closed");
            Check(DisplaySettings.LightEnabled==(save?!prior:prior),"light home save or cancel");
            Check(DisplaySettings.ReturnEnabled==(save?!prior:prior),"release on return save or cancel");
            Check(DisplaySettings.ToolsEnabled==(save?!prior:prior),"tools save or cancel");
        }
        [STAThread] static int Main()
        {
            SafeStore.TestRoot=Directory.CreateDirectory(Path.GetFullPath("render-"+Guid.NewGuid().ToString("N"))).FullName;
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            try{
                var d=Open(RenderMode.SoftwareOnly);
                Change(d,true,false);Change(d,true,true);
                Check(RenderOptions.ProcessRenderMode==RenderMode.SoftwareOnly,"save applies on next launch");
                d.win.Close();
                SafeLaunch.Enabled=true;
                d=Open(RenderMode.SoftwareOnly);d.win.Close();SafeLaunch.Enabled=false;
                d=Open(RenderMode.Default);Change(d,false,true);
                Check(RenderOptions.ProcessRenderMode==RenderMode.Default,"do not replace renderer on a live window");
                d.win.Close();
                d=Open(RenderMode.SoftwareOnly);d.win.Close();
                SafeStore.Write("render-342.txt","invalid");
                Check(PreferenceCheck.Inspect().Any(x=>x.Title=="界面绘制"),"self-check");
                d=Open(RenderMode.SoftwareOnly);d.win.Close();
                Console.WriteLine("Rendering tests passed "+count);return 0;
            }catch(Exception ex){Console.WriteLine(ex);return 1;}
            finally{app.Shutdown();}
        }
    }
}
