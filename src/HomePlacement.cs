using System;
using System.Drawing;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace QingJian
{
    internal static class HomePlacement
    {
        static string Read()
        {
            var file=new FileInfo(Path.Combine(SafeStore.Data,WindowPlacement.FileName));
            if(!file.Exists)return "";
            if((file.Attributes&FileAttributes.ReparsePoint)!=0)return null;
            return file.Length<=256?SafeStore.Read(WindowPlacement.FileName):"";
        }

        static void LimitMinimum(Form form,Rectangle area)
        {
            var min=form.MinimumSize;
            if(min.Width>area.Width || min.Height>area.Height)
                form.MinimumSize=new Size(Math.Min(min.Width,area.Width),Math.Min(min.Height,area.Height));
        }

        internal static void Restore(Form form,float dpi)
        {
            try
            {
                if(SafeLaunch.Enabled || !(dpi>0) || float.IsInfinity(dpi))return;
                string text=Read();
                if(!String.IsNullOrEmpty(text) && Apply(form,dpi,text))return;
                // CenterScreen uses the monitor under the pointer for an unowned form.
                var area=Screen.FromPoint(Cursor.Position).WorkingArea;
                LimitMinimum(form,area);
                if(form.Width>area.Width || form.Height>area.Height)
                    form.Size=new Size(Math.Min(form.Width,area.Width),Math.Min(form.Height,area.Height));
                if(area.Height<735*dpi)form.WindowState=FormWindowState.Maximized;
            }
            catch{}
        }

        // Keep WindowsBase.Rect out of the first-show path when there is no saved placement.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool Apply(Form form,double dpi,string text)
        {
            var saved=WindowPlacement.Read(text);
            if(saved==null)return false;
            var point=new Point((int)Math.Floor(saved.x*dpi),(int)Math.Floor(saved.y*dpi));
            var monitor=Screen.FromPoint(point);
            var area=(monitor.Bounds.Contains(point)?monitor:Screen.PrimaryScreen).WorkingArea;
            LimitMinimum(form,area);
            var bounds=saved.Fit(Logical(area,dpi),form.MinimumSize.Width/dpi,form.MinimumSize.Height/dpi);
            int width=Math.Min(area.Width,(int)Math.Round(bounds.Width*dpi));
            int height=Math.Min(area.Height,(int)Math.Round(bounds.Height*dpi));
            int x=Math.Max(area.Left,Math.Min(area.Right-width,(int)Math.Round(bounds.Left*dpi)));
            int y=Math.Max(area.Top,Math.Min(area.Bottom-height,(int)Math.Round(bounds.Top*dpi)));
            form.StartPosition=FormStartPosition.Manual;
            form.Bounds=new Rectangle(x,y,width,height);
            form.WindowState=saved.Maximized?FormWindowState.Maximized:FormWindowState.Normal;
            return true;
        }

        static System.Windows.Rect Logical(Rectangle rect,double dpi)
        {
            return new System.Windows.Rect(rect.Left/dpi,rect.Top/dpi,rect.Width/dpi,rect.Height/dpi);
        }

        internal static void Save(Form form,float dpi,bool maximized)
        {
            try
            {
                if(SafeLaunch.Enabled || !(dpi>0) || float.IsInfinity(dpi))return;
                var state=form.WindowState;
                var box=state==FormWindowState.Normal?form.Bounds:form.RestoreBounds;
                if(box.Width<200*dpi || box.Height<160*dpi)return;
                var monitor=Screen.FromRectangle(box);
                if(!monitor.Bounds.IntersectsWith(box))return;
                string original=Read();
                if(original==null)return;
                if(state!=FormWindowState.Minimized)maximized=state==FormWindowState.Maximized;
                var text=WindowPlacement.Encode(Logical(box,dpi),Logical(monitor.WorkingArea,dpi),maximized);
                if(text!=original)SafeStore.Write(WindowPlacement.FileName,text);
            }
            catch{}
        }
    }
}
