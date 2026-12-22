using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace QingJian
{
    internal sealed partial class LightHome
    {
        // Reuse the visible page of buttons. No WPF visual tree or refresh timer.
        sealed class LibraryView : Panel
        {
            const int Slots=12;
            readonly LightHome home;
            internal readonly List<Desktop.ToolEntry> entries=Desktop.ToolCatalog();
            internal readonly List<string> recent;
            readonly List<string> stars,order;
            readonly List<Choice> tabs=new List<Choice>(),foot=new List<Choice>();
            readonly Choice[] cards=new Choice[Slots],pins=new Choice[Slots];
            readonly Choice mode,edit,search,clear,prev,next;
            readonly ToolTip tips=new ToolTip();
            int page,pages,count;
            Choice dragging;
            bool starter;
            string Group {get{return Desktop.groups[home.lastGroup];}}
            sealed class Choice : Button
            {
                internal bool Active,Hover,Star;
                internal bool ShowFocus {get{return ShowFocusCues;}}
                internal Desktop.ToolEntry Tool;
                internal LibraryView View;
                protected override void OnPaint(PaintEventArgs e){View.Draw(e.Graphics,this);}
                protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);Hover=true;Invalidate();}
                protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);Hover=false;Invalidate();}
                Point start;
                protected override void OnMouseDown(MouseEventArgs e){start=e.Location;base.OnMouseDown(e);}
                protected override void OnMouseMove(MouseEventArgs e)
                {
                    base.OnMouseMove(e);
                    if(!Capture || e.Button!=MouseButtons.Left || Tool==null || View.starter ||
                        View.Group=="最近使用" || (Math.Abs(e.X-start.X)<SystemInformation.DragSize.Width &&
                        Math.Abs(e.Y-start.Y)<SystemInformation.DragSize.Height))return;
                    Capture=false;
                    View.home.modalTool=true;
                    View.dragging=this;
                    try{DoDragDrop(new DataObject(),DragDropEffects.Move);}
                    finally{
                        View.dragging=null;
                        View.home.modalTool=false;
                        if(!View.home.IsDisposed && View.home.offer)View.home.BeginInvoke(new Action(View.home.ShowOffer));
                    }
                }
            }
            internal LibraryView(LightHome owner)
            {
                home=owner;DoubleBuffered=true;
                var ids=entries.Select(t=>t.Id).ToArray();
                order=SafeStore.Read("tool-order-34.txt").Split('|').Where(ids.Contains).Concat(ids).Distinct().ToList();
                recent=Desktop.ReadRecent(entries);
                stars=SafeStore.Read(Desktop.StarsFile).Split('|').Where(ids.Contains).Distinct().ToList();
                starter=SafeStore.Read("catalog-mode-34.txt")=="starter";
                mode=Add("ToolView","新手模式",delegate{
                    if(!Save("catalog-mode-34.txt",starter?"pro":"starter"))return;
                    starter=!starter;page=0;RefreshView();
                });
                edit=Add("EditShelf","自定义首页",()=>home.Open("EditShelf"));
                search=Add("GlobalSearch","搜索工具    Ctrl K",()=>home.Open("Search"));
                for(int i=0;i<Desktop.groups.Length;i++){
                    int index=i;
                    tabs.Add(Add("group."+i,Desktop.groups[i],delegate{home.lastGroup=index;page=0;RefreshView();}));
                }
                clear=Add("ClearRecent","清空记录",delegate{
                    if(Save(Desktop.RecentFile,"")){recent.Clear();RefreshView();}
                });
                for(int i=0;i<Slots;i++){
                    int slot=i;
                    var card=cards[i]=Add("","",()=>home.Open(cards[slot].Name));
                    var pin=pins[i]=Add("","",()=>Favorite(cards[slot].Tool));
                    pin.Star=true;pin.BringToFront();
                    card.AllowDrop=true;
                    card.DragOver+=delegate(object s,DragEventArgs e){
                        e.Effect=dragging!=null && dragging!=card?DragDropEffects.Move:DragDropEffects.None;
                    };
                    card.DragDrop+=delegate(object s,DragEventArgs e){
                        if(dragging!=null)MoveCard(dragging.Name,card.Name);
                    };
                }
                prev=Add("Previous","‹ 上一页",()=>Turn(-1));
                next=Add("Next","下一页 ›",()=>Turn(1));
                foreach(string command in new[]{"DashFull","LastHealth","Inbox","Appearance","ThemeBtn","QuickUpdate"}){
                    string id=command;
                    foot.Add(Add(id,new[]{"全盘扫描","体检记录","通知","显示与性能","深色模式","检查更新"}[foot.Count],()=>home.Open(id)));
                }
            }
            Choice Add(string key,string label,Action run)
            {
                var button=new Choice{View=this,Name=key,Text=label,AccessibleName=label,
                    FlatStyle=FlatStyle.Flat,UseVisualStyleBackColor=false,Cursor=Cursors.Hand,TabIndex=Controls.Count};
                button.Click+=delegate{run();};
                Controls.Add(button);
                return button;
            }
            bool Save(string file,string text)
            {
                try{SafeStore.Write(file,text);return true;}
                catch(Exception ex){MessageBox.Show(home,"未能保存设置。\n"+ex.Message,"轻检");return false;}
            }
            void Favorite(Desktop.ToolEntry item)
            {
                var updated=stars.ToList();
                if(!updated.Remove(item.Id))updated.Add(item.Id);
                if(!Save(Desktop.StarsFile,String.Join("|",updated)))return;
                stars.Clear();stars.AddRange(updated);RefreshView();
            }
            internal void MoveCard(string id,string target)
            {
                if(starter || Group=="最近使用" || id==target)return;
                if(Group!="收藏" && (!entries.Any(t=>t.Id==id && t.Group==Group) ||
                    !entries.Any(t=>t.Id==target && t.Group==Group)))return;
                var list=Group=="收藏"?stars:order;
                int a=list.IndexOf(id),b=list.IndexOf(target);
                if(a<0 || b<0)return;
                var updated=list.ToList();updated.RemoveAt(a);updated.Insert(b,id);
                if(!Save(Group=="收藏"?Desktop.StarsFile:"tool-order-34.txt",String.Join("|",updated)))return;
                list.Clear();list.AddRange(updated);RefreshView();
            }
            void Turn(int delta)
            {
                if(page+delta<0 || page+delta>=pages)return;
                page+=delta;RefreshView();
            }
            protected override void OnMouseWheel(MouseEventArgs e){Turn(e.Delta<0?1:-1);base.OnMouseWheel(e);}
            internal void RefreshView()
            {
                SuspendLayout();BackColor=home.BackColor;
                mode.Text=mode.AccessibleName=starter?"专业模式":"新手模式";
                foot[4].Text=foot[4].AccessibleName=home.dark?"浅色模式":"深色模式";
                clear.Visible=!starter && Group=="最近使用" && recent.Count>0;
                for(int i=0;i<tabs.Count;i++){tabs[i].Visible=!starter;tabs[i].Active=i==home.lastGroup;}
                IEnumerable<string> ids=starter?Desktop.guided.AsEnumerable():Group=="收藏"?stars:Group=="最近使用"?
                    recent:order.Where(id=>entries.Any(t=>t.Id==id && t.Group==Group));
                var all=ids.Select(id=>entries.First(t=>t.Id==id)).ToList();
                pages=(all.Count+Slots-1)/Slots;
                page=Math.Max(0,Math.Min(page,pages-1));
                count=Math.Min(Slots,all.Count-page*Slots);
                for(int i=0;i<Slots;i++){
                    var card=cards[i];var pin=pins[i];
                    card.Visible=pin.Visible=i<count;
                    if(i>=count){card.Tool=null;continue;}
                    var info=all[page*Slots+i];
                    card.Name=info.Id;card.Text=card.AccessibleName=info.Title;
                    card.Tool=info;card.AccessibleDescription=info.Detail;
                    pin.Name="star."+info.Id;pin.Active=stars.Contains(info.Id);
                    pin.AccessibleName=(pin.Active?"取消收藏":"收藏")+info.Title;
                    tips.SetToolTip(card,info.Detail+(starter || Group=="最近使用"?"":"  ·  可拖动排序"));
                    tips.SetToolTip(pin,pin.AccessibleName);
                }
                prev.Visible=next.Visible=pages>1;prev.Enabled=page>0;next.Enabled=page+1<pages;
                ArrangeItems();ResumeLayout(false);Invalidate(true);
            }
            int P(float n){return home.Px(n);}
            internal void ArrangeItems()
            {
                int w=Width,h=Height,p=P(10),gap=P(12);
                if(w<=0 || h<=0)return;
                SuspendLayout();
                mode.Bounds=new Rectangle(w-P(388),P(6),P(94),P(36));
                edit.Bounds=new Rectangle(w-P(286),P(6),P(110),P(36));
                search.Bounds=new Rectangle(w-P(168),P(6),P(155),P(36));
                int at=p;
                foreach(var tab in tabs){
                    int width=P(tab.Text.Length*15+32);
                    tab.Bounds=new Rectangle(at,P(56),width,P(35));at+=width+P(6);
                }
                clear.Bounds=new Rectangle(w-p-P(96),P(56),P(96),P(35));
                int cell=(w-2*p-2*gap)/3,top=P(109),bottom=h-P(68);
                int step=Math.Min(P(111),(bottom-top)/Math.Max(3,(count+2)/3));
                for(int i=0;i<count;i++){
                    int x=p+i%3*(cell+gap),y=top+i/3*step;
                    cards[i].Bounds=new Rectangle(x,y,cell,step-gap);
                    pins[i].Bounds=new Rectangle(x+cell-P(35),y+P(4),P(30),P(30));
                }
                int left=p;
                foreach(var button in foot){
                    int width=P(button.Text.Length*15+29);
                    button.Bounds=new Rectangle(left,h-P(52),width,P(37));left+=width+P(3);
                }
                prev.Bounds=new Rectangle(w-p-P(172),h-P(52),P(84),P(37));
                next.Bounds=new Rectangle(w-p-P(84),h-P(52),P(84),P(37));
                ResumeLayout(false);Invalidate();
            }
            void Label(Graphics g,Rectangle box,string text,Color color,int size,bool strong=false,bool centered=false)
            {
                using(var font=new Font("Microsoft YaHei UI",Math.Max(1,size*home.scale),strong?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
                    TextRenderer.DrawText(g,text,font,box,color,TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter|
                        TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine|(centered?TextFormatFlags.HorizontalCenter:TextFormatFlags.Left));
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g=e.Graphics;
                Label(g,home.Box(10,2,340,42),"全部工具"+(pages>1?"     "+(page+1)+" / "+pages:""),home.BodyInk,23,true);
                if(starter)Label(g,home.Box(10,55,790,37),"常用操作在这里。切换专业模式可查看全部分类。",home.BodyMuted,14);
                if(count==0)Label(g,new Rectangle(0,P(148),Width,P(110)),Group=="最近使用"?
                    "还没有最近使用的工具。":"点击工具右上角的星标，即可收藏到这里。",home.BodyMuted,15,false,true);
                using(var pen=new Pen(home.dark?Color.FromArgb(48,70,84):Color.FromArgb(222,231,235)))
                    g.DrawLine(pen,P(10),Height-P(65),Width-P(10),Height-P(65));
                base.OnPaint(e);
            }
            void Draw(Graphics g,Choice b)
            {
                g.SmoothingMode=SmoothingMode.AntiAlias;
                var box=b.ClientRectangle;
                var bounds=box;bounds.Inflate(-1,-1);
                bool focus=b.Focused && b.ShowFocus;
                bool hot=b.Hover || focus;
                var line=home.dark?Color.FromArgb(47,67,81):Color.FromArgb(222,231,235);
                Color edge=hot?home.accent:line;
                if(b.Star){
                    g.Clear(home.TileFill);
                    Label(g,box,b.Active?"★":"☆",hot||b.Active?home.accent:home.BodyMuted,19,false,true);
                    return;
                }
                g.Clear(BackColor);
                if(b.Tool==null){
                    if(hot || b.Active)HomePaint.Surface(g,bounds,P(9),Color.FromArgb(b.Active?36:19,home.accent),focus?home.accent:Color.Empty,1);
                    Label(g,box,b.Text,b.Active?home.accent:!b.Enabled?line:home.BodyInk,14,b.Active,true);
                    return;
                }
                HomePaint.Surface(g,bounds,P(13),home.TileFill,edge,1);
                bool favorite=stars.Contains(b.Name);
                Label(g,new Rectangle(box.Width-P(35),P(4),P(30),P(30)),favorite?"★":"☆",
                    favorite?home.accent:home.BodyMuted,19,false,true);
                int y=box.Height/2;
                HomePaint.Surface(g,new Rectangle(P(14),y-P(20),P(40),P(40)),P(12),Color.FromArgb(22,home.accent),Color.Empty,1);
                HomePaint.Icon(g,b.Tool.Icon,P(34),y,home.scale,home.accent);
                Label(g,new Rectangle(P(63),y-P(23),box.Width-P(98),P(24)),b.Text,home.BodyInk,15,true);
                Label(g,new Rectangle(P(63),y+P(3),box.Width-P(75),P(22)),b.Tool.Detail,home.BodyMuted,12);
            }
            protected override void Dispose(bool disposing)
            {
                if(disposing)tips.Dispose();
                base.Dispose(disposing);
            }
        }
    }
}
