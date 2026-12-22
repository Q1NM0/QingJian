using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

namespace QingJian
{
    internal sealed partial class Desktop
    {
        internal void ReturnGuards()
        {
            Action<bool,string> check=ReturnHomeTests.Check;
            check(CanReturn(),"quiet and eligible");
            check(returnDelay.IsEnabled && returnDelay.Interval.TotalSeconds==4,"single delay");
            busy=true;check(!CanReturn(),"scan");busy=false;
            driverWorking=true;check(!CanReturn(),"driver");driverWorking=false;
            restartNeeded=true;check(!CanReturn(),"pending reboot");restartNeeded=false;
            driverHistory.Add("test");check(!CanReturn(),"driver diagnostics");driverHistory.Clear();
            recentKeys.Add(new RegistryGuard.Undo());check(!CanReturn(),"undo in memory");recentKeys.Clear();
            opt.MinAgeDays=30;check(!CanReturn(),"temporary age");opt.MinAgeDays=7;
            opt.Junk=false;check(!CanReturn(),"temporary categories");opt.Junk=true;
            preferred=new string[0];check(!CanReturn(),"selected drives");preferred=null;
            startupRequest=new TaskCompletionSource<ReleaseFeed>().Task;
            check(!CanReturn(),"startup offer");startupRequest=null;
            returningTasks++;check(!CanReturn(),"cancellation draining");returningTasks--;
            sampling=true;check(!CanReturn(),"disk sample");sampling=false;
            var sheet=new Sheet(this,"Test",400);
            check(!CanReturn(),"owned dialog");sheet.Dialog.Close();
            SafeStore.Write(DisplaySettings.ReturnFile,"off");check(!CanReturn(),"opt out");
            SafeStore.Write(DisplaySettings.ReturnFile,"on");check(CanReturn(),"opt back in");
            SetToolsPage(true);
            check(!returnDelay.IsEnabled && !CanReturn(),"quick reopen cancels timer");
            SetToolsPage(false);
            check(CanReturn() && returnDelay.IsEnabled,"new delay");
        }
        internal void SimulateReturn()
        {
            TryReturn(null,EventArgs.Empty);
        }
        internal bool WaitingForHome { get{return pendingHome!=null;} }
    }

