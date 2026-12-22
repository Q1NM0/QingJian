using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Path=System.IO.Path;

namespace QingJian
{
    internal sealed class Capacity
    {
        internal long Free,Total;
        internal DateTime Time;
        internal string Root;
        internal static string Delta(long delta)
        {
            return delta==0?"无变化":(delta>0?"增加 ":"减少 ")+Format.Size(Math.Abs(delta));
        }
        internal static List<Capacity> Load()
        {
            var all=new List<Capacity>();
            foreach(string s in SafeStore.Read("disks-v3.tsv").Split('\n').Take(2400))
            {
                string[] f=s.Split('\t');long n,m,t;
                if(f.Length!=4 || f[0].Length!=3 || !long.TryParse(f[1],out t) || t<=0 || t>DateTime.UtcNow.Ticks ||
                    !long.TryParse(f[2],out n) || !long.TryParse(f[3],out m) || m<=0 || n<0 || n>m)continue;
                all.Add(new Capacity{Root=f[0],Time=new DateTime(t,DateTimeKind.Utc),Free=n,Total=m});
            }
            return all.OrderBy(x=>x.Time).ToList();
        }
        internal static List<Capacity> Sample(bool save,string expectedDirectory=null)
        {
            var now=DateTime.UtcNow;
            var data=Load().Where(x=>(now-x.Time).TotalDays<60).ToList();
            var visible=new List<Capacity>();
            foreach(string root in DiskCatalog.ReadyRoots())
            {
                try
                {
                    var drive=new DriveInfo(root);
                    var entry=new Capacity{Time=now,Total=drive.TotalSize,Free=drive.AvailableFreeSpace,Root=root};
                    if(entry.Total<=0)continue;
                    var prev=data.Where(x=>x.Root==root && x.Total==entry.Total).ToList();
                    visible.AddRange(prev);visible.Add(entry);
                    var firstToday=prev.FirstOrDefault(p=>p.Time.ToLocalTime().Date==now.ToLocalTime().Date);
                    data.RemoveAll(x=>x.Root==root && (x.Total!=entry.Total || x.Time.ToLocalTime().Date==now.ToLocalTime().Date && x!=firstToday));
                    data.Add(entry);
                }
                catch(IOException){}catch(UnauthorizedAccessException){}
            }
            if(save)try
            {
                lock(SafeStore.gate)
                    if(expectedDirectory==null || expectedDirectory==SafeStore.Data)
                        SafeStore.Write("disks-v3.tsv",String.Join("\n",data.OrderByDescending(d=>d.Time).Take(2400)
                            .Select(d=>String.Join("\t",d.Root,d.Time.Ticks,d.Free,d.Total))));
            }
            catch{}
            return visible;
        }
        internal static string Step(IEnumerable<Capacity> history)
        {
            var begin=history.First();var end=history.Last();
            if((end.Time-begin.Time).TotalMinutes<1)return "首次记录，稍后可查看趋势";
            var when=begin.Time.ToLocalTime();
            return "较 "+when.ToString(when.Date==DateTime.Today?"HH:mm":"MM-dd")+" 可用空间"+Delta(end.Free-begin.Free);
        }
    }

