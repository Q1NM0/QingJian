using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace QingJian
{
    internal sealed partial class LightHome
    {
        // Only viewing a report stays here. The existing tools own all further actions.
        internal string ReadReport(string id)
        {
            while(id=="Disks" || id=="DiskTrend" || id=="History")
            {
                using(var form=new ReportForm(this,id))
                {
                    PrepareDialog(form);
                    if(form.ShowDialog(this)!=DialogResult.OK)return null;
                    if(form.Next!="DiskTrend")return form.Next;
                    id=form.Next;
                }
            }
            return null;
        }

        sealed class ReportForm : ToolDialog
        {
            readonly Panel body=new Panel{AutoScroll=true};
            readonly ToolTip tips=new ToolTip();
            readonly Color ink,muted,line,surface,accent,primary;
            readonly Font regular,bold,heading;
            readonly float factor;
            readonly int width,content,low;
            int top,right;
            internal string Next;

            int Units(float n){return (int)Math.Round(n*factor);}
            internal ReportForm(LightHome home,string id)
            {
                bool night=home.dark;
                low=home.display.Low;
                accent=home.accent;primary=home.solid;
                ink=night?Color.FromArgb(239,246,250):Color.FromArgb(21,47,59);
                muted=night?Color.FromArgb(178,199,211):Color.FromArgb(79,102,113);
                line=night?Color.FromArgb(56,78,92):Color.FromArgb(219,229,234);
                surface=night?Color.FromArgb(33,53,67):Color.FromArgb(244,248,250);
                BackColor=night?Color.FromArgb(23,39,50):Color.White;
                ForeColor=ink;
                var area=Screen.FromControl(home).WorkingArea;
                int logicalWidth=id=="History"?712:id=="DiskTrend"?645:570;
                factor=Math.Min(home.scale,(area.Width-32f)/logicalWidth);
                if(factor<=0)factor=home.dpi;
                width=Units(logicalWidth);
                content=width-Units(48)-SystemInformation.VerticalScrollBarWidth;
                regular=new Font("Microsoft YaHei UI",14*factor,FontStyle.Regular,GraphicsUnit.Pixel);
                bold=new Font(regular,FontStyle.Bold);
                heading=new Font(regular.FontFamily,20*factor,FontStyle.Bold,GraphicsUnit.Pixel);
                AutoScaleMode=AutoScaleMode.None;
                Font=regular;Name=id;
                string title=id=="History"?"清理记录与恢复":id=="DiskTrend"?"可用空间趋势":"磁盘空间";
                Text="轻检  ·  "+title;
                ShowInTaskbar=false;ShowIcon=false;MinimizeBox=false;MaximizeBox=false;
                StartPosition=FormStartPosition.CenterParent;FormBorderStyle=FormBorderStyle.FixedDialog;
                Controls.Add(new Label{Text=title,Font=heading,AutoSize=false,TextAlign=ContentAlignment.MiddleLeft,
                    Bounds=new Rectangle(Units(24),Units(12),content,Units(38))});
                body.SuspendLayout();
                if(id=="History")History();
                else Drives(id=="DiskTrend",night);
                int available=area.Height-SystemInformation.CaptionHeight-Units(154);
                int height=Math.Min(top,Math.Max(Units(85),available));
                ClientSize=new Size(width,Units(122)+height);
                body.Bounds=new Rectangle(Units(24),Units(60),width-Units(48),height);
                body.AutoScrollMinSize=new Size(0,top);
                Controls.Add(body);
                body.ResumeLayout();
                right=width-Units(24);
                if(id=="History"){
                    ActionButton("打开隔离区","Vault",true);
                    ActionButton("注册表备份与回收站","Recovery");
                }else if(id=="DiskTrend")ActionButton("查看目录变化","Growth",true);
                else{
                    ActionButton("占用排行","Space",true);
                    ActionButton("空间趋势","DiskTrend");
                    ActionButton("磁盘地图","MapView");
                }
                ActionButton("关闭",null);
            }
            protected override void Dispose(bool disposing)
            {
                if(disposing)tips.Dispose();
                base.Dispose(disposing);
                if(disposing){heading.Dispose();bold.Dispose();regular.Dispose();}
            }
            void ActionButton(string label,string destination,bool main=false)
            {
                int w=TextRenderer.MeasureText(label,regular).Width+Units(25);
                right-=w;
                var b=new Button{Name=destination??"Close",Text=label,
                    Bounds=new Rectangle(right,ClientSize.Height-Units(49),w,Units(34)),
                    BackColor=main?primary:surface,ForeColor=main?Color.White:ink,
                    Cursor=Cursors.Hand,UseVisualStyleBackColor=false,FlatStyle=FlatStyle.Flat};
                b.FlatAppearance.BorderSize=0;
                if(destination==null){b.DialogResult=DialogResult.Cancel;CancelButton=b;}
                else b.Click+=delegate{Next=destination;DialogResult=DialogResult.OK;};
                Controls.Add(b);
                right-=Units(8);
            }
            void AddRow(Control row,int height)
            {
                row.Bounds=new Rectangle(0,top,content,height);
                body.Controls.Add(row);
                top+=height+Units(10);
            }
            void Note(string text,bool strong=false)
            {
                var font=strong?bold:regular;
                var measured=TextRenderer.MeasureText(text,font,new Size(content,int.MaxValue),
                    TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix);
                AddRow(new Label{Text=text,UseMnemonic=false,Font=font,ForeColor=strong?ink:muted},
                    measured.Height+Units(3));
            }

            // The summary covers the whole file. Keep just the latest 250 rows for display.
            void History()
            {
                string file=Path.Combine(SafeStore.Data,"operations.tsv");
                var rows=new Queue<string[]>(250);
                long size=0;int restored=0;
                try
                {
                    DataLocation.CheckCurrent();
                    if(File.Exists(file))
                    {
                        if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)throw new IOException();
                        using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                        using(var reader=new StreamReader(stream))
                        {
                            string record;
                            while((record=reader.ReadLine())!=null)
                            {
                                var fields=record.Split('\t');
                                if(fields.Length!=4)continue;
                                long value;
                                if(fields[1]=="彻底清理" && long.TryParse(fields[2],out value) && value>0 &&
                                   size<=long.MaxValue-value)size+=value;
                                if(fields[1]=="还原文件")restored++;
                                if(rows.Count==250)rows.Dequeue();
                                rows.Enqueue(fields);
                            }
                        }
                    }
                }
                catch(Exception)
                {
                    Note("未能读取清理记录。请检查数据目录是否可用。",true);
                    return;
                }
                Note("累计彻底清理 "+Format.Size(size)+"    ·    已还原 "+restored+" 个文件",true);
                Note("按彻底删除的隔离文件逻辑大小统计。磁盘实际可用空间会受压缩和其他写入影响。隔离与移入回收站不计入。");
                if(rows.Count==0)Note("暂无处理记录。");
                else AddRow(new TextBox{Name="HistoryRows",AccessibleName="最近的清理记录",ReadOnly=true,
                    Multiline=true,ScrollBars=ScrollBars.Vertical,BackColor=surface,ForeColor=ink,BorderStyle=BorderStyle.FixedSingle,
                    Text=string.Join("\r\n\r\n",rows.Reverse().Select(r=>r[0]+"    "+r[1]+"\r\n"+r[3]))},Units(255));
                Note("显示最近 250 条。完整记录保存在 "+file+"，包含本机路径，请勿随软件分享。");
            }
            void Drives(bool trend,bool night)
            {
                string system=Path.GetPathRoot(Environment.SystemDirectory);
                if(trend)Note("展示最近 60 天内轻检运行时的记录。每天保留最早和最近一次读数，按盘符和容量统计。图中越高代表可用空间越多。");
                var list=Capacity.Sample(false);
                if(list.Count==0){Note("未取得固定盘容量");return;}
                foreach(var group in list.GroupBy(c=>c.Root).OrderByDescending(g=>g.Key==system).ThenBy(g=>g.Key))
                {
                    var entries=group.ToArray();
                    var first=entries[0];var last=entries[entries.Length-1];
                    bool systemDisk=last.Root==system,warning=100.0*last.Free/last.Total<low;
                    bool history=(last.Time-first.Time).TotalMinutes>=1;
                    Color color=warning?(night?Color.FromArgb(255,180,121):Color.FromArgb(166,73,15)):
                        systemDisk?accent:(night?Color.FromArgb(140,185,255):Color.FromArgb(53,103,189));
                    string name=last.Root[0]+" 盘"+(systemDisk?"  ·  系统":"");
                    string free=Format.Size(last.Free)+" 可用";
                    string step=Capacity.Step(entries);
                    string total="已用 "+Format.Size(last.Total-last.Free)+"    /    "+Format.Size(last.Total);
                    string limits="最低 "+Format.Size(entries.Min(c=>c.Free))+"    最高 "+Format.Size(entries.Max(c=>c.Free));
                    string title=name+"    "+free+(warning?"    剩余不足 "+low+"%":"");
                    if(trend)
                    {
                        Note(title+"    ·    "+step,true);
                        if(!history)continue;
                    }
                    var row=new Panel{BackColor=surface,AccessibleRole=AccessibleRole.Graphic,
                        AccessibleName=title+"，"+total+"，"+step+(history?"，"+limits:"")};
                    tips.SetToolTip(row,title+"\n"+total+"\n"+step+(history?"\n"+limits:""));
                    row.Paint+=delegate(object sender,PaintEventArgs e){
                        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
                        int pad=Units(13),chartWidth=Units(76);
                        if(trend)DrawTrend(g,new Rectangle(pad,pad,row.Width-2*pad,row.Height-2*pad),entries,color);
                        else
                        {
                            double used=1.0-last.Free/(double)last.Total;
                            var circle=new Rectangle(pad,Units(12),Units(47),Units(47));
                            using(var basePen=new Pen(line,4*factor))g.DrawEllipse(basePen,circle);
                            if(used>0)using(var pen=new Pen(color,4*factor))g.DrawArc(pen,circle,-90,(float)(360*used));
                            TextRenderer.DrawText(g,Math.Round(100*used)+"%",regular,circle,ink,
                                TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
                            int left=circle.Right+pad;
                            int w=row.Width-left-pad-(history?chartWidth+pad:0);
                            var flags=TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine;
                            TextRenderer.DrawText(g,title,bold,new Rectangle(left,Units(10),w,Units(25)),warning?color:ink,flags);
                            TextRenderer.DrawText(g,total,regular,new Rectangle(left,Units(35),w,Units(25)),muted,flags);
                            if(history)DrawTrend(g,new Rectangle(row.Width-chartWidth-pad,Units(21),chartWidth,Units(29)),entries,color);
                        }
                    };
                    AddRow(row,Units(trend?104:71));
                    if(trend)Note(first.Time.ToLocalTime().ToString("MM-dd HH:mm")+"   "+Format.Size(first.Free)+
                        "    →    "+last.Time.ToLocalTime().ToString("MM-dd HH:mm")+"   "+Format.Size(last.Free)+"    "+limits);
                }
                if(!trend)Note("圆环显示已用比例。选择「占用排行」可逐层查看文件夹。");
            }
            void DrawTrend(Graphics g,Rectangle area,Capacity[] data,Color color)
            {
                long min=data.Min(d=>d.Free),max=data.Max(d=>d.Free),start=data[0].Time.Ticks;
                double span=Math.Max(1,data[data.Length-1].Time.Ticks-start);
                var points=new PointF[data.Length];
                for(int i=0;i<data.Length;i++)
                {
                    float x=(float)((data[i].Time.Ticks-start)/span);
                    float y=max==min?.5f:(float)((max-data[i].Free)/(double)(max-min));
                    points[i]=new PointF(area.Left+x*area.Width,area.Top+y*area.Height);
                }
                using(var fill=new GraphicsPath())
                using(var shade=new SolidBrush(Color.FromArgb(24,color)))
                using(var pen=new Pen(color,2*factor){LineJoin=LineJoin.Round})
                using(var dot=new SolidBrush(color))
                {
                    fill.AddLines(points);
                    fill.AddLine(area.Right,area.Bottom,area.Left,area.Bottom);
                    fill.CloseFigure();
                    g.FillPath(shade,fill);
                    g.DrawLines(pen,points);
                    var end=points[points.Length-1];
                    g.FillEllipse(dot,end.X-3*factor,end.Y-3*factor,6*factor,6*factor);
                }
            }
        }
    }
}
