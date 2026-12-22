using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace QingJian
{
    // Only a window opened by LightHome can enter this path. Never restart on ordinary exit.
    internal sealed partial class Desktop
    {
        DispatcherTimer returnDelay;
        int activity,returningTasks;
        bool keepSession,changingHome;
        HomeReturn pendingHome;

        internal void RestoreToolGroup(int index)
        {
            if(index>=0 && index<groups.Length)toolGroup=index;
        }
        void EnableHomeReturn()
        {
            if(SafeStore.TestRoot!=null && !HomeReturn.Testing)return;
            returnDelay=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(4)};
            returnDelay.Tick+=TryReturn;
            Get<FrameworkElement>("FocusPanel").IsVisibleChanged+=delegate{PlanReturn();};
            win.ContentRendered+=delegate{PlanReturn();};
            win.Activated+=delegate{PlanReturn();};
            win.Deactivated+=delegate{
                if(!changingHome && pendingHome!=null && pendingHome.Revealed)keepSession=true;
                PlanReturn();
            };
            win.PreviewMouseDown+=delegate{PlanReturn();};
            win.PreviewKeyDown+=delegate{PlanReturn();};
            win.LocationChanged+=delegate{PlanReturn();};
            win.SizeChanged+=delegate{PlanReturn();};
            win.StateChanged+=delegate{PlanReturn();};
            win.Closed+=delegate{
                returnDelay.Stop();returnDelay=null;
                if(pendingHome!=null && !changingHome)pendingHome.Cancel();
            };
        }
        void PlanReturn()
        {
            if(returnDelay==null)return;
            activity++;
            returnDelay.Stop();
            if(pendingHome!=null && !changingHome)pendingHome.Cancel();
            if(!keepSession && !changingHome && !toolsOpen && CanRefresh &&
                (win.IsActive || HomeReturn.Testing) && Get<FrameworkElement>("FocusPanel").IsVisible)
                returnDelay.Start();
        }

        // Undo snapshots, scan restrictions and driver history belong to this session only.
        internal bool CanReturn()
        {
            if(returnDelay==null || keepSession || toolsOpen || busy || batch || closeAfterCheck ||
                checkingFiles || driverWorking || driverInstalling || reviewOnly || checking || sampling ||
                activeMode==2 || display.Tray || notification!=null || notices.Count!=0 || restartNeeded || driverHistory.Count!=0 ||
                returningTasks!=0 || ctx!=null || activeHealth!=null || startupRequest!=null || startupCancel!=null ||
                (initialSample!=null && !initialSample.IsCompleted) || recentKeys.Count!=0 || preferred!=null ||
                !opt.Junk || !opt.EmptyKey || !opt.Leftover || opt.FullMatch || opt.DeepRegistry ||
                !opt.Duplicates || opt.MinAgeDays!=7)return false;
            if(!win.IsLoaded || !CanRefresh || !win.IsEnabled || win.Dispatcher.HasShutdownStarted ||
                !Get<FrameworkElement>("FocusPanel").IsVisible || win.OwnedWindows.Count!=0 ||
                ComponentDispatcher.IsThreadModal || (!HomeReturn.Testing &&
                (!win.IsActive || LightHome.GetForegroundWindow()!=new WindowInteropHelper(win).Handle ||
                Mouse.Captured!=null || Mouse.LeftButton==MouseButtonState.Pressed ||
                Mouse.RightButton==MouseButtonState.Pressed)))return false;
            return DisplaySettings.ReturnEnabled && LightHome.Eligible();
        }
        async void TryReturn(object sender,EventArgs args)
        {
            if(returnDelay==null)return;
            returnDelay.Stop();
            try
            {
                if(pendingHome!=null || !CanReturn())return;
                var box=WindowPlacement.Capture(win,win.WindowState==WindowState.Maximized);
                if(box==null && !HomeReturn.Testing)return;
                int revision=activity;
                using(var transfer=new HomeReturn())
                {
                    pendingHome=transfer;
                    try
                    {
                        using(var next=transfer.Start(box,toolGroup))
                        {
                            // Check again both before revealing the new window and after its first paint.
                            for(int i=0;i<2;i++)
                            {
                                bool ready=await transfer.WaitReady();
                                if(revision!=activity || !CanReturn())return;
                                if(!ready || next.HasExited){keepSession=true;return;}
                                if(i==0)transfer.Show();
                            }
                            changingHome=true;
                            win.Closed+=transfer.Commit;
                            try{win.Close();}
                            finally{win.Closed-=transfer.Commit;changingHome=false;}
                        }
                    }
                    finally{pendingHome=null;}
                }
            }
            catch{keepSession=true;}
        }
    }

    // Two-phase, one-use handshake. No exported state file, command from the network or resident helper.
    internal sealed class HomeReturn : IDisposable
    {
        internal const string Switch="--resume-home";
        internal static bool Sandbox=false;
        internal static Action<LightHome> Prepare=null;
        internal static bool Testing {get{return Sandbox && SafeStore.TestRoot!=null;}}
        const string Prefix=@"Local\QingJian.Resume.";
        const int TimeoutMs=5000;
        readonly string key=Guid.NewGuid().ToString("N");
        readonly EventWaitHandle ready,advance,cancel;
        bool committed;
        public HomeReturn()
        {
            ready=Create("ready");advance=Create("advance");cancel=Create("cancel");
        }
        EventWaitHandle Create(string part)
        {
            bool created;
            var evt=new EventWaitHandle(false,part=="cancel"?EventResetMode.ManualReset:EventResetMode.AutoReset,
                Prefix+key+part,out created);
            if(created)return evt;
            evt.Dispose();throw new IOException();
        }
        internal Process Start(string box,int group)
        {
            var assembly=Assembly.GetExecutingAssembly();
            string path=assembly.Location;
            using(File.OpenRead(path))
            {
                if((SafeStore.TestRoot!=null && !Testing) || AssemblyName.GetAssemblyName(path).FullName!=assembly.FullName)
                    throw new IOException();
                string args=String.Join(" ",Switch,key,group.ToString(),(StartupTiming.Elapsed??0).ToString(),box??"-");
                return Process.Start(new ProcessStartInfo(path,args){
                    WorkingDirectory=Path.GetDirectoryName(path),UseShellExecute=false,CreateNoWindow=true});
            }
        }
        internal Task<bool> WaitReady()
        {
            return Task.Run(()=>WaitHandle.WaitAny(new WaitHandle[]{cancel,ready},TimeoutMs)==1);
        }
        internal bool Revealed {get;private set;}
        internal void Show(){Revealed=true;advance.Set();}
        internal void Cancel(){cancel.Set();}
        internal void Commit(object sender,EventArgs args){committed=true;advance.Set();}
        public void Dispose()
        {
            if(!committed)Cancel();
            ready.Dispose();advance.Dispose();cancel.Dispose();
        }
        internal static bool Valid(string[] args)
        {
            Guid token;int group;long elapsed;
            return args.Length==5 && args[0]==Switch && Guid.TryParseExact(args[1],"N",out token) &&
                int.TryParse(args[2],out group) && group>=0 && group<8 &&
                long.TryParse(args[3],out elapsed) && elapsed>=0 &&
                (WindowPlacement.Read(args[4])!=null || (Testing && args[4]=="-"));
        }
        internal static void Resume(Application app,string[] args)
        {
            if(!Valid(args) || !DisplaySettings.ReturnEnabled || !LightHome.Eligible())return;
            string name=Prefix+args[1];
            using(var form=new LightHome(app,true))
            {
                using(var ready=EventWaitHandle.OpenExisting(name+"ready"))
                using(var advance=EventWaitHandle.OpenExisting(name+"advance"))
                using(var cancel=EventWaitHandle.OpenExisting(name+"cancel"))
                {
                    StartupTiming.Resume(long.Parse(args[3]));
                    form.ResumeView(int.Parse(args[2]),args[4]);
                    if(Testing && Prepare!=null)Prepare(form);
                    if(form.Handle==IntPtr.Zero)return;
                    var decision=new WaitHandle[]{cancel,advance};
                    ready.Set();
                    if(WaitHandle.WaitAny(decision,TimeoutMs)!=1)return;
                    form.Show();form.Update();
                    foreach(System.Windows.Forms.Control button in form.Controls)
                        if(button.Visible)button.Update();
                    if(!form.Visible || form.IsDisposed)return;
                    ready.Set();
                    if(WaitHandle.WaitAny(decision,TimeoutMs)!=1)return;
                }
                form.AcceptView();
                app.Run();
            }
        }
    }
}
