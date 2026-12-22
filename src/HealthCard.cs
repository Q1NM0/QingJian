using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace QingJian
{
    // Keep reports numeric. Never parse or forward raw inventory, logs, names or file paths.
    internal sealed class CheckReport
    {
        internal int Missing=-1,Memory=-1,Free=-1,Events=-1,Devices=-1;
        internal int PowerEvents=-1;
        // Live check only. Do not retain event timestamps or drive identities in the saved score.
        internal DateTime? LastEventUtc;
        internal bool DiskIncomplete;
        internal int Visited,Files,Keys,Skipped;
        internal long Bytes;
        internal bool Partial;
        internal DateTime Date=DateTime.Now;
        internal bool Complete { get {return !Partial && Missing>=0 && Free>=0 && Memory>=0 && Events>=0;} }
        internal int DiskLoss {get{return Free<0?0:Free<5?30:Free<10?15:0;}}
        internal int DeviceLoss {get{return Missing<0?0:Math.Min(3,Missing)*10;}}
        internal int EventLoss {get{return Events<0?0:Math.Min(4,Events)*5;}}
        internal int MemoryLoss {get{return Memory>=95?15:Memory>=90?8:0;}}
        internal int Score {get{return 100-DiskLoss-DeviceLoss-EventLoss-MemoryLoss;}}
        internal string Title {get{
            if(!Complete)return "有项目未能检查";
            if(DiskLoss>0)return "磁盘空间偏少";
            if(DeviceLoss>0)return "有设备缺少驱动";
            if(EventLoss>0)return "有系统事件待核对";
            if(MemoryLoss>0)return "内存占用偏高";
            return "本次检查状态良好";
        }}
        internal string HomeStatus { get {
            if(!Complete)return "上次体检未完成，暂未评分";
            if(DiskLoss>0)return "磁盘可用空间最低只剩 "+Free+"%";
            if(DeviceLoss>0)return "上次发现 "+Missing+" 台设备缺少驱动";
            if(EventLoss>0)return PowerEvents==Events?"上次检测到 "+Events+" 次非正常关机":"上次检测到 "+Events+" 条系统关键事件";
            if(MemoryLoss>0)return "上次体检时内存占用 "+Memory+"%";
            return "上次体检状态良好";
        }}
        internal string SaveText()
        {
            return String.Join("|",Date.Ticks,Missing,Memory,Free,Events,Devices,Visited,Files,Keys,Skipped,Bytes,Partial?1:0)+
                (PowerEvents>0 && PowerEvents<=Events?"|41="+PowerEvents:"");
        }
        internal static CheckReport Parse(string text)
        {
            var p=text.Trim().Split('|');long ticks,bytes;int value;
            if((p.Length!=12 && p.Length!=13) || !long.TryParse(p[0],out ticks) || ticks<=0 || ticks>DateTime.MaxValue.Ticks ||
                !long.TryParse(p[10],out bytes) || bytes<0 || (p[11]!="0" && p[11]!="1"))return null;
            var values=new int[10];
            for(int i=1;i<10;i++)
            {
                if(!int.TryParse(p[i],out value) || value<(i<6?-1:0) || ((i==2 || i==3) && value>100))return null;
                values[i]=value;
            }
            int power=-1;
            if(p.Length==13 && (!p[12].StartsWith("41=",StringComparison.Ordinal) || !Int32.TryParse(p[12].Substring(3),out power) ||
                power<1 || power>values[4]))return null;
            return new CheckReport{Date=new DateTime(ticks),Missing=values[1],Memory=values[2],Free=values[3],Events=values[4],PowerEvents=power,
                Devices=values[5],Visited=values[6],Files=values[7],Keys=values[8],Skipped=values[9],Bytes=bytes,Partial=p[11]=="1"};
        }
        internal string Advice()
        {
            var items=new List<string>();
            if(!Complete)items.Add("部分数据不可用，暂不评分。可在设备连接正常后重新体检。");
            if(DiskLoss>0)items.Add("优先查看磁盘地图和大文件，清理前核对备份。");
            if(DeviceLoss>0)items.Add("打开驱动更新，核对缺少驱动的设备。");
            if(EventLoss>0)items.Add("打开系统诊断，核对关键事件是否重复出现。");
            if(MemoryLoss>0)items.Add("查看实时性能，确认内存占用较高的程序。");
            if(items.Count==0)items.Add("本次未发现需要优先处理的情况。");
            return String.Join("\r\n",items);
        }
        internal string ExportText()
        {
            string[] rows={
                "轻检 3.4.0   /   诊断摘要     "+Date.ToString("yyyy-MM-dd HH:mm"),
                Complete?"维护参考分    "+Score+" / 100":"部分数据缺失，本次未评分",
                "磁盘最低可用比例    "+(Free<0?"未知":Free+"%")+"    ·    内存占用    "+(Memory<0?"未知":Memory+"%"),
                "设备数    "+(Devices<0?"未知":Devices.ToString())+"    ·    缺少驱动    "+(Missing<0?"未知":Missing.ToString()),
                "近 24 小时系统关键事件    "+(Events<0?"未知":Events.ToString()),
                "检查 "+Visited+" 处    跳过 "+Skipped+" 处",
                "文件候选 "+Files+" 项，共 "+Format.Size(Bytes)+"    注册表候选 "+Keys+" 项",
                "",Advice(),"",
                Complete?"按 100 分起算。空间扣 "+DiskLoss+" 分，驱动扣 "+DeviceLoss+" 分，系统事件扣 "+EventLoss+" 分，内存扣 "+MemoryLoss+" 分。":"",
                "评分只反映检查时的部分状态。文件和注册表候选数量不影响评分。"};
            return String.Join("\r\n",rows);
        }
    }

    internal static partial class MachineHealth
    {
        internal static string CaptureStatus(CheckReport data,CancellationToken token)
        {
            double? load;string memory=ReadMemory(out load);
            if(load.HasValue)data.Memory=(int)Math.Floor(load.Value);
            data.Date=DateTime.Now;
            var system=ReadIssues("System",token,data.Date);
            if(system.Available){data.Events=system.Critical;data.PowerEvents=system.PowerEvents;data.LastEventUtc=system.LastEventUtc;}
            return "物理内存已用 "+memory+"  ·  近 24 小时系统错误和关键事件 "+system.Amount;
        }
    }

    internal sealed partial class Desktop
    {
        const string ScoreFile="check-31.txt";
        CheckReport displayedScore;
        static CheckReport LastScore(){return CheckReport.Parse(SafeStore.Read(ScoreFile));}
        void RenderScore()
        {
            var data=displayedScore=LastScore();
            bool valid=data!=null && data.Complete;
            var details=Btn("ScoreDetails");
            details.ToolTip=valid?"查看扣分原因和处理建议":data==null?"尚未体检，查看体检说明":"查看未评分原因";
            System.Windows.Automation.AutomationProperties.SetName(details,valid?
                "体检评分 "+data.Score+" 分，查看评分明细":details.ToolTip.ToString());
            Show("ScoreArc",valid);Show("PulseIcon",!valid);Show("ScoreNumber",valid);
            if(valid)
            {
                Txt("ScoreLabel").Text=data.Score.ToString();
                var ring=Get<Ellipse>("ScoreArc");
                ring.StrokeDashArray=new DoubleCollection{(Math.PI*159/9)*data.Score/100.0,60};
                AnimateRing(ring);
            }
            Txt("CheckTitle").Text=data!=null?data.HomeStatus:"准备好检查电脑";
            var reason=Btn("CheckReason");
            System.Windows.Automation.AutomationProperties.SetName(reason,Txt("CheckTitle").Text+"，查看评分明细");
            var dot=Get<Ellipse>("FocusDot");
            dot.Fill=data!=null && (!valid || data.Score<100)?Paint("#AD610C"):(Brush)win.FindResource("FocusAccent");
            Txt("CheckHint").Text=data==null?"只做检查，清理前由你确认":"上次体检   "+data.Date.ToString("yyyy-MM-dd HH:mm");
            Txt("HealthStamp").Text=new[]{"极简运行   ·   仅手动检查","轻量运行   ·   关闭窗口即退出","主动提醒   ·   最小化暂停刷新"}[activeMode];
        }
        void DiagnosticPage()
        {
            var data=LastScore();
            if(data==null)
            {
                var ui=new Sheet(this,"诊断报告",540);
                ui.Note("暂无体检记录。先完成一次本机体检，就能预览和导出摘要。不会自动删除文件或安装驱动。");
                ui.Cancel();ui.Button("一键体检","Main",delegate{ui.Dialog.DialogResult=true;});
                if(ui.Show()){Overview(false);ToHome();RunScan(null,false,true);}return;
            }
            ExportScore(data);
        }
        void ExportScore(CheckReport data)
        {
            var ui=new Sheet(this,"导出诊断摘要",630);
            ui.Note("只保存下方内容，不含用户名、设备标识、文件路径、网络地址或原始日志。");
            var report=data.ExportText();
            ui.Readable(report,345);
            ui.Note("评分规则    可用空间低于 10% / 5% 扣 15 / 30 分。缺驱动每台扣 10 分，最多 30 分。关键事件每条扣 5 分，最多 20 分。内存占用达 90% / 95% 扣 8 / 15 分。");
            ui.Cancel();ui.Button("保存到本机","Main",delegate{
                var file=new SaveFileDialog{Title="导出诊断摘要",Filter="文本文档 (*.txt)|*.txt",FileName="轻检诊断-"+data.Date.ToString("yyyyMMdd-HHmm")+".txt",DefaultExt=".txt"};
                if(file.ShowDialog(ui.Dialog)!=true)return;
                try
                {
                    using(var stream=new FileStream(file.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    using(var writer=new StreamWriter(stream,new UTF8Encoding(true)))writer.Write(report);
                    ui.Dialog.DialogResult=true;
                }
                catch(Exception ex){Tell("请使用新的文件名保存。\n"+ex.Message);}
            });
            ui.Show();
        }
    }
}
