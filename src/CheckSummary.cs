using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;

namespace QingJian
{
    // Per-check data flows straight from the worker to the dialog. The persisted
    // score may already be stale or belong to a simultaneous scheduled check.
    internal sealed class CheckSummary
    {
        internal sealed class Row
        {
            internal string Name,Value,Detail;
            internal int Points;
            internal bool Missing;
            internal Row(string name,string value,string detail,int points=0,bool missing=false)
            {
                Name=name;Value=value;Detail=detail;Points=points;Missing=missing;
            }
        }

        internal CheckReport Report {get;private set;}
        internal bool ScoreNotSaved,HistoryNotSaved;
        internal string Devices="";
        readonly List<string> disks=new List<string>();
        bool scanIncomplete,diskIncomplete;
        string lowest;
        int recommended;
        long recommendedBytes;
        internal CheckReport Begin(ScanContext scan)
        {
            scanIncomplete=scan.Incomplete || scan.Cancelled;
            Report=new CheckReport{Visited=scan.Visited,Skipped=scan.Skipped,Partial=scanIncomplete};
            foreach(var item in scan.Results)
            {
                if(item.Category==Category.Junk){Report.Files++;Report.Bytes+=item.Bytes??0;}
                if(item.Category==Category.Leftover || item.Category==Category.EmptyKey)Report.Keys++;
                if(item.AutoPick){recommended++;recommendedBytes+=item.Bytes??0;}
            }
            return Report;
        }
        internal void Disk(string name,int percent,string description)
        {
            if(Report.Free<0 || percent<Report.Free){Report.Free=percent;lowest=name+" 盘";}
            disks.Add(name+" 盘    "+description);
        }
        internal void MissingDisk(string name)
        {
            diskIncomplete=Report.Partial=true;
            disks.Add(name+" 盘    未能读取空间");
        }

        internal string ScoreText {get{return Report.Complete?Report.Score+" 分":"未评分";}}
        internal string Title
        {
            get
            {
                var r=Report;
                if(!r.Complete)return "部分检查未完成";
                var issues=new List<string>();
                if(r.DiskLoss>0)issues.Add(lowest+" 仅剩 "+r.Free+"% 可用空间");
                if(r.DeviceLoss>0)issues.Add(r.Missing+" 台设备缺少驱动");
                if(r.EventLoss>0)issues.Add(r.PowerEvents==r.Events?"检测到 "+r.Events+" 次非正常关机":r.Events+" 条系统关键事件待核对");
                if(r.MemoryLoss>0)issues.Add("内存占用已达 "+r.Memory+"%");
                return issues.Count==0?"本次体检未扣分":issues.Count==1?issues[0]:issues.Count+" 类问题需要关注";
            }
        }
        internal IEnumerable<Row> Rows()
        {
            var r=Report;
            var checks=new[]{
                new Row("磁盘空间",diskIncomplete?"部分磁盘未能读取":r.Free<0?"未能读取":lowest+" 可用 "+r.Free+"%",
                    String.Join("\n",disks)+(r.DiskLoss>0?"\n打开磁盘地图，优先检查大文件。移动或清理前请先备份。":
                    r.Free<0 || diskIncomplete?"\n请确认本地磁盘已连接后重新体检。":"\n可用空间低于 10% 时会扣分。"),r.DiskLoss,r.Free<0 || diskIncomplete),
                new Row("设备驱动",r.Missing<0?"清单不完整":r.Missing>0?r.Missing+" 台设备缺少驱动":"未发现缺少驱动的设备",
                    Devices+"\n在「驱动检测」中查看设备型号和更新。",r.DeviceLoss,r.Missing<0),
                new Row("系统事件",r.Events<0?"未能读取":r.Events==0?"近 24 小时无关键事件":
                    r.PowerEvents==r.Events?"Kernel-Power 41  ×  "+r.Events:"近 24 小时 "+r.Events+" 条关键事件",
                    r.Events<0?"未能读取系统日志，请稍后重新体检。":"仅统计近 24 小时，每条关键事件扣 5 分，最多扣 20 分。清理文件不会消除扣分。",r.EventLoss,r.Events<0),
                new Row("内存占用",r.Memory<0?"未能读取":"已使用 "+r.Memory+"%",
                    r.Memory<0?"未能读取内存占用，请稍后重新体检。":"体检时内存占用达到 90% 扣 8 分，达到 95% 扣 15 分。"+
                    (r.MemoryLoss>0?"\n保存工作后关闭暂时不用的程序，再查看「实时性能」。":""),r.MemoryLoss,r.Memory<0)};
            foreach(var row in checks.Where(x=>x.Missing || x.Points!=0))yield return row;
            string count=recommended==0?"暂无推荐清理项":"推荐 "+recommended+" 项"+(recommendedBytes>0?"  ·  "+Format.Size(recommendedBytes):"");
            yield return new Row("垃圾清理",scanIncomplete?"检查未完成":count,
                "发现 "+r.Files+" 个文件，共 "+Format.Size(r.Bytes)+"，空注册表项与疑似残留 "+r.Keys+" 条。\n候选数量不影响评分。点「查看清理结果」核对明细，清理前仍需确认。");
            foreach(var row in checks.Where(x=>!x.Missing && x.Points==0))yield return row;
        }
    }

