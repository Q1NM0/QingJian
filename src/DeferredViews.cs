using System;
using System.Windows;
using System.Windows.Controls;
namespace QingJian
{
    internal sealed partial class Desktop
    {
        // The build emits the list of names from the same XAML it compiles.
        // Templates have their own name scopes. Expose each view only on first access.
        object ResolveControl(string id)
        {
            var found=win.FindName(id);
            if(found!=null)return found;
            foreach(string[] names in pageNames)
            {
                if(Array.IndexOf(names,id)<0)continue;
                string key=names[0];
                var view=(FrameworkElement)((DataTemplate)win.Resources["Deferred"+key]).LoadContent();
                view.Visibility=Visibility.Collapsed;
                foreach(string name in names)
                {
                    var part=view.FindName(name);
                    if(part==null)throw new InvalidOperationException("未找到界面元素 "+name);
                    win.RegisterName(name,part);
                }
                if(key=="Progress")Panel.SetZIndex(view,10);
                var container=key=="ProTools"?Get<ScrollViewer>("Overview").Content:win.Content;
                ((Grid)container).Children.Add(view);
                switch(key)
                {
                    case "Home": InitScanHome();Motion("Home");break;
                    case "HealthPage": InitHealthPage();Motion("HealthPage");break;
                    case "ProTools": InitToolsView();Motion("ProTools");break;
                    case "Results": InitResultActions();InitResultOverview();Motion("ResultOverview");Motion("ResultDetails");break;
                    case "DriverPage": InitDrivers();Motion("DriverPage");break;
                    case "Progress":
                        ActionOf("Stop",delegate{
                            if(cancel!=null)cancel.Cancel();
                            Btn("Stop").IsEnabled=false;Btn("Stop").Content="正在停止…";
                        });
                        break;
                }
                return win.FindName(id);
            }
            return null;
        }
        bool OnScreen(string key)
        {
            var e=win.FindName(key) as UIElement;
            return e!=null && e.Visibility==Visibility.Visible;
        }
        void EnableScanPages(bool value)
        {
            foreach(string key in new[]{"Home","Results"})
            {
                var page=win.FindName(key) as UIElement;
                if(page!=null)page.IsEnabled=value;
            }
        }
    }
}
