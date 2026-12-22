using System;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace QingJian
{
    internal static class ExitTests
    {
        [STAThread] static int Main()
        {
            SafeStore.TestRoot=Directory.CreateDirectory(Path.GetFullPath("exit-"+Guid.NewGuid().ToString("N"))).FullName;
            try
            {
                SafeStore.Write("runtime-31.txt","2");
                new DisplaySettings{Alerts=false,Tray=false}.Save();
                var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
                var desktop=new Desktop();
                var win=desktop.win;
                win.Opacity=0;win.ShowInTaskbar=false;win.ShowActivated=false;
                win.WindowStartupLocation=WindowStartupLocation.Manual;win.Left=win.Top=-16000;
                desktop.EnableDashboardMonitoring();
                bool active=false;
                win.Loaded+=delegate{win.Dispatcher.BeginInvoke(new Action(delegate{
                    active=desktop.MonitorActive;
                    win.Close();
                }),DispatcherPriority.ApplicationIdle);};
                int result=app.Run(win);
                if(result!=0 || !active || desktop.MonitorActive || win.IsVisible || !win.Dispatcher.HasShutdownStarted)
                    throw new Exception("window close left monitoring or UI active");
                Console.WriteLine("Main window exited; opted-in timer stopped, dispatcher stopped.");return 0;
            }
            catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}
