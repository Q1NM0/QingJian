using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace QingJian
{
    internal sealed partial class Desktop
    {
        void DriverProperties(DeviceDriver device)
        {
            if(!DriverRecheck.ValidId(device.InstanceId)){DriverManager();return;}
            // Microsoft's Device Manager property sheet; this never performs rollback itself.
            Open(Path.Combine(Environment.SystemDirectory,"rundll32.exe"),
                "\""+Path.Combine(Environment.SystemDirectory,"devmgr.dll")+"\",DeviceProperties_RunDLL /DeviceID \""+device.InstanceId+"\"");
        }
        void VendorVersions(DeviceDriver initial,Window parent)
        {
            if(driverWorking || machineRows.Count==0)return;
            var devices=machineRows.Select(x=>x.Device).OrderByDescending(DriverCatalog.PublicListing)
                .ThenByDescending(x=>DriverCatalog.Maker(x)!="").ToList();
            var ui=new Sheet(this,"厂商版本核对",664);
            ui.Dialog.Owner=parent;
            var choice=new ComboBox{Height=36,Margin=new Thickness(0,0,0,8),ItemsSource=devices,DisplayMemberPath="Name",
                SelectedIndex=Math.Max(0,devices.IndexOf(initial)),MaxDropDownHeight=275,IsTextSearchEnabled=true};
            ui.Add(choice);
            var current=ui.Note("",true);
            var description=ui.Note("");
            var outcome=ui.Note("",true);
            outcome.Visibility=Visibility.Collapsed;
            ui.Add(new Border{Height=1,Margin=new Thickness(0,12,0,8),Background=Paint("#DFE7EB")});
            ui.Note("公版驱动可能不含整机定制功能。请核对系统版本和厂商发行说明。这里只读核对，不下载驱动或安装。");
            ui.Note("本地核对只需选择解压后的 INF。请将配套的 CAT 保留在同一目录，供 Windows 验证签名。");
            var token=new CancellationTokenSource();
            string page=null;
            var website=ui.Button("厂商官网  ↗","Link",delegate{if(page!=null)Open(page);});
            Button local=null,online=null;
            Action<bool> wait=working=>{
                choice.IsEnabled=local.IsEnabled=website.IsEnabled=!working;
                online.IsEnabled=!working && DriverCatalog.PublicListing((DeviceDriver)choice.SelectedItem);
            };
            Action reset=delegate{
                var selected=(DeviceDriver)choice.SelectedItem;
                if(selected==null)return;
                current.Text=DriverRow.Join(selected.Vendor,"当前 "+DriverPolicy.Val(selected.Version),DriverPolicy.Label(selected));
                bool supported=DriverCatalog.PublicListing(selected);
                description.Text=supported?"点击「联网核对」读取官方显卡公版目录，型号在本机匹配，不上传设备信息。":
                    "此设备暂无在线目录匹配。可核对本机已下载的签名 INF 文件。";
                page=DriverCatalog.Url(selected);
                website.Content="厂商官网  ↗";
                website.Visibility=page==null?Visibility.Collapsed:Visibility.Visible;
                outcome.Visibility=Visibility.Collapsed;
                wait(false);
            };
            local=ui.Button("核对本地 INF","Btn",async delegate{
                var open=new OpenFileDialog{Filter="驱动信息文件 (*.inf)|*.inf",Title="选择已解压的驱动 INF 文件",Multiselect=false};
                if(open.ShowDialog(ui.Dialog)!=true)return;
                var selected=(DeviceDriver)choice.SelectedItem;
                string file=open.FileName;
                reset();wait(true);outcome.Visibility=Visibility.Visible;outcome.Text="正在核对签名和设备兼容性…";
                try{
                    var result=await Task.Run(()=>DriverInf.Compare(file,selected));
                    if(ui.Dialog.IsVisible)outcome.Text=result;
                }
                catch(Exception ex){if(ui.Dialog.IsVisible)outcome.Text="未能完成核对。"+ex.Message;}
                finally{if(ui.Dialog.IsVisible)wait(false);}
            });
            online=ui.Button("联网核对","Main",async delegate{
                var selected=(DeviceDriver)choice.SelectedItem;
                reset();wait(true);outcome.Visibility=Visibility.Visible;outcome.Text="正在读取厂商目录…";
                try{
                    var data=await DriverCatalog.Check(selected,token.Token);
                    if(!ui.Dialog.IsVisible)return;
                    if(data==null){outcome.Text="当前目录未能唯一匹配，请用签名 INF 或厂商官网核对。";return;}
                    outcome.Text=data.Message;
                    page=data.Page;website.Content="发行说明  ↗";
                }
                catch(Exception){if(ui.Dialog.IsVisible)outcome.Text="厂商目录暂时不可用，请稍后重试或核对本地 INF。";}
                finally{if(ui.Dialog.IsVisible)wait(false);}
            });
            ui.Cancel();
            choice.SelectionChanged+=delegate{reset();};
            reset();
            ui.Dialog.Closed+=delegate{token.Cancel();token.Dispose();};
            ui.Show();
        }
    }
}
