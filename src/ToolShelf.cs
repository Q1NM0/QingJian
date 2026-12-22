using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace QingJian
{
    internal sealed partial class Desktop
    {
        internal sealed class ToolEntry
        {
            internal string Id,Title,Detail,Group,Keys,Icon;
            internal Button Button;
            internal Action<Desktop> Run;
            internal string Command;
            public override string ToString(){return Group+"     /     "+Title;}
            internal bool Match(string text)
            {
                var value=Title+" "+Detail+" "+Group+" "+Keys;
                return text.Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries).All(w=>value.IndexOf(w,StringComparison.OrdinalIgnoreCase)>=0);
            }
        }
        readonly List<ToolEntry> catalog=new List<ToolEntry>();
        internal static readonly string[] groups={"清理","文件","应用","硬件","系统","更新","收藏","最近使用"};
        static readonly string[] usual={"CleanHome","Disks","DriveUpdates","Snapshots"};
        readonly List<string> shelf=new List<string>();
        internal int toolGroup;
        static void RegisterTool(List<ToolEntry> tools,string id,string title,string detail,string group,string icon,Action<Desktop> run,string keys="")
        {
            tools.Add(new ToolEntry{Id=id,Title=title,Detail=detail,Group=group,Run=run,Keys=keys,Icon=icon});
        }
        void EnsureTile(ToolEntry entry)
        {
            if(entry.Button!=null && entry.Button.Parent==null){UseTile(entry.Button);return;}
            string id=entry.Id,title=entry.Title,detail=entry.Detail,icon=entry.Icon;
            var button=new Button{Name=id,Height=92,Margin=new Thickness(7,0,7,13),Padding=new Thickness(16,0,16,0),
                Style=(Style)win.FindResource("ShelfButton"),ToolTip=detail,Tag=icon};
            System.Windows.Automation.AutomationProperties.SetName(button,title);
            UseTile(button);
            entry.Button=button;
            AllowMove(button,id);
            button.Click+=delegate{OpenEntry(entry);};
        }
        internal static List<ToolEntry> ToolCatalog()
        {
            var entries=new List<ToolEntry>();
            RegisterTool(entries,"CleanHome","垃圾清理","临时文件、注册表和残留","清理","broom",d=>{d.Overview(false);d.ToHome();},"垃圾与注册表 空项");
            RegisterTool(entries,"Slim","系统盘瘦身","找出系统盘的大文件","清理","drive",d=>d.SlimPage(),"C盘 c 盘");
            RegisterTool(entries,"GameCache","游戏缓存","检查 Steam 和 Epic 缓存","清理","game",d=>d.GameCachePage());
            RegisterTool(entries,"Special","专项清理","聊天、游戏与应用缓存","清理","chat",d=>d.SpecialPage(),"微信 QQ");
            RegisterTool(entries,"SystemClean","Windows 清理","打开系统清理工具","清理","grid",d=>d.Toolbox(),"回收站");
            RegisterTool(entries,"Protections","保护名单","管理保留和忽略的项目","清理","shield",d=>d.ProtectionPage());
            RegisterTool(entries,"History","清理记录","查看历史操作","清理","clock",d=>d.HistoryPage());
            RegisterTool(entries,"Disks","磁盘空间","各盘可用空间、趋势和占用排行","文件","drive",d=>d.DiskPage(),"空间趋势 容量");
            RegisterTool(entries,"DiskTrend","空间趋势","查看可用空间的历史变化","文件","chart",d=>d.TrendPage(),"剩余空间");
            RegisterTool(entries,"MapView","磁盘地图","按面积查看文件夹大小","文件","map",d=>d.MapPage(),"磁盘空间分析 占用");
            RegisterTool(entries,"Downloads","下载整理","查看安装包、压缩包和重复项","文件","down",d=>d.DownloadsPage());
            RegisterTool(entries,"Dup","重复文件","核对后保留需要的副本","文件","copy",d=>d.DuplicatePage());
            RegisterTool(entries,"Growth","空间变化","查看最近增长的目录","文件","chart",d=>d.GrowthPage());
            RegisterTool(entries,"Space","占用排行","逐层查看文件夹占用","文件","folder",d=>d.SpacePage(),"磁盘空间分析");
            RegisterTool(entries,"MoveFile","大文件搬迁","选定文件，复制并校验","文件","move",d=>d.MovePage(),"迁移");
            RegisterTool(entries,"Vault","文件隔离区","还原或清理隔离副本","文件","box",d=>d.VaultPage());
            RegisterTool(entries,"Apps","软件管理","卸载软件，跟踪残留","应用","grid",d=>d.AppsPage());
            RegisterTool(entries,"MoveApp","软件搬家","用系统工具迁移支持的应用","应用","move",d=>d.AppMovePage(),"C盘 D盘");
            RegisterTool(entries,"Remnant","卸载残留","复查已卸载软件的配置目录","应用","folder",d=>d.RemnantsPage());
            RegisterTool(entries,"SoftUpdate","软件更新","查询可升级的应用","应用","refresh",d=>d.SoftwareUpdatesPage(),"WinGet");
            RegisterTool(entries,"Startup","开机启动项","查看和管理自启动应用","应用","power",d=>d.StartupPage());
            RegisterTool(entries,"OwnUsage","轻检自身占用","核对程序、缓存和备份","应用","box",d=>d.UsagePage());
            RegisterTool(entries,"OwnCaches","轻检缓存管理","扫描索引与过期备份","应用","clock",d=>d.ManageIndexes(),"自动整理");
            RegisterTool(entries,"DriveUpdates","驱动更新","查看设备和可用驱动","硬件","chip",d=>d.OpenDriverPage(false),"显卡");
            RegisterTool(entries,"Hardware","硬件信息","查看整机配置","硬件","screen",d=>d.HardwarePage(),"CPU GPU 内存 显卡");
            RegisterTool(entries,"DriveHealth","硬盘健康","查看硬盘状态和警告","硬件","drive",d=>d.DiskHealthPage(),"SMART 写入量 SSD 寿命");
            RegisterTool(entries,"BatteryTool","电池健康","查看容量和损耗","硬件","power",d=>d.BatteryPage());
            RegisterTool(entries,"DriveBackup","驱动备份","备份和恢复第三方驱动","硬件","copy",d=>d.DriverTools());
            RegisterTool(entries,"Performance","实时性能","观察设备负载","硬件","chart",d=>d.PerformancePage());
            RegisterTool(entries,"Snapshots","备份与恢复","撤销清理，查看备份","系统","restore",d=>d.RecoveryCenter(),"还原 注册表 快照与恢复");
            RegisterTool(entries,"Report31","诊断报告","导出不含个人路径的摘要","系统","report",d=>d.DiagnosticPage(),"分享 隐私 体检 评分");
            RegisterTool(entries,"MaintenanceHubBtn","电脑维护","网络、电池和系统还原点","系统","screen",d=>d.MaintenanceHub());
            RegisterTool(entries,"SelfCheck","轻检自检","核对程序与偏好设置","系统","shield",d=>d.SelfCheckPage(),"修复 配置损坏");
            RegisterTool(entries,"Schedule","定时体检","设置或关闭自动体检","系统","clock",d=>d.Schedules());
            RegisterTool(entries,"Diagnostics","系统诊断","查看系统异常与事件","系统","chart",d=>d.DiagnosticsPage(),"错误 开机耗时 启动变慢");
            RegisterTool(entries,"Crashes31","蓝屏分析","查看近期崩溃记录","系统","screen",d=>d.CrashPage(),"异常关机 追溯");
            RegisterTool(entries,"Network31","网络诊断","检查网络与 DNS","系统","network",d=>d.NetworkPage());
            RegisterTool(entries,"Repair","系统修复","打开 Windows 修复工具","系统","shield",d=>d.RepairPage());
            RegisterTool(entries,"Restore31","系统还原点","查看或通过系统创建还原点","系统","restore",d=>d.RestorePointsPage());
            RegisterTool(entries,"Offline","离线更新","导入 .qjupdate 文件","更新","box",d=>d.OfflineUpdatePage());
            RegisterTool(entries,"ShareSetup","分享安装包","保存已验证的原版安装包","更新","share",d=>d.ShareSetupPage());
            RegisterTool(entries,"Versions","更新日志","查看轻检版本历史","更新","clock",d=>d.ReleaseHistoryPage());
            RegisterTool(entries,"UpdateTools","更新管理","备用地址、缓存与回滚","更新","refresh",d=>d.UpdateToolsPage());
            RegisterTool(entries,"RulesUpdate","清理规则更新","单独核对与更新应用规则","更新","shield",d=>d.RulesUpdatePage(),"签名 深度缓存");
            RegisterTool(entries,"UpdateNetwork","更新连接诊断","检测更新站和下载连接","更新","network",d=>d.UpdateDiagnosticsPage());
            RegisterTool(entries,"HelpFile","使用说明","查看当前版本的操作指南","更新","report",d=>d.Guide());
            return entries;
        }
        void BuildShelf()
        {
            catalog.AddRange(ToolCatalog());
            LoadShelf();
            win.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
                if(e.Key==Key.K && Keyboard.Modifiers==ModifierKeys.Control && !busy && !driverWorking && !reviewOnly && win.IsEnabled)
                {
                    e.Handled=true;SearchTools();
                }
            };
        }
        void LoadShelf()
        {
            LoadLibrary();LoadOrder();
            shelf.Clear();
            var known=catalog.Select(t=>t.Id).ToArray();
            shelf.AddRange(SafeStore.Read("home-31.txt").Split('|').Where(id=>known.Contains(id)).Distinct().Take(12));
            if(shelf.Count==0)shelf.AddRange(usual);
        }
        string Symbol(string name)
        {
            switch(name)
            {
                case "broom":return "M8,10 H16 L21,20 H3 Z M12,10 L15,3 M8,20 L9,16 M13,20 L13,16";
                case "drive":return "M3,14 L6,5 H18 L21,14 V19 H3 Z M3,14 H21 M15,16.5 H17";
                case "chip":return "M5,5 H19 V19 H5 Z M9,9 H15 V15 H9 Z M9,2 V5 M15,2 V5 M9,19 V22 M15,19 V22 M2,9 H5 M2,15 H5 M19,9 H22 M19,15 H22";
                case "map":return "M3,4 H21 V20 H3 Z M11,4 V20 M11,12 H21 M16,12 V20";
                case "grid":return "M4,4 H10 V10 H4 Z M14,4 H20 V10 H14 Z M4,14 H10 V20 H4 Z M14,14 H20 V20 H14 Z";
                case "restore":return "M3,4 V10 H9 M3,10 A9,9 0 1 1 5,18 M12,7 V12 L15,14";
                case "game":return "M6,7 Q12,9 18,7 C21,7 24,22 19,18 L16,15 H8 L5,18 C0,22 3,7 6,7 Z M6,12 H10 M8,10 V14 M16,11 H16.3 M18,13 H18.3";
                case "chat":return "M3,5 H21 V17 H11 L6,21 V17 H3 Z M8,11 H8.1 M12,11 H12.1 M16,11 H16.1";
                case "shield":return "M12,3 L20,6 V11 Q20,18 12,21 Q4,18 4,11 V6 Z M8,11 L11,14 16,9";
                case "clock":return "M12,3 A9,9 0 1 0 12.1,3 M12,7 V12 L16,14";
                case "down":return "M12,3 V15 M7,10 L12,15 17,10 M4,15 V20 H20 V15";
                case "copy":return "M4,15 V3 H15 M9,8 H20 V21 H9 Z";
                case "chart":return "M3,4 V20 H21 M7,15 L11,10 15,13 21,6";
                case "folder":return "M3,5 H10 L13,8 H21 V19 H3 Z M3,10 H21";
                case "move":return "M5,8 H20 L16,4 M20,16 H4 L8,20";
                case "box":return "M3,4 H21 V9 H3 Z M5,9 V20 H19 V9 M10,13 H14";
                case "refresh":return "M3,5 V10 H8 M3,10 A9,9 0 0 1 20,8 M21,19 V14 H16 M21,14 A9,9 0 0 1 4,16";
                case "power":return "M12,2 V11 M7,6 A8,8 0 1 0 17,6";
                case "screen":return "M3,4 H21 V17 H3 Z M12,17 V21 M8,21 H16";
                case "network":return "M3,9 Q12,1 21,9 M6,13 Q12,7 18,13 M9,17 Q12,14 15,17 M12,20 H12.2";
                case "share":return "M12,16 V3 M7,8 L12,3 17,8 M4,13 V21 H20 V13";
                default:return "M5,3 H15 L19,7 V21 H5 Z M9,10 H15 M9,14 H15";
            }
        }
        readonly Dictionary<string,Geometry> glyphs=new Dictionary<string,Geometry>();
        Geometry Glyph(string icon)
        {
            Geometry cached;
            if(!glyphs.TryGetValue(icon,out cached))
            {
                cached=Geometry.Parse(Symbol(icon));cached.Freeze();glyphs.Add(icon,cached);
            }
            return cached;
        }
        void PaintTile(ToolEntry t)
        {
            t.Button.Height=92;t.Button.Margin=new Thickness(7,0,7,13);
            t.Button.Padding=new Thickness(15,0,32,0);
            t.Button.Style=(Style)win.FindResource("ShelfButton");
            var content=new DockPanel{VerticalAlignment=VerticalAlignment.Center};
            var ink=AccentColor(false);
            var icon=new System.Windows.Shapes.Path{Data=Glyph(t.Icon),Stroke=new SolidColorBrush(ink),StrokeThickness=1.8,
                Width=24,Height=24,StrokeLineJoin=PenLineJoin.Round,StrokeEndLineCap=PenLineCap.Round,StrokeStartLineCap=PenLineCap.Round};
            content.Children.Add(new Border{Width=44,Height=44,CornerRadius=new CornerRadius(13),Margin=new Thickness(0,0,14,0),
                Background=new SolidColorBrush(Color.FromArgb(night?(byte)29:(byte)21,ink.R,ink.G,ink.B)),Child=icon});
            var labels=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            labels.Children.Add(new TextBlock{Text=t.Title,FontSize=15,FontWeight=FontWeights.DemiBold,Foreground=Paint("#152F3B")});
            labels.Children.Add(new TextBlock{Text=t.Detail,FontSize=12,Margin=new Thickness(0,5,0,0),TextTrimming=TextTrimming.CharacterEllipsis,Foreground=Paint("#586D79")});
            content.Children.Add(labels);t.Button.Content=content;
        }
        void PaintQuick(ToolEntry t)
        {
            t.Button.Style=(Style)win.FindResource("Quiet");t.Button.Height=80;
            t.Button.Margin=new Thickness(3,0,3,0);t.Button.Padding=new Thickness(4);
            var body=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center};
            body.Children.Add(new System.Windows.Shapes.Path{Data=Glyph(t.Icon),
                Stroke=(Brush)win.FindResource("FocusAccent"),StrokeThickness=1.8,StrokeLineJoin=PenLineJoin.Round,
                StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
                Width=25,Height=25,HorizontalAlignment=HorizontalAlignment.Center});
            body.Children.Add(new TextBlock{Text=t.Title,FontSize=15,TextAlignment=TextAlignment.Center,
                Foreground=Paint("#152F3B"),Margin=new Thickness(0,7,0,0)});
            t.Button.Content=body;
        }
        // The same action can appear on both pages. Route its name to the visible button.
        void UseTile(Button button)
        {
            var old=win.FindName(button.Name);
            if(old==button)return;
            if(old!=null)win.UnregisterName(button.Name);
            win.RegisterName(button.Name,button);
        }
        void RenderShelf(bool switching=false)
        {
            var simple=Get<UniformGrid>("SimpleTools");
            var all=win.FindName("ToolTiles") as UniformGrid;
            // Reuse just the shortcuts and the last group. Edits and theme changes
            // rebuild both, and recent tools can change even while the group is hidden.
            if(switching && !toolsOpen && simple.Children.Count>0)
            {
                foreach(Button quick in simple.Children)UseTile(quick);
                return;
            }
            if(switching && toolsOpen && all.Children.Count>0 && groups[toolGroup]!="最近使用")
            {
                foreach(Grid tile in all.Children)UseTile((Button)tile.Children[0]);
                return;
            }
            if(!switching || !toolsOpen)simple.Children.Clear();
            if(all!=null && (!switching || toolsOpen))
            {
                foreach(var tile in all.Children.OfType<Grid>())
                {
                    var entry=tile.Children[0] as Button;
                    if(entry!=null)entry.Content=null;
                    tile.Children.Clear();
                }
                all.Children.Clear();
                Get<WrapPanel>("ToolGroups").Children.Clear();
            }
            if(!toolsOpen)
            {
                simple.Columns=Math.Min(shelf.Count,4);
                simple.MaxWidth=180*simple.Columns;
                foreach(var t in LibraryItems())
                {
                    EnsureTile(t);t.Button.ToolTip=t.Detail;PaintQuick(t);simple.Children.Add(t.Button);
                }
                return;
            }
            var bar=Get<WrapPanel>("ToolGroups");
            Show("LibraryTabs",!starter);
            Show("StarterTips",starter);
            Btn("ToolView").Content=starter?"专业模式":"新手模式";
            Btn("ToolView").ToolTip=starter?"显示全部工具，可在分类内拖动排序":"只展示常用工具和简要说明";
            if(!starter)foreach(var group in groups)
            {
                int pos=Array.IndexOf(groups,group);
                var button=new Button{Content=group,Style=(Style)win.FindResource("Quiet"),Height=32,Padding=new Thickness(14,0,14,0),
                    Margin=new Thickness(0,0,6,0),FontWeight=pos==toolGroup?FontWeights.Bold:FontWeights.Normal};
                if(pos==toolGroup){button.Background=new SolidColorBrush(AccentColor(true));button.Foreground=Brushes.White;}
                button.Click+=delegate{toolGroup=pos;RenderShelf();};
                bar.Children.Add(button);
            }
            foreach(var t in LibraryItems())
            {
                EnsureTile(t);
                t.Button.ToolTip=t.Detail+(!starter && groups[toolGroup]!="最近使用"?"  ·  可拖动排序":"");
                PaintTile(t);all.Children.Add(WithStar(t));
            }
            bool history=groups[toolGroup]=="最近使用";
            Show("ClearRecent",toolsOpen && history && recent.Count>0);
            Show("LibraryEmpty",toolsOpen && all.Children.Count==0);
            Txt("LibraryEmpty").Text=history?"还没有最近使用的工具。":"点击工具右上角的星标，即可收藏到这里。";
        }
        void EditShelf()
        {
            var ui=new Sheet(this,"自定义常用工具",695);
            ui.Note("左侧是首页顺序。选中后可移动或隐藏，右侧可添加，最多 12 个。所有工具都能通过搜索找到。");
            var chosen=shelf.ToList();
            var row=new Grid{Margin=new Thickness(0,12,0,0)};
            row.ColumnDefinitions.Add(new ColumnDefinition());row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(118)});row.ColumnDefinitions.Add(new ColumnDefinition());
            var a=new ListBox{Height=270};var b=new ListBox{Height=270};
            var actions=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            Grid.SetColumn(b,2);Grid.SetColumn(actions,1);row.Children.Add(a);row.Children.Add(actions);row.Children.Add(b);ui.Add(row);
            Action render=delegate{a.ItemsSource=chosen.Select(id=>catalog.First(t=>t.Id==id)).ToList();b.ItemsSource=catalog.Where(t=>!chosen.Contains(t.Id)).ToList();};
            Action<string,Action> add=(name,act)=>{var btn=new Button{Content=name,Margin=new Thickness(10,4,10,4)};btn.Click+=delegate{act();};actions.Children.Add(btn);};
            Action<int> move=delta=>{int i=a.SelectedIndex,j=i+delta;if(i<0 || j<0 || j>=chosen.Count)return;var value=chosen[i];chosen.RemoveAt(i);chosen.Insert(j,value);render();a.SelectedIndex=j;};
            add("上移",()=>move(-1));add("下移",()=>move(1));
            add("隐藏  ›",delegate{int i=a.SelectedIndex;if(i<0)return;if(chosen.Count==1){ui.Hint("首页请至少保留一个工具。");return;}chosen.RemoveAt(i);render();a.SelectedIndex=Math.Min(i,chosen.Count-1);});
            add("‹  添加",delegate{if(b.SelectedItem==null)return;if(chosen.Count>=12){ui.Hint("已选 12 个工具，请先隐藏一项。");return;}chosen.Add(((ToolEntry)b.SelectedItem).Id);render();a.SelectedIndex=chosen.Count-1;});
            render();a.SelectedIndex=b.SelectedIndex=0;
            ui.Button("恢复默认","Link",delegate{chosen=usual.ToList();render();});ui.Cancel("取消");
            ui.Button("保存","Main",delegate{ui.Dialog.DialogResult=true;});
            if(!ui.Show())return;
            try{SafeStore.Write("home-31.txt",String.Join("|",chosen));shelf.Clear();shelf.AddRange(chosen);RenderShelf();}
            catch(Exception ex){Tell("没有保存更改。\n"+ex.Message);}
        }
        internal static ToolEntry[] HomeCommands()
        {
            return new[]{
                new ToolEntry{Title="一键体检",Detail="检查本机并计算健康评分",Command="Health",Run=d=>d.Btn("Health").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)),Group="首页"},
                new ToolEntry{Title="全盘扫描",Detail="扫描所选固定盘",Command="DashFull",Run=d=>d.Btn("DashFull").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)),Group="首页"},
                new ToolEntry{Title="设置与更新",Detail="启动检查、核对版本",Command="About",Run=d=>d.AboutPage(),Group="首页"},
                new ToolEntry{Title="显示与性能",Detail="轻量首页 轻量工具 返回首页 释放内存 省内存绘制 扫描模式 节能 极简运行 主题 颜色 提醒 字号 托盘",Command="Appearance",Run=d=>d.DisplayPage(),Group="首页"},
                new ToolEntry{Title="数据存储位置",Detail="更换数据目录",Command="FolderSettings",Run=d=>d.DataFolderPage(),Group="首页"},
                new ToolEntry{Title="检查更新",Detail="轻检在线升级",Command="QuickUpdate",Run=d=>d.UpdatePage(),Group="首页"},
                new ToolEntry{Title="体检记录",Detail="查看最近体检结果",Command="LastHealth",Run=d=>d.HealthLog(),Group="首页",Keys="评分趋势 7天 30天"}};
        }
        void SearchTools()
        {
            var ui=new Sheet(this,"搜索工具",585);
            var box=new TextBox{FontSize=16,Height=40,Padding=new Thickness(10,6,8,0),MaxLength=90};
            var list=new ListBox{Height=300,Margin=new Thickness(0,10,0,3),FontSize=14};
            ui.Add(box);ui.Add(list);var hint=ui.Note("");
            var extra=HomeCommands();
            ui.Cancel();var start=ui.Button("打开","Main",delegate{if(list.SelectedItem!=null)ui.Dialog.DialogResult=true;});
            Action filter=delegate{
                var results=catalog.Concat(extra).Where(t=>t.Match(box.Text)).OrderByDescending(t=>t.Title.StartsWith(box.Text,StringComparison.OrdinalIgnoreCase)).ToList();
                list.ItemsSource=results;list.SelectedIndex=results.Count>0?0:-1;start.IsEnabled=results.Count>0;
                if(results.Count!=0)list.ScrollIntoView(results[0]);else hint.Text="没有匹配的工具，请试试其他关键词。";
            };
            list.SelectionChanged+=delegate{var tool=list.SelectedItem as ToolEntry;if(tool!=null)hint.Text=tool.Detail;};
            box.TextChanged+=delegate{filter();};filter();
            ui.Dialog.Loaded+=delegate{box.Focus();};list.MouseDoubleClick+=delegate{if(list.SelectedItem!=null)ui.Dialog.DialogResult=true;};
            ui.Dialog.PreviewKeyDown+=delegate(object o,KeyEventArgs e){
                if(e.Key==Key.Enter && list.SelectedItem!=null){e.Handled=true;ui.Dialog.DialogResult=true;}
                else if(box.IsKeyboardFocused && (e.Key==Key.Up || e.Key==Key.Down) && list.Items.Count>0){
                    e.Handled=true;list.SelectedIndex=Math.Max(0,Math.Min(list.Items.Count-1,list.SelectedIndex+(e.Key==Key.Up?-1:1)));list.ScrollIntoView(list.SelectedItem);}
            };
            if(ui.Show() && list.SelectedItem!=null)OpenEntry((ToolEntry)list.SelectedItem);
        }
    }
}
