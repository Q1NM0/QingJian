using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Interop;
using Microsoft.Win32;

namespace QingJian
{
    // Lazily inserted outside the scrolling content. Repeated hints share one
    // line and one short-lived timer, never a window or a keyboard focus change.
    internal sealed class HintLine
    {
        readonly TextBlock label;
        readonly System.Windows.Threading.DispatcherTimer timer;
        internal bool Active{get{return timer.IsEnabled;}}
        internal HintLine(DockPanel frame,Window dialog)
        {
            label=new TextBlock{IsHitTestVisible=false,FontSize=13,TextWrapping=TextWrapping.Wrap,
                Margin=new Thickness(0,8,0,0),LineHeight=21};
            DockPanel.SetDock(label,Dock.Bottom);
            frame.Children.Insert(frame.Children.Count-1,label);
            timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(4)};
            timer.Tick+=delegate{timer.Stop();label.Visibility=Visibility.Collapsed;};
            dialog.Closed+=delegate{timer.Stop();};
        }
        internal void Show(string message)
        {
            timer.Stop();label.Text=message;label.Visibility=Visibility.Visible;timer.Start();
        }
    }

    internal sealed partial class Desktop
    {
        sealed class Sheet
        {
            public Window Dialog;
            readonly StackPanel body;
            readonly WrapPanel foot;
            readonly Desktop owner;
            HintLine hint;
            public void Hint(string message)
            {
                if(!Dialog.IsVisible)return;
                if(hint==null)hint=new HintLine((DockPanel)((Border)Dialog.Content).Child,Dialog);
                hint.Show(message);
            }
            public Sheet(Desktop app, string title, int width)
            {
                owner = app;
                double scale=Math.Min(app.display.Zoom/100.0,SystemParameters.WorkArea.Width/(width+16));
                Dialog = new Window { Title = "轻检  ·  " + title, Owner = app.win, Width = Math.Min(width*scale, SystemParameters.WorkArea.Width),
                    ShowInTaskbar = false, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    ResizeMode = ResizeMode.NoResize, FontFamily = app.win.FontFamily, FontSize = 14, Background = Paint("#FFFFFF"),
                    Foreground = app.win.Foreground, UseLayoutRounding = true };
                TextOptions.SetTextFormattingMode(Dialog, TextFormattingMode.Display);
                Dialog.Resources.MergedDictionaries.Add(app.win.Resources);
                if(night)
                {
                    Dialog.Resources[SystemColors.WindowBrushKey]=Paint("#FFFFFF");
                    Dialog.Resources[SystemColors.WindowTextBrushKey]=Paint("#152F3B");
                    Dialog.Resources[SystemColors.ControlTextBrushKey]=Paint("#152F3B");
                }
                var frame = new DockPanel();
                Dialog.Content = new Border { Background = Paint("#FFFFFF"), Padding = new Thickness(24,20,24,20), Child = frame, LayoutTransform=new ScaleTransform(scale,scale) };
                var header=new DockPanel{Margin=new Thickness(0,0,0,14)};
                var tool=app.catalog.FirstOrDefault(t=>t.Title==title);
                string symbol=tool!=null?tool.Icon:
                    title.Contains("更新")?"refresh":title.Contains("备份")?"restore":title.Contains("设置")?"grid":
                    title.Contains("清理") || title.Contains("删除") || title.Contains("保护")?"shield":"report";
                header.Children.Add(new System.Windows.Shapes.Path{
                    Data=Geometry.Parse(app.Symbol(symbol)),Style=(Style)app.win.FindResource("Icon"),
                    Stroke=(Brush)app.win.FindResource("FocusAccent"),Width=22,Height=22,Stretch=Stretch.Uniform,
                    Margin=new Thickness(0,0,10,0)});
                header.Children.Add(new TextBlock{Text=title,FontSize=20,FontWeight=FontWeights.DemiBold,TextWrapping=TextWrapping.Wrap});
                DockPanel.SetDock(header,Dock.Top);
                frame.Children.Add(header);
                foot = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,12,0,0) };
                DockPanel.SetDock(foot, Dock.Bottom); frame.Children.Add(foot);
                body = new StackPanel { Margin = new Thickness(0,0,4,0) };
                frame.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    MaxHeight = Math.Max(120,Math.Min(SystemParameters.WorkArea.Height/scale - 210, 550)) });
            }
            public void Add(UIElement elem) { body.Children.Add(elem); }
            public TextBlock Note(string copy, bool strong = false)
            {
                var text = new TextBlock { Text = copy, FontSize = strong ? 14 : 13, TextWrapping = TextWrapping.Wrap,
                    FontWeight = strong ? FontWeights.DemiBold : FontWeights.Normal, LineHeight = 22,
                    Foreground = Paint(strong ? "#143945" : "#485F6D"), Margin = new Thickness(0,strong ? 9 : 1,2,4) };
                Add(text); return text;
            }
            public TextBox Readable(string copy, double maxHeight = 94)
            {
                var text = new TextBox { Text = copy, IsReadOnly = true, BorderThickness = new Thickness(0), Padding = new Thickness(11,9,11,9),
                   TextWrapping = TextWrapping.Wrap, Foreground = Paint("#244A53"), Background = Paint("#F1F6F6"), FontSize = 13,
                   VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = maxHeight, Margin = new Thickness(0,3,0,6) };
                Add(text); return text;
            }
            public Button Button(string label, string style, Action handler)
            {
                var b = new Button { Content = label, Style = (Style)owner.win.FindResource(style), Margin = new Thickness(8,6,0,0), Height = 36,FontSize=14 };
                b.Click += delegate { handler(); };
                foot.Children.Add(b);
                return b;
            }
            public void Cancel(string label = "关闭")
            {
                var button = Button(label,"Btn", delegate { Dialog.DialogResult = false; });
                button.IsCancel = true;
                Dialog.Loaded += delegate { button.Focus(); };
            }
            public void Row(string name, string description, Action click)
            {
                var panel = new DockPanel { Margin = new Thickness(0,9,0,10) };
                var action = new Button { Style = (Style)owner.win.FindResource("Btn"), Content = "打开  ↗", Height = 32, VerticalAlignment = VerticalAlignment.Center };
                action.Click += delegate { click(); };
                DockPanel.SetDock(action,Dock.Right);
                panel.Children.Add(action);
                var info = new StackPanel { Margin = new Thickness(0,0,12,0) };
                info.Children.Add(new TextBlock {Text = name, FontWeight = FontWeights.DemiBold});
                info.Children.Add(new TextBlock {Text = description, TextWrapping = TextWrapping.Wrap, FontSize = 13,
                    Foreground = Paint("#526974"), LineHeight = 20, Margin = new Thickness(0,4,0,0)});
                panel.Children.Add(info); Add(panel);
                Add(new Border { Background = Paint("#E8EFF0"), Height = 1 });
            }
            public bool Show() { return Dialog.ShowDialog() == true; }
        }

        void Tell(string message)
        {
            Window current = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? win;
            MessageBox.Show(current, message, "轻检", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        void Rules()
        {
            var ui = new Sheet(this, "检查规则", 550);
            ui.Note("全电脑扫描与快速扫描",true);
            ui.Note("全电脑扫描会分析所选本地固定盘中的大文件、旧安装包、压缩包、空文件夹等，并检查下方选中的常规项目。可在「选择磁盘」中关闭重复文件比对。快速扫描只检查常规项目，不遍历磁盘。");
            ui.Note("磁盘选择只限制全盘模式的文件范围。注册表和卸载记录属于本机，按勾选项统一检查一次。盘根 Temp、Tmp 中符合严格命名规则的旧临时文件可手选回收，分散在其他目录的文件只供查看。");
            ui.Note("旧文件与缓存",true);
            ui.Note("仅列出创建和修改时间均已满 " + opt.MinAgeDays +
                " 天的指定类型。文件推荐范围限于用户或系统临时目录中的 .tmp 和 .temp。日志、崩溃转储、已归档的 Windows 错误报告均需手动核对。");
            ui.Note("还会检查部分浏览器、显卡、桌面应用与开发工具的缓存。缓存可能在重启程序后重建。不会清除浏览器历史、Cookie 或密码。");
            ui.Note("空注册表项",true);
            ui.Note("检查 HKCU、HKLM 的 SOFTWARE 应用分支及其中的 32 位软件分支。没有子项且没有任何值才算空项，空字符串也算一个值。跳过 Classes、策略等系统区域。空项可能标记应用状态，建议保留不熟悉的项。");
            ui.Note("轻检会先保护内置浏览器可能用到的 Chrome 空项，以及删除后再次出现或已还原的空项。它们只供查看，不参与全选。点「详情」可查看保护依据。");
            ui.Note("未跟踪卸载也能核实部分旧软件。轻检会比对 Windows 中的历史路径和当前安装状态。历史遗留项需至少 24 小时未写入，近期变动项可点「详情」看复查时间。跟踪卸载仍可比对卸载前后的变化。");
            ui.Note("只推荐证据充分的当前用户专属空项。系统项和本机共享项不自动勾选。删除前须确认风险，轻检会复核并备份，清理结束和下次扫描时再检查是否重建。");
            ui.Note("疑似卸载残留",true);
            ui.Note("检查卸载记录和 App Paths 中明确指向缺失程序的项。软件搬家、更新也可能造成路径失效。不会运行卸载命令或删除程序目录。");
            ui.Note("检查边界",true);
            ui.Note("跳过链接、部分受保护的位置和未纳入规则的文件。不能访问的项目可在检查记录中查看。仅分析当前用户和本机，不遍历其他用户的配置。");
            ui.Cancel("知道了"); ui.Show();
        }
        void Preferences()
        {
            var ui = new Sheet(this, "扫描设置", 502);
            ui.Note("文件时间范围",true);
            var days = new[] { 7,14,30,60,90 };
            var select = new ComboBox { ItemsSource = days.Select(d => "至少 " + d + " 天").ToList(),
                SelectedIndex = Array.IndexOf(days, opt.MinAgeDays), Height = 36, Margin = new Thickness(0,4,0,8), Padding = new Thickness(9,5,0,0) };
            ui.Add(select);
            ui.Note("仅列出创建时间与最后修改时间均达到此期限的临时文件、诊断文件和缓存。");
            ui.Note("注册表范围",true);
            var deep = new CheckBox { IsChecked = opt.DeepRegistry, Content = "深入检查 Microsoft 的部分应用分支", Padding = new Thickness(7,0,0,0),
                Style = (Style)win.FindResource("Check"), Margin = new Thickness(0,6,0,9) };
            ui.Add(deep);
            var complete=new CheckBox{IsChecked=opt.FullMatch,Content="逐项重查文件，不复用增量索引",
                Style=(Style)win.FindResource("Check"),Padding=new Thickness(7,0,0,0),Margin=new Thickness(0,4,0,8)};
            ui.Add(complete);
            ui.Note("默认复用未变化的非候选项，最多连续 4 次或 7 天。所有清理候选仍会重新核实。");
            ui.Note("额外发现的空项仅供查看。设置在下一次扫描时生效，关闭程序后重置。");
            ui.Cancel("取消");
            ui.Button("应用设置", "Main", delegate { ui.Dialog.DialogResult = true; });
            if (ui.Show())
            {
                opt.FullMatch=complete.IsChecked==true;
                opt.MinAgeDays = days[select.SelectedIndex]; opt.DeepRegistry = deep.IsChecked == true; ReadScope();
            }
        }

        internal void Details(Finding f)
        {
            var ui = new Sheet(this, "项目详情", 595);
            ui.Note(f.Type + "    ·    " + f.Badge, true);
            ui.Note(CleanupPlan.Safety(f),true);
            ui.Readable(f.Path);
            bool trace=false;
            if(f.Category==Category.EmptyKey && EmptyKeyScanner.IsApplicationPath(f.Path))
            {
                if(!String.IsNullOrEmpty(f.OriginLevel))
                {
                    ui.Note("创建来源    ·    "+f.OriginLevel,true);
                    ui.Note(f.OriginDetail);
                }
                ui.Button("追踪来源","Btn",delegate {trace=true;ui.Dialog.DialogResult=true;});
            }
            ui.Note("判断依据", true);
            ui.Note(f.Reason);
            if(!String.IsNullOrEmpty(f.ReviewNote))
            {
                ui.Note(f.ProtectedKey?"保护依据":"自动核实",true);
                ui.Note(f.ReviewNote);
            }
            ui.Note("最后写入  " + f.Time + (f.Bytes.HasValue ? "      大小  " + f.Size : ""));
            if(f.ProtectedKey)
                ui.Note("此项仅供查看。手动勾选、全选和一键删除都会跳过它。");
            else if (f.Category == Category.Personal)
                ui.Note("只读分析。请核对文件用途和备份，重复文件也可能是应用所需的独立副本。");
            else if (f.Category != Category.Junk)
                ui.Note(f.InspectOnly ? "此记录受保护或未能充分确认，不能勾选。" :
                    "删除可能影响软件行为。仅删除这一个注册表项及其值，事先保存 .reg 备份。");
            else if(f.InUse)ui.Note("关闭相关程序后，可在结果概览点「复查占用文件」。");
            else if (!f.InspectOnly)
                ui.Note(CleanupInsights.Impact(f)+" 隔离后可在文件隔离区还原，也可改用回收站。");
            ui.Button("复制路径", "Link", delegate {
                try { Clipboard.SetText(f.Path); } catch (Exception e) { Tell("复制失败\n" + e.Message); }
            });
            if (f.Category == Category.Junk || f.Category == Category.Personal)
                ui.Button("定位文件", "Btn", delegate { Locate(f.Path); });
            if (f.Selectable)
                ui.Button(f.Selected ? "取消勾选" : "勾选此项", "Main", delegate { f.Selected = !f.Selected; ui.Dialog.DialogResult = true; });
            ui.Cancel();
            ui.Show();
            if(trace)
            {
                TracePage(f,win);
                if(ctx!=null)Filter();
            }
        }

        void PickByType()
        {
            var ui = new Sheet(this, "按类型勾选垃圾文件", 580);
            ui.Note("范围包括全部扫描结果中的可选文件，不受当前搜索影响。只更改文件勾选状态，保留已选注册表项。");
            var edits = new Dictionary<CheckBox,List<Finding>>();
            var groups = ctx.Results.Where(f => f.Category == Category.Junk && f.Selectable)
                .GroupBy(f => f.DisplayType).OrderByDescending(g => g.Sum(f => f.Bytes ?? 0));
            foreach (var group in groups)
            {
                var list = group.ToList();
                int picked = list.Count(f => f.Selected);
                var row = new DockPanel { Margin = new Thickness(1,11,0,11) };
                var amount = new TextBlock { Text = list.Count.ToString("N0") + " 项    " +
                    Format.Size(list.Sum(f => f.Bytes ?? 0)), VerticalAlignment = VerticalAlignment.Center,
                    Foreground = Paint("#4C6470"), FontSize = 13 };
                DockPanel.SetDock(amount, Dock.Right);
                row.Children.Add(amount);
                var choice = new CheckBox { Style = (Style)win.FindResource("Check"), Padding = new Thickness(9,0,0,0),
                    Content = group.Key + (picked > 0 && picked < list.Count ? "（部分已选）" : ""),
                    IsChecked = picked == list.Count };
                choice.Tag = false;
                choice.Click += delegate { choice.Tag = true; choice.Content = group.Key; };
                edits.Add(choice,list);
                row.Children.Add(choice); ui.Add(row); ui.Add(new Border { Height = 1, Background = Paint("#E6EDEF") });
            }
            ui.Note("点击「应用」后仍需核对列表并确认删除。需排查故障时，请保留诊断文件。");
            ui.Cancel("取消");
            ui.Button("应用", "Main", delegate { ui.Dialog.DialogResult = true; });
            if (!ui.Show()) return;
            batch = true;
            foreach (var kv in edits)
                if ((bool)kv.Key.Tag)
                    foreach (Finding item in kv.Value) item.Selected = kv.Key.IsChecked == true;
            Search.Clear();
            batch = false; location = null; tab = Picked; Filter();
        }

        void Recovery()
        {
            var ui = new Sheet(this, "备份与恢复", 555);
            bool keys=false;
            if(recentKeys.Count!=0)ui.Row("还原本次删除的注册表项    "+recentKeys.Count+" 项","在本次运行期间从内存快照还原，不覆盖同名项。",
                delegate {keys=true;ui.Dialog.DialogResult=true;});
            ui.Row("文件隔离区", "批量恢复已隔离的文件，或复核后彻底清理。",delegate {ui.Dialog.DialogResult=true;});
            ui.Row("已移除的文件", "在 Windows 回收站中核对原位置，右键选择「还原」。清空后将无法从这里找回。", OpenBin);
            ui.Row("注册表备份", "每个注册表项单独备份。按时间找到对应批次，先用记事本核对 .reg 的路径和值，再双击合并。", delegate {
                try { Open(RegistryGuard.OpenBackups()); } catch (Exception e) { Tell(e.Message); }
            });
            ui.Note("备份位置",true);
            ui.Readable(RegistryGuard.Backups);
            ui.Note("合并会写入同名值，可能覆盖后来修改的设置。备份只保留项与值，不含原权限或时间。未成功删除的项也可能留有备份。请只恢复自己核对过的文件。");
            ui.Cancel(); if(ui.Show()){if(keys)RestoreKeys();else VaultPage();}
        }

        void RestoreKeys()
        {
            var ui=new Sheet(this,"还原本次删除的注册表项",660);
            ui.Note("选择需要恢复的项。程序只还原本次删除时保存的名称和值，同名项会跳过。关闭轻检后可使用磁盘上的 .reg 备份。");
            var list=new ListBox{SelectionMode=SelectionMode.Extended,ItemsSource=recentKeys.ToArray(),Height=214};
            ui.Add(list);
            ui.Button("全选","Btn",list.SelectAll);ui.Cancel();
            var yes=ui.Button("确认还原所选项","Main",delegate{ui.Dialog.DialogResult=true;});
            yes.IsEnabled=false;list.SelectionChanged+=delegate{yes.IsEnabled=list.SelectedItems.Count!=0;};
            if(!ui.Show())return;
            var chosen=list.SelectedItems.Cast<RegistryGuard.Undo>().ToList();
            var failed=new List<string>();
            int done=0;
            StorageWork("正在还原注册表项",token=>{
                foreach(var item in chosen)
                {
                    if(token.IsCancellationRequested)break;
                    try{item.Restore();recentKeys.Remove(item);done++;SafeStore.Log("还原注册表",item.Original);}
                    catch(Exception ex){failed.Add(item.Original+"    "+ex.Message);}
                }
            },delegate{return "已还原 "+done+" / "+chosen.Count;});
            Tell("已还原 "+done+" / "+chosen.Count+" 项。请重新扫描核对。"+(failed.Count==0?"":"\n"+String.Join("\n",failed.Take(5))));
        }

        void ShowLog()
        {
            var ui = new Sheet(this, "检查与操作记录", 695);
            ui.Note(ctx.Start.ToString("yyyy-MM-dd HH:mm:ss") + "  开始    ·    已检查 " + ctx.Visited.ToString("N0") + " 处");
            if (ctx.Options.Folder != null) ui.Readable(ctx.Options.Folder);
            if (ctx.Options.MultiDrive)
            {
                ui.Note("所选磁盘    " + DriveNames(ctx.Options.DriveRoots), true);
                ui.Note(ctx.Options.Duplicates ? "已启用跨盘重复文件比对" : "未启用重复文件比对");
                if (ctx.DriveLog.Count > 0) ui.Readable(String.Join("\r\n",ctx.DriveLog),160);
                ui.Note("文件合计包含仅供查看的项目。各盘当前结果可在名称列旁的「全部位置」中筛选。");
            }
            if (ctx.Operations.Count > 0)
            {
                ui.Note("操作记录  ·  " + ctx.Operations.Count.ToString("N0") + " 条", true);
                ui.Readable(String.Join("\r\n\r\n", ctx.Operations.Take(300)), 230);
                if (ctx.Operations.Count > 300) ui.Note("这里只显示前 300 条，导出报告可查看完整操作记录。");
            }
            ui.Note("检查时跳过  ·  " + ctx.Skipped.ToString("N0") + " 处", true);
            if(ctx.ReusedFiles>0)ui.Note("已核对元数据并复用 "+ctx.ReusedFiles.ToString("N0")+" 条未变化的非候选文件记录。");
            AddSkipReview(ui,ctx);
            if (ctx.Skips.Count > 0) ui.Readable(String.Join("\r\n\r\n", ctx.Skips.Take(300)), 210);
            else ui.Note("没有记录到访问失败。");
            if (ctx.Skipped > 300) ui.Note("这里只显示前 300 条，导出报告最多保留 2,000 条跳过明细。");
            ui.Cancel(); ui.Show();
        }
        async void Export()
        {
            if (busy || ctx == null) return;
            var picker = new SaveFileDialog { Title = "保存检查报告（含本地路径）", FileName = "轻检-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".html",
                DefaultExt = ".html", Filter = "本地网页报告 (*.html)|*.html", OverwritePrompt = true };
            if (picker.ShowDialog(win) != true) return;
            string target = picker.FileName;
            Working("正在导出报告", "报告包含本地路径，分享前请检查个人信息。",false);
            string result = "报告已保存到\n" + target;
            try { await System.Threading.Tasks.Task.Run(delegate { Report.Save(ctx, target); }); }
            catch (Exception ex) { result = "导出失败\n" + ex.Message; }
            finally { Idle(); }
            Tell(result);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int SHParseDisplayName(string name, IntPtr bc, out IntPtr id, uint flags, IntPtr attrs);
        [DllImport("shell32.dll")]
        static extern int SHOpenFolderAndSelectItems(IntPtr id, uint count, IntPtr children, uint flags);
        void Locate(string path)
        {
            IntPtr id = IntPtr.Zero;
            try
            {
                if (!File.Exists(path) && !Directory.Exists(path)) { Tell("项目已移动或当前不可访问。"); return; }
                Marshal.ThrowExceptionForHR(SHParseDisplayName(path, IntPtr.Zero, out id, 0, IntPtr.Zero));
                Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(id, 0, IntPtr.Zero, 0));
            }
            catch (Exception ex) { Tell("定位失败\n" + ex.Message); }
            finally { if (id != IntPtr.Zero) Marshal.FreeCoTaskMem(id); }
        }
        void Open(string fixedName, string args = "")
        {
            try { Process.Start(new ProcessStartInfo(fixedName, args) { UseShellExecute = true }); }
            catch (Exception e) { Tell("无法打开，当前 Windows 版本可能不支持此功能。\n" + e.Message); }
        }
        void OpenBin()
        {
            Open(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "shell:RecycleBinFolder");
        }
        void Folder()
        {
            var intro = new Sheet(this, "大文件与重复文件", 535);
            intro.Note("选择一个本机文件夹进行只读分析。不会自动移动或删除这里的文件。");
            intro.Note("列出 100 MB 及以上的大文件、满 30 天的安装包和压缩包，以及空目录。",true);
            intro.Note("对大小相同且至少 1 MB 的文件计算 SHA-256，比对内容后列出重复副本。单次最多读取 2 GB 用于计算哈希。");
            intro.Note("跳过系统、应用私有、隐藏、链接和云端位置。仅在本机处理。");
            intro.Cancel("取消");
            intro.Button("选择文件夹", "Main", delegate { intro.Dialog.DialogResult = true; });
            if (!intro.Show()) return;
            using (var pick = new System.Windows.Forms.FolderBrowserDialog { Description = "选择要分析的本机文件夹", ShowNewFolderButton = false })
            {
                var handle = new System.Windows.Forms.NativeWindow();
                handle.AssignHandle(new WindowInteropHelper(win).Handle);
                try { if (pick.ShowDialog(handle) == System.Windows.Forms.DialogResult.OK) RunScan(pick.SelectedPath); }
                finally { handle.ReleaseHandle(); }
            }
        }

        void Toolbox()
        {
            var ui = new Sheet(this, "清理工具", 590);
            ui.Note("系统项目由 Windows 管理。打开相应页面后，请核对范围再操作。");
            ui.Row("大文件与重复文件", "选择一个本机文件夹，分析占用空间的文件、安装包和空目录。", delegate { ui.Dialog.DialogResult = true; });
            ui.Row("回收站", "查看已回收的项目，按需还原或手动清空。", OpenBin);
            ui.Row("磁盘清理", "用系统工具检查缩略图、传递优化文件、诊断日志和更新残留。", delegate { Open(Path.Combine(Environment.SystemDirectory,"cleanmgr.exe")); });
            ui.Row("存储与临时文件", "查看各类占用，检查 Windows 更新清理、旧系统安装及临时文件。请留意「下载」选项。", delegate { Open("ms-settings:storagesense"); });
            ui.Row("清理建议", "查看 Windows 推荐处理的大文件、未使用的应用等项目。", delegate { Open("ms-settings:storagerecommendations"); });
            ui.Row("存储感知", "管理系统的自动清理周期及回收站保留期限。", delegate { Open("ms-settings:storagepolicies"); });
            ui.Row("已安装的应用", "按占用空间查看应用，并通过系统卸载不再需要的软件。", delegate { Open("ms-settings:appsfeatures"); });
            ui.Row("系统保护与还原点", "查看还原点的空间配额。删除还原点会减少可用的恢复选项。", delegate { Open(Path.Combine(Environment.SystemDirectory,"SystemPropertiesProtection.exe")); });
            ui.Row("可选功能", "查看不再使用的 Windows 附加组件。", delegate { Open("ms-settings:optionalfeatures"); });
            ui.Row("语言包", "检查已安装的语言资源、语音包和手写组件。", delegate { Open("ms-settings:regionlanguage"); });
            ui.Row("启动应用", "检查登录时自动运行的应用，减少不必要的后台占用。", delegate { Open("ms-settings:startupapps"); });
            ui.Cancel(); if (ui.Show()) Folder();
        }
    }
}
