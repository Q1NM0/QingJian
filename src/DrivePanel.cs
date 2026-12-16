using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace QingJian
{
    internal sealed partial class Desktop
    {
        // Null means "all ready drives". A user's explicit subset is never expanded silently.
        string[] preferred;
        string location;

        internal static string DriveNames(IEnumerable<string> roots)
        {
            return String.Join("  ", roots.Select(s => s.TrimEnd('\\')));
        }

        string[] UpdateDrives()
        {
            string[] available = DiskCatalog.ReadyRoots();
            string[] ready = preferred == null ? available :
                available.Intersect(preferred, StringComparer.OrdinalIgnoreCase).ToArray();
            string caption = ready.Length == 0 ? "未找到可用的已选磁盘" :
                (preferred == null ? "全部本地固定盘    " : "已选磁盘    ") + DriveNames(ready);
            if (preferred != null && preferred.Length > ready.Length)
                caption += "   ·   部分不可用";
            Txt("DriveLabels").Text = caption;
            Txt("DriveLabels").ToolTip = caption;
            Txt("DriveSummary").Text = opt.Duplicates ?
                "检查常见垃圾，查找各盘的大文件和重复文件。" :
                "检查常见垃圾和各盘的大文件，跳过重复文件比对。";
            Txt("FullStartText").Text = preferred == null ? "全电脑扫描" : "扫描所选磁盘";
            return ready;
        }

        void ChooseDrives()
        {
            var ui = new Sheet(this,"选择磁盘",546);
            string[] available = DiskCatalog.ReadyRoots();
            ui.Note("默认检查全部就绪的本地固定盘。磁盘选择只影响全盘模式，快速扫描仍检查系统和当前用户的常规位置。");
            if (available.Length == 0)
            {
                ui.Note("当前没有就绪的本地固定盘。请检查磁盘是否已经连接或解锁。",true);
                ui.Cancel(); ui.Show(); return;
            }
            var choices = new Dictionary<string,CheckBox>(StringComparer.OrdinalIgnoreCase);
            ui.Note("本机固定盘",true);
            foreach (string drive in available)
            {
                var panel = new DockPanel { Margin = new Thickness(0,9,3,9) };
                var detail = new TextBlock { Text=DiskCatalog.Description(drive), VerticalAlignment=VerticalAlignment.Center,
                    FontSize=13, Foreground=Paint("#4B6671") };
                DockPanel.SetDock(detail,Dock.Right);
                panel.Children.Add(detail);
                var box = new CheckBox { Style=(Style)win.FindResource("Check"), Content=drive.Substring(0,1)+" 盘",
                    FontWeight=FontWeights.DemiBold, FontSize=15, Padding=new Thickness(9,0,0,0),
                    IsChecked=preferred==null || preferred.Contains(drive,StringComparer.OrdinalIgnoreCase) };
                panel.Children.Add(box);
                ui.Add(panel); ui.Add(new Border { Height=1, Background=Paint("#DFE9EC") });
                choices.Add(drive,box);
            }
            var hashes = new CheckBox { Style=(Style)win.FindResource("Check"), Margin=new Thickness(0,17,0,8),
                Padding=new Thickness(9,0,0,0), IsChecked=opt.Duplicates, Content="比对所选磁盘内和磁盘之间的重复文件" };
            ui.Add(hashes);
            ui.Note("对大小相同且至少 1 MB 的文件在本机计算 SHA-256，合计最多读取 8 GB。关闭后仍会列出大文件、旧安装包、旧临时文件和空目录。");
            ui.Note("跳过网络盘、可移动盘、系统保护目录、其他账户的个人目录和链接。部分外置硬盘也会被 Windows 识别为固定盘。");
            ui.Note("常规项目中的注册表和卸载记录会按本机统一检查。扫描期间可随时停止，文件分析结果仅供查看。");
            ui.Button("全选磁盘","Link",delegate { foreach(var box in choices.Values) box.IsChecked=true; });
            ui.Cancel("取消");
            var save = ui.Button("应用","Main",delegate { ui.Dialog.DialogResult=true; });
            Action check = delegate { save.IsEnabled=choices.Values.Any(b => b.IsChecked==true); };
            foreach(var box in choices.Values) box.Click += delegate { check(); };
            check();
            if(!ui.Show()) return;
            string[] selected = available.Where(r=>choices[r].IsChecked==true).ToArray();
            if(selected.Length==0) return;
            preferred = selected.Length==available.Length ? null : selected;
            opt.Duplicates=hashes.IsChecked==true;
            UpdateDrives();
        }

        internal void SwitchLocation(string root)
        {
            location=root;
            if (root!=null && (tab==2 || tab==3)) tab=0;
            Filter();
        }

        void ChooseLocation()
        {
            if(ctx==null || !ctx.Options.MultiDrive) return;
            var menu = new ContextMenu { PlacementTarget=Btn("DiskFilter"), Placement=PlacementMode.Bottom,
                FontFamily=win.FontFamily, FontSize=13, MinWidth=210 };
            var all = new MenuItem { Header="全部位置    " + ctx.Results.Count.ToString("N0") + " 项", IsChecked=location==null };
            all.Click += delegate { SwitchLocation(null); };
            menu.Items.Add(all);
            menu.Items.Add(new Separator());
            foreach(string root in ctx.Options.DriveRoots)
            {
                int count=0;
                long size=0;
                foreach (var f in ctx.Results)
                {
                    if (!f.Path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                    count++; size+=f.Bytes??0;
                }
                var entry = new MenuItem { Header=String.Format("{0} 盘    {1:N0} 项    {2}", root[0], count, Format.Size(size)),
                    IsChecked=location==root, ToolTip="此盘当前的全部文件结果，包含仅查看项" };
                entry.Click+=delegate { SwitchLocation(root); };
                menu.Items.Add(entry);
            }
            menu.IsOpen=true;
        }
    }
}
