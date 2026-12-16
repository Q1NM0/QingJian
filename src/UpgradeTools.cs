using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Win32;

namespace QingJian
{
    internal sealed partial class Desktop
    {
        void SystemProtection()
        {
            Open(Path.Combine(Environment.SystemDirectory,"SystemPropertiesProtection.exe"));
        }
        void DriverManager()
        {
            Open(Path.Combine(Environment.SystemDirectory,"mmc.exe"),"\""+Path.Combine(Environment.SystemDirectory,"devmgmt.msc")+"\"");
        }
        string SaveDriverAction(string message)
        {
            try {UpgradeInfo.WriteHistory(UpgradeInfo.HistoryPath,message);return "";}
            catch(Exception e){return "\n未能保存驱动历史。"+e.Message;}
        }
        void DriverHistoryPage(Window owner)
        {
            var ui=new Sheet(this,"驱动操作历史",665);ui.Dialog.Owner=owner;
            ui.Note("显示当前账户最近 100 条轻检驱动安装、备份与恢复记录。Windows 自己安装的更新请查看系统更新历史。");
            var body=ui.Readable("正在读取…",285);
            ui.Note(UpgradeInfo.HistoryPath,true);
            ui.Dialog.Loaded+=async delegate
            {
                try{body.Text=await Task.Run(()=>UpgradeInfo.ReadHistory(UpgradeInfo.HistoryPath));}
                catch(Exception e){body.Text="未能读取历史记录。"+e.Message;}
            };
            ui.Cancel();
            ui.Button("系统更新历史  ↗","Btn",delegate{Open("ms-settings:windowsupdate-history");});
            ui.Show();
        }
        void DriverTools()
        {
            if(driverWorking||busy)return;
            var ui=new Sheet(this,"驱动工具",692);
            var brand=UpgradeInfo.Brand();
            ui.Note(brand==""?"未能识别整机或主板型号。":brand,true);
            var state=ui.Note("正在检查本机还原点…");
            ui.Dialog.Loaded+=async delegate{state.Text=await Task.Run(()=>UpgradeInfo.RestoreState());};
            ui.Row("硬件分类与异常诊断","按显卡、主板、音频、网卡等查看驱动和处理建议。",delegate{DriverGroups(ui.Dialog,brand,false);});
            ui.Row("厂商官方驱动渠道","按电脑、主板和设备品牌优先列出相关官网。",delegate{DriverGroups(ui.Dialog,brand,true);});
            ui.Row("备份第三方驱动","选择保存位置，使用 Windows 导出并创建 SHA-256 校验清单。",delegate{BackupDrivers(ui.Dialog);});
            ui.Row("从备份恢复","选择本机导出的备份和一个驱动包，由 Windows 判断是否适用。",delegate{RecoverDrivers(ui.Dialog);});
            ui.Row("驱动操作历史","查询当前账户的更新、备份、恢复和失败记录。",delegate{DriverHistoryPage(ui.Dialog);});
            ui.Row("系统保护与还原点","检查系统保护、创建还原点，或在 Windows 中查看恢复选项。",SystemProtection);
            ui.Row("无法启动设备或更新后异常","保存工作，按 Windows 提示重启。仍异常时打开设备属性，检查「驱动程序」中能否回退。",DriverManager);
            ui.Cancel();ui.Show();
        }
        void DriverGroups(Window owner,string brand,bool vendors)
        {
            var ui=new Sheet(this,vendors?"厂商官方驱动渠道":"硬件分类与异常诊断",720);ui.Dialog.Owner=owner;
            var state=ui.Note("正在读取本机设备清单…");
            var body=new StackPanel();
            ui.Add(body);
            var cts=new CancellationTokenSource();
            bool read=false;
            ui.Dialog.Closed+=delegate{if(read)cts.Dispose();else cts.Cancel();};
            ui.Dialog.Loaded+=async delegate
            {
                InventoryResult local;
                try {local=await Task.Run(()=>DriverInventory.Read(cts.Token));}
                catch(OperationCanceledException){return;}
                catch(Exception){local=new InventoryResult();local.Warnings.Add("未取得本机设备清单。");}
                finally{read=true;if(!ui.Dialog.IsVisible)cts.Dispose();}
                if(!ui.Dialog.IsVisible)return;
                if(vendors)
                {
                    string devices=brand+" "+String.Join(" ",local.Devices.Select(d=>d.Vendor+" "+d.Name));
                    state.Text=(brand==""?"请核对设备型号。":brand+"。")+" 仅按品牌排序。打开官网后请自行核对型号和系统版本。轻检不会发送设备清单或直接下载厂商安装程序。";
                    foreach(var source in UpgradeInfo.Sources.OrderByDescending(s=>s.Match(devices)))
                    {
                        var item=source;
                        ui.Row(source.Name+(source.Match(devices)?"    ·    检测到相关品牌":""),new Uri(source.Url).Host,
                            delegate{Open(item.Url);});
                    }
                    return;
                }
                var rows=local.Devices;
                state.Text="本机设备 "+rows.Count+" 个    ·    状态提示 "+rows.Count(d=>d.ProblemCode.GetValueOrDefault()!=0)+" 个。 "+
                    String.Join(" ",local.Warnings);
                var groups=new List<string>{"全部设备","仅看状态提示"};
                groups.AddRange(rows.Select(UpgradeInfo.Category).Distinct().OrderBy(x=>x));
                var categories=new ComboBox{ItemsSource=groups,SelectedIndex=0,Height=34,Padding=new Thickness(8,5,0,0),Margin=new Thickness(0,6,0,8)};
                var list=new ListBox{Height=234,Padding=new Thickness(4),FontSize=13};
                var details=ui.Readable("选择设备查看状态和处理建议。",116);
                body.Children.Add(categories);body.Children.Add(list);
                DeviceDriver[] current=new DeviceDriver[0];
                list.SelectionChanged+=delegate
                {
                    int i=list.SelectedIndex;
                    if(i<0 || i>=current.Length){details.Text="没有符合条件的设备。";return;}
                    var d=current[i];
                    details.Text=d.Name+"    ·    "+DriverPolicy.Label(d)+"\r\n"+
                        DriverRow.Join(d.Vendor,DriverPolicy.Val(d.Version),DriverPolicy.Date(d.Date),d.Inf)+"\r\n"+UpgradeInfo.Advice(d.ProblemCode);
                };
                Action rebuild=delegate
                {
                    int index=categories.SelectedIndex;
                    if(index<0)return;
                    current=rows.Where(d=>index==0 || (index==1?d.ProblemCode.GetValueOrDefault()!=0:UpgradeInfo.Category(d)==groups[index])).ToArray();
                    list.ItemsSource=current.Select(d=>DriverRow.Join(UpgradeInfo.Category(d),d.Name,DriverPolicy.Val(d.Version),
                        d.ProblemCode.GetValueOrDefault()!=0?"代码 "+d.ProblemCode:"")).ToArray();
                    if(current.Length!=0)list.SelectedIndex=0;
                    else details.Text="没有符合条件的设备。";
                };
                categories.SelectionChanged+=delegate{rebuild();};rebuild();
            };
            ui.Cancel();
            if(!vendors)ui.Button("设备管理器  ↗","Btn",DriverManager);
            ui.Show();
        }
        // Keep the selected files open for reading until Windows finishes. An active
        // installation must not be terminated by closing the progress window.
        T UpgradeTask<T>(Window owner,string label,string note,Func<T> work)
        {
            var ui=new Sheet(this,label,540);ui.Dialog.Owner=owner;
            ui.Note(note);
            ui.Add(new ProgressBar{Height=5,IsIndeterminate=true,Margin=new Thickness(0,14,0,0),Foreground=Paint("#00846E")});
            bool done=false,started=false;
            Exception error=null;T value=default(T);
            ui.Dialog.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs args){if(!done)args.Cancel=true;};
            ui.Dialog.Loaded+=async delegate
            {
                if(started)return;
                started=true;
                try{value=await Task.Run(work);}
                catch(Exception e){error=e;}
                finally{done=true;ui.Dialog.DialogResult=true;}
            };
            ui.Show();
            if(error!=null)throw error;
            return value;
        }
        void BackupDrivers(Window owner)
        {
            try
            {
                string parent;
                using(var pick=new System.Windows.Forms.FolderBrowserDialog{Description="选择本机保存位置，将新建独立的驱动备份文件夹。"})
                {
                    var handle=new System.Windows.Forms.NativeWindow();
                    handle.AssignHandle(new WindowInteropHelper(owner).Handle);
                    try {if(pick.ShowDialog(handle)!=System.Windows.Forms.DialogResult.OK)return;parent=pick.SelectedPath;}
                    finally{handle.ReleaseHandle();}
                }
                UpgradeBackup.RequireLocal(parent,true);
                string root=Path.Combine(parent,"QingJian-Drivers-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N").Substring(0,8));
                if(root.Length>145)throw new IOException("请选择层级更浅的本机目录，为驱动包文件名留出空间。");
                var confirm=new Sheet(this,"确认备份第三方驱动",600);confirm.Dialog.Owner=owner;
                confirm.Note("将以管理员权限运行 Windows PnPUtil 导出驱动存储中的第三方包，可能占用数 GB 空间。不会安装或删除驱动。");
                confirm.Note("备份位置",true);confirm.Readable(root);
                confirm.Note("请选用本机可信目录。备份不包含 Windows 自带驱动、配套应用或系统还原点。导出及校验可能需要几分钟。");
                confirm.Cancel("取消");confirm.Button("确认导出","Main",delegate{confirm.Dialog.DialogResult=true;});
                if(!confirm.Show())return;
                string status=UpgradeTask(owner,"正在备份驱动","请在 Windows 提示时核对权限。正在导出并计算校验值，完成前请勿退出。",delegate
                {
                    UpgradeBackup.RequireLocal(parent,true);
                    if(Directory.Exists(root))throw new IOException("目标目录已存在，请重试。");
                    Directory.CreateDirectory(root);
                    if(Directory.EnumerateFileSystemEntries(root).Any())throw new IOException("目标目录不是空目录。");
                    UpgradeBackup.Run(true,root);
                    int count=UpgradeBackup.Index(root);
                    return "已导出并校验 "+count+" 个 INF 条目。请保留完整目录和校验清单。\n"+root;
                });
                Tell(status+SaveDriverAction(status));
            }
            catch(OperationCanceledException e){Tell(e.Message);}
            catch(Exception e){string msg="备份未完成。"+e.Message;Tell(msg+SaveDriverAction(msg));}
        }
        void RecoverDrivers(Window owner)
        {
            if(restartNeeded){Tell("Windows 已提示需要重启。请先保存工作并手动重启，再恢复驱动。");return;}
            try
            {
                var pick=new OpenFileDialog{Title="选择轻检导出的校验清单",Filter="轻检驱动备份|"+UpgradeBackup.IndexFile,CheckFileExists=true};
                if(pick.ShowDialog(owner)!=true)return;
                var list=UpgradeBackup.Read(pick.FileName);
                var ui=new Sheet(this,"从备份中选择一个驱动",685);ui.Dialog.Owner=owner;
                ui.Note("请仅使用本人在这台电脑上导出的可信备份。SHA-256 用于核对文件变化，无法证明备份的来源。");
                var search=new TextBox{Height=33,Padding=new Thickness(6),Margin=new Thickness(0,3,0,6)};
                ui.Note("按 INF 文件名筛选    ·    "+list.Count+" 项",true);
                ui.Add(search);
                var box=new ListBox{ItemsSource=list,Height=219,FontSize=13,Padding=new Thickness(4)};
                ui.Add(box);
                search.TextChanged+=delegate{box.ItemsSource=list.Where(p=>p.ToString().IndexOf(search.Text.Trim(),StringComparison.OrdinalIgnoreCase)>=0).ToList();};
                ui.Cancel();
                var check=ui.Button("校验所选驱动","Main",delegate{ui.Dialog.DialogResult=true;});check.IsEnabled=false;
                box.SelectionChanged+=delegate{check.IsEnabled=box.SelectedItem!=null;};
                if(!ui.Show())return;
                var package=(UpgradeBackup.Package)box.SelectedItem;
                string point="",details="";
                using(var lease=UpgradeTask(owner,"正在校验备份","正在检查驱动文件、校验值和还原点，不会安装驱动。",delegate
                {
                    point=UpgradeInfo.RestoreState();
                    var locked=UpgradeBackup.Verify(package);
                    try{details=UpgradeBackup.Details(package);return locked;}
                    catch {locked.Dispose();throw;}
                }))
                {
                    var confirm=new Sheet(this,"确认恢复驱动",665);confirm.Dialog.Owner=owner;
                    confirm.Note("将以管理员权限调用 Windows PnPUtil，把此包加入驱动存储并尝试安装到所有匹配的设备。Windows 会选择适用版本，不会强制降级。",true);
                    confirm.Readable(package.Inf+"\r\n"+details+"\r\nSHA-256    "+package.Hash,164);
                    confirm.Note(point);
                    confirm.Note("请保存工作并接通电源。网络、声音或画面可能短暂中断。建议先创建还原点。");
                    var sure=new CheckBox{Content="已核对备份来源和设备，确认尝试恢复此驱动",Style=(Style)win.FindResource("Check"),Margin=new Thickness(0,9,0,4),Padding=new Thickness(8,0,0,0)};
                    confirm.Add(sure);
                    confirm.Cancel("取消");
                    confirm.Button("系统保护  ↗","Btn",SystemProtection);
                    var apply=confirm.Button("确认恢复","Main",delegate{if(sure.IsChecked==true)confirm.Dialog.DialogResult=true;});
                    apply.IsEnabled=false;sure.Click+=delegate{apply.IsEnabled=sure.IsChecked==true;};
                    if(!confirm.Show() || sure.IsChecked!=true)return;
                    int code=UpgradeTask(owner,"正在恢复驱动","Windows 正在处理所选驱动，请勿关机或重启。",delegate{
                        lease.Recheck(package);
                        return UpgradeBackup.Run(false,package.Inf);
                    });
                    bool reboot=code==3010;
                    restartNeeded|=reboot;
                    string status="Windows 已处理 "+Path.GetFileName(package.Inf)+"。"+(reboot?"请手动重启，再核对版本。":"请刷新设备清单核对实际启用的版本。");
                    inventoryWhen=DateTime.MinValue;
                    if(Get<Grid>("DriverPage").IsVisible)InvalidateDrivers("驱动恢复已执行",status);
                    Tell(status+SaveDriverAction("驱动恢复    "+status));
                }
            }
            catch(OperationCanceledException e){Tell(e.Message);}
            catch(Exception e)
            {
                string message="未能确认驱动恢复成功。"+e.Message+"\n请打开设备管理器核对版本和状态。";
                Tell(message+SaveDriverAction(message));
            }
        }
    }
}
