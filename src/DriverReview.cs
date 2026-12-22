using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace QingJian
{
    internal sealed partial class Desktop
    {
        // Review hints can preselect only the same update and revision after an explicit,
        // fresh check. Arguments never start an online search, accept terms or install.
        internal void DriverRequest(IEnumerable<string> ids)
        {
            foreach(string s in ids.Take(96))
            {
                Guid id;int rev;
                if(s.Length<38 || s.Length>47 || s[36]!='.' || !Guid.TryParseExact(s.Substring(0,36),"D",out id) ||
                    id==Guid.Empty || !Int32.TryParse(s.Substring(37),out rev) || rev<=0)continue;
                requestedUpdates.Add(id.ToString("D")+"."+rev.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }
        void ElevateReview(List<DriverChoice> chosen)
        {
            var ui=new Sheet(this,"使用管理员权限复核",535);
            ui.Note("安装驱动需要管理员权限。轻检会请求 Windows 授权，并在单独的窗口中重新读取本机清单。");
            ui.Note("在新窗口点「联网检查更新」，重新核对已选的 "+chosen.Count+" 个候选包。仅相同标识和修订号的项目会预先勾选。",true);
            ui.Note("授权不会自动安装或重启。下载、接受许可和安装仍须在新窗口逐项核对后确认。");
            ui.Cancel("取消");
            ui.Button("继续复核","Main",delegate {ui.Dialog.DialogResult=true;});
            if(!ui.Show())return;
            try
            {
                string args="--driver-review "+String.Join(" ",chosen.Select(c=>DriverPolicy.Key(c.Offer)));
                using(Process p=Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,args){
                    WorkingDirectory=Environment.SystemDirectory,UseShellExecute=true,Verb="runas"}))
                {
                    if(p==null) throw new InvalidOperationException("未启动管理员窗口。");
                }
                InvalidateDrivers("已转入单独的复核窗口","请在新窗口完成联网核对。返回本窗口后可以刷新驱动清单。");
            }
            catch(Win32Exception e){Tell(e.NativeErrorCode==1223?"已取消管理员授权，没有开始安装。":"无法启动管理员复核。\n"+e.Message);}
            catch(Exception e){Tell("无法启动管理员复核。\n"+e.Message);}
        }

        internal bool ConfirmDrivers(List<DriverChoice> chosen, string point=null)
        {
            var ui=new Sheet(this,"确认安装 "+chosen.Count.ToString("N0")+" 个驱动更新",645);
            ui.Note("请保存工作并接通电源。安装可能暂时中断联网、声音或画面，完成后可能需要手动重启。轻检不会主动重启。");
            ui.Note("这些候选包来自此电脑设置的 Windows 更新源。可选驱动建议按需安装。轻检会记录更新结果，不会自动创建还原点。");
            if(point!=null)ui.Note(point,true);
            var checks=new List<CheckBox>();
            foreach(var c in chosen)
            {
                var offer=c.Offer;
                ui.Note(offer.Title,true);
                ui.Note("设备    "+c.DeviceNames);
                ui.Note("当前版本    "+c.Current+"    ·    候选版本    "+DriverPolicy.Val(c.Target));
                ui.Note("提供商    "+DriverPolicy.Val(offer.Provider)+"    ·    驱动日期    "+DriverPolicy.Date(offer.Date));
                ui.Note(c.Info);
                ui.Note(c.Recommendation);
                if (!offer.EulaAccepted)
                {
                    if (String.IsNullOrWhiteSpace(offer.EulaText))return false;
                    ui.Readable(offer.EulaText,140);
                    var terms=new CheckBox {Style=(Style)win.FindResource("Check"), Content="我已阅读并同意此更新的许可条款",
                        FontSize=13,Padding=new Thickness(9,0,0,0),Margin=new Thickness(0,4,0,9)};
                    checks.Add(terms);ui.Add(terms);
                }
                ui.Add(new Border { Background=Paint("#E4ECEC"),Height=1,Margin=new Thickness(0,6,0,4)});
            }
            var sure=new CheckBox {Style=(Style)win.FindResource("Check"), Content="已核对以上设备与版本，同意下载并安装所列驱动",
                FontSize=13, Padding=new Thickness(9,0,0,0), Margin=new Thickness(0,14,0,3)};
            checks.Add(sure);ui.Add(sure);
            ui.Cancel("取消");
            ui.Button("系统保护  ↗","Btn",SystemProtection);
            var ok=ui.Button("确认下载并安装","Main",delegate {
                if(checks.All(c=>c.IsChecked==true))ui.Dialog.DialogResult=true;
            });
            ok.IsEnabled=false;
            foreach(var mark in checks)mark.Click+=delegate{ok.IsEnabled=checks.All(c=>c.IsChecked==true);};
            return ui.Show() && checks.All(c=>c.IsChecked==true);
        }

        void InvalidateDrivers(string title,string desc)
        {
            driverStatus=title;
            Record(title+"    "+desc);
            offers.Clear(); driverComplete=false; driverTab=0;
            foreach(var row in machineRows)
            {
                row.Badge="待重新检查";row.Flag=false;
            }
            DriverSearchBox.Clear();
            DriverList.ItemsSource=null;
            DriverBanner(title,desc);
            RenderDrivers();
        }

        async void RequestDriverInstall()
        {
            if(driverWorking || !driverComplete || restartNeeded)return;
            var chosen=offers.Where(row=>row.Selected && row.Selectable).Select(r=>r.Choice).ToList();
            string conflict=DriverPolicy.Conflict(chosen);
            if(!String.IsNullOrEmpty(conflict)){Tell(conflict);return;}
            if(chosen.Count>96){Tell("一次最多复核 96 个更新。请分批选择。");return;}
            if(!Admin()){ElevateReview(chosen);return;}
            string point=UpgradeTask(win,"检查系统还原点","正在读取本机还原点列表，尚未下载或安装。",UpgradeInfo.RestoreState);
            if(!ConfirmDrivers(chosen,point))return;
            DriverBusy(true,true);
            var token=driverCts.Token;
            DriverBanner("正在重新核对更新","将对比设备、已安装版本、候选包和许可条款。复核通过后逐项处理。");
            Action<string> progress=delegate(string action){
                win.Dispatcher.BeginInvoke(new Action(delegate {
                    if(driverInstalling && !token.IsCancellationRequested)
                        DriverBanner(action,"当前操作完成前请勿断电或重启。可以停止后续项目。");
                }));
            };
            DriverBatch batchResult=null;
            InventoryResult refreshed=null;
            string review="";
            var checkedDevices=new List<DeviceDriver>();
            string title,description;
            try
            {
                batchResult=await Task.Run(delegate{
                    if(!Admin())throw new UnauthorizedAccessException("请在管理员窗口内复核。");
                    using(var live=DriverSearch.Search(token))
                    {
                        token.ThrowIfCancellationRequested();
                        var local=DriverInventory.Read(token);
                        var current=DriverPolicy.Verify(chosen,local,live.Offers,live.Complete);
                        token.ThrowIfCancellationRequested();
                        return DriverBatch.Run(current,true,token,progress,
                            (update,accept,report)=>DriverInstaller.Install(update,accept,report,token));
                    }
                });
                foreach(string entry in batchResult.Messages)Record(entry);
                restartNeeded=batchResult.NeedsRestart;
                title=batchResult.Failed?"部分更新未完成":batchResult.Stopped?"已停止后续更新":
                    restartNeeded?"Windows 提示需要重启":"所选驱动已安装";
                description="已确认安装 "+batchResult.Done+" / "+chosen.Count+" 项。"+
                    (restartNeeded?"请保存工作后手动重启，再检查驱动。":"请查看本次复查结果。");
                if(batchResult.Attempted>0)
                {
                    DriverBanner("正在复查设备","正在核对安装后的版本和设备状态，不再安装驱动。");
                    Btn("DriverCancel").Content="停止复查";
                    try{refreshed=await Task.Run(()=>DriverInventory.Read(token),token);}
                    catch(Exception){refreshed=null;}
                    var lines=new List<string>();
                    foreach(var choice in chosen.Take(batchResult.Attempted))
                        foreach(var device in choice.Matches)
                        {
                            checkedDevices.Add(device);
                            lines.Add(device.Name+"    "+DriverRecheck.State(device,choice.Target,refreshed,restartNeeded));
                        }
                    review="安装后复查\r\n"+String.Join("\r\n",lines);
                    if(refreshed==null)review+="\r\n未完成设备复查，请手动刷新本机清单。";
                    Record(review);
                }
            }
            catch(OperationCanceledException){title="已取消复核";description="未开始安装，请重新检查更新。";}
            catch(Exception ex){title="驱动更新未完成";description=ex.Message;}
            finally {DriverBusy(false);}
            string list=String.Join("\r\n",chosen.Select(c=>c.Offer.Title+"    "+c.Current+" → "+DriverPolicy.Val(c.Target)));
            description+=SaveDriverAction(title+"    "+description+"\r\n所选项目\r\n"+list+
                (batchResult==null?"":"\r\n实际结果\r\n"+String.Join("\r\n",batchResult.Messages))+
                (review.Length>0?"\r\n"+review:""));
            InvalidateDrivers(title,description);
            if(refreshed!=null && refreshed.Complete)
            {
                inventoryWhen=DateTime.Now;
                DisplayDriverData(refreshed,new List<DriverOffer>(),false);
                RenderDrivers();
            }
            var ui=new Sheet(this,title,590);
            ui.Note(description,true);
            if(batchResult!=null)ui.Readable(String.Join("\r\n\r\n",batchResult.Messages),276);
            if(review.Length>0)
            {
                ui.Note("设备状态和版本可能需要重启后才能确认。复查仅针对尝试更新的设备。",true);
                ui.Readable(review,172);
                ui.Note("若更新后出现异常，选择设备并在「驱动程序」页核对能否回退。");
                var targets=new ComboBox{ItemsSource=checkedDevices,DisplayMemberPath="Name",SelectedIndex=0,Height=35};
                ui.Add(targets);
                ui.Button("属性与回退  ↗","Link",delegate{
                    var device=targets.SelectedItem as DeviceDriver;
                    if(device!=null)DriverProperties(device);
                });
            }
            if(refreshed==null || !refreshed.Complete)ui.Note("当前页面仍显示安装前的设备清单，建议重新刷新。");
            if(batchResult==null || batchResult.Failed)
            {
                ui.Note("请检查网络和 Windows 更新状态，按系统提示重启后重新检查。若更新后出现异常，请在设备管理器的驱动程序属性中核对能否回退。");
                ui.Button("设备管理器  ↗","Btn",DriverManager);
            }
            ui.Cancel("完成");
            if(!restartNeeded)ui.Button("刷新本机清单","Main",delegate {ui.Dialog.DialogResult=true;});
            if(ui.Show())CheckDrivers(false);
        }
    }
}
