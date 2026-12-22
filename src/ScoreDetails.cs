using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace QingJian
{
    internal sealed partial class Desktop
    {
        void StartHealthCheck()
        {
            Overview(false);ToHome();RunScan(null,false,true);
        }

        void AddHealthRetry(Sheet ui,CheckReport data)
        {
            if(data==null || !HealthReview.Plan(data).Any())return;
            var result=ui.Note("");
            result.Visibility=Visibility.Collapsed;
            Button retry=null;
            retry=ui.Button("只复查异常项","Link",delegate{RetryHealth(data,retry,result);});
            retry.ToolTip="只检查异常或未能读取的评分项，不扫描文件、注册表，不改动原体检评分。";
        }

        void ShowScoreDetails()
        {
            var data=displayedScore;
            var ui=new Sheet(this,"体检评分明细",610);
            if(data==null || !data.Complete)
            {
                ui.Note(data==null?"还没有体检记录":"本次未评分",true);
                if(data==null)ui.Note("先运行一次体检，查看磁盘、驱动、系统事件和内存的检查结果。");
                else
                {
                    var missing=new List<string>();
                    if(data.Free<0)missing.Add("磁盘空间");
                    if(data.Missing<0)missing.Add("设备驱动");
                    if(data.Events<0)missing.Add("系统事件");
                    if(data.Memory<0)missing.Add("内存占用");
                    if(missing.Count>0)ui.Note("未能读取"+string.Join("、",missing)+"。");
                    if(data.Partial)ui.Note("上次检查未完整完成。请确认磁盘和设备连接正常后重新体检。");
                }
                ui.Note("体检只做检查，不会自动清理或安装驱动。");
                AddHealthRetry(ui,data);
                ui.Cancel();
                ui.Button("一键体检","Main",delegate{ui.Dialog.DialogResult=true;});
                if(ui.Show())StartHealthCheck();
                return;
            }

            int loss=100-data.Score;
            var summary=new DockPanel();
            var score=MachineText(data.Score+" 分",26,"#15575D",true);
            score.Foreground=new SolidColorBrush(AccentColor(false));
            score.Margin=new Thickness(0,0,16,0);
            summary.Children.Add(score);
            var stamp=new StackPanel();
            stamp.Children.Add(MachineText(loss==0?"四项检查均未扣分":"满分 100 分，共扣 "+loss+" 分",15,"#143945",true));
            stamp.Children.Add(MachineText("上次体检    "+data.Date.ToString("yyyy-MM-dd HH:mm"),13,"#485F6D"));
            summary.Children.Add(stamp);
            ui.Add(MachinePanel(summary));
            AddHealthRetry(ui,data);

            Action next=null;
            var normal=new List<string>();
            Action<string,int,string,string,string,Action> item=delegate(string name,int points,string value,string advice,string tool,Action open){
                if(points==0){normal.Add(name+"    "+value);return;}
                var row=new DockPanel {Margin=new Thickness(0,12,0,3)};
                var go=new Button {Style=(Style)win.FindResource("Link"),Content=tool+"  ›",Height=30};
                go.Click+=delegate{next=open;ui.Dialog.DialogResult=true;};
                DockPanel.SetDock(go,Dock.Right);row.Children.Add(go);
                row.Children.Add(MachineText(name,15,"#143945",true));
                var cost=MachineText("扣 "+points+" 分",14,"#984411",true);
                cost.Margin=new Thickness(14,0,0,0);row.Children.Add(cost);
                ui.Add(row);
                ui.Note(value,true).Margin=new Thickness(0,0,0,2);
                ui.Note(advice);
            };
            item("系统事件",data.EventLoss,"体检前 24 小时检出 "+data.Events+" 条系统关键事件",
                "每条扣 5 分，最多扣 20 分。普通错误和警告不扣分。","系统诊断",DiagnosticsPage);
            if(data.EventLoss>0)
            {
                var log=MachineText("正在核对体检时段的系统日志…",13,"#143945");
                log.LineHeight=22;
                ui.Add(MachinePanel(log));
                ui.Dialog.Loaded+=async delegate{
                    string details=await Task.Run(()=>HealthEvents.Describe(data));
                    if(ui.Dialog.IsVisible)log.Text=details;
                };
            }
            item("磁盘空间",data.DiskLoss,"各盘中最低可用空间为 "+data.Free+"%",
                "低于 10% 扣 15 分，低于 5% 扣 30 分。用「磁盘地图」找出占用较大的文件，先备份，再移动或清理，尽量留出 10% 以上的空间。","磁盘地图",MapPage);
            item("设备驱动",data.DeviceLoss,data.Missing==0?"未发现缺少驱动的设备":data.Missing+" 台设备缺少驱动",
                "每台扣 10 分，最多扣 30 分。在「驱动更新」核对缺驱动的设备和型号，优先使用 Windows 更新或厂商提供的驱动。","驱动更新",delegate{OpenDriverPage(false);});
            item("内存占用",data.MemoryLoss,"体检时已用 "+data.Memory+"%",
                "达到 90% 扣 8 分，达到 95% 扣 15 分。用「实时性能」查看负载，保存工作并关闭暂时不用的程序，等占用稳定后再体检。","实时性能",PerformancePage);
            if(normal.Count>0)
            {
                ui.Note("未扣分项目",true);
                foreach(string line in normal) ui.Note(line);
            }
            ui.Add(new Border{Height=1,Background=Paint("#DFE7EB"),Margin=new Thickness(0,10,0,7)});
            ui.Note("分数反映上次体检时的状态。垃圾文件和注册表候选数量不影响评分。");
            ui.Cancel();
            ui.Button("重新体检","Main",delegate{next=StartHealthCheck;ui.Dialog.DialogResult=true;});
            if(ui.Show() && next!=null)next();
        }
    }
}