    internal sealed partial class Desktop
    {
        void AddCheckSummary(Sheet ui,CheckSummary summary)
        {
            var report=summary.Report;
            var color=new SolidColorBrush(AccentColor(false));
            var head=new DockPanel{Margin=new Thickness(0,0,0,16)};
            var score=MachineText(summary.ScoreText,33,"#984411",true);
            if(report.Complete)score.Foreground=color;
            score.Margin=new Thickness(0,0,22,0);head.Children.Add(score);
            var info=new StackPanel();
            info.Children.Add(MachineText(summary.Title,17,"#143945",true));
            info.Children.Add(MachineText("检查 "+report.Visited.ToString("N0")+" 处    ·    跳过 "+report.Skipped.ToString("N0")+" 处",13,"#485F6D"));
            head.Children.Add(info);ui.Add(head);
            foreach(var row in summary.Rows())
                AddCheckRow(ui,row,report,color);
            ui.Add(new Border{Height=1,Background=Paint("#DFE7EB"),Margin=new Thickness(0,0,0,10)});
            ui.Note("点开各项可查看依据和建议。本次体检未删除文件或安装驱动。");
        }

        static string CheckIcon(string name)
        {
            switch(name)
            {
                case "设备驱动":return "M4 4H16V16H4Z M7 7H13V13H7Z M7 1V4M13 1V4M7 16V19M13 16V19M1 7H4M1 13H4M16 7H19M16 13H19";
                case "磁盘空间":return "M2 12L5 4H15L18 12V17H2Z M2 12H18M5 14.5H6M9 14.5H10";
                case "系统事件":return "M1 10H5L8 3L12 17L15 10H19";
                case "内存占用":return "M1 5H19V14H1Z M5 9V10M10 9V10M15 9V10M4 14V17M8 14V17M12 14V17M16 14V17";
                default:return "M12 8L18 2M8 7L14 13M9 8L2 11L4 14L2 16Q7 19 13 17L14 13M8 17L9 14";
            }
        }
        void AddCheckRow(Sheet ui,CheckSummary.Row row,CheckReport report,Brush color)
        {
            ui.Add(new Border{Height=1,Background=Paint("#DFE7EB")});
            var b=new Button{Height=50,Style=(Style)win.FindResource("Quiet"),Padding=new Thickness(0)};
            var surface=new DockPanel();
            surface.SetBinding(FrameworkElement.WidthProperty,new Binding("ActualWidth"){Source=b});
            b.Content=surface;
            surface.Children.Add(new Path{Style=(Style)win.FindResource("Icon"),Data=Geometry.Parse(CheckIcon(row.Name)),
                Stroke=color,Margin=new Thickness(6,0,12,0)});
            surface.Children.Add(MachineText(row.Name,15,"#143945",true));
            var arrow=MachineText("›",21,"#526974");
            arrow.Margin=new Thickness(14,0,8,0);DockPanel.SetDock(arrow,Dock.Right);surface.Children.Add(arrow);
            string loss=report.Complete && row.Points>0?"    ·    扣 "+row.Points+" 分":"";
            var label=MachineText(row.Value+loss,14,row.Missing || row.Points>0?"#984411":"#485F6D");
            label.TextAlignment=TextAlignment.Right;surface.Children.Add(label);
            ui.Add(b);
            var explain=MachineText(row.Detail,13,"#485F6D");
            explain.Margin=new Thickness(38,0,8,12);explain.LineHeight=21;explain.Visibility=Visibility.Collapsed;
            ui.Add(explain);
            string topic=row.Name+"，"+row.Value+loss;
            AutomationProperties.SetName(b,topic+"，展开详情");
            bool loaded=false;
            b.Click+=async delegate {
                bool open=explain.Visibility!=Visibility.Visible;
                explain.Visibility=open?Visibility.Visible:Visibility.Collapsed;
                arrow.Text=open?"⌄":"›";
                AutomationProperties.SetName(b,topic+(open?"，收起详情":"，展开详情"));
                if(open)explain.BringIntoView();
                if(!open || loaded || row.Name!="系统事件" || report.Events<=0)return;
                loaded=true;
                explain.Text=row.Detail+"\n正在核对体检时段的系统日志…";
                string more=await Task.Run(()=>HealthEvents.Describe(report));
                if(ui.Dialog.IsVisible)explain.Text=row.Detail+"\n"+more;
            };
        }
    }
}
