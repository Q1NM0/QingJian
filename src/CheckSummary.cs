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
    // Per-check data flows straight from the worker to the results page. The persisted
    // score may already be stale or belong to a simultaneous scheduled check.
    internal sealed class CheckSummary
    {
        internal sealed class Row
        {
            internal HealthMetric Metric;
            internal string Name,Value,Detail;
            internal int Points;
            internal bool Missing;
            internal Row(HealthMetric metric,string value,string detail,int points=0,bool missing=false)
            {
                Metric=metric;Name=HealthReview.Name(metric);Value=value;Detail=detail;Points=points;Missing=missing;
            }
        }

        internal CheckReport Report {get;private set;}
        internal CheckReport Previous;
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
            Report.DiskIncomplete=diskIncomplete=Report.Partial=true;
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
                return issues.Count==0?"本次体检未扣分":issues.Count==1?issues[0]:"发现 "+issues.Count+" 类问题";
            }
        }
        internal IEnumerable<Row> Rows()
        {
            var r=Report;
            var checks=new[]{
                new Row(HealthMetric.Disk,diskIncomplete?"部分磁盘未能读取":r.Free<0?"未能读取":lowest+" 可用 "+r.Free+"%",
                    String.Join("\n",disks)+(r.DiskLoss>0?"\n打开磁盘地图，优先检查大文件。移动或清理前请先备份。":
                    r.Free<0 || diskIncomplete?"\n请确认本地磁盘已连接后重新体检。":"\n可用空间低于 10% 时会扣分。"),r.DiskLoss,r.Free<0 || diskIncomplete),
                new Row(HealthMetric.Drivers,r.Missing<0?"清单不完整":r.Missing>0?r.Missing+" 台设备缺少驱动":"未发现缺少驱动的设备",
                    Devices+"\n在「驱动检测」中查看设备型号和更新。",r.DeviceLoss,r.Missing<0),
                new Row(HealthMetric.Events,r.Events<0?"未能读取":r.Events==0?"近 24 小时无关键事件":
                    r.PowerEvents==r.Events?"Kernel-Power 41  ×  "+r.Events:"近 24 小时 "+r.Events+" 条关键事件",
                    r.Events<0?"未能读取系统日志，请稍后重新体检。":"仅统计近 24 小时，每条关键事件扣 5 分，最多扣 20 分。清理文件不会消除扣分。",r.EventLoss,r.Events<0),
                new Row(HealthMetric.Memory,r.Memory<0?"未能读取":"已使用 "+r.Memory+"%",
                    r.Memory<0?"未能读取内存占用，请稍后重新体检。":"体检时内存占用达到 90% 扣 8 分，达到 95% 扣 15 分。"+
                    (r.MemoryLoss>0?"\n保存工作后关闭暂时不用的程序，再查看「实时性能」。":""),r.MemoryLoss,r.Memory<0)};
            foreach(var row in checks.Where(x=>x.Missing || x.Points!=0).OrderByDescending(x=>x.Points))yield return row;
            string count=recommended==0?"暂无推荐清理项":"推荐 "+recommended+" 项"+(recommendedBytes>0?"  ·  "+Format.Size(recommendedBytes):"");
            yield return new Row(HealthMetric.Cleanup,scanIncomplete?"检查未完成":count,
                "发现 "+r.Files+" 个文件，共 "+Format.Size(r.Bytes)+"，空注册表项与疑似残留 "+r.Keys+" 条。\n候选数量不影响评分。点「查看清理结果」核对明细，清理前仍需确认。");
            foreach(var row in checks.Where(x=>!x.Missing && x.Points==0))yield return row;
        }
    }

    internal sealed partial class Desktop
    {
        CheckSummary activeHealth,healthBeforeDriver;
        CheckSummary.Row[] healthyRows;
        int healthRowHeight;

        void InitHealthPage()
        {
            ActionOf("HealthDone",delegate{Overview(true);});
            ActionOf("HealthDriver",delegate{OpenDriverPage(false);});
            ActionOf("HealthExport",delegate{if(activeHealth!=null)ExportScore(activeHealth.Report);});
            ActionOf("HealthCleanup",delegate{
                if(activeHealth==null)return;
                PresentResults();
            });
            ActionOf("HealthNormal",delegate{
                SetHealthyExpanded(!Get<StackPanel>("HealthHealthy").IsVisible);
            });
            ActionOf("HealthRetry",delegate{
                if(activeHealth==null)return;
                Get<ScrollViewer>("HealthScroll").ScrollToTop();
                RetryHealth(activeHealth.Report,Btn("HealthRetry"),Txt("HealthRetryNote"));
            });
        }

        void HideHealthPage()
        {
            if(activeHealth==null)return;
            activeHealth=null;
            healthyRows=null;
            Show("HealthPage",false);
            Get<StackPanel>("HealthIssues").Children.Clear();
            Get<StackPanel>("HealthHealthy").Children.Clear();
        }

        void SetHealthyExpanded(bool expanded)
        {
            var panel=Get<StackPanel>("HealthHealthy");
            if(expanded && panel.Children.Count==0)
            {
                var color=new SolidColorBrush(AccentColor(false));
                foreach(var row in healthyRows)AddCheckRow(panel,row,activeHealth.Report,color,healthRowHeight);
            }
            Show("HealthHealthy",expanded);
            Btn("HealthNormal").Content=(expanded?"收起":"展开")+" "+healthyRows.Length+" 项正常结果"+(expanded?"    ⌃":"    ›");
        }

        internal void HealthOverview(CheckSummary current)
        {
            DetachResultRows();
            Overview(false);
            activeHealth=current;
            Show("Home",false);Show("Results",false);Show("Toolbar",false);
            var report=current.Report;
            string level=HealthReview.Level(report);
            var color=new SolidColorBrush(AccentColor(false));
            Txt("HealthStatus").Text="体检结果    ·    "+report.Date.ToString("MM-dd HH:mm");
            Txt("HealthPoints").Text=current.ScoreText;
            Txt("HealthPoints").Foreground=report.Complete && level!="需要处理"?color:Paint("#984411");
            Txt("HealthConclusion").Text=report.Complete?level+"    ·    "+current.Title:current.Title;
            string expiry=HealthReview.Expiry(report,DateTime.UtcNow);
            var rows=current.Rows().ToArray();
            Txt("HealthAdvice").Text=!report.Complete?"先核对未完成的项目，再重新体检。":
                rows[0].Metric==HealthMetric.Disk?"先检查空间占用，备份重要文件再移动或清理。":
                rows[0].Metric==HealthMetric.Drivers?"打开驱动检测，核对设备型号和可用驱动。":
                rows[0].Metric==HealthMetric.Events?(report.Events==1 && report.PowerEvents==1?"偶发可先观察。":"请核对系统日志，留意同类事件是否持续出现。"):
                rows[0].Metric==HealthMetric.Memory?"保存工作后关闭不常用的程序，再复查内存。":"四项评分指标均在正常范围内。";
            if(expiry.Length>0)Txt("HealthAdvice").Text+=expiry;
            var delta=HealthReview.Compare(current.Previous,report);
            Txt("HealthDelta").Text=delta;Show("HealthDelta",delta.Length>0);
            Txt("HealthCounts").Text=String.Format("已检查 {0:N0} 处    ·    跳过 {1:N0} 处    ·    {2}",report.Visited,report.Skipped,
                Housekeeping.Enabled?"未清理候选或安装驱动，轻检自身整理见记录":"本次未删除文件或安装驱动");
            Txt("HealthStorage").Text=(current.ScoreNotSaved?"评分未写入数据目录，仍可导出本次结果。":"")+
                (current.HistoryNotSaved?"未能保存体检记录。":"");
            Show("HealthStorage",current.ScoreNotSaved || current.HistoryNotSaved);
            Show("HealthRetry",HealthReview.Plan(report).Any());
            Btn("HealthRetry").IsEnabled=true;
            Show("HealthRetryNote",false);
            healthyRows=rows.Where(x=>!x.Missing && x.Points==0 && x.Metric!=HealthMetric.Cleanup).ToArray();
            healthRowHeight=rows.Count(x=>x.Missing || x.Points>0)>=3?43:54;
            foreach(var row in rows.Except(healthyRows))
                AddCheckRow(Get<StackPanel>("HealthIssues"),row,report,color,healthRowHeight);
            Show("HealthFold",healthyRows.Length>0);
            SetHealthyExpanded(false);
            Show("HealthPage",true);
            Get<ScrollViewer>("HealthScroll").ScrollToTop();
        }

        internal Action<HealthMetric,CheckReport,System.Threading.CancellationToken> HealthProbe=MachineHealth.CheckOne;
        async void RetryHealth(CheckReport report,Button button,TextBlock note)
        {
            if(!button.IsEnabled || !button.IsVisible)return;
            button.IsEnabled=false;
            note.Visibility=Visibility.Visible;
            note.Text="正在复查异常项，不扫描文件和注册表…";
            note.BringIntoView();
            using(var cts=new System.Threading.CancellationTokenSource())
            {
                DependencyPropertyChangedEventHandler leave=delegate{if(!button.IsVisible)cts.Cancel();};
                button.IsVisibleChanged+=leave;
                returningTasks++;
                try
                {
                    string text=await Task.Run(()=>HealthReview.Retry(report,cts.Token,HealthProbe));
                    if(!cts.IsCancellationRequested)note.Text="复查 "+DateTime.Now.ToString("HH:mm")+"    ·    原体检评分和时间保留不变\n"+text;
                }
                catch(OperationCanceledException){}
                catch(Exception){if(!cts.IsCancellationRequested)note.Text="复查未完成，请稍后重试。";}
                finally
                {
                    button.IsVisibleChanged-=leave;
                    returningTasks--;PlanReturn();
                    if(!cts.IsCancellationRequested)button.IsEnabled=true;
                }
            }
        }
        static string CheckIcon(HealthMetric metric)
        {
            switch(metric)
            {
                case HealthMetric.Drivers:return "M4 4H16V16H4Z M7 7H13V13H7Z M7 1V4M13 1V4M7 16V19M13 16V19M1 7H4M1 13H4M16 7H19M16 13H19";
                case HealthMetric.Disk:return "M2 12L5 4H15L18 12V17H2Z M2 12H18M5 14.5H6M9 14.5H10";
                case HealthMetric.Events:return "M1 10H5L8 3L12 17L15 10H19";
                case HealthMetric.Memory:return "M1 5H19V14H1Z M5 9V10M10 9V10M15 9V10M4 14V17M8 14V17M12 14V17M16 14V17";
                default:return "M12 8L18 2M8 7L14 13M9 8L2 11L4 14L2 16Q7 19 13 17L14 13M8 17L9 14";
            }
        }
        void AddCheckRow(StackPanel rows,CheckSummary.Row row,CheckReport report,Brush color,int height)
        {
            if(rows.Children.Count>0 || rows.Name=="HealthHealthy")
                rows.Children.Add(new Border{Height=1,Background=Paint("#DFE7EB")});
            var b=new Button{Height=height,Style=(Style)win.FindResource("Quiet"),Padding=new Thickness(0)};
            var surface=new DockPanel();
            surface.SetBinding(FrameworkElement.WidthProperty,new Binding("ActualWidth"){Source=b});
            b.Content=surface;
            surface.Children.Add(new Path{Style=(Style)win.FindResource("Icon"),Data=Geometry.Parse(CheckIcon(row.Metric)),
                Stroke=color,Margin=new Thickness(6,0,12,0)});
            surface.Children.Add(MachineText(row.Name,15,"#143945",true));
            var arrow=MachineText("›",21,"#526974");
            arrow.Margin=new Thickness(14,0,8,0);DockPanel.SetDock(arrow,Dock.Right);surface.Children.Add(arrow);
            string loss=report.Complete && row.Points>0?"    ·    扣 "+row.Points+" 分":"";
            var label=MachineText(row.Value+loss,14,row.Missing || row.Points>0?"#984411":"#485F6D");
            label.TextAlignment=TextAlignment.Right;surface.Children.Add(label);
            rows.Children.Add(b);
            var panel=new StackPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(38,0,8,12)};
            var explain=MachineText(row.Detail,13,"#485F6D");explain.LineHeight=21;
            panel.Children.Add(explain);
            string tool;
            Action open;
            switch(row.Metric)
            {
                case HealthMetric.Disk:tool="磁盘地图";open=MapPage;break;
                case HealthMetric.Drivers:tool="驱动检测";open=delegate{OpenDriverPage(false);};break;
                case HealthMetric.Events:tool="系统诊断";open=DiagnosticsPage;break;
                case HealthMetric.Memory:tool="实时性能";open=PerformancePage;break;
                default:tool=null;open=null;break;
            }
            if(open!=null)
            {
                var action=new Button{Content=tool+"  ›",Style=(Style)win.FindResource("Link"),
                    HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(-7,4,0,0)};
                action.Click+=delegate{open();};
                panel.Children.Add(action);
            }
            rows.Children.Add(panel);
            string topic=row.Name+"，"+row.Value+loss;
            AutomationProperties.SetName(b,topic+"，展开详情");
            bool loaded=false;
            b.Click+=async delegate{
                bool expanded=panel.Visibility!=Visibility.Visible;
                panel.Visibility=expanded?Visibility.Visible:Visibility.Collapsed;
                arrow.Text=expanded?"⌄":"›";
                AutomationProperties.SetName(b,topic+(expanded?"，收起详情":"，展开详情"));
                if(expanded)panel.BringIntoView();
                if(!expanded || loaded || row.Metric!=HealthMetric.Events || report.Events<=0)return;
                loaded=true;
                explain.Text=row.Detail+"\n正在核对体检时段的系统日志…";
                string more=await Task.Run(()=>HealthEvents.Describe(report));
                if(activeHealth!=null && activeHealth.Report==report)explain.Text=row.Detail+"\n"+more;
            };
        }
    }
}
