using System;
using System.Collections.Generic;
using System.Linq;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Security.Principal;
using Microsoft.Win32;

namespace QingJian
{
    internal sealed class DriverRow : INotifyPropertyChanged
    {
        public DeviceDriver Device;
        public DriverChoice Choice;
        public string Name {get;set;}
        public string Current {get;set;}
        public string Target {get;set;}
        public string SourceLine {get;set;}
        public string Badge {get;set;}
        public bool Selectable {get;set;}
        public bool Flag {get;set;}
        public bool Attention {get;set;}
        public Visibility CheckVisible {get{return Choice!=null ? Visibility.Visible:Visibility.Collapsed;}}
        public Visibility IconVisible {get{return Choice==null ? Visibility.Visible:Visibility.Collapsed;}}
        public string Color {get{return Attention?"#965519":Flag?"#00715D":"#5B707C";}}
        public string Tint {get{return Attention?"#FFF0D7":Flag?"#DDF5EB":"#EEF3F6";}}
        public event PropertyChangedEventHandler PropertyChanged;
        bool selected;
        public bool Selected
        {
            get{return selected;}
            set
            {
                bool next=Selectable && value;
                if(next==selected) return;
                selected=next;
                var action=PropertyChanged;
                if(action!=null)action(this,new PropertyChangedEventArgs("Selected"));
            }
        }
        public bool Problem {get{return Device!=null && Device.ProblemCode.GetValueOrDefault()!=0;}}
        public static string Join(params string[] parts)
        {
            return String.Join("  ·  ",parts.Where(v=>!String.IsNullOrWhiteSpace(v)));
        }
        public bool Matches(string q)
        {
            if(q.Length==0) return true;
            return Join(Name,SourceLine,Current,Target,Badge,Device==null?Choice.DeviceNames:Join(Device.Inf,UpgradeInfo.Category(Device)))
                 .IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0;
        }
    }

