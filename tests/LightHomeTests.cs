using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

namespace QingJian
{
    internal static class LightHomeTests
    {
        static int count;
        static void Check(bool value,string label){if(!value)throw new Exception(label);count++;}
        static void Pump(){Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate{}));}
        static void Flags()
        {
            Check(Desktop.LightAllowed(0,false),"normal launch");
            Check(!Desktop.LightAllowed(1,false) && !Desktop.LightAllowed(0,true),"special launch and accessibility");
            SafeStore.Write("runtime-31.txt","2");Check(!Desktop.LightAllowed(0,false),"active notifications");
            SafeStore.Write("runtime-31.txt","0");
            SafeStore.Write("display-v3.txt","True|True|True|True|100|10|30");
            Check(!Desktop.LightAllowed(0,false),"tray");
            SafeStore.Write("display-v3.txt","True|False|True|True|100|10|30");
            SafeStore.Write("home-31.txt","Apps|Downloads");Check(!Desktop.LightAllowed(0,false),"custom shelf");
            SafeStore.Write("home-31.txt","");SafeStore.Write("render-342.txt","system");
            Check(!Desktop.LightAllowed(0,false),"system rendering");
            SafeStore.Write("render-342.txt","software");SafeStore.Write("light-home-343.txt","off");
            Check(!Desktop.LightAllowed(0,false),"opt out");
            SafeStore.Write("light-home-343.txt","on");
            SafeLaunch.Enabled=true;Check(!Desktop.LightAllowed(0,false),"safe mode");SafeLaunch.Enabled=false;
            Check(Desktop.LightAllowed(0,false),"manual launch");
        }
        static LightHome Open(Application app,Func<CancellationToken,Task<ReleaseFeed>> channel=null)
        {
            var f=new LightHome(app);
            if(channel!=null)f.CheckChannel=channel;
            f.StartPosition=Forms.FormStartPosition.Manual;f.Location=new System.Drawing.Point(-16500,-16500);
            f.WindowState=Forms.FormWindowState.Normal;f.ShowInTaskbar=false;
            f.Show();f.Update();Pump();return f;
        }
        static void Pending(Application app,bool transfer)
        {
            int calls=0;
            var data=new TaskCompletionSource<ReleaseFeed>();
            using(var seen=new ManualResetEventSlim())
            using(var stopped=new ManualResetEventSlim())
            using(var f=Open(app,token=>{
                Interlocked.Increment(ref calls);
                token.Register(delegate{stopped.Set();data.TrySetCanceled();});
                seen.Set();return data.Task;
            })){
                Check(seen.Wait(3000) && f.Feed!=null,"start update after paint");
                if(transfer){
                    ((Forms.Button)f.Controls["CleanHome"]).PerformClick();Pump();
                    Check(f.Full.Get<FrameworkElement>("Home").IsVisible,"quick action opened");
                    Check(!stopped.IsSet && SafeStore.Read("recent-tools-33.txt").StartsWith("CleanHome"),"handoff and history");
                    f.Full.win.Close();
                }else f.Close();
                Pump();
                Check(stopped.IsSet && calls==1,"one request cancelled on close");
            }
        }
        [STAThread] static int Main()
        {
            SafeStore.TestRoot=Directory.CreateDirectory(Path.GetFullPath("light-"+Guid.NewGuid().ToString("N"))).FullName;
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            try{
                Flags();
                SafeStore.Write(DisplaySettings.ToolsFile,"off"); // Opt out of the native tools page.
                StartupTiming.Start();
                SafeStore.Write("check-31.txt",new CheckReport{Missing=0,Free=42,Memory=25,Events=1,PowerEvents=1}.SaveText());
                using(var form=Open(app))
                {
                    Check(form.Controls["ScoreDetails"].AccessibleName.Contains("95"),"score");
                    Check(form.Controls["CheckReason"].Text.Contains("非正常关机"),"cause");
                    Check(form.Feed==null && form.Full==null && app.Windows.Count==0,"manual no update or full shell");
                    long? first=StartupTiming.Elapsed;
                    Check(first.HasValue,"native first paint");
                    foreach(string id in new[]{"CleanHome","Disks","DriveUpdates","Snapshots","Health","About","ModeSwitch"})
                        Check(form.Controls[id].Visible && form.Controls[id].Enabled,id);
                    ((Forms.Button)form.Controls["ModeSwitch"]).PerformClick();
                    Pump();
                    var d=form.Full;
                    Check(d!=null && d.Get<FrameworkElement>("ProTools").IsVisible && !form.Visible,"transfer");
                    Check(first==StartupTiming.Elapsed,"first timing preserved");
                    d.win.Close();Pump();
                }
                SafeStore.Write("runtime-31.txt","1");
                SafeStore.Write("startup-update.txt","off");
                SafeStore.Write("check-31.txt","");
                using(var f=Open(app,token=>{throw new Exception("disabled");})){
                    Check(f.Feed==null && f.Controls["CheckReason"].Text=="准备好检查电脑","opt out and empty state");
                    f.Close();Pump();
                }
                SafeStore.Write("startup-update.txt","on");
                Pending(app,true);Pending(app,false);
                Console.WriteLine("Light home passed "+count);return 0;
            }catch(Exception ex){Console.WriteLine(ex);return 1;}
            finally{if(!app.Dispatcher.HasShutdownStarted)app.Shutdown();}
        }
    }
}
