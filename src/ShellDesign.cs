using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;

namespace QingJian
{
    // Safety lists, data roots, update verification and recovery files are never overridden.
    internal static class SafeLaunch
    {
        internal static bool Enabled;
        static readonly HashSet<string> choices=new HashSet<string>(new[]{
            "runtime-31.txt","display-v3.txt","appearance.txt","accent-31.txt","home-31.txt","scan-mode.txt",
            DisplaySettings.RenderFile,DisplaySettings.LightFile,DisplaySettings.ReturnFile,DisplaySettings.ToolsFile,
            "theme-sync-34.txt","catalog-mode-34.txt","tool-order-34.txt","favorites-33.txt","recent-tools-33.txt",
            "startup-update.txt","housekeeping-34.txt","file-index-34.dat","digest-v3.dat",CachePolicy.FileName
        });
        static readonly Dictionary<string,string> session=new Dictionary<string,string>();
        internal static bool Store(string name,string value)
        {
            if(!Enabled || !choices.Contains(name))return false;
            lock(session)session[name]=value;
            return true;
        }
        internal static bool Read(string name,out string value)
        {
            value="";
            if(!Enabled || !choices.Contains(name))return false;
            lock(session){string saved;if(session.TryGetValue(name,out saved))value=saved;}
            if(name=="runtime-31.txt")value="0";
            if(name=="startup-update.txt" || name=="housekeeping-34.txt")value="off";
            return true;
        }
    }
    internal sealed partial class Desktop
    {
        static bool FollowWindows{get{return SafeStore.Read("theme-sync-34.txt")=="on";}}
        internal static bool PreferredNight()
        {
            if(FollowWindows)
            {
                try{return Convert.ToInt32(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1))==0;}
                catch{}
            }
            return SafeStore.Read("appearance.txt").Trim()=="dark";
        }
        void UpdateWindowsTheme()
        {
            if(!FollowWindows || !win.IsEnabled || busy || driverWorking)return;
            bool dark=PreferredNight();
            if(dark==night)return;
            night=dark;ApplyPalette();RenderShelf();
            if(Get<FrameworkElement>("Overview").IsVisible)RenderScore();
        }
        void InitShell()
        {
            var chrome=new WindowChrome{ResizeBorderThickness=new Thickness(6),CaptionHeight=46,
                UseAeroCaptionButtons=false,GlassFrameThickness=new Thickness(0),CornerRadius=new CornerRadius(8)};
            WindowChrome.SetWindowChrome(win,chrome);
            foreach(string id in new[]{"WindowActions","OverviewNav","OverviewBack","Toolbar","DriverNav"})
                WindowChrome.SetIsHitTestVisibleInChrome(Get<FrameworkElement>(id),true);
            Show("SafeFlag",SafeLaunch.Enabled);
            ActionOf("CaptionMin",delegate{win.WindowState=WindowState.Minimized;});
            ActionOf("CaptionMax",delegate{win.WindowState=win.WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;});
            ActionOf("CaptionClose",win.Close);
            Action sync=delegate{
                bool max=win.WindowState==WindowState.Maximized;
                ((Grid)win.Content).Margin=max?SystemParameters.WindowResizeBorderThickness:new Thickness();
                Btn("CaptionMax").ToolTip=max?"还原":"最大化";
                Get<System.Windows.Shapes.Path>("MaxGlyph").Data=Geometry.Parse(max?"M3,2 V1 H11 V9 H10 M1,3 H9 V11 H1 Z":"M1,1 H11 V11 H1 Z");
            };
            sync();win.StateChanged+=delegate{sync();SyncRefresh();};
            win.IsVisibleChanged+=delegate{SyncRefresh();};
            // Listen only during the lifetime of this window; no timer or background process.
            UserPreferenceChangedEventHandler handler=delegate{
                if(!win.Dispatcher.HasShutdownStarted)win.Dispatcher.BeginInvoke(new Action(delegate{if(win.IsVisible)UpdateWindowsTheme();}));
            };
            win.Loaded+=delegate{SystemEvents.UserPreferenceChanged+=handler;};
            win.Closed+=delegate{SystemEvents.UserPreferenceChanged-=handler;};
            win.Activated+=delegate{if(win.IsLoaded)UpdateWindowsTheme();};
        }
        void InitToolMode()
        {
            ActionOf("ToolView",delegate{
                try{SafeStore.Write("catalog-mode-34.txt",starter?"pro":"starter");}
                catch{Tell("无法保存模式，本次切换仍然生效。");}
                starter=!starter;RenderShelf();
            });
        }
        void AnimateRing(System.Windows.Shapes.Ellipse ring)
        {
            if(Economy.LowSpec || win.WindowState==WindowState.Minimized || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)return;
            ring.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty,
                new DoubleAnimation(-ring.StrokeDashArray[0],0,TimeSpan.FromMilliseconds(360)){
                EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop});
        }
        bool starter;
        readonly List<string> order=new List<string>();
        internal static readonly string[] guided={"CleanHome","Disks","DriveUpdates","Snapshots","Downloads","SelfCheck"};
        void LoadOrder()
        {
            starter=SafeStore.Read("catalog-mode-34.txt")=="starter";
            var known=catalog.Select(t=>t.Id).ToArray();
            order.Clear();
            order.AddRange(SafeStore.Read("tool-order-34.txt").Split('|').Where(known.Contains).Concat(known).Distinct());
        }
        internal bool ReorderTile(string from,string to)
        {
            var left=catalog.FirstOrDefault(t=>t.Id==from);
            var right=catalog.FirstOrDefault(t=>t.Id==to);
            if(starter || !toolsOpen || left==null || right==null || left==right || groups[toolGroup]=="最近使用")return false;
            bool favorites=groups[toolGroup]=="收藏";
            if(!favorites && (left.Group!=right.Group || left.Group!=groups[toolGroup]))return false;
            var target=favorites?stars:order;
            int i=target.IndexOf(from),j=target.IndexOf(to);
            if(i<0 || j<0)return false;
            var next=target.ToList();next.RemoveAt(i);next.Insert(j,from);
            try{SafeStore.Write(favorites?StarsFile:"tool-order-34.txt",String.Join("|",next));}
            catch(Exception ex){Tell("无法保存新顺序。\n"+ex.Message);return false;}
            target.Clear();target.AddRange(next);RenderShelf();return true;
        }
        string dragging;
        void AllowMove(Button button,string id)
        {
            Point? origin=null;
            button.AllowDrop=true;
            button.PreviewMouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e){origin=e.GetPosition(win);};
            button.PreviewMouseLeftButtonUp+=delegate{origin=null;};
            button.PreviewMouseMove+=delegate(object sender,MouseEventArgs e){
                if(starter || !toolsOpen || groups[toolGroup]=="最近使用" || !origin.HasValue ||
                    e.LeftButton!=MouseButtonState.Pressed || dragging!=null)return;
                var distance=e.GetPosition(win)-origin.Value;
                if(Math.Abs(distance.X)<SystemParameters.MinimumHorizontalDragDistance && Math.Abs(distance.Y)<SystemParameters.MinimumVerticalDragDistance)return;
                origin=null;dragging=id;button.ReleaseMouseCapture();
                try{DragDrop.DoDragDrop(button,new DataObject("QingJian.Tool",id),DragDropEffects.Move);}
                finally{dragging=null;}
            };
            button.DragOver+=delegate(object sender,DragEventArgs e){
                e.Effects=dragging!=null && dragging!=id?DragDropEffects.Move:DragDropEffects.None;e.Handled=true;
            };
            button.Drop+=delegate(object sender,DragEventArgs e){
                e.Effects=dragging!=null && ReorderTile(dragging,id)?DragDropEffects.Move:DragDropEffects.None;e.Handled=true;
            };
        }
    }
}
