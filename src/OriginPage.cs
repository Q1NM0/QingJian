using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace QingJian
{
    internal sealed partial class Desktop
    {
        internal Func<string,Process> LaunchTrace=TraceHost.Start;

        void TraceRemoved(Window owner,IEnumerable<Finding> completed)
        {
            var keys=completed.Where(f=>f.Category==Category.EmptyKey && EmptyKeyScanner.IsApplicationPath(f.Path))
                .OrderBy(f=>f.Path).ToList();
            if(keys.Count==0)return;
            if(keys.Count==1){TracePage(keys[0],owner);return;}
            var select=new Sheet(this,"选择要追踪的空项",610);
            select.Dialog.Owner=owner;
            select.Note("从本次成功删除的空项中选一个，观察哪个进程会重新创建它。");
            var rows=new ListBox{ItemsSource=keys,DisplayMemberPath="Path",SelectedIndex=0,MaxHeight=255,
                Background=Paint("#F1F6F6"),Foreground=Paint("#143945"),FontSize=13};
            select.Add(rows);select.Cancel();
            select.Button("下一步","Main",delegate {if(rows.SelectedItem!=null)select.Dialog.DialogResult=true;});
            if(select.Show())TracePage((Finding)rows.SelectedItem,owner);
        }

        void RecordCreation(Finding f,TraceHost.Creation hit)
        {
            bool known=RegistryOrigin.SafeImage(hit.Image);
            f.OriginLevel=known?"已确认":"无法确定";
            string hint=ctx!=null && ctx.OriginApps!=null?ctx.OriginApps.InstallHint(hit.Image):"";
            f.OriginDetail=hint+"实时捕获    "+hit.When.ToString("yyyy-MM-dd HH:mm:ss")+"    ·    进程 ID "+hit.Pid+"\n"+
                (known?Path.GetFileName(hit.Image)+" 创建了此项\n"+hit.Image+"\n只确认了执行创建的进程，宿主背后的服务或脚本仍需核对。":
                "捕获到创建事件，但无法核实进程路径。进程可能已退出。");
            f.PreserveKey("再次出现","追踪期间发现此路径被重新创建，原扫描结果已过期。已保护，请重新扫描。");
        }
        internal void TracePage(Finding f,Window owner)
        {
            if(f.Category!=Category.EmptyKey || !EmptyKeyScanner.IsApplicationPath(f.Path))return;
            var ui=new Sheet(this,"追踪来源",585);
            ui.Dialog.Owner=owner;
            ui.Note("只看这个路径的新建事件",true);
            ui.Readable(f.Path);
            ui.Note("追踪时长",true);
            var group=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,3,0,12)};
            ui.Add(group);
            int minutes=5;
            var choices=new List<Button>();
            Action<int> choose=delegate(int next){
                minutes=next;
                foreach(var b in choices){
                    bool active=(int)b.Tag==next;
                    b.Style=(Style)win.FindResource(active?"Main":"Btn");
                    b.FontWeight=active?FontWeights.Bold:FontWeights.Normal;
                }
            };
            foreach(int n in new[]{5,10,30})
            {
                int duration=n;
                var b=new Button{Content=n+" 分钟",Tag=n,Height=33,MinWidth=90,Margin=new Thickness(0,0,9,0)};
                b.Click+=delegate{choose(duration);};choices.Add(b);group.Children.Add(b);
            }
            choose(minutes);
            var status=ui.Note("准备就绪",true);
            var note=ui.Note("请先开始追踪，再打开怀疑的软件。只打开已有项不会触发记录，请勿为测试手动删除注册表项。");
            ui.Note("需管理员授权。捕获一次、停止、到时或关窗即结束，不常驻，不修改审核设置。");
            var display=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(250)};
            Stopwatch elapsed=new Stopwatch();
            CancellationTokenSource stop=null;
            bool closed=false;
            Button start=null;
            var close=ui.Button("关闭","Btn",delegate{ui.Dialog.Close();});
            close.IsCancel=true;
            display.Tick+=delegate{
                int seconds=Math.Max(0,minutes*60-(int)elapsed.Elapsed.TotalSeconds);
                status.Text=seconds>0?"正在追踪    ·    剩余 "+(seconds/60).ToString("00")+":"+(seconds%60).ToString("00"):"正在结束追踪…";
            };
            Action cancel=delegate{
                if(stop==null || stop.IsCancellationRequested)return;
                display.Stop();stop.Cancel();
                start.IsEnabled=false;
                status.Text="正在停止追踪…";
            };
            ui.Dialog.Closed+=delegate{closed=true;cancel();display.Stop();};
            start=ui.Button("开始追踪","Main",async delegate{
                if(stop!=null){cancel();return;}
                group.IsEnabled=false;
                stop=new CancellationTokenSource();
                var token=stop.Token;
                status.Text="等待 Windows 授权…";
                note.Text="请核对轻检的管理员提示。取消授权不会启动追踪。";
                start.Content="停止追踪";
                Action ready=delegate{
                    ui.Dialog.Dispatcher.BeginInvoke(new Action(delegate{
                        if(closed || token.IsCancellationRequested || stop==null)return;
                        elapsed.Restart();display.Start();
                        status.Text="正在追踪    ·    剩余 "+minutes.ToString("00")+":00";
                        note.Text="现在可以打开怀疑的软件。只记录首次成功新建，不记录读取或写值。";
                    }));
                };
                try
                {
                    returningTasks++;
                    var hit=await Task.Run(()=>TraceHost.Observe(f.Path,minutes,token,ready,LaunchTrace));
                    if(hit!=null)RecordCreation(f,hit);
                    if(closed && hit!=null && !busy && ctx!=null && ctx.Results.Contains(f))Filter();
                    if(closed)return;
                    if(hit==null)
                    {
                        status.Text=token.IsCancellationRequested?"已停止":"追踪结束";
                        note.Text="未捕获到完整路径的创建事件。软件已提前打开注册表时，Windows 可能只返回相对路径。不能据此判断该项无人使用。";
                    }
                    else
                    {
                        status.Text="创建来源    ·    "+f.OriginLevel+"    ·    追踪已停止";
                        note.Text=f.OriginDetail;
                    }
                }
                catch(Exception e)
                {
                    if(closed)return;
                    var ex=e.GetBaseException();
                    var os=ex as Win32Exception;
                    bool declined=os!=null && os.NativeErrorCode==1223;
                    status.Text=declined?"已取消授权":"未能完成追踪";
                    note.Text=declined?"本次没有开始追踪。":ex is TimeoutException?"等待 Windows 响应超时，请稍后重试。":
                        "请使用同一账户确认管理员权限。"+ex.Message;
                }
                finally
                {
                    display.Stop();stop.Dispose();stop=null;
                    returningTasks--;PlanReturn();
                    group.IsEnabled=true;start.Content="开始追踪";start.IsEnabled=true;
                }
            });
            ui.Show();
        }
    }
}