    internal sealed partial class Desktop
    {
        static readonly string systemRoot=Path.GetPathRoot(Environment.SystemDirectory);
        static FrameworkElement Ring(double used,string color)
        {
            var grid=new Grid{Width=46,Height=46,Margin=new Thickness(0,0,12,0)};
            grid.Children.Add(new Ellipse{Stroke=Paint("#E1EBEE"),StrokeThickness=4});
            double length=42*Math.PI/4;
            if(used>0)grid.Children.Add(new Ellipse{Stroke=Paint(color),StrokeThickness=4,
                RenderTransformOrigin=new Point(.5,.5),RenderTransform=new RotateTransform(-90),
                StrokeDashArray=new DoubleCollection{length*Math.Min(used,1),length+1}});
            grid.Children.Add(new TextBlock{Text=Math.Round(used*100)+"%",FontSize=11.5,FontWeight=FontWeights.DemiBold,
                HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center});
            return grid;
        }
        static FrameworkElement TrendChart(Capacity[] items,double width,double height,string color)
        {
            long min=items.Min(x=>x.Free),max=items.Max(x=>x.Free),origin=items[0].Time.Ticks;
            double span=Math.Max(1,items.Last().Time.Ticks-origin);
            var canvas=new Canvas{Width=width,Height=height};
            var line=new Polyline{Stroke=Paint(color),StrokeThickness=2,StrokeLineJoin=PenLineJoin.Round};
            var fill=new Polygon{Fill=Paint(color),Opacity=.09};
            fill.Points.Add(new Point(0,height));Point p=new Point();
            foreach(var item in items)
            {
                p=new Point((item.Time.Ticks-origin)/span*width,max==min?height*.5:3+(max-item.Free)/(double)(max-min)*(height-6));
                line.Points.Add(p);fill.Points.Add(p);
            }
            fill.Points.Add(new Point(width,height));canvas.Children.Add(fill);canvas.Children.Add(line);
            var dot=new Ellipse{Fill=Paint(color),Width=6,Height=6};
            Canvas.SetTop(dot,p.Y-3);Canvas.SetLeft(dot,p.X-3);canvas.Children.Add(dot);
            canvas.ToolTip="可用空间    最低 "+Format.Size(min)+"    最高 "+Format.Size(max);
            return canvas;
        }
        internal static string DiskWarning(List<Capacity> list,int minimum)
        {
            var low=list.GroupBy(x=>x.Root).Select(g=>g.Last())
                .Where(x=>100.0*x.Free/x.Total<minimum).OrderBy(x=>x.Free/(double)x.Total).FirstOrDefault();
            return low==null?"":low.Root[0]+" 盘仅剩 "+Format.Size(low.Free);
        }
        System.Threading.Tasks.Task<List<Capacity>> initialSample;
        bool sampling;
        async void FillDisks()
        {
            if(sampling || !monitoring || !CanRefresh || activeMode==0)return;
            sampling=true;
            List<Capacity> list;
            try
            {
                string data=SafeStore.Data;
                var pending=initialSample;initialSample=null;
                list=await (pending??System.Threading.Tasks.Task.Run(()=>Capacity.Sample(true,data)));
                if(!monitoring || !CanRefresh || activeMode==0 || SafeStore.Data!=data)return;
            }
            catch{return;}
            finally{sampling=false;PlanReturn();}
            var warning=DiskWarning(list,display.Low);
            Show("DiskNotice",display.Alerts && warning.Length>0);
            if(warning.Length>0)Btn("DiskNotice").Content=warning;
        }
        void DiskPage()
        {
            var ui=new Sheet(this,"磁盘空间",570);
            var disks=new StackPanel();
            var list=Capacity.Sample(false);
            foreach(var drive in list.GroupBy(x=>x.Root).OrderByDescending(x=>x.Key==systemRoot).ThenBy(x=>x.Key))
            {
                var cur=drive.Last();
                double used=1.0-cur.Free/(double)cur.Total;
                var color=used>1-display.Low/100.0?"#AD610C":drive.Key==systemRoot?"#008364":"#3567BD";
                var panel=new DockPanel{Margin=new Thickness(0,4,7,6),ToolTip=DiskCatalog.Description(cur.Root)+"\n"+Capacity.Step(drive)};
                panel.Children.Add(Ring(used,color));
                if((cur.Time-drive.First().Time).TotalMinutes>=1)
                {
                    var spark=TrendChart(drive.ToArray(),65,25,color);
                    DockPanel.SetDock(spark,Dock.Right);panel.Children.Add(spark);
                }
                var labels=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
                labels.Children.Add(new TextBlock{Text=cur.Root[0]+" 盘"+(cur.Root==systemRoot?"   ·   系统":"")+"     "+Format.Size(cur.Free)+" 可用",
                    FontWeight=FontWeights.DemiBold,FontSize=13,TextTrimming=TextTrimming.CharacterEllipsis});
                labels.Children.Add(new TextBlock{Text="已用 "+Format.Size(cur.Total-cur.Free)+"    /    "+Format.Size(cur.Total),Foreground=Paint("#526974"),
                    FontSize=12,Margin=new Thickness(0,3,0,0),TextTrimming=TextTrimming.CharacterEllipsis});
                panel.Children.Add(labels);disks.Children.Add(panel);
            }
            if(disks.Children.Count==0)disks.Children.Add(new TextBlock{Text="未取得固定盘容量"});
            ui.Add(disks);
            ui.Note("圆环显示已用比例。选择「占用排行」可逐层查看文件夹。");
            Action more=null;
            ui.Button("磁盘地图","Link",delegate{more=MapPage;ui.Dialog.DialogResult=true;});
            ui.Button("空间趋势","Btn",delegate{more=TrendPage;ui.Dialog.DialogResult=true;});
            ui.Button("占用排行","Btn",delegate{more=SpacePage;ui.Dialog.DialogResult=true;});
            ui.Cancel();if(ui.Show() && more!=null)more();
        }
        void TrendPage()
        {
            var ui=new Sheet(this,"可用空间趋势",645);
            ui.Note("展示最近 60 天内轻检运行时的记录。每天保留最早和最近一次读数，按盘符和容量统计。图中越高代表可用空间越多。");
            foreach(var drive in Capacity.Sample(false).GroupBy(x=>x.Root))
            {
                var first=drive.First();var last=drive.Last();
                ui.Note(last.Root[0]+" 盘    "+Format.Size(last.Free)+" 可用    ·    "+Capacity.Step(drive),true);
                if((last.Time-first.Time).TotalMinutes>=1)
                {
                    ui.Add(TrendChart(drive.ToArray(),518,88,drive.Key==systemRoot?"#008364":"#3567BD"));
                    ui.Note(first.Time.ToLocalTime().ToString("MM-dd HH:mm")+"  "+Format.Size(first.Free)+
                        "     →     "+last.Time.ToLocalTime().ToString("MM-dd HH:mm")+"  "+Format.Size(last.Free)+
                        "      最低 "+Format.Size(drive.Min(d=>d.Free)));
                }
            }
            ui.Cancel();ui.Button("查看目录变化","Main",delegate{ui.Dialog.DialogResult=true;});
            if(ui.Show())GrowthPage();
        }

        void SlimPage()
        {
            var ui=new Sheet(this,"系统盘瘦身  ·  "+systemRoot[0]+" 盘",650);
            ui.Note(DiskCatalog.Description(systemRoot),true);
            ui.Note("优先核对临时文件和大目录。扫描限系统盘，跳过注册表与重复比对。清理前会显示明细，移入同盘隔离区仍会占用空间。");
            ui.Row("查看目录占用","统计系统盘的一级目录，并记录与上次分析相比的变化。",delegate{CompareSpace(systemRoot);});
            ui.Row("Windows 存储管理","由系统确认临时文件、更新文件和存储感知选项。",delegate{Open("ms-settings:storagesense");});
            ui.Row("个人大文件搬迁","选择文件夹，核对目标盘与文件后再迁移。",MovePage);
            ui.Row("核对隔离副本","按磁盘、保留时间筛选，确认不再需要后永久清理。",VaultPage);
            ui.Row("轻检自身占用","检查数据、更新缓存和各盘隔离副本。",UsagePage);
            ui.Cancel();ui.Button("扫描系统盘","Main",delegate{ui.Dialog.DialogResult=true;});
            if(!ui.Show())return;
            Overview(false);ToHome();RunScan(null,true,false,true);
        }
    }
}
