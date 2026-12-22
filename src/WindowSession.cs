using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace QingJian
{
    // Measure the app entry point to the first rendered main window only. No polling.
    internal static class StartupTiming
    {
        static long? started;
        internal static long? Elapsed{get;private set;}
        internal static void Start(){started=Stopwatch.GetTimestamp();Elapsed=null;}
        internal static void Resume(long elapsed){Elapsed=elapsed;}
        internal static bool Started{get{return started.HasValue;}}
        internal static void Rendered(object sender,EventArgs args)
        {
            ((Window)sender).ContentRendered-=Rendered;
            FirstPaint();
        }
        internal static void FirstPaint()
        {
            if(!Elapsed.HasValue && started.HasValue)
                Elapsed=Math.Max(0,(Stopwatch.GetTimestamp()-started.Value)*1000/Stopwatch.Frequency);
        }
        internal static string Snapshot()
        {
            string result="首屏 "+(Elapsed.HasValue?Elapsed.Value+" 毫秒":"尚未计时");
            try{
                using(var process=Process.GetCurrentProcess())
                {
                    result+=String.Format("    ·    工作集 {0:0.#} MB    ·    私有内存 {1:0.#} MB",
                        process.WorkingSet64/1048576.0,process.PrivateMemorySize64/1048576.0);
                }
            }catch{result+="    ·    内存读数暂不可用";}
            return result;
        }
    }

    // Size is in logical units. Offset is a fraction of the remaining work area,
    // so resolution and taskbar changes cannot push the caption off screen.
    internal sealed class WindowPlacement
    {
        internal const string FileName="window-341.txt";
        internal double x,y;
        double width,height,left,top;
        internal bool Maximized;
        static double Fraction(double offset,double space)
        {return space<=0?.5:Math.Min(1,Math.Max(0,offset/space));}
        internal static string Encode(Rect box,Rect screen,bool maximized)
        {
            return String.Format(CultureInfo.InvariantCulture,"{0:R}|{1:R}|{2:R}|{3:R}|{4:R}|{5:R}|{6}",
                screen.Left+1,screen.Top+1,box.Width,box.Height,
                Fraction(box.X-screen.X,screen.Width-box.Width),Fraction(box.Y-screen.Y,screen.Height-box.Height),
                maximized?1:0);
        }
        internal static WindowPlacement Read(string text)
        {
            if(String.IsNullOrEmpty(text) || text.Length>256)return null;
            string[] p=text.Split('|');
            if(p.Length!=7 || (p[6]!="0" && p[6]!="1"))return null;
            double[] v=new double[6];
            for(int i=0;i<6;i++)if(!Double.TryParse(p[i],NumberStyles.Float,CultureInfo.InvariantCulture,out v[i]) ||
                Double.IsNaN(v[i]) || Math.Abs(v[i])>250000)return null;
            if(v[2]<200 || v[3]<160 || v[4]<0 || v[4]>1 || v[5]<0 || v[5]>1)return null;
            return new WindowPlacement{x=v[0],y=v[1],width=v[2],height=v[3],left=v[4],top=v[5],Maximized=p[6]=="1"};
        }
        internal Rect Fit(Rect screen,double minWidth,double minHeight)
        {
            double w=Math.Min(screen.Width,Math.Max(minWidth,width)),h=Math.Min(screen.Height,Math.Max(minHeight,height));
            return new Rect(screen.X+(screen.Width-w)*left,screen.Y+(screen.Height-h)*top,w,h);
        }
        [StructLayout(LayoutKind.Sequential)] struct Box{internal int L,T,R,B;}
        [StructLayout(LayoutKind.Sequential)] struct Monitor{internal int Length;internal Box Full,Work;internal int Flags;}
        [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref Box rect,uint flags);
        [DllImport("user32.dll",EntryPoint="GetMonitorInfoW")] static extern bool GetMonitorInfo(IntPtr handle,ref Monitor info);
        static Rect WorkArea(Window window,Rect region)
        {
            DpiScale scale=VisualTreeHelper.GetDpi(window);
            double dx=scale.DpiScaleX,dy=scale.DpiScaleY;
            var bounds=new Box{L=(int)Math.Floor(region.Left*dx),T=(int)Math.Floor(region.Top*dy),
                R=(int)Math.Ceiling(region.Right*dx),B=(int)Math.Ceiling(region.Bottom*dy)};
            var monitor=new Monitor{Length=Marshal.SizeOf(typeof(Monitor))};
            IntPtr handle=MonitorFromRect(ref bounds,0);
            if(handle==IntPtr.Zero || !GetMonitorInfo(handle,ref monitor))return Rect.Empty;
            var r=monitor.Work;
            return new Rect(r.L/dx,r.T/dy,(r.R-r.L)/dx,(r.B-r.T)/dy);
        }
        internal static string Capture(Window w,bool maximized)
        {
            try{
                var box=w.RestoreBounds;
                if(box.IsEmpty || box.Width<200 || box.Height<160)return null;
                var screen=WorkArea(w,box);
                return screen.IsEmpty?null:Encode(box,screen,maximized);
            }catch{return null;}
        }
        internal static void Remember(Window w,Func<bool> allowSave)
        {
            string original="";
            try{
                var info=new FileInfo(Path.Combine(SafeStore.Data,FileName));
                if(info.Exists && info.Length<=256 && (info.Attributes&FileAttributes.ReparsePoint)==0)
                {
                    original=SafeStore.Read(FileName);
                    var saved=Read(original);
                    if(saved!=null)
                    {
                        var screen=WorkArea(w,new Rect(saved.x,saved.y,1,1));
                        if(screen.IsEmpty)screen=SystemParameters.WorkArea;
                        var bounds=saved.Fit(screen,w.MinWidth,w.MinHeight);
                        w.MinWidth=Math.Min(w.MinWidth,screen.Width);
                        w.MinHeight=Math.Min(w.MinHeight,screen.Height);
                        w.WindowStartupLocation=WindowStartupLocation.Manual;
                        w.Top=bounds.Top;w.Left=bounds.Left;w.Width=bounds.Width;w.Height=bounds.Height;
                        w.WindowState=saved.Maximized?WindowState.Maximized:WindowState.Normal;
                    }
                }
            }catch{}
            string pending=null;
            bool lastMax=w.WindowState==WindowState.Maximized;
            w.StateChanged+=delegate{if(w.WindowState!=WindowState.Minimized)lastMax=w.WindowState==WindowState.Maximized;};
            w.Closing+=delegate{pending=allowSave()?Capture(w,lastMax):null;};
            w.Closed+=delegate{
                if(pending!=null && original!=pending && allowSave())
                    try{SafeStore.Write(FileName,pending);}catch{}
            };
        }
    }
    internal sealed partial class Desktop
    {
        void InitWindowSession()
        {
            if(!StartupTiming.Started)return;
            win.ContentRendered+=StartupTiming.Rendered;
            if(!SafeLaunch.Enabled)WindowPlacement.Remember(win,()=>!reviewOnly && !SafeLaunch.Enabled && !changingHome);
        }
    }
}
