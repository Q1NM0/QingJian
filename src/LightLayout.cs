using System;
using System.Drawing;
using System.Windows.Forms;

namespace QingJian
{
    internal sealed partial class LightHome
    {
        sealed class ActionButton : Button
        {
            internal string Part;
            bool hover;
            protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hover=true;Invalidate();}
            protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hover=false;Invalidate();}
            protected override void OnPaint(PaintEventArgs e)
            {
                var owner=(LightHome)Parent;
                string id=Part??Name;
                if(id=="CaptionMax" && owner.maximized)id="CaptionRestore";
                owner.PaintPart(e.Graphics,ClientRectangle,id,Text,hover,Focused && ShowFocusCues);
            }
        }
        bool dark,maximized,sizing;
        float dpi,scale;
        Color solid,accent;
        int score;
        Icon logo;
        Rectangle glow,brand,hint,divider,strip;
        string hintText;
        static Color RGB(System.Windows.Media.Color color){return Color.FromArgb(color.R,color.G,color.B);}
        void Palette()
        {
            dark=Desktop.PreferredNight();
            string hex=Desktop.ReadAccent();
            solid=RGB(Desktop.ThemeColor(hex,false));
            accent=dark && hex=="#007865"?Color.FromArgb(98,227,195):RGB(Desktop.ThemeColor(hex,dark));
            BackColor=dark?Color.FromArgb(16,29,39):Color.FromArgb(245,248,250);
            Invalidate(true);
        }
        Button Add(string id,string label,string part=null)
        {
            var b=new ActionButton{Name=id,Text=label,AccessibleName=label,Part=part,
                TabIndex=Controls.Count,FlatStyle=FlatStyle.Flat,UseVisualStyleBackColor=false,
                BackColor=Color.Transparent,Cursor=Cursors.Hand};
            b.Click+=delegate{
                switch(id){
                    case "CaptionMin":WindowState=FormWindowState.Minimized;break;
                    case "CaptionMax":WindowState=maximized?FormWindowState.Normal:FormWindowState.Maximized;break;
                    case "CaptionClose":Close();break;
                    default:Open(id);break;
                }
            };
            Controls.Add(b);return b;
        }
        void InitializeView(bool resume)
        {
            SuspendLayout();
            AutoScaleMode=AutoScaleMode.None;
            Text="轻检 "+ReleaseFeed.Current.ToString(3)+"   ·   电脑维护助手";
            FormBorderStyle=FormBorderStyle.None;StartPosition=FormStartPosition.CenterScreen;
            DoubleBuffered=true;ResizeRedraw=true;
            using(var g=Graphics.FromHwnd(IntPtr.Zero))dpi=g.DpiX/96f;
            try{logo=Icon.ExtractAssociatedIcon(Application.ExecutablePath);Icon=logo;}catch{}
            MinimumSize=new Size((int)(856*dpi),(int)(610*dpi));
            Size=new Size((int)(1080*dpi),(int)(725*dpi));
            Palette();
            score=report!=null && report.Complete?report.Score:-1;
            hintText=report==null?"只做检查，清理前由你确认":"上次体检   "+report.Date.ToString("yyyy-MM-dd HH:mm");
            Add("Health","一键体检");
            Add("ScoreDetails",score>=0?"体检评分 "+score+" 分，查看评分明细":report==null?"查看体检说明":"查看未评分原因");
            Add("CheckReason",report==null?"准备好检查电脑":report.HomeStatus);
            if(display.Compact){
                Add("CleanHome","垃圾清理","broom");Add("Disks","磁盘空间","drive");
                Add("DriveUpdates","驱动更新","chip");Add("Snapshots","备份与恢复","restore");
            }
            Add("DiskNotice","查看各盘空间").Visible=false;
            Add("ModeSwitch","全部工具");Add("About","设置").AccessibleName="设置与更新";
            Add("CaptionMin","最小化");Add("CaptionMax","最大化或还原");Add("CaptionClose","关闭");
            if(!resume)HomePlacement.Restore(this,dpi);
            ResumeLayout(false);
            Arrange();
        }
        int Px(float x){return (int)Math.Round(x*scale);}
        Rectangle Box(float x,float y,float w,float h){return new Rectangle(Px(x),Px(y),Px(w),Px(h));}
        void Arrange()
        {
            if(!Controls.ContainsKey("CaptionClose") || WindowState==FormWindowState.Minimized)return;
            maximized=WindowState==FormWindowState.Maximized;
            int width=ClientSize.Width,height=ClientSize.Height;
            scale=Math.Min(dpi*display.Zoom/100f,Math.Min((width-16*dpi)/865,(height-40*dpi)/566));
            if(scale<=0)return;
            float right=width/scale,cx=right/2f,h=height/scale;
            bool small=h<675;
            float ring=small?174:211,gap=small?22:42,pad=small?10:21;
            float y=(h+65-ring-10-38-13-49-12-20-(display.Compact?gap+pad+80:0)-13)/2f;
            brand=Box(24,12,110,40);divider=Box(right-139,23,1,20);
            Controls["CaptionClose"].Bounds=Box(right-51,16,39,34);
            Controls["CaptionMax"].Bounds=Box(right-90,16,39,34);
            Controls["CaptionMin"].Bounds=Box(right-129,16,39,34);
            Controls["About"].Bounds=Box(right-228,13,80,38);
            Controls["ModeSwitch"].Bounds=Box(right-346,13,110,38);
            Controls["DiskNotice"].Bounds=Box(right-526,13,180,38);
            if(InLibrary)LayoutLibrary();
            glow=Box(cx-380,y+ring/2-165,760,330);
            Controls["ScoreDetails"].Bounds=Box(cx-ring/2,y,ring,ring);
            y+=ring+10;
            Controls["CheckReason"].Bounds=Box(cx-290,y,580,38);
            y+=51;Controls["Health"].Bounds=Box(cx-104,y,208,49);
            y+=61;hint=Box(cx-290,y-3,580,26);
            if(display.Compact){
                y+=20+gap;strip=Box(cx-360,y,720,1);y+=pad;
                Controls["CleanHome"].Bounds=Box(cx-360,y,180,80);
                Controls["Disks"].Bounds=Box(cx-180,y,180,80);
                Controls["DriveUpdates"].Bounds=Box(cx,y,180,80);
                Controls["Snapshots"].Bounds=Box(cx+180,y,180,80);
            }
            Invalidate(true);
        }
        protected override void OnResize(EventArgs e){base.OnResize(e);Arrange();}
        protected override void OnResizeBegin(EventArgs e){sizing=true;base.OnResizeBegin(e);}
        protected override void OnResizeEnd(EventArgs e){sizing=false;base.OnResizeEnd(e);Invalidate(true);}
        void PaintPart(Graphics g,Rectangle area,string id,string label,bool hover=false,bool focus=false)
        {
            HomePaint.Part(g,area,id,label,id=="Brand"?solid:accent,dark,
                id=="CheckReason" && report!=null && score<0?0:score,hover,focus,scale);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if(scale<=0)return;
            if(!InLibrary && !sizing && e.ClipRectangle.IntersectsWith(glow))HomePaint.Glow(e.Graphics,glow,accent,dark);
            if(e.ClipRectangle.IntersectsWith(brand))PaintPart(e.Graphics,brand,"Brand","轻检");
            if(!InLibrary && e.ClipRectangle.IntersectsWith(hint))PaintPart(e.Graphics,hint,"CheckHint",hintText);
            using(var brush=new SolidBrush(dark?Color.FromArgb(56,77,90):Color.FromArgb(223,231,235))){
                e.Graphics.FillRectangle(brush,divider);
                if(!InLibrary && display.Compact)e.Graphics.FillRectangle(brush,strip);
            }
            base.OnPaint(e);
        }
        protected override CreateParams CreateParams
        {
            get{var cp=base.CreateParams;cp.Style|=0x40000|0x20000|0x10000|0x80000;return cp;}
        }
        protected override void WndProc(ref Message m)
        {
            if(m.Msg==0x1c && m.WParam!=IntPtr.Zero && offer && !switching) // WM_ACTIVATEAPP
                BeginInvoke(new Action(ShowOffer));
            // Keep native sizing, title dragging, snapping and taskbar shortcuts.
            if(m.Msg==0x83){m.Result=IntPtr.Zero;return;} // WM_NCCALCSIZE
            if(m.Msg==0x24){
                var screen=Screen.FromHandle(m.HWnd);
                var area=screen.WorkingArea;
                var limits=new Rectangle(area.X-screen.Bounds.X,area.Y-screen.Bounds.Y,area.Width,area.Height);
                if(MaximizedBounds!=limits)MaximizedBounds=limits;
            }
            if(m.Msg==0x84){
                var p=PointToClient(new Point(unchecked((int)m.LParam.ToInt64())));
                int border=Math.Max(4,(int)(6*dpi));
                bool l=p.X<border,r=p.X>=ClientSize.Width-border,t=p.Y<border,b=p.Y>=ClientSize.Height-border;
                int hit=1;
                if(!maximized)hit=t?(l?13:r?14:12):b?(l?16:r?17:15):l?10:r?11:1;
                if(hit==1 && p.Y<Px(46))hit=2;
                m.Result=(IntPtr)hit;return;
            }
            base.WndProc(ref m);
        }
    }
}
