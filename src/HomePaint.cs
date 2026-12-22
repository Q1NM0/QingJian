using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace QingJian
{
    // The front page has no rendering loop. Paint only the area invalidated by Windows.
    internal static class HomePaint
    {
        static void Label(Graphics g, Rectangle bounds, string text, Color ink, float size, bool bold=false, string family="Microsoft YaHei UI")
        {
            if(bounds.Width<1 || bounds.Height<1 || String.IsNullOrEmpty(text))return;
            using(var font=new Font(family,Math.Max(1f,size),bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
            using(var brush=new SolidBrush(ink))
            using(var format=new StringFormat(StringFormatFlags.NoWrap){
                Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter})
                g.DrawString(text,font,brush,bounds,format);
        }
        static Pen Stroke(Color ink,float width)
        {
            return new Pen(ink,width){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
        }
        static void Surface(Graphics g, RectangleF r, float radius, Color fill, Color outline, float width)
        {
            float d=Math.Min(2*radius,Math.Min(r.Width,r.Height));
            if(d<=0)return;
            using(var path=new GraphicsPath()){
                path.AddArc(r.Left,r.Top,d,d,180,90);
                path.AddArc(r.Right-d,r.Top,d,d,270,90);
                path.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);
                path.AddArc(r.Left,r.Bottom-d,d,d,90,90);
                path.CloseFigure();
                if(fill.A>0)using(var brush=new SolidBrush(fill))g.FillPath(brush,path);
                if(outline.A>0)using(var pen=Stroke(outline,width))g.DrawPath(pen,path);
            }
        }
        internal static void Glow(Graphics g,Rectangle bounds,Color accent,bool dark)
        {
            if(bounds.Width<=1 || bounds.Height<=1 || !g.IsVisible(bounds))return;
            Color bg=dark?Color.FromArgb(16,29,39):Color.FromArgb(245,248,250);
            int steps=dark?21:17;
            using(var brush=new SolidBrush(bg)){
                for(int a=1;a<=steps;a++){
                    int b=255-a;
                    brush.Color=Color.FromArgb((accent.R*a+bg.R*b+127)/255,(accent.G*a+bg.G*b+127)/255,(accent.B*a+bg.B*b+127)/255);
                    float fx=(a-.5f)/(steps*2);
                    RectangleF area=bounds;
                    area.Inflate(-fx*bounds.Width,-fx*bounds.Height);
                    g.FillEllipse(brush,area);
                }
            }
        }
        static void Ring(Graphics g,Rectangle r,int score,Color accent,Color ink,Color muted,bool hover,bool focus)
        {
            float k=Math.Min(r.Width,r.Height)/194f;
            float x=r.X+r.Width*.5f,y=r.Y+r.Height*.5f;
            var state=g.Save();
            try{
                g.TranslateTransform(x-97*k,y-97*k);
                g.ScaleTransform(k,k);
                if(hover || focus)using(var pen=Stroke(focus?accent:Color.FromArgb(115,accent),2))g.DrawEllipse(pen,2,2,190,190);
                using(var pen=new Pen(Color.FromArgb(97,accent),4)){
                    pen.DashPattern=new[]{.24f,1.18f};
                    g.DrawEllipse(pen,8,8,178,178);
                }
                using(var track=new Pen(Color.FromArgb(41,accent),9))g.DrawEllipse(track,17.5f,17.5f,159f,159f);
                if(score<0){
                    using(var pulse=Stroke(accent,5))Lines(g,pulse,54,98,75,98,87,73,101,119,113,89,122,98,140,98);
                    return;
                }
                using(var arc=Stroke(accent,9)){
                    if(score==100)g.DrawEllipse(arc,17.5f,17.5f,159,159);
                    else if(score>0)g.DrawArc(arc,17.5f,17.5f,159,159,-90,score*3.6f);
                }
            }finally{g.Restore(state);}
            Label(g,Rectangle.Round(new RectangleF(x-82*k,y-55*k,164*k,83*k)),score.ToString(),ink,65*k,false,"Segoe UI Semibold");
            Label(g,Rectangle.Round(new RectangleF(x-72*k,y+23*k,144*k,26*k)),"体检评分",muted,14*k);
        }
        static void Lines(Graphics g,Pen pen,params float[] xy)
        {
            var points=new PointF[xy.Length/2];
            for(int i=0;i<points.Length;i++)points[i]=new PointF(xy[2*i],xy[2*i+1]);
            g.DrawLines(pen,points);
        }
        static void Icon(Graphics g,string id,float x,float y,float scale,Color color)
        {
            var state=g.Save();
            try{
                g.TranslateTransform(x-12*scale,y-12*scale);
                g.ScaleTransform(scale,scale);
                using(var p=Stroke(color,1.8f)){
                    switch(id){
                    case "Brand":
                        Surface(g,new RectangleF(-4.5f,-4.5f,33,33),10,color,Color.Empty,0);
                        p.Color=Color.FromArgb(179,241,205);p.Width=2.5f;
                        Lines(g,p,3,9.5f,3,5.5f,4,3.5f,6,2.5f,10.5f,2.5f);
                        Lines(g,p,13.5f,21.5f,18,21.5f,20,20.5f,21,18.5f,21,14.5f);
                        p.Color=Color.White;p.Width=3;Lines(g,p,5,12.5f,10,17,19.5f,6.5f);break;
                    case "CaptionClose":p.Width=1.3f;g.DrawLine(p,7,7,17,17);g.DrawLine(p,7,17,17,7);break;
                    case "CaptionMax":p.Width=1.2f;g.DrawRectangle(p,7,7,10,10);break;
                    case "CaptionRestore":p.Width=1.2f;Lines(g,p,9,8,9,7,17,7,17,15,16,15);g.DrawRectangle(p,7,9,8,8);break;
                    case "CaptionMin":p.Width=1.2f;g.DrawLine(p,6,12,18,12);break;
                    case "ModeSwitch":p.Width=1.6f;g.DrawRectangle(p,4,4,6,6);g.DrawRectangle(p,14,4,6,6);g.DrawRectangle(p,4,14,6,6);g.DrawRectangle(p,14,14,6,6);break;
                    case "About":p.Width=1.6f;g.DrawLine(p,4,8,8,8);g.DrawLine(p,12,8,20,8);g.DrawLine(p,4,16,12,16);g.DrawLine(p,16,16,20,16);g.DrawEllipse(p,8,6,4,4);g.DrawEllipse(p,12,14,4,4);break;
                    case "Health":
                        for(int i=0;i<4;i++){
                            Lines(g,p,8,3,5,3,3.5f,3.5f,3,5,3,8);
                            g.TranslateTransform(24,0);g.RotateTransform(90);
                        }
                        Lines(g,p,7.5f,12,11,15,17,8);break;
                    case "broom":Lines(g,p,8,10,16,10,21,20,3,20,8,10);g.DrawLine(p,12,10,15,3);g.DrawLine(p,8,20,9,16);g.DrawLine(p,13,20,13,16);break;
                    case "drive":Lines(g,p,3,14,6,5,18,5,21,14,21,19,3,19,3,14,21,14);g.DrawLine(p,15,16.5f,17,16.5f);break;
                    case "chip":
                        g.DrawRectangle(p,5,5,14,14);g.DrawRectangle(p,9,9,6,6);
                        for(int i=9;i<=15;i+=6){g.DrawLine(p,i,2,i,5);g.DrawLine(p,i,19,i,22);g.DrawLine(p,2,i,5,i);g.DrawLine(p,19,i,22,i);}break;
                    case "restore":Lines(g,p,3,4,3,10,9,10);g.DrawArc(p,3,3,18,18,193,305);Lines(g,p,12,7,12,12,15,14);break;
                    default:Lines(g,p,5,3,15,3,19,7,19,21,5,21,5,3);g.DrawLine(p,9,10,15,10);g.DrawLine(p,9,14,15,14);break;
                    }
                }
            }finally{g.Restore(state);}
        }
        internal static void Part(Graphics g,Rectangle bounds,string id,string text,Color accent,bool dark,int score,bool hover,bool focus,float scale)
        {
            if(bounds.Width<1 || bounds.Height<1 || !g.IsVisible(bounds) || scale<=0)return;
            Color ink=dark?Color.FromArgb(237,246,249):Color.FromArgb(21,47,59);
            Color muted=dark?Color.FromArgb(185,207,215):Color.FromArgb(88,109,121);
            Color warning=dark?Color.FromArgb(255,187,104):Color.FromArgb(173,97,12);
            Color nav=dark?muted:Color.FromArgb(66,91,102);
            float x=bounds.Left+bounds.Width*.5f,y=bounds.Top+bounds.Height*.5f;
            var state=g.Save();
            try{
                g.SetClip(bounds,CombineMode.Intersect);
                g.SmoothingMode=SmoothingMode.AntiAlias;
                g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                if(id=="ScoreDetails"){Ring(g,bounds,score,accent,ink,muted,hover,focus);return;}
                if(id=="Brand"){
                    Icon(g,id,bounds.Left+16.5f*scale,y,scale,accent);
                    Label(g,Rectangle.Round(new RectangleF(bounds.Left+34*scale,bounds.Top,60*scale,bounds.Height)),"轻检",ink,21*scale,true);
                    return;
                }
                if(id=="CheckHint"){Label(g,bounds,text,muted,13*scale);return;}
                Color fill=Color.Empty,outline=focus?accent:Color.Empty;
                if(hover)fill=Color.FromArgb(dark?24:20,accent);
                if(id=="CaptionClose" && hover){fill=Color.FromArgb(194,51,62);nav=Color.White;}
                if(id=="Health"){
                    fill=accent;
                    if(hover)fill=Color.FromArgb((int)(accent.R*.9),(int)(accent.G*.9),(int)(accent.B*.9));
                    if(focus)outline=ink;
                }
                if(id=="CheckReason"){
                    int width;
                    using(var font=new Font("Microsoft YaHei UI",Math.Max(1f,16*scale),FontStyle.Regular,GraphicsUnit.Pixel))
                        width=(int)Math.Ceiling(g.MeasureString(text??"",font).Width);
                    int span=Math.Min(bounds.Width,width+(int)Math.Ceiling(57*scale));
                    bounds.X+=(bounds.Width-span)/2;bounds.Width=span;
                }
                if(hover || focus || id=="Health"){
                    RectangleF panel=bounds;
                    panel.Inflate(focus?-scale:-.5f,focus?-scale:-.5f);
                    Surface(g,panel,8*scale,fill,outline,Math.Max(1,1.5f*scale));
                }
                switch(id){
                case "CaptionMin":case "CaptionMax":case "CaptionRestore":case "CaptionClose":
                    Icon(g,id,x,y,scale,nav);break;
                case "ModeSwitch":case "About":case "Health":
                    bool health=id=="Health";
                    Color label=health?(dark?Color.FromArgb(7,32,35):Color.White):nav;
                    int fontSize=health?17:14;
                    float left=x-(id=="ModeSwitch"?32:health?39:18)*scale;
                    Icon(g,id,left,y,scale,label);
                    int inset=(int)Math.Round((health?30:24)*scale);
                    bounds.X+=inset;bounds.Width-=inset;
                    Label(g,bounds,String.IsNullOrEmpty(text)?(health?"一键体检":id=="About"?"设置":"全部工具"):text,label,fontSize*scale,health);break;
                case "DiskNotice":case "AlertNotice":Label(g,bounds,text,warning,13*scale);break;
                case "CheckReason":
                    using(var dot=new SolidBrush(score>=0 && score<100?warning:accent))
                        g.FillEllipse(dot,bounds.Left+12*scale,y-3.5f*scale,7*scale,7*scale);
                    float end=bounds.Right-12*scale;
                    using(var arrow=Stroke(nav,1.6f*scale))
                        Lines(g,arrow,end-5*scale,y-5*scale,end,y,end-5*scale,y+5*scale);
                    bounds.Inflate(-(int)Math.Round(27*scale),0);
                    Label(g,bounds,text,ink,16*scale);break;
                default:
                    Icon(g,id,x,y-14*scale,scale,accent);
                    Label(g,Rectangle.Round(new RectangleF(bounds.Left,y+3*scale,bounds.Width,26*scale)),text,ink,15*scale);break;
                }
            }finally{g.Restore(state);}
        }
    }
}
