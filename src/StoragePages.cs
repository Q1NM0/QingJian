using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace QingJian
{
    internal sealed partial class Desktop
    {
        string StorageFolder(string prompt,bool create=false)
        {
            using(var picker=new System.Windows.Forms.FolderBrowserDialog {Description=prompt,ShowNewFolderButton=create})
            {
                var handle=new System.Windows.Forms.NativeWindow();
                handle.AssignHandle(new WindowInteropHelper(win).Handle);
                try{return picker.ShowDialog(handle)==System.Windows.Forms.DialogResult.OK?picker.SelectedPath:null;}
                catch(Exception ex){Tell(ex.Message);return null;}
                finally{handle.ReleaseHandle();}
            }
        }

        // Await work inside a modal progress dialog so users can cancel without closing
        // the application halfway through an active copy or quarantine operation.
        bool StorageWork(string title,Action<CancellationToken> work,Func<string> status,Func<ScanControl> control=null)
        {
            var ui=new Sheet(this,title,525);
            var line=ui.Note(status(),true);
            var meter=new ProgressBar{Height=5,Margin=new Thickness(0,12,0,12),
                Foreground=Paint("#00846E"),BorderThickness=new Thickness(0)};
            ui.Add(meter);
            ui.Note("停止时会先结束当前读写。已完成的项目会保留。");
            var cts=new CancellationTokenSource();
            bool finished=false;
            Exception error=null;
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(Economy.LowSpec?450:220)};
            bool active=false,measured=false;
            Action refresh=delegate{
                bool visible=active && !finished && ui.Dialog.IsVisible && ui.Dialog.WindowState!=WindowState.Minimized;
                meter.IsIndeterminate=visible && !measured;
                if(visible)timer.Start();
                else timer.Stop();
            };
            ui.Dialog.StateChanged+=delegate{refresh();};
            ui.Dialog.IsVisibleChanged+=delegate{refresh();};
            timer.Tick+=delegate{
                if(!ui.Dialog.IsVisible || ui.Dialog.WindowState==WindowState.Minimized)return;
                line.Text=cts.IsCancellationRequested?"正在停止…":status();
                var running=control==null?null:control();
                if(running!=null && running.ProgressPercent>=0)
                {
                    measured=true;meter.IsIndeterminate=false;meter.Value=running.ProgressPercent;
                }
            };
            if(control!=null)
            {
                Button pause=null;
                pause=ui.Button("暂停扫描","Btn",delegate{
                    var scan=control(); if(scan==null || cts.IsCancellationRequested)return;
                    scan.Paused=!scan.Paused;
                    pause.Content=scan.Paused?"继续扫描":"暂停扫描";
                });
            }
            var cancelButton=ui.Button("停止","Btn",delegate{cts.Cancel();});
            ui.Dialog.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){
                if(!finished){e.Cancel=true;cts.Cancel();cancelButton.IsEnabled=false;}
            };
            ui.Dialog.ContentRendered+=async delegate{
                if(active)return;
                active=true;refresh();
                try{await Task.Run(()=>work(cts.Token));}
                catch(Exception ex){error=ex;}
                finally{timer.Stop();finished=true;ui.Dialog.DialogResult=error==null && !cts.IsCancellationRequested;}
            };
            bool ok=ui.Show();
            cts.Dispose();
            if(error!=null && !(error is OperationCanceledException)) Tell(error.GetBaseException().Message);
            return ok;
        }

        StorageScan StorageQuery(StorageMode mode,string[] roots,string chat=null)
        {
            StorageScan scan=null;
            int estimate=0;
            string key="storage-"+mode;
            bool success=StorageWork(mode==StorageMode.Space?"分析文件夹占用":mode==StorageMode.Downloads?"检查下载目录":mode==StorageMode.Special?
                "检查专项文件":mode==StorageMode.Move?"查找个人大文件":"查找重复文件",
                token=>{
                    var created=new StorageScan(mode,token){UseCache=mode!=StorageMode.Downloads};
                    estimate=created.LoadEstimate(key);
                    scan=created;
                    try{
                        if(mode==StorageMode.Special)scan.Standard(chat);
                        else scan.Run(roots);
                    }finally{scan.ReleaseScratch();}
                },()=>scan==null?"正在准备":scan.Status+"\n"+scan.Rate(scan.Visited,estimate),()=>scan);
            if(success && scan!=null && !scan.Limited && scan.Roots.Count>0)
                scan.SaveEstimate(key,scan.Visited);
            return success?scan:null;
        }

        void SpacePage(){SpaceBrowser(false);}
        void MapPage(){SpaceBrowser(true);}

        void SpaceBrowser(bool map)
        {
            string path=null;
            var ui=new Sheet(this,map?"磁盘面积图":"磁盘空间分析",645);
            ui.Note(map?"矩形越大，占用越多。选择一个位置开始分析。":"按一级目录统计文件大小，可切换面积图或继续查看子目录。");
            foreach(var drive in DiskCatalog.ReadyRoots())
            {
                var root=drive;
                try
                {
                    var info=new DriveInfo(root);long total=info.TotalSize, used=total-info.AvailableFreeSpace;
                    ui.Row(root+"    ·    已用 "+Format.Size(used),DiskCatalog.Description(root),
                        delegate{path=root;ui.Dialog.DialogResult=true;});
                    ui.Add(StorageBar(used,total));
                }
                catch(Exception){ui.Note(root+"    当前不可用");}
            }
            ui.Cancel();
            ui.Button("选择文件夹","Main",delegate{ui.Dialog.DialogResult=true;});
            if(!ui.Show())return;
            if(path==null)path=StorageFolder("选择要统计的文件夹");
            while(path!=null)
            {
                var scan=StorageQuery(StorageMode.Space,new[]{path});
                if(scan==null)return;
                if(scan.Roots.Count==0){Tell("无法读取此位置。请检查权限、保护名单与磁盘状态。");return;}
                bool recorded=RecordSpace(path,scan);
                string scanned=path;
                do
                {
                    path=SpaceDetail(scan,scanned,map,recorded);
                    // Returning the same folder only switches the view. Preserve both snapshots.
                    if(path==scanned)map=!map;
                }while(path==scanned);
            }
        }

        string SpaceDetail(StorageScan scan,string path,bool map,bool recorded)
        {
            string next=null;
            var detail=new Sheet(this,(map?"面积图":"目录占用")+"  ·  "+Format.Size(scan.Top),775);
            detail.Readable(path,60);
            detail.Note(scan.Summary+"按可读文件的逻辑大小统计，压缩与硬链接可能影响结果。");
            if(!recorded)detail.Note("未保存对比记录，请检查目录数量、扫描上限和数据目录权限。");
            detail.Cancel();
            var parent=Path.GetDirectoryName(path);
            if(parent!=null)detail.Button("上一级","Btn",delegate{next=parent;detail.Dialog.DialogResult=true;});
            if(scan.Top>0)detail.Button(map?"列表":"面积图",map?"Btn":"Main",delegate{next=path;detail.Dialog.DialogResult=true;});
            if(recorded)detail.Button("对比记录","Btn",delegate{FolderReport(path);});
            if(scan.Top==0)detail.Note("没有找到非空的可读文件。",true);
            else if(map)AddMap(detail,scan.Sizes,folder=>{next=folder;detail.Dialog.DialogResult=true;});
            else
            {
                var groups=scan.Sizes.OrderByDescending(p=>p.Value).ToList();
                var list=new ListBox { Height=285,BorderThickness=new Thickness(0),Margin=new Thickness(0,8,0,0),
                    HorizontalContentAlignment=HorizontalAlignment.Stretch };
                ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
                foreach(var pair in groups.Take(200))
                {
                    var stack=new StackPanel{Margin=new Thickness(6,5,6,6)};
                    var labels=new DockPanel();
                    var label=new TextBlock{Text=Format.Size(pair.Value)+"    "+(pair.Value/(double)Math.Max(1,scan.Top)).ToString("P1"),
                        FontWeight=FontWeights.DemiBold};
                    DockPanel.SetDock(label,Dock.Right);labels.Children.Add(label);
                    labels.Children.Add(new TextBlock{Text=pair.Key==""?"此目录直属文件":Path.GetFileName(pair.Key),
                        TextTrimming=TextTrimming.CharacterEllipsis});
                    stack.Children.Add(labels);stack.Children.Add(StorageBar(pair.Value,scan.Top));
                    list.Items.Add(new ListBoxItem{Content=stack,Tag=pair.Key,ToolTip=pair.Key==""?path:pair.Key});
                }
                Action descend=delegate {
                    var row=list.SelectedItem as ListBoxItem;
                    if(row==null || String.IsNullOrEmpty((string)row.Tag)){detail.Hint("请选择一个子文件夹。");return;}
                    next=(string)row.Tag; detail.Dialog.DialogResult=true;
                };
                list.MouseDoubleClick+=delegate{descend();};
                detail.Add(list);
                if(groups.Count>200)detail.Note("按大小显示前 200 个目录与直属文件分组。");
                detail.Button("定位","Btn",delegate{
                    var row=list.SelectedItem as ListBoxItem;
                    Locate(row==null||String.IsNullOrEmpty((string)row.Tag)?path:(string)row.Tag);
                });
                if(groups.Any(g=>g.Key.Length>0))detail.Button("查看子目录","Btn",descend);
            }
            return detail.Show()?next:null;
        }

        static FrameworkElement StorageBar(long bytes,long total)
        {
            double ratio=Math.Min(1,Math.Max(0,bytes/(double)Math.Max(1,total)));
            var bar=new Grid {Height=7, Margin=new Thickness(0,6,0,4),Background=Paint("#DFEDEB")};
            bar.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(ratio,GridUnitType.Star)});
            bar.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(1-ratio,GridUnitType.Star)});
            bar.Children.Add(new Border{Background=Paint("#00846E"),CornerRadius=new CornerRadius(3)});
            return bar;
        }

        void DuplicatePage()
        {
            var ui=new Sheet(this,"重复文件",605);
            ui.Note("比对文件大小和 SHA-256，按内容分组。每组始终保留一份。",true);
            ui.Note("较大文件先抽样排除差异，符合复用条件的文件使用本机加密缓存的摘要。隔离前会对保留件和副本重新计算完整 SHA-256。");
            ui.Note("检查常见文档、照片、视频、音乐与压缩包。单个文件夹检查非空文件，全部固定盘只比对 1 MB 及以上文件。跳过系统、程序、其他用户、云端及硬链接文件。");
            ui.Note("单次最多遍历 100 万项、索引 10 万个候选，最多读取 16 GB。仅比较文件正文，不比较文件名、权限和附加数据流。");
            bool all=false;
            ui.Cancel();
            ui.Button("全部固定盘","Btn",delegate{all=true;ui.Dialog.DialogResult=true;});
            ui.Button("选择文件夹","Main",delegate{ui.Dialog.DialogResult=true;});
            if(!ui.Show())return;
            string root=all?null:StorageFolder("选择要检查的个人文件夹");
            if(!all && root==null)return;
            StorageReview(StorageQuery(StorageMode.Duplicate,all?DiskCatalog.ReadyRoots():new[]{root}));
        }

        void MovePage()
        {
            bool manual=false;
            var ui=new Sheet(this,"跨盘搬迁",580);
            ui.Note("选择个人文件，或在文件夹中查找 100 MB 及以上的常见个人文档、图片、视频与压缩包。",true);
            ui.Note("选择另一块本地磁盘上的子目录后，完整复制并核对文件正文的 SHA-256，同名文件不会覆盖。请勿搬迁软件、游戏、项目依赖或其他程序正在使用的文件。");
            ui.Note("确认复制成功后，原件移入原盘隔离区。检查新文件无误并清理隔离副本后，原盘才会释放空间。还原原件不会移除目标副本。");
            ui.Cancel();
            ui.Button("查找大文件","Btn",delegate{ui.Dialog.DialogResult=true;});
            ui.Button("手动选择文件","Main",delegate{manual=true;ui.Dialog.DialogResult=true;});
            if(!ui.Show())return;
            if(!manual)
            {
                var folder=StorageFolder("选择个人文件夹");
                if(folder!=null)StorageReview(StorageQuery(StorageMode.Move,new[]{folder}));
                return;
            }
            var pick=new OpenFileDialog{Title="选择个人文件",Multiselect=true,CheckFileExists=true,
                DereferenceLinks=false,Filter="个人文件 (*.*)|*.*"};
            if(pick.ShowDialog(win)!=true)return;
            string[] filenames=pick.FileNames;
            var scan=new StorageScan(StorageMode.Move,CancellationToken.None);
            if(!StorageWork("复核文件位置",token=>{
                foreach(var name in filenames.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    token.ThrowIfCancellationRequested();
                    scan.Visited++;
                    try
                    {
                        if(!StorageFiles.Local(name) || !StorageFiles.PersonalFile(name) ||
                            !StorageFiles.DirectoryOK(Path.GetDirectoryName(name),scan.Mode)){scan.Skipped++;continue;}
                        var item=StorageFiles.Item(new FileInfo(name),"手选文件");
                        using(StorageFiles.Read(item,scan.Mode)){}
                        item.CheckUsage();
                        scan.Items.Add(item);
                    }
                    catch(Exception){scan.Skipped++;}
                }
            },()=>"已检查 "+scan.Visited+" 个文件"))return;
            StorageReview(scan);
        }

        void SpecialPage()
        {
            var ui=new Sheet(this,"专项清理",608);
            Action next=null;
            ui.Row("游戏缓存","单独检查 Steam 与 Epic 的旧缓存。",delegate{next=GameCachePage;ui.Dialog.DialogResult=true;});
            ui.Row("下载整理","查找旧安装包、压缩包和重复下载。",delegate{next=DownloadsPage;ui.Dialog.DialogResult=true;});
            ui.Note("检查常见位置",true);
            ui.Note("分类查看微信和 QQ 媒体、旧缓存、旧游戏安装包与疑似失效的快捷方式。跳过聊天数据库，受保护的媒体仅供查看。");
            bool custom=false;
            ui.Cancel();
            ui.Button("加选聊天目录","Btn",delegate{custom=true;ui.Dialog.DialogResult=true;});
            ui.Button("检查常见位置","Main",delegate{ui.Dialog.DialogResult=true;});
            if(!ui.Show())return;
            if(next!=null){next();return;}
            string path=null;
            if(custom)
            {
                path=StorageFolder("请指定聊天软件的个人数据子文件夹，不要选择整个磁盘或用户目录");
                if(path==null)return;
                try
                {
                    if(path.Length<=3 || !StorageFiles.DirectoryOK(path,StorageMode.Move))
                    {
                        // Permit the known chat folders even though the general personal scanner omits them.
                        var name=Path.GetFileName(path);
                        if(!new[]{"WeChat Files","xwechat_files","Tencent Files"}.Contains(name,StringComparer.OrdinalIgnoreCase) ||
                            !StorageFiles.DirectoryOK(Path.GetDirectoryName(path),StorageMode.Move) ||
                            !StorageFiles.DirectoryOK(path,StorageMode.Special))
                            throw new IOException("请选择个人目录中的聊天数据文件夹。");
                    }
                    if(path.Equals(StorageFiles.Folder(Environment.SpecialFolder.UserProfile),StorageFiles.Same) ||
                        path.Equals(StorageFiles.Folder(Environment.SpecialFolder.MyDocuments),StorageFiles.Same) ||
                        path.Equals(StorageFiles.Folder(Environment.SpecialFolder.DesktopDirectory),StorageFiles.Same) ||
                        Path.GetFileName(path).Equals("Users",StorageFiles.Same))
                        throw new IOException("请只选择聊天数据子文件夹。");
                }
                catch(Exception ex){Tell(ex.Message);return;}
            }
            StorageReview(StorageQuery(StorageMode.Special,null,path));
        }

        void DownloadsPage()
        {
            string root=StorageSources.Downloads();
            var ui=new Sheet(this,"下载整理",605);
            ui.Note("只整理所选目录的第一层。单独列出创建、修改均满 30 天的安装包、压缩包与镜像。");
            ui.Note("重复下载按完整 SHA-256 分组，最多读取 16 GB。文档、媒体和普通程序的副本仅供查看。每组至少保留一份。");
            if(root!=null)ui.Readable(root,62);
            else ui.Note("默认下载目录不可用，请指定本地文件夹。",true);
            bool choose=false;
            ui.Cancel();ui.Button("选择文件夹",root==null?"Main":"Btn",delegate{choose=true;ui.Dialog.DialogResult=true;});
            if(root!=null)ui.Button("检查下载目录","Main",delegate{ui.Dialog.DialogResult=true;});
            if(!ui.Show())return;
            if(choose)root=StorageFolder("选择一个本地下载文件夹");
            if(root==null)return;
            try{
                if(!StorageSources.DownloadLocation(root) || !StorageFiles.DirectoryOK(root,StorageMode.Downloads))
                    throw new IOException("目录受保护或不可用，请选择本地下载文件夹。");
            }catch(Exception ex){Tell(ex.Message);return;}
            StorageReview(StorageQuery(StorageMode.Downloads,new[]{root}));
        }

        void GameCachePage()
        {
            var ui=new Sheet(this,"游戏缓存",560);
            Func<string,CheckBox> option=label=>{
                var c=new CheckBox{Content=label,Style=(Style)win.FindResource("Check"),IsChecked=true,
                    Padding=new Thickness(8,0,0,0),Margin=new Thickness(0,7,0,7)};
                ui.Add(c);return c;
            };
            var steam=option("Steam    网页与 HTTP 缓存");
            var epic=option("Epic Games    启动器网页缓存");
            ui.Note("检查创建、修改均满 30 天的缓存文件。跳过正在运行的启动器，不进入游戏库、存档或安装目录中的游戏文件夹。");
            ui.Cancel();var ok=ui.Button("开始检查","Main",delegate{ui.Dialog.DialogResult=true;});
            RoutedEventHandler changed=delegate{ok.IsEnabled=steam.IsChecked==true || epic.IsChecked==true;};
            steam.Click+=changed;epic.Click+=changed;
            if(!ui.Show())return;
            bool checkSteam=steam.IsChecked==true,checkEpic=epic.IsChecked==true;
            StorageScan scan=null;
            if(StorageWork("检查游戏缓存",token=>{
                scan=new StorageScan(StorageMode.Special,token){GameOnly=true};
                try{scan.Games(checkSteam,checkEpic);}finally{scan.ReleaseScratch();}
            },()=>scan==null?"正在准备":scan.Status+"\n"+scan.Rate(scan.Visited,0),()=>scan))
                StorageReview(scan);
        }

        DataTemplate StorageRow()
        {
            var dock=new FrameworkElementFactory(typeof(DockPanel));
            dock.SetValue(FrameworkElement.MarginProperty,new Thickness(5,6,8,6));
            var check=new FrameworkElementFactory(typeof(CheckBox));
            check.SetValue(FrameworkElement.StyleProperty,win.FindResource("Check"));
            check.SetValue(FrameworkElement.MarginProperty,new Thickness(0,0,10,0));
            check.SetBinding(UIElement.IsEnabledProperty,new Binding("Allowed"));
            check.SetBinding(CheckBox.IsCheckedProperty,new Binding("Picked"){Mode=BindingMode.TwoWay,UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged});
            check.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty,new Binding("Title"));
            dock.AppendChild(check);
            var body=new FrameworkElementFactory(typeof(StackPanel));
            foreach(string name in new[]{"Title","Caption"})
            {
                var line=new FrameworkElementFactory(typeof(TextBlock));
                line.SetBinding(TextBlock.TextProperty,new Binding(name));
                line.SetBinding(FrameworkElement.ToolTipProperty,new Binding(name));
                line.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
                line.SetValue(TextBlock.FontSizeProperty,name=="Title"?14.0:12.0);
                if(name=="Title")line.SetValue(TextBlock.FontWeightProperty,FontWeights.DemiBold);
                else line.SetValue(FrameworkElement.MarginProperty,new Thickness(0,2,0,0));
                body.AppendChild(line);
            }
            dock.AppendChild(body);return new DataTemplate{VisualTree=dock};
        }

        void StorageReview(StorageScan scan)
        {
            if(scan==null)return;
            bool dup=scan.Mode==StorageMode.Duplicate, move=scan.Mode==StorageMode.Move,
                downloads=scan.Mode==StorageMode.Downloads;
            var items=scan.Items;
            string title=dup?"重复文件  ·  "+scan.Groups+" 组":move?"跨盘搬迁":
                downloads?"下载整理":scan.GameOnly?"游戏缓存":"专项清理";
            var ui=new Sheet(this,title+"  ·  "+items.Count.ToString("N0")+" 项",830);
            ui.Note(scan.Summary+(dup || downloads?"比对已读 "+Format.Size(scan.ReadBytes)+"。":""));
            if(scan.ActiveGames.Count>0)ui.Note("已跳过 "+String.Join("、",scan.ActiveGames)+"。请完全退出启动器后再检查。",true);
            if(downloads && scan.Roots.Count>0)ui.Readable(scan.Roots[0],54);
            if(scan.Roots.Count>0 && scan.Mode==StorageMode.Special)
                ui.Readable("已检查的位置\r\n"+String.Join("\r\n",scan.Roots),65);
            if(items.Count==0)
            {
                ui.Note("未发现符合条件的项目。请核对扫描位置、文件格式和保护名单。",true);
                ui.Cancel();ui.Show();return;
            }
            ui.Note(downloads?"发现 "+scan.Groups+" 组重复下载。请核对每组的保留件。独立安装包和压缩包需要逐个勾选。":
                scan.GameOnly?"请确认启动器已退出。隔离后部分缓存会重新生成。":
                dup?"点击文件行后可指定保留副本。只会处理已勾选项，保留文件将再次比对。":
                move?"勾选要移动的项目。只能迁往其他盘，遇到同名文件会跳过。":
                "请确认媒体已备份，隔离后聊天软件可能无法显示相应内容。仅查看项目不可勾选。");
            int protectedFiles=items.Count(i=>i.Important);
            if(protectedFiles>0)ui.Note("已保护 "+protectedFiles+" 项可能的重要资料，依据文件类型和路径关键词判断，只供查看。",true);
            var filters=new DockPanel{Margin=new Thickness(0,5,0,7)};
            var group=new ComboBox{Width=210,Height=31,Padding=new Thickness(5),Margin=new Thickness(0,0,8,0)};
            group.Items.Add("全部类别");group.Items.Add("已勾选");
            if(downloads && scan.Groups>0)group.Items.Add("重复下载");
            if(!dup)foreach(var category in items.Where(f=>f.Group==0).Select(f=>f.Kind).Distinct())group.Items.Add(category);
            group.SelectedIndex=0;filters.Children.Add(group);
            var query=new TextBox{Height=31,Padding=new Thickness(6,4,4,0),ToolTip="搜索路径或分类"};
            filters.Children.Add(new TextBlock{Text="筛选路径或分类   ",VerticalAlignment=VerticalAlignment.Center});
            filters.Children.Add(query);
            ui.Add(filters);
            var list=new ListBox { Height=265,HorizontalContentAlignment=HorizontalAlignment.Stretch,
                ItemTemplate=StorageRow(),BorderBrush=Paint("#D9E4E5"),ItemsSource=items };
            VirtualizingPanel.SetIsVirtualizing(list,true);
            VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
            ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
            ui.Add(list);
            var tally=ui.Note("",true);
            Action preview=delegate{
                var current=list.SelectedItem as StorageItem;
                if(current==null){ui.Hint("请先单击文件名选中一行。");return;}
                StoragePreview(current,scan.Mode,ui.Dialog);
            };
            list.MouseDoubleClick+=delegate{preview();};
            var proceed=ui.Button(move?"选择目标文件夹":"核对隔离清单","Main",delegate{ui.Dialog.DialogResult=true;});
            int count=0;long total=0;
            bool batchChange=false;
            Action update=delegate{
                if(batchChange)return;
                tally.Text="当前显示 "+list.Items.Count.ToString("N0")+" 项     ·     全部已选 "+count.ToString("N0")+" 项   "+Format.Size(total)+"（含筛选外项目）";
                proceed.IsEnabled=count>0;
            };
            foreach(var file in items)file.PropertyChanged+=delegate(object s,System.ComponentModel.PropertyChangedEventArgs e){
                if(e.PropertyName!="Picked")return;
                var changed=(StorageItem)s;
                count+=changed.Picked?1:-1; total+=changed.Picked?changed.Bytes:-changed.Bytes;update();
            };
            Action filter=delegate {
                string text=query.Text.Trim();
                list.ItemsSource=items.Where(f=>(group.SelectedIndex==0 || (group.SelectedIndex==1?f.Picked:
                    (string)group.SelectedItem=="重复下载"?f.Group>0:f.Kind==(string)group.SelectedItem)) &&
                    (text.Length==0 || f.Path.IndexOf(text,StorageFiles.Same)>=0 || f.Kind.IndexOf(text,StorageFiles.Same)>=0)).ToList();
                update();
            };
            query.TextChanged+=delegate{filter();};group.SelectionChanged+=delegate{filter();};
            ui.Button("预览","Btn",preview);
            if(dup || downloads && scan.Groups>0)
            {
                ui.Button("保留当前文件","Btn",delegate{
                    var current=list.SelectedItem as StorageItem;
                    if(current==null || current.Group<=0){ui.Hint("请先单击一个重复组内的文件。");return;}
                    foreach(var f in items.Where(x=>x.Group==current.Group))f.Keep(f==current);
                    filter();
                });
                ui.Button("勾选所示副本","Btn",delegate{
                    batchChange=true;foreach(StorageItem row in list.Items)if(row.Group>0)row.Picked=true;batchChange=false;update();
                });
            }
            ui.Button("清除勾选","Btn",delegate{batchChange=true;foreach(var f in items)f.Picked=false;batchChange=false;filter();});
            ui.Cancel();
            update();
            if(!ui.Show())return;
            string destination=null;
            if(move)
            {
                destination=StorageFolder("请选择其他本地磁盘上的个人子文件夹",true);
                if(destination==null)return;
                try
                {
                    if(destination.Length<=3 || !StorageFiles.DirectoryOK(destination,StorageMode.Move))
                        throw new IOException("目标目录不可用或受保护。");
                    if(items.Where(f=>f.Picked).Any(f=>Path.GetPathRoot(f.Path).Equals(Path.GetPathRoot(destination),StorageFiles.Same)))
                        throw new IOException("目标盘必须与所有已选源文件所在盘不同。");
                    if(new DriveInfo(Path.GetPathRoot(destination)).AvailableFreeSpace<total)
                        throw new IOException("目标盘可用空间不足。");
                }
                catch(Exception ex){Tell(ex.Message);return;}
            }
            StorageConfirm(scan,destination);
        }

        void StoragePreview(StorageItem item,StorageMode mode,Window owner)
        {
            var ui=new Sheet(this,"文件预览",625);
            ui.Dialog.Owner=owner;
            ui.Note(item.Title,true);ui.Readable(item.Path);
            ui.Note("最后修改    "+item.Modified.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
            if(item.Hash!=null)ui.Readable("SHA-256    "+item.Hash);
            if(item.Note!=null)ui.Note(item.Note);
            string ext=Path.GetExtension(item.Path).ToLowerInvariant();
            try
            {
                if(item.Bytes<=24*1024*1024 && new[]{".jpg",".jpeg",".png",".bmp",".gif"}.Contains(ext))
                {
                    using(var stream=StorageFiles.Read(item,mode))
                    {
                        var bmp=new BitmapImage();bmp.BeginInit();bmp.StreamSource=stream;
                        bmp.DecodePixelWidth=420;bmp.DecodePixelHeight=300;bmp.CacheOption=BitmapCacheOption.OnLoad;
                        bmp.EndInit();bmp.Freeze();
                        ui.Add(new Image{Source=bmp,Height=210,Stretch=Stretch.Uniform});
                    }
                }
                else if(ext==".txt" || ext==".md" || ext==".csv")
                {
                    using(var stream=StorageFiles.Read(item,mode))
                    using(var reader=new StreamReader(stream,Encoding.UTF8,true))
                    {
                        char[] buf=new char[2048];int read=reader.Read(buf,0,buf.Length);
                        ui.Note("文本开头（最多 2,048 个字符）"); ui.Readable(new string(buf,0,read),160);
                    }
                }
                else ui.Note("此格式或大小仅显示属性，不会启动文件。");
            }
            catch(Exception ex){ui.Note("无法预览   "+ex.Message);}
            if(ext!=".lnk")ui.Button("定位文件","Btn",delegate{Locate(item.Path);});
            if(item.Allowed)ui.Button(item.Picked?"取消勾选":"勾选此项","Main",delegate{item.Picked=!item.Picked;ui.Dialog.DialogResult=true;});
            ui.Cancel();ui.Show();
        }

        void StorageConfirm(StorageScan scan,string destination)
        {
            bool move=destination!=null, dup=scan.Mode==StorageMode.Duplicate, downloads=scan.Mode==StorageMode.Downloads;
            var groups=scan.Items.Where(f=>f.Picked && f.Allowed).GroupBy(f=>f.Group).ToList();
            int count=groups.Sum(g=>g.Count());
            if(count==0)return;
            var keepers=scan.Items.Where(f=>f.Keeper).ToDictionary(f=>f.Group);
            var confirm=new Sheet(this,move?"确认搬迁 "+count+" 个文件":"确认隔离 "+count+" 个文件",720);
            var lines=new List<string>();
            confirm.Note("所选文件共 "+Format.Size(groups.SelectMany(g=>g).Sum(f=>f.Bytes))+"。"+
                (dup?"中风险    ·    每组锁定保留件，再对副本和保留件完整计算 SHA-256。":
                "高风险    ·    原路径将无法继续打开文件，关联应用可能需要重新指定位置。")+
                "将加密保存操作前清单。");
            if(move)confirm.Readable("目标文件夹    "+destination);
            foreach(var g in groups)
            {
                if(g.Key>0)lines.Add("保留    "+keepers[g.Key].Path);
                foreach(var item in g)lines.Add((move?"搬迁    ":"隔离    ")+item.Path);
            }
            confirm.Add(new ListBox{ItemsSource=lines,Height=195,FontSize=13});
            confirm.Note(move?"先复制并校验，再隔离原件。同名跳过。若中断，目标盘可能留有副本。":
                dup?"即使文件正文相同，副本也可能具有不同用途或附加数据。请核对必须保留的位置。":
                downloads?"下载包可能是唯一副本。重复组将锁定保留件并复核 SHA-256，其他文件请逐个确认用途。":
                scan.GameOnly?"将再次核对启动器状态。缓存缺失可能使游戏商店下次打开时需要重新下载资源。":
                "聊天图片、视频可能是唯一副本。请先备份，关闭相关应用。失效快捷方式也可能指向临时移走的文件。",true);
            confirm.Note("可在隔离区恢复。隔离仍占用原盘空间，清理隔离副本后才会释放。");
            var check=new CheckBox{Style=(Style)win.FindResource("Check"),Padding=new Thickness(7,0,0,0),
                Margin=new Thickness(0,8,0,0),Content="已核对全部路径，确认处理所选文件"};
            confirm.Add(check);confirm.Cancel("取消");
            var ok=confirm.Button(move?"确认搬迁":"确认隔离","Danger",delegate{if(check.IsChecked==true)confirm.Dialog.DialogResult=true;});
            ok.IsEnabled=false;check.Click+=delegate{ok.IsEnabled=check.IsChecked==true;};
            if(!confirm.Show())return;
            int done=0,attempted=0;
            var problems=new List<string>();
            var delta=new VolumeDelta(groups.SelectMany(g=>g).Select(f=>f.Path).Concat(new[]{destination,SafeStore.Data}));
            bool complete=StorageWork(move?"正在复制并校验":"正在复核并隔离",token=>{
                token.ThrowIfCancellationRequested();
                SafeStore.ReloadExclusions(true);
                using(CleanupBatch.Begin((move?"搬迁至 "+destination:dup?"重复文件隔离":downloads?"下载整理":
                    scan.GameOnly?"游戏缓存":"专项清理")+"    ·    "+count+" 项",lines))
                foreach(var g in groups)
                {
                    token.ThrowIfCancellationRequested();
                    StorageItem keep=g.Key>0?keepers[g.Key]:null;
                    FileStream held=null;
                    try
                    {
                        if(keep!=null)held=StorageFiles.HoldKeeper(keep,token);
                        foreach(var file in g)
                        {
                            token.ThrowIfCancellationRequested();
                            try
                            {
                                if(move)StorageFiles.Transfer(file,destination,token);
                                else StorageFiles.Quarantine(file,keep,token);
                                done++;
                            }
                            catch(OperationCanceledException){throw;}
                            catch(Exception ex){problems.Add(file.Path+"    "+ex.Message);}
                            attempted++;
                        }
                    }
                    catch(OperationCanceledException){throw;}
                    catch(Exception ex){problems.Add("跳过整组 "+g.Key+"    "+ex.Message);attempted+=g.Count();}
                    finally{if(held!=null)held.Dispose();}
                }
            },()=>"已处理 "+attempted+" / "+count+" 项");
            var result=new Sheet(this,complete?"处理结果":"已停止处理",600);
            result.Note("已完成 "+done+" / "+count+" 项。"+(move?"请检查目标副本。":"")+"可在隔离区中还原原件。",true);
            string change=delta.Report();
            AddSpaceResult(result,delta);
            SafeStore.Log("文件处理结果",change);
            if(move)result.Readable(destination);
            if(problems.Count>0)result.Readable(String.Join("\r\n\r\n",problems.Take(100)),225);
            if(problems.Count>100)result.Note("仅显示前 100 条提示。");
            result.Cancel("完成");result.Show();
        }
    }
}
