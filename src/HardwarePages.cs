using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;

namespace QingJian
{
    internal sealed partial class Desktop
    {
        void HardwarePage()
        {
            MachinePage("硬件检测","本机配置不含产品密钥或设备序列号字段。传感器数据取决于设备和权限，分享前请核对报告。",MachineHealth.Inventory,
                true,"激活设置",delegate {Open("ms-settings:activation");});
        }

        void DiagnosticsPage()
        {
            MachinePage("启动速度与运行诊断","查看最近 5 次启动和近 30 天 Windows 标记的慢启动项。按单次额外耗时排序，各项可能重叠，不能相加。下方列出近 24 小时的异常事件。",
                MachineHealth.Diagnostics,false,"可靠性历史",delegate {Open(Path.Combine(Environment.SystemDirectory,"perfmon.exe"),"/rel");},
                "管理启动应用",delegate{Open("ms-settings:startupapps");});
        }

        void StartupPage()
        {
            MachinePage("启动项管理","这里列出 Windows 报告的登录启动项，同名项合并显示。登记不代表当前启用。点「管理启动应用」在系统中核对和开关，保留不熟悉的项目。",
                MachineHealth.Startup,false,"管理启动应用",delegate {Open("ms-settings:startupapps");},
                "任务管理器  ↗",delegate {Open(Path.Combine(Environment.SystemDirectory,"Taskmgr.exe"));});
        }

        static TextBlock MachineText(string s,double size,string color,bool bold=false)
        {
            return new TextBlock {Text=s,FontSize=size,Foreground=Paint(color),
                FontWeight=bold?FontWeights.DemiBold:FontWeights.Normal,TextWrapping=TextWrapping.Wrap,
                VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,1,0,1)};
        }

        static Border MachinePanel(UIElement child)
        {
            return new Border {Child=child,Background=Paint("#F1F6F6"),CornerRadius=new CornerRadius(9),Padding=new Thickness(13,8,13,8),
                Margin=new Thickness(0,3,6,5)};
        }

