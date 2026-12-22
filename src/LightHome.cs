using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Interop;
using App=System.Windows.Application;

namespace QingJian
{
    // One STA and one dispatcher per process. No hidden WPF window on startup.
    internal sealed partial class LightHome : Form
    {
        readonly App app;
        readonly DisplaySettings display=DisplaySettings.Load();
        readonly CheckReport report=Desktop.LastScore();
        internal Desktop Full {get;private set;}
        internal Task<ReleaseFeed> Feed {get;private set;}
        internal Func<CancellationToken,Task<ReleaseFeed>> CheckChannel=Desktop.CheckRelease;
        Task<List<Capacity>> sample;
        CancellationTokenSource cancel;
        bool switching,offer,started;
        bool resumed,preparing;
        Rectangle resumeBounds;
        int lastGroup;
        protected override bool ShowWithoutActivation {get{return preparing || !ShowInTaskbar;}}
        internal void ResumeView(int group,string placement)
        {
            resumed=preparing=true;
            lastGroup=group;
            if(placement!="-" && !HomePlacement.Apply(this,dpi,placement))
                throw new InvalidOperationException();
            // WinForms ignores ShowWithoutActivation for a maximized form. Paint at
            // the same size without activation until the previous window has closed.
            if(WindowState==FormWindowState.Maximized)
            {
                WindowState=FormWindowState.Normal;
                resumeBounds=Bounds;
                Bounds=Screen.FromRectangle(resumeBounds).WorkingArea;
            }
        }
        internal void AcceptView()
        {
            preparing=false;
            if(!resumeBounds.IsEmpty && ShowInTaskbar)
            {
                WindowState=FormWindowState.Maximized;
                Bounds=resumeBounds;
                // Work-area size can be unchanged, so Windows need not send Resize.
                Arrange();
            }
            if(ShowInTaskbar)Activate();
        }
        [DllImport("user32.dll",EntryPoint="SystemParametersInfoW")]
        static extern bool ReadSetting(uint action,uint param,out int enabled,uint flags);
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        internal static bool Eligible()
        {
            int reader;
            return Desktop.LightAllowed(0,SystemInformation.HighContrast || (ReadSetting(70,0,out reader,0) && reader!=0));
        }
        internal static bool TryStart(App app)
        {
            LightHome form=null;
            try{
                if(!Eligible())return false;
                form=new LightHome(app);
                form.Show();
                return true;
            }catch{
                if(form!=null)form.Dispose();
                return false;
            }
        }
        internal LightHome(App application):this(application,false){}
        internal LightHome(App application,bool resume)
        {
            app=application;
            InitializeView(resume);
        }
        protected override void OnShown(EventArgs e)
        {
            if(!started)
            {
                started=true;
                ComponentDispatcher.ThreadFilterMessage+=KeyMessage;
                SystemEvents.UserPreferenceChanged+=OnPreference;
                Update();
                StartupTiming.FirstPaint();
                if(!Desktop.ManualMode)
                {
                    var data=SafeStore.Data;
                    sample=Task.Run(()=>Capacity.Sample(!resumed,data));
                    ReadSpace();
                    if(!resumed && Desktop.StartupUpdateEnabled)
                    {
                        cancel=new CancellationTokenSource();
                        var token=cancel.Token;
                        Feed=Task.Run(()=>CheckChannel(token),token);
                        ReadUpdate();
                    }
                }
            }
            base.OnShown(e);
        }
        async void ReadSpace()
        {
            try{
                var list=await sample;
                if(switching || IsDisposed || !display.Alerts)return;
                var warning=Desktop.DiskWarning(list,display.Low);
                var notice=Controls["DiskNotice"];
                notice.Text=warning;notice.AccessibleName=warning+"，查看各盘空间";notice.Visible=warning.Length>0;
            }catch{}
        }
        async void ReadUpdate()
        {
            try{
                var release=await Feed;
                if(switching || IsDisposed || release==null || !release.CanUpgrade)return;
                offer=true;
                ShowOffer();
            }catch{}
        }
        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            if(offer)BeginInvoke(new Action(ShowOffer));
        }
        void ShowOffer()
        {
            // Child focus can persist on another desktop. Do not interrupt the foreground app.
            if(offer && !modalTool && !IsDisposed && Visible && WindowState!=FormWindowState.Minimized && GetForegroundWindow()==Handle)
                Open("Update");
        }
        void KeyMessage(ref MSG message,ref bool handled)
        {
            if(handled || message.message!=0x100 || switching || !ContainsFocus)return;
            var key=(Keys)(int)message.wParam;
            if(key==Keys.Escape && InLibrary){handled=true;ToggleLibrary();}
            else if(key==Keys.K && ModifierKeys==Keys.Control){handled=true;Open("Search");}
            else if(key==Keys.Tab){
                handled=true;SelectNextControl(ActiveControl,(ModifierKeys&Keys.Shift)==0,true,true,true);
            }
            else if(key==Keys.Enter && ActiveControl is Button){
                handled=true;((Button)ActiveControl).PerformClick();
            }
        }
        void OnPreference(object sender,UserPreferenceChangedEventArgs e)
        {
            if(app.Dispatcher.HasShutdownStarted)return;
            app.Dispatcher.BeginInvoke(new Action(delegate{
                if(!IsDisposed && !switching && dark!=Desktop.PreferredNight()){Palette();if(InLibrary)library.RefreshView();}
            }));
        }
        void Open(string command)
        {
            if(switching || IsDisposed || modalTool)return;
            if(UseLightTool(ref command))return;
            switching=true;
            try{
                UseWaitCursor=true;
                var box=WindowState==FormWindowState.Normal?Bounds:RestoreBounds;
                var desktop=new Desktop();
                desktop.RestoreToolGroup(lastGroup);
                var window=desktop.win;
                if(box.Width>0 && box.Height>0)
                {
                    window.WindowState=System.Windows.WindowState.Normal;
                    window.WindowStartupLocation=System.Windows.WindowStartupLocation.Manual;
                    window.Left=box.Left/dpi;window.Top=box.Top/dpi;
                    window.Width=box.Width/dpi;window.Height=box.Height/dpi;
                    if(maximized)window.WindowState=System.Windows.WindowState.Maximized;
                }
                window.ShowInTaskbar=ShowInTaskbar;
                window.ShowActivated=ShowInTaskbar;
                app.MainWindow=window;
                desktop.FromHome(command,sample,Feed,cancel,InLibrary);
                window.Show();
                Full=desktop;
                cancel=null;
            }catch(Exception ex){
                UseWaitCursor=false;switching=false;
                MessageBox.Show(this,"无法打开完整界面。"+ex.GetBaseException().Message,"轻检",MessageBoxButtons.OK,MessageBoxIcon.Error);
                return;
            }
            Close();
        }
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if(Full==null)HomePlacement.Save(this,dpi,maximized);
            base.OnFormClosed(e);
            if(Full==null && app.ShutdownMode!=System.Windows.ShutdownMode.OnExplicitShutdown && !app.Dispatcher.HasShutdownStarted)
                app.Shutdown();
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing){
                if(started){
                    ComponentDispatcher.ThreadFilterMessage-=KeyMessage;
                    SystemEvents.UserPreferenceChanged-=OnPreference;
                    started=false;
                }
                if(cancel!=null){cancel.Cancel();cancel.Dispose();cancel=null;}
                if(logo!=null){logo.Dispose();logo=null;}
            }
            base.Dispose(disposing);
        }
    }
}