    internal sealed partial class Desktop
    {
        bool driverWorking, driverInstalling, reviewOnly, wasResults, wasOverview, driverComplete, restartNeeded;
        int driverTab;
        CancellationTokenSource driverCts;
        readonly string[] driverTabs={"DeviceTab","ProblemTab","OfferTab"};
        readonly List<DriverRow> machineRows=new List<DriverRow>(), offers=new List<DriverRow>();
        readonly List<string> driverHistory=new List<string>();
        readonly HashSet<string> requestedUpdates=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        DateTime inventoryWhen;
        string driverStatus="未联网检查";
        ListBox DriverList {get{return Get<ListBox>("DriverRows");}}
        TextBox DriverSearchBox {get{return Get<TextBox>("DriverQuery");}}
        static bool Admin()
        {
            using(var identity=WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        void InitDrivers()
        {
            ActionOf("DriverBack",delegate {
                if(driverWorking)return;
                if(reviewOnly){win.Close();return;}
                ReleaseDriverRows();
                if(wasOverview){Overview(true);return;}
                Show("DriverPage",false);Show("DriverNav",false);Show("Toolbar",true);Show("OverviewBack",true);
                if(healthBeforeDriver!=null){HealthOverview(healthBeforeDriver);healthBeforeDriver=null;return;}
                Show("Results",wasResults);Show("Home",!wasResults);
            });
            ActionOf("WindowsUpdate",delegate{Open("ms-settings:windowsupdate");});
            ActionOf("DeviceManager",delegate{Open(Path.Combine(Environment.SystemDirectory,"mmc.exe"),
                "\""+Path.Combine(Environment.SystemDirectory,"devmgmt.msc")+"\"");});
            ActionOf("UpdateOptions",delegate{Open("ms-settings:windowsupdate-optionalupdates");});
            ActionOf("DriverRefresh",delegate{CheckDrivers(false);});
            ActionOf("DriverSource",delegate{VendorVersions(null,win);});
            ActionOf("DriverSearch",delegate{CheckDrivers(true);});
            ActionOf("DriverCancel",StopDriverTask);
            ActionOf("DriverInstall",RequestDriverInstall);
            ActionOf("DriverLog",DriverLog);
            ActionOf("DriverExport",ExportDrivers);
            ActionOf("DriverDeselect",delegate{foreach(var row in offers)row.Selected=false;});
            ActionOf("ClearDriverQuery",delegate{DriverSearchBox.Clear();});
            for(int i=0;i<driverTabs.Length;i++)
            {
                int index=i;
                ActionOf(driverTabs[i],delegate{driverTab=index;DriverSearchBox.Clear();RenderDrivers();});
            }
            DriverSearchBox.TextChanged+=delegate{
                Show("DriverHint",DriverSearchBox.Text.Length==0);Show("ClearDriverQuery",DriverSearchBox.Text.Length!=0);
                RenderDrivers();
            };
            DriverList.AddHandler(Button.ClickEvent,new RoutedEventHandler(delegate(object s,RoutedEventArgs e){
                var b=e.OriginalSource as Button;
                if(b!=null && (string)b.Tag=="DriverDetails") DriverDetails((DriverRow)b.DataContext);
            }));
        }

        internal void ReleaseDriverRows()
        {
            if(driverWorking)return;
            var rows=win.FindName("DriverRows") as ListBox;
            if(rows==null)return;
            driverTab=0;driverComplete=false;inventoryWhen=DateTime.MinValue;
            machineRows.Clear();offers.Clear();requestedUpdates.Clear();
            DriverSearchBox.Clear();
            rows.ItemsSource=null;
            // Retain the restart warning and the recent diagnostic text only.
            if(driverHistory.Count>80)driverHistory.RemoveRange(0,driverHistory.Count-80);
        }

        internal void OpenDriverPage(bool only)
        {
            if(busy || driverWorking || Get<Grid>("DriverPage").IsVisible)return;
            reviewOnly=only;
            wasResults=OnScreen("Results");
            wasOverview=Get<UIElement>("Overview").Visibility==Visibility.Visible;
            healthBeforeDriver=activeHealth;
            Overview(false);
            Show("OverviewBack",false);Show("DriverToolsBtn",!only);
            Show("Results",false);Show("Home",false);Show("Toolbar",false);
            Show("DriverPage",true);Show("DriverNav",true);
            Btn("DriverBack").Content=only?"关闭窗口":wasOverview?"返回总览":healthBeforeDriver!=null?"返回体检":"返回清理";
            if(only)win.Title="轻检  ·  驱动更新复核";
            if(inventoryWhen==DateTime.MinValue || only) CheckDrivers(false);
            else RenderDrivers();
        }

        void DriverBanner(string title,string desc)
        {
            Txt("DriverHeading").Text=title;
            Txt("DriverSummary").Text=desc;
            Txt("DriverSummary").ToolTip=desc;
        }
        void Record(string text) { driverHistory.Add(DateTime.Now.ToString("HH:mm:ss")+"    "+text); }
        void DriverBusy(bool active,bool install=false)
        {
            driverWorking=active;driverInstalling=active&&install;
            if(active) driverCts=new CancellationTokenSource();
            else
            {
                if(driverCts!=null)driverCts.Dispose();
                driverCts=null;
            }
            Show("DriverMeter",active);Get<ProgressBar>("DriverMeter").IsIndeterminate=active && CanRefresh;
            Show("DriverSearch",!active);Show("DriverRefresh",!active);Show("DriverCancel",active);
            Btn("DriverCancel").Content=install?"停止后续更新":"停止检查";
            Btn("DriverCancel").IsEnabled=true;
            foreach(var id in new[]{"DriverNav","DriverDeselect","DriverExport","DriverLog","UpdateOptions","DriverRows","DriverQuery","DriverInstall","ClearDriverQuery","DriverSource"})
                Get<UIElement>(id).IsEnabled=!active;
            foreach(var id in driverTabs)Btn(id).IsEnabled=!active;
            if(!active)DriverCounts();
        }
        void StopDriverTask()
        {
            if(driverCts==null)return;
            driverCts.Cancel();
            Btn("DriverCancel").IsEnabled=false;
            Btn("DriverCancel").Content="正在停止…";
            DriverBanner("已请求停止",driverInstalling?"等待当前下载或安装结束，不再开始新的安装。请勿关机。":"正在结束本次检查。");
        }

        async void CheckDrivers(bool online)
        {
            if(driverWorking)return;
            DriverBusy(true);
            CancellationToken token=driverCts.Token;
            DriverBanner(online?"正在检查 Windows 驱动更新":"正在读取本机设备",
                online?"通过此电脑配置的 Windows 更新源查询，尚未下载或安装。":"本机检查不会联网。");
            driverTab=0;
            offers.Clear();machineRows.Clear();driverComplete=false;
            DriverSearchBox.Clear();
            driverStatus=online?"检查中":"未联网检查";
            RenderDrivers();
            InventoryResult local=new InventoryResult();
            string report=null;
            string state="未联网检查";
            List<DriverOffer> found=new List<DriverOffer>();
            bool complete=false;
            try
            {
                local=await Task.Run(()=>DriverInventory.Read(token));
                token.ThrowIfCancellationRequested();
                inventoryWhen=DateTime.Now;
                Record("本机设备 "+local.Devices.Count+" 个，有版本信息 "+local.Devices.Count(d=>!String.IsNullOrEmpty(d.Version))+" 个。");
                foreach(var issue in local.Warnings)Record(issue);
                if(online)
                {
                    var result=await Task.Run(delegate{
                        using(var data=DriverSearch.Search(token))
                        {
                            token.ThrowIfCancellationRequested();
                            return new {Offers=data.Offers.ToList(),Warnings=data.Warnings.ToList(),Complete=data.Complete};
                        }
                    });
                    token.ThrowIfCancellationRequested();
                    found=result.Offers;complete=result.Complete;
                    foreach(string warn in result.Warnings)Record(warn);
                    state=!complete?"联网检查不完整":!local.Complete?"本机清单不完整":"已联网检查";
                    report=!local.Complete?"本机设备或驱动记录不完整，暂不安装。请查看检查记录或打开 Windows 更新。":
                        complete?"Windows 更新提供 "+found.Count+" 个候选包。没有检出更新不代表已是厂商最新版。":
                        "结果不完整，暂不安装。请查看检查记录或打开 Windows 更新。";
                }
                else if(local.Warnings.Count>0)report=local.Warnings[0]+" 详见检查记录。";
            }
            catch(OperationCanceledException){state="检查已停止";report="未确认本机驱动是否有更新，可再次检查。";}
            catch(Exception e){state="检查未完成";report=e.Message+" 请查看检查记录或系统更新。";}
            finally {DriverBusy(false);}
            if(closeAfterCheck){closeAfterCheck=false;win.Close();return;}
            driverStatus=state;
            Record(state+(online && complete?"，候选包 "+found.Count+" 个。":"")+(report==null?"":" "+report));
            DisplayDriverData(local,found,complete);
            if(online && found.Count>0)driverTab=2;
            string title=state;
            if(online && complete && local.Complete)
                title=found.Count==0?"Windows 更新未返回驱动包":"发现 "+found.Count+" 个候选驱动包";
            if(state=="未联网检查")
            {
                title="驱动更新  ·  "+local.Devices.Count.ToString("N0")+" 个本机设备";
                if(report==null)report=reviewOnly?"已打开驱动复核窗口。请联网重新匹配，核对后再确认安装。":
                    "已读取本机设备。点击「联网检查更新」查询此电脑配置的 Windows 更新源。";
            }
            if(restartNeeded)report="系统曾提示需要重启。请先保存工作并手动重启，再检查驱动。";
            DriverBanner(title,report);
            RenderDrivers();
        }

        internal void DisplayDriverData(InventoryResult local,List<DriverOffer> found,bool complete)
        {
            Get<Grid>("DriverPage");
            offers.Clear();machineRows.Clear();driverComplete=complete && local.Complete;
            var linked=new HashSet<DeviceDriver>();
            var enabled=new HashSet<DeviceDriver>();
            var all=found.Select(o=>DriverPolicy.Evaluate(o,local.Devices)).OrderByDescending(c=>c.CanInstall).ToList();
            foreach(var c in all)
            {
                var o=c.Offer;
                bool selectable=c.CanInstall && driverComplete && !restartNeeded;
                foreach(var device in c.Matches){linked.Add(device);if(selectable)enabled.Add(device);}
                var row=new DriverRow {
                    Name=o.Title,Current=c.Current,Target=String.IsNullOrEmpty(c.Target)?DriverPolicy.Date(o.Date):c.Target,
                    SourceLine=DriverRow.Join(o.Optional==true?"可选":null,c.DeviceNames,o.Bytes>0?Format.Size(o.Bytes):""),
                    Badge=selectable?(o.Optional==true?"可选更新":"可更新"):"需核对",
                    Flag=selectable,Attention=!selectable,Choice=c,Selectable=selectable
                };
                if(requestedUpdates.Contains(DriverPolicy.Key(o)))row.Selected=true;
                row.PropertyChanged+=delegate{DriverCounts();};
                offers.Add(row);
            }
            if(driverComplete)requestedUpdates.Clear();
            foreach(var d in local.Devices)
            {
                string label=enabled.Contains(d)?"有可用更新":linked.Contains(d)?"需核对":
                    complete?(!local.Complete || d.HardwareIds.Length==0 || !d.ProblemCode.HasValue || String.IsNullOrWhiteSpace(d.Version)?"未能核实":"未检出更新"):
                    (driverStatus=="未联网检查"?"尚未检查":"待重新检查");
                if(d.ProblemCode==22)label="已禁用";
                else if(d.ProblemCode==28 && !linked.Contains(d))label="缺少驱动";
                else if(d.ProblemCode.GetValueOrDefault()!=0 && !linked.Contains(d))label="设备待查";
                machineRows.Add(new DriverRow {
                    Name=d.Name,Device=d,SourceLine=DriverRow.Join(d.Vendor,d.ClassName,
                        d.ProblemCode.GetValueOrDefault()!=0?"代码 "+d.ProblemCode:""),
                    Current=DriverPolicy.Val(d.Version),Target=DriverPolicy.Date(d.Date),Badge=label,
                    Attention=d.ProblemCode.GetValueOrDefault()!=0 || label=="未能核实" || (linked.Contains(d)&&!enabled.Contains(d)),
                    Flag=enabled.Contains(d)
                });
            }
        }

        void RenderDrivers()
        {
            int flags=machineRows.Count(r=>r.Problem);
            Btn("DeviceTab").Content="本机设备  "+machineRows.Count;
            Btn("ProblemTab").Content="状态提示  "+flags;
            Btn("OfferTab").Content="候选更新  "+(driverComplete || offers.Count>0?offers.Count.ToString():"—");
            for(int i=0;i<3;i++)
            {
                var b=Btn(driverTabs[i]);
                b.Background=i==driverTab?Paint("#D5EFE7"):Brushes.Transparent;
                b.Foreground=i==driverTab?Paint("#006651"):Paint("#425E6A");
                b.FontWeight=i==driverTab?FontWeights.DemiBold:FontWeights.Normal;
            }
            bool candidates=driverTab==2;
            Txt("DriverCol1").Text=candidates?"更新包与匹配设备":"设备与提供商";
            Txt("DriverCol3").Text=candidates?"候选版本 / 日期":"驱动日期";
            string q=DriverSearchBox.Text.Trim();
            var shown=(candidates?offers:machineRows).Where(r=>(driverTab!=1||r.Problem)&&r.Matches(q)).ToList();
            DriverList.ItemsSource=shown;
            if(shown.Count>0)DriverList.ScrollIntoView(shown[0]);
            Txt("DriverEmpty").Text=shown.Count>0?"":driverWorking?"正在检查…":q!=""?"没有匹配的结果。":
                candidates?(driverComplete?"Windows 更新未返回适用的驱动包。":"请点击「联网检查更新」获取结果。"):
                driverTab==1?"当前清单没有设备状态提示。":"没有可用的设备信息，请刷新或查看检查记录。";
            DriverCounts();
        }

        void DriverCounts()
        {
            int count=offers.Count(r=>r.Selected);
            int hidden=driverTab!=2?count:count-offers.Count(r=>r.Selected&&r.Matches(DriverSearchBox.Text.Trim()));
            Txt("DriverSelected").Text=count>0?"已选 "+count+" 个更新  ·  "+
                (offers.Any(r=>r.Selected && r.Choice.Offer.Bytes<=0)?"下载量待定":
                    "最多 "+Format.Size(offers.Where(r=>r.Selected).Sum(r=>r.Choice.Offer.Bytes))):
                driverTab==2?"可勾选 "+offers.Count(r=>r.Selectable)+" 项":
                "有版本信息 "+machineRows.Count(r=>r.Device.Version.Length!=0)+" 个";
            Txt("DriverNote").Text=hidden>0?"有 "+hidden+" 个已选更新不在当前列表。安装前将列出全部选项。":
                driverTab==1?"已禁用的设备也会出现在此处。设备状态提示不一定与驱动版本有关。":
                driverTab==2?"可选驱动不一定适合当前配置。「需核对」项目请在 Windows 更新中处理。":
                "查询范围为本机即插即用设备。Windows 更新可能未收录厂商的最新驱动。";
            Show("DriverDeselect",count>0);
            Btn("DriverInstall").IsEnabled=!driverWorking && count>0 && driverComplete && !restartNeeded;
            Btn("DriverInstall").Content=Admin()?"安装所选驱动":"管理员复核";
            Btn("DriverExport").IsEnabled=!driverWorking && machineRows.Count>0;
            Btn("DriverSource").IsEnabled=!driverWorking && machineRows.Count>0;
        }

        void DriverDetails(DriverRow row)
        {
            if(row==null || driverWorking)return;
            var ui=new Sheet(this,row.Choice==null?"设备与驱动":"驱动更新详情",585);
            ui.Note(row.Name,true);
            if(row.Device!=null)
            {
                DeviceDriver d=row.Device;
                ui.Note("提供商    "+DriverPolicy.Val(d.Vendor)+"     ·     类别    "+DriverPolicy.Val(d.ClassName));
                ui.Note("当前版本    "+row.Current+"     ·     驱动日期    "+row.Target);
                ui.Note("驱动文件    "+DriverPolicy.Val(d.Inf)+"     ·     Windows 签名记录    "+(d.Signed==true?"有":d.Signed==false?"无":"未知"));
                ui.Note(DriverPolicy.Label(d),true);
                if(d.ProblemCode!=0)ui.Note(UpgradeInfo.Advice(d.ProblemCode));
                ui.Note("更新状态    "+row.Badge);
                ui.Note("如更新后出现异常，可在设备属性的「驱动程序」页核对能否回退。回退需 Windows 保留旧版。");
                ui.Button("属性与回退  ↗","Link",delegate{DriverProperties(d);});
                ui.Button("厂商版本","Btn",delegate{VendorVersions(d,ui.Dialog);});
                var related=offers.Where(r=>r.Choice.Matches.Contains(d)).ToList();
                foreach(var candidate in related)ui.Note(candidate.Name+"    "+candidate.Choice.Info);
                if(related.Count>0)ui.Button("查看更新","Main",delegate{ui.Dialog.DialogResult=true;});
            }
            else
            {
                DriverChoice c=row.Choice;DriverOffer o=c.Offer;
                ui.Note("匹配设备    "+c.DeviceNames);
                ui.Note("驱动提供商    "+DriverPolicy.Val(o.Provider)+"    ·    厂商    "+DriverPolicy.Val(o.Manufacturer));
                ui.Note("当前版本    "+c.Current+"    ·    候选版本    "+DriverPolicy.Val(c.Target));
                ui.Note("驱动日期    "+DriverPolicy.Date(o.Date)+"    ·    最大下载量    "+(o.Bytes>0?Format.Size(o.Bytes):"未知"));
                ui.Note(c.Info,true);
                ui.Note(c.Recommendation);
                ui.Note("候选版本可能取自更新标题。驱动安装可能需要重启或短暂中断显示、声音或网络。");
                if(row.Selectable)ui.Button(row.Selected?"取消勾选":"勾选此项","Main",delegate{row.Selected=!row.Selected;ui.Dialog.DialogResult=false;});
            }
            ui.Cancel();
            if(ui.Show()){driverTab=2;DriverSearchBox.Clear();RenderDrivers();}
        }

        void DriverLog()
        {
            var ui=new Sheet(this,"驱动检查与安装记录",625);
            ui.Note("下方为当前窗口记录。已确认的安装、备份和恢复操作另存至执行账户的驱动历史。");
            if(driverHistory.Count!=0)ui.Readable(String.Join("\r\n\r\n",driverHistory),342);
            ui.Note("更新后设备出现异常时，可在设备管理器中打开设备属性，检查「驱动程序」页能否回退。具体取决于旧版驱动是否仍可用。");
            ui.Cancel();
            ui.Button("驱动操作历史","Btn",delegate{DriverHistoryPage(ui.Dialog);});
            ui.Show();
        }

        async void ExportDrivers()
        {
            if(driverWorking)return;
            var save=new SaveFileDialog{Title="保存本机驱动报告",FileName="轻检-驱动-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".html",
                Filter="离线网页 (*.html)|*.html",DefaultExt=".html",OverwritePrompt=true};
            if(save.ShowDialog(win)!=true)return;
            var devices=machineRows.Select(r=>new[]{r.Name,r.Device.Vendor,r.Current,r.Target,DriverPolicy.Label(r.Device),r.Badge}).ToList();
            var candidates=offers.Select(r=>new[]{r.Name,r.Choice.DeviceNames,r.Current,r.Choice.Target,DriverPolicy.Date(r.Choice.Offer.Date),r.Choice.Info}).ToList();
            var history=new List<string>(driverHistory);
            DriverBusy(true);
            string title=Txt("DriverHeading").Text,blurb=Txt("DriverSummary").Text;
            DriverBanner("正在导出驱动报告","报告包含硬件和驱动名称，分享前请核对内容。");
            string message="已保存驱动报告。\n"+save.FileName;
            string target=save.FileName;
            try{await Task.Run(delegate{DriverReport.Save(target,inventoryWhen,driverStatus,devices,candidates,history);});}
            catch(Exception e){message="保存失败\n"+e.Message;}
            finally{DriverBusy(false);DriverBanner(title,blurb);}
            Tell(message);
        }
    }
}