    internal static class ReturnHomeTests
    {
        const string Root="QINGJIAN_RETURN_TEST_ROOT";
        static int count;
        internal static void Check(bool ok,string text){if(!ok)throw new Exception(text);count++;}
        static string PathAt(string file){return Path.Combine(SafeStore.TestRoot,file);}
        static void Place(LightHome form)
        {
            form.ShowInTaskbar=false;form.WindowState=Forms.FormWindowState.Normal;
            form.StartPosition=Forms.FormStartPosition.Manual;form.Top=form.Left=-16000;
        }
        static void Pump()
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate{}));
        }
        static void Until(Func<bool> done)
        {
            var time=Stopwatch.StartNew();
            while(!done() && time.ElapsedMilliseconds<8000){Thread.Sleep(15);Pump();}
            Check(done(),"handoff timeout");
        }
        static void Toggle(Desktop d)
        {
            var button=d.Get<Button>("ModeSwitch");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));Pump();
        }
        static Desktop Open(Application app)
        {
            // SimulateReturn bypasses the normal four-second delay. Wait for the same
            // first-frame event that arms the real timer before simulating a handoff.
            bool rendered=false;
            var d=new Desktop();
            var w=d.win;
            w.WindowStartupLocation=WindowStartupLocation.Manual;
            w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowState=WindowState.Normal;
            w.Left=w.Top=-16000;
            app.MainWindow=w;
            d.FromHome("ModeSwitch",null,null,null);
            w.ContentRendered+=delegate{rendered=true;};
            w.Show();Until(()=>rendered);
            Check(!d.CanReturn() && d.Get<FrameworkElement>("ProTools").IsVisible,"tools visible");
            Toggle(d);
            return d;
        }
        static void Child(Application app,string[] args)
        {
            HomeReturn.Prepare=delegate(LightHome form){
                Place(form);
                if(File.Exists(PathAt("reject")))throw new IOException("simulated preparation failure");
                form.Shown+=delegate{
                    Check(form.Feed==null && form.Visible && form.Full==null,"single update check");
                    Check(form.Controls["ScoreDetails"].AccessibleName.Contains("95"),"score");
                    Check(StartupTiming.Elapsed==123,"session timing");
                    ((Forms.Button)form.Controls["ModeSwitch"]).PerformClick();
                    Check(form.Full.toolGroup==2 && !form.Visible,"restored tool group");
                    form.Full.win.Close();
                    File.WriteAllText(PathAt("committed"),"ok");
                    app.Shutdown();
                };
            };
            try{HomeReturn.Resume(app,args);}
            catch(IOException){if(!File.Exists(PathAt("reject")))throw;}
            catch(WaitHandleCannotBeOpenedException){if(!File.Exists(PathAt("abort")))throw;}
            File.WriteAllText(PathAt("child-exit"),"ok");
        }
        [STAThread] static int Main(string[] args)
        {
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            try
            {
                bool child=args.Length>0 && args[0]==HomeReturn.Switch;
                if(child)
                {
                    string dir=Environment.GetEnvironmentVariable(Root);
                    if(dir==null || !Path.GetFileName(dir).StartsWith("return-test-") ||
                        Path.GetDirectoryName(dir)!=Path.GetDirectoryName(typeof(Desktop).Assembly.Location))return 3;
                    SafeStore.TestRoot=dir;
                }
                else
                {
                    SafeStore.TestRoot=Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(typeof(Desktop).Assembly.Location),
                        "return-test-"+Guid.NewGuid().ToString("N"))).FullName;
                    Environment.SetEnvironmentVariable(Root,SafeStore.TestRoot);
                    SafeStore.Write(DisplaySettings.ToolsFile,"off"); // Exercise full-window handoff.
                    SafeStore.Write("runtime-31.txt","0");
                    SafeStore.Write("check-31.txt",new CheckReport{Missing=0,Free=42,Memory=25,Events=1,PowerEvents=1}.SaveText());
                }
                StartupTiming.Start();DataLocation.Initialize();HomeReturn.Sandbox=true;
                if(child){Child(app,args);return 0;}
                Check(!HomeReturn.Valid(new[]{HomeReturn.Switch,"bad","0","0","-"}),"nonce");
                Check(!HomeReturn.Valid(new[]{HomeReturn.Switch,Guid.NewGuid().ToString("N"),"9","0","-"}),"group");
                Check(DisplaySettings.ReturnEnabled,"default");
                var d=Open(app);d.ReturnGuards();
                File.WriteAllText(PathAt("abort"),"");
                d.SimulateReturn();Check(d.WaitingForHome,"preparing");
                Toggle(d);Until(()=>!d.WaitingForHome && File.Exists(PathAt("child-exit")));
                Check(!File.Exists(PathAt("committed")) && d.win.IsVisible,"navigation cancels handoff");
                d.win.Close();Pump();
                File.Delete(PathAt("child-exit"));
                d=Open(app);
                d.SimulateReturn();d.win.Close();
                Until(()=>File.Exists(PathAt("child-exit")));
                Check(!File.Exists(PathAt("committed")),"ordinary close does not restart");
                File.Delete(PathAt("abort"));File.Delete(PathAt("child-exit"));
                File.WriteAllText(PathAt("reject"),"");
                d=Open(app);d.SimulateReturn();
                Until(()=>!d.WaitingForHome && File.Exists(PathAt("child-exit")));
                Check(d.win.IsVisible && !d.CanReturn() && !File.Exists(PathAt("committed")),"failure keeps old window");
                d.win.Close();Pump();
                File.Delete(PathAt("reject"));File.Delete(PathAt("child-exit"));
                d=Open(app);d.RestoreToolGroup(2);StartupTiming.Resume(123);
                SafeStore.Write("runtime-31.txt","1");
                d.SimulateReturn();
                Until(()=>File.Exists(PathAt("child-exit")));
                Check(!d.win.IsVisible && File.Exists(PathAt("committed")),"successful handoff");
                Console.WriteLine("Return home passed "+count);return 0;
            }
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
            finally{if(!app.Dispatcher.HasShutdownStarted)app.Shutdown();}
        }
    }
}
