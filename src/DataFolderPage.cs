using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace QingJian
{
    internal sealed partial class Desktop
    {
        static string BrowseDataDirectory(Window owner)
        {
            using(var picker=new System.Windows.Forms.FolderBrowserDialog {
                Description="选择磁盘或父文件夹。轻检将使用其下的 QingJianData 文件夹，确认前可以修改完整路径。",
                ShowNewFolderButton=true})
            {
                var handle=new System.Windows.Forms.NativeWindow();
                handle.AssignHandle(new WindowInteropHelper(owner).Handle);
                try
                {
                    if(picker.ShowDialog(handle)!=System.Windows.Forms.DialogResult.OK)return null;
                    string folder=picker.SelectedPath;
                    return (String.Equals(Path.GetFileName(folder),"QingJianData",StringComparison.OrdinalIgnoreCase) ||
                            String.Equals(folder,DataLocation.DefaultDirectory,StringComparison.OrdinalIgnoreCase) ||
                            (UpgradeBackup.LocalSyntax(folder) && DiskCatalog.IsReady(Path.GetPathRoot(folder)) &&
                                File.Exists(Path.Combine(folder,".qingjian-data"))))
                        ?folder:Path.Combine(folder,"QingJianData");
                }
                finally{handle.ReleaseHandle();}
            }
        }

        internal void DataFolderPage()
        {
            if(busy || driverWorking || reviewOnly)return;
            var ui=new Sheet(this,"数据存储位置",658);
            ui.Note(ProgramUpdate.Installed?"安装版 · 程序位置":"便携版 · 程序位置",true);
            ui.Readable(Path.GetDirectoryName(AppLocation),62);
            ui.Note("当前数据目录",true);
            var active=ui.Readable(SafeStore.Data,62);
            ui.Note("新数据目录",true);
            var line=new DockPanel{Margin=new Thickness(0,3,3,6)};
            var browse=new Button{Content="浏览…",Style=(Style)win.FindResource("Btn"),Margin=new Thickness(10,0,0,0),Height=36};
            DockPanel.SetDock(browse,Dock.Right);
            line.Children.Add(browse);
            var target=new TextBox{Name="DataTarget",Text=SafeStore.Data,Padding=new Thickness(8,7,8,7),
                MaxLength=245,VerticalContentAlignment=VerticalAlignment.Center,
                Foreground=Paint("#152F3B"),Background=Paint("#FFFFFF"),BorderBrush=Paint("#ACBFCA")};
            line.Children.Add(target);ui.Add(line);
            ui.Note("请指定本机固定磁盘上的新目录或空目录，路径最多 150 个字符。该目录将仅限当前账户使用。设置、体检记录、注册表备份和驱动历史会复制到这里。");
            ui.Note("切换前请关闭其他轻检窗口。程序、快捷方式和旧更新缓存保持原位，隔离文件仍留在原盘。");
            var reuse=new CheckBox{Content="使用以前的轻检数据目录，不复制或合并当前数据",Style=(Style)win.FindResource("Check"),
                Margin=new Thickness(0,8,0,5),Padding=new Thickness(8,0,0,0)};
            ui.Add(reuse);
            var progress=new ProgressBar{Height=5,Margin=new Thickness(0,8,0,6),IsIndeterminate=true,
                Foreground=Paint("#00846E"),BorderThickness=new Thickness(0),Visibility=Visibility.Collapsed};
            ui.Add(progress);
            var status=ui.Note("核对文件后才切换。原目录保留为备份，不会覆盖其他文件。");
            bool moving=false;
            var open=ui.Button("打开当前目录","Link",delegate{
                try
                {
                    SafeStore.CheckDir(SafeStore.Data,false);
                    Open(SafeStore.Data);
                }
                catch(Exception ex){status.Text=ex.GetBaseException().Message;}
            });
            var reset=ui.Button("填入默认路径","Btn",delegate{target.Text=DataLocation.DefaultDirectory;});
            ui.Cancel();
            var apply=ui.Button("迁移并切换","Main",delegate{});
            Action refresh=delegate{
                target.IsEnabled=browse.IsEnabled=open.IsEnabled=reset.IsEnabled=reuse.IsEnabled=!moving;
                string value=target.Text.Trim();
                apply.IsEnabled=!moving && value.Length>0 && !String.Equals(value.TrimEnd('\\'),SafeStore.Data,StringComparison.OrdinalIgnoreCase);
                progress.Visibility=moving?Visibility.Visible:Visibility.Collapsed;
            };
            reuse.Click+=delegate{
                bool existing=reuse.IsChecked==true;
                apply.Content=existing?"切换到旧数据":"迁移并切换";
                status.Foreground=Paint("#485F6D");
                status.Text=existing?"请选原来的轻检数据目录。将使用该目录中的设置、备份与历史记录。":"核对文件后才切换。原目录保留为备份，不会覆盖其他文件。";
            };
            target.TextChanged+=delegate{refresh();};
            browse.Click+=delegate{
                try
                {
                    string choice=BrowseDataDirectory(ui.Dialog);
                    if(choice!=null){target.Text=choice;target.CaretIndex=choice.Length;}
                }
                catch(Exception ex){status.Text=ex.GetBaseException().Message;}
            };
            ui.Dialog.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){if(moving)e.Cancel=true;};
            apply.Click+=async delegate{
                if(moving || !apply.IsEnabled)return;
                string path=target.Text.Trim();
                string before=SafeStore.Data;
                bool existing=reuse.IsChecked==true;
                if(existing && MessageBox.Show(ui.Dialog,"将改用以下目录里的旧数据，当前设置和记录会留在原处。\n\n"+path+
                    "\n\n确认切换吗？","轻检 · 确认数据目录",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                moving=true;refresh();
                status.Foreground=Paint("#485F6D");
                status.Text=existing?"正在核实旧数据目录…":"正在复制并校验数据，请不要关闭轻检或断开磁盘。";
                try
                {
                    await Task.Run(delegate{
                        if(String.Equals(path.TrimEnd('\\'),DataLocation.DefaultDirectory,StringComparison.OrdinalIgnoreCase))
                        {
                            if(existing)DataLocation.RecoverDefault();
                            else DataLocation.ResetToDefault();
                        }
                        else if(existing)DataLocation.UseExisting(path);
                        else DataLocation.Change(path);
                    });
                    active.Text=target.Text=SafeStore.Data;
                    reuse.IsChecked=false;
                    apply.Content="迁移并切换";
                    night=SafeStore.Read("appearance.txt").Trim()=="dark";
                    display=DisplaySettings.Load();activeMode=RuntimeMode();accentHex=ReadAccent();
                    if(ManualMode || !StartupUpdateEnabled)StopStartupCheck();
                    LoadShelf();ApplyPalette();LayoutTools();FitDisplay();RenderScore();FillDisks();
                    if(monitoring){SetTray();SyncMonitor();}
                    status.Foreground=Paint("#008364");
                    status.Text="切换成功，已立即生效。原数据保留在 "+before+"。";
                }
                catch(Exception ex)
                {
                    status.Foreground=Paint("#BD4140");
                    status.Text="未切换数据目录。"+ex.GetBaseException().Message;
                }
                finally{moving=false;refresh();}
            };
            refresh();ui.Show();
        }
    }
}