        static Grid MachineLine(string left,string right)
        {
            var row=new Grid {Margin=new Thickness(1,6,3,6)};
            row.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(148)});
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var title=MachineText(left,13,"#526974");
            title.Margin=new Thickness(0,0,14,0);
            title.VerticalAlignment=VerticalAlignment.Top; row.Children.Add(title);
            var detail=MachineText(right,13,"#143945",true);Grid.SetColumn(detail,1);row.Children.Add(detail);
            return row;
        }

        static TextBox MachineFilter(Sheet ui,string label)
        {
            var bar=new DockPanel {Margin=new Thickness(0,10,5,11)};
            var caption=MachineText(label,13,"#485F6D",true); caption.Margin=new Thickness(0,0,14,0);
            bar.Children.Add(caption);
            var entry=new TextBox {Padding=new Thickness(8,4,8,4),VerticalContentAlignment=VerticalAlignment.Center,Height=32,
                FontSize=13,MaxLength=120,Foreground=Paint("#143945"),Background=Paint("#F6FAFB"),BorderBrush=Paint("#DAE5E7")};
            System.Windows.Automation.AutomationProperties.SetName(entry,label);
            bar.Children.Add(entry);ui.Add(bar);return entry;
        }

        static ScrollViewer MachineScroll(Sheet ui,StackPanel content,int height)
        {
            var scroll=new ScrollViewer {Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
                Height=Math.Max(145,Math.Min(height,SystemParameters.WorkArea.Height-386))};
            ui.Add(scroll);return scroll;
        }

        void MachinePage(string name,string description,Func<CancellationToken,List<MachineItem>> read,
            bool export,string actionName,Action manage,string extraLabel=null,Action extra=null)
        {
            var ui=new Sheet(this,name,738);
            ui.Note(description);
            var filter=MachineFilter(ui,"筛选名称或内容");
            var rows=new StackPanel();
            var scroll=MachineScroll(ui,rows,360);
            var status=ui.Note("正在读取本机信息…");
            status.Margin=new Thickness(0,9,0,0);
            var current=new List<MachineItem>();
            var when=DateTime.Now;
            var cts=new CancellationTokenSource();
            var token=cts.Token;
            bool reading=false;
            Button save=null;
            ui.Button(actionName+"  ↗","Link",manage);
            if(extra!=null)ui.Button(extraLabel,"Btn",extra);
            Action render=delegate {
                rows.Children.Clear();
                string query=filter.Text.Trim();
                var shown=current.Where(item=>(item.Group+" "+item.Title+" "+item.Detail)
                    .IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0).ToList();
                foreach(var group in shown.GroupBy(x=>x.Group))
                {
                    var title=MachineText(group.Key,14,"#007865",true);
                    title.Margin=new Thickness(0,10,0,4);
                    rows.Children.Add(title);
                    var card=new StackPanel();
                    foreach(var item in group)card.Children.Add(MachineLine(item.Title,item.Detail));
                    rows.Children.Add(MachinePanel(card));
                }
                if(shown.Count==0)rows.Children.Add(MachineText("没有符合条件的项目。",13,"#526974"));
                status.Text=when.ToString("HH:mm:ss")+"  已刷新    ·    共 "+current.Count+" 项，当前显示 "+shown.Count+" 项"+
                    (export?"    ·    导出时包含全部配置":"");
                scroll.ScrollToTop();
            };
            filter.TextChanged+=delegate{if(!reading && current.Count>0)render();};
            if(export)
            {
                save=ui.Button("导出配置","Main",delegate{
                    if(current.Count==0 || reading)return;
                    var dialog=new SaveFileDialog {Filter="离线网页 (*.html)|*.html",DefaultExt=".html",Title="导出本机配置",
                        FileName="轻检-电脑配置-"+when.ToString("yyyyMMdd-HHmmss")+".html",OverwritePrompt=true};
                    if(dialog.ShowDialog(ui.Dialog)!=true)return;
                    try {MachineHealth.Save(dialog.FileName,current,when);ui.Hint("已导出电脑配置，请先核对内容再分享。");}
                    catch(Exception ex){Tell("报告未能保存。\n"+ex.Message);}
                });
                save.IsEnabled=false;
            }
            Button refresh=null;
            Action reload=async delegate {
                if(reading || token.IsCancellationRequested)return;
                reading=true; refresh.IsEnabled=false; filter.IsEnabled=false;
                if(save!=null)save.IsEnabled=false;
                status.Text="正在读取本机信息…";
                rows.Children.Clear();
                var progress=new ProgressBar {IsIndeterminate=true,Height=4,Foreground=Paint("#00846E"),Background=Paint("#D5EFE7"),BorderThickness=new Thickness(0)};
                rows.Children.Add(progress);
                try
                {
                    var data=await Task.Run(()=>read(token),token);
                    token.ThrowIfCancellationRequested();
                    current=data;when=DateTime.Now;render();
                }
                catch(OperationCanceledException){}
                catch(Exception)
                {
                    if(!token.IsCancellationRequested)
                    {
                        current.Clear();rows.Children.Clear();
                        status.Text="无法读取本机信息，请确认 Windows 系统服务或权限后重试。";
                    }
                }
                finally
                {
                    reading=false;
                    if(!token.IsCancellationRequested)
                    {
                        refresh.IsEnabled=true; filter.IsEnabled=true;
                        if(save!=null)save.IsEnabled=current.Count>0;
                    }
                }
            };
            refresh=ui.Button("刷新","Btn",reload);
            ui.Cancel();
            ui.Dialog.Loaded+=delegate {reload();};
            ui.Dialog.Closed+=delegate {cts.Cancel();cts.Dispose();};
            ui.Show();
        }

        sealed class UsageTile
        {
            internal readonly TextBlock Value,Note;
            internal readonly ProgressBar Bar;
            internal readonly Border Box;
            internal UsageTile(string label)
            {
                var panel=new StackPanel();
                panel.Children.Add(MachineText(label,13,"#526974",true));
                Value=MachineText("—",24,"#006651",true);
                Value.Margin=new Thickness(0,4,0,7);panel.Children.Add(Value);
                Bar=new ProgressBar {Minimum=0,Maximum=100,Height=5,Foreground=Paint("#00846E"),Background=Paint("#D5E6E5"),BorderThickness=new Thickness(0)};
                panel.Children.Add(Bar);
                Note=MachineText("正在采样…",12,"#526974");Note.Margin=new Thickness(0,7,0,0);
                panel.Children.Add(Note);
                Box=MachinePanel(panel);
            }
            internal void Set(double? value,string description)
            {
                Value.Text=value.HasValue?value.Value.ToString("0.#")+"%":"—";
                Bar.Value=value??0;
                Note.Text=description;
            }
        }

        static Grid TaskLine(string name,string id,string cpu,string memory,bool header)
        {
            var line=new Grid {Margin=new Thickness(0,header?8:5,8,header?8:5)};
            var fields=new[]{name,id,cpu,memory};
            var widths=new[]{0,80,100,122};
            for(int i=0;i<4;i++)
            {
                line.ColumnDefinitions.Add(new ColumnDefinition{Width=i==0?new GridLength(1,GridUnitType.Star):new GridLength(widths[i])});
                var field=MachineText(fields[i],13,header?"#007865":"#143945",header);
                field.TextWrapping=TextWrapping.NoWrap;field.TextTrimming=TextTrimming.CharacterEllipsis;
                field.TextAlignment=i==0?TextAlignment.Left:TextAlignment.Right;
                if(i==0)field.ToolTip=fields[0];
                Grid.SetColumn(field,i);line.Children.Add(field);
            }
            return line;
        }

        void PerformancePage()
        {
            var ui=new Sheet(this,"性能监控",748);
            var tiles=new UniformGrid {Columns=3};
            UsageTile cpu=new UsageTile("处理器"),memory=new UsageTile("物理内存"),gpu=new UsageTile("图形处理器");
            tiles.Children.Add(cpu.Box);tiles.Children.Add(memory.Box);tiles.Children.Add(gpu.Box);ui.Add(tiles);
            var query=MachineFilter(ui,"筛选进程名或 PID");
            ui.Add(TaskLine("运行中的进程","PID","CPU","内存工作集",true));
            var rows=new StackPanel();
            var scroll=MachineScroll(ui,rows,226);
            var status=ui.Note("正在采样，首次 CPU 占用需要两次读数。");
            ui.Note("图形负载为最忙引擎的估算值。受限进程和不支持的指标显示为横线。");
            var cts=new CancellationTokenSource(); var token=cts.Token;
            UsageSample latest=null;
            bool byCpu=true,paused=false;
            Action render=delegate {
                if(latest==null)return;
                string key=query.Text.Trim();
                var matches=latest.Processes.Values.Where(p=>p.Name.IndexOf(key,StringComparison.OrdinalIgnoreCase)>=0 ||
                    p.Pid.ToString().Contains(key)).ToList();
                var sorted=byCpu?matches.OrderByDescending(p=>p.Cpu??-1).ThenByDescending(p=>p.Memory):
                    matches.OrderByDescending(p=>p.Memory).ThenByDescending(p=>p.Cpu??-1);
                double pos=scroll.VerticalOffset;
                rows.Children.Clear();
                foreach(var p in sorted.Take(30))rows.Children.Add(TaskLine(p.Name,p.Pid.ToString(),
                    p.Cpu.HasValue?p.Cpu.Value.ToString("0.0")+"%":"—",Format.Size(p.Memory),false));
                scroll.ScrollToVerticalOffset(pos);
                status.Text=(paused?"已暂停":"实时采样")+"    ·    按 "+(byCpu?"CPU":"内存")+" 排序    ·    匹配 "+matches.Count+" 个，显示前 "+Math.Min(30,matches.Count)+" 个";
            };
            query.TextChanged+=delegate{scroll.ScrollToTop();render();};
            Button order=null,pause=null;
            order=ui.Button("按内存排序","Btn",delegate{
                byCpu=!byCpu;order.Content=byCpu?"按内存排序":"按 CPU 排序";scroll.ScrollToTop();render();
            });
            pause=ui.Button("暂停","Btn",delegate{
                paused=!paused;pause.Content=paused?"继续":"暂停";render();
            });
            ui.Button("任务管理器  ↗","Link",delegate{Open(Path.Combine(Environment.SystemDirectory,"Taskmgr.exe"));});
            ui.Cancel();
            ui.Dialog.Loaded+=async delegate {
                while(!token.IsCancellationRequested)
                {
                    try
                    {
                        if(!paused)
                        {
                            var reading=await Task.Run(()=>MachineHealth.Sample(latest,token),token);
                            token.ThrowIfCancellationRequested();
                            if(!paused)
                            {
                                bool first=latest==null;
                                latest=reading;
                                cpu.Set(reading.Cpu,first?"等待第二次读数":reading.Cpu.HasValue?Environment.ProcessorCount+" 个逻辑处理器":"本次未取得");
                                memory.Set(reading.Memory,reading.MemoryDetail);
                                gpu.Set(reading.Gpu,reading.Gpu.HasValue?"最忙引擎":"计数器不可用");
                                render();
                            }
                        }
                    }
                    catch(OperationCanceledException){return;}
                    catch(Exception){if(!token.IsCancellationRequested)status.Text="本次采样未完成，将自动重试。";}
                    try {await Task.Delay(1400,token);}
                    catch(OperationCanceledException){return;}
                }
            };
            ui.Dialog.Closed+=delegate {cts.Cancel();cts.Dispose();};
            ui.Show();
        }
    }
}
