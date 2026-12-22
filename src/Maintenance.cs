using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace QingJian
{
    internal sealed partial class Desktop
    {
        void VaultPage()
        {
            while(true)
            {
                int errors=0;
                List<SafeStore.Entry> entries=null;
                if(!StorageWork("正在读取隔离区",delegate(CancellationToken t){entries=SafeStore.List(out errors);},
                    delegate{return "检查本机已就绪的固定盘";}) || entries==null)return;
                var ui=new Sheet(this,"文件隔离区",762);
                ui.Note("共 "+entries.Count+" 个文件，仍占用 "+Format.Size(entries.Sum(e=>e.Size))+"。还原不会覆盖已有文件。",true);
                if(errors>0)ui.Note("有 "+errors+" 条记录或磁盘未能核实，已跳过。请检查磁盘连接、账户与目录权限。");
                if(entries.Count==0){ui.Note("这里会显示使用当前 Windows 账户隔离的文件。");ui.Cancel();ui.Show();return;}
                ui.Note("可按住 Ctrl 或 Shift 多选。原文件夹必须存在。请在原机原账户下还原。");
                var filters=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,5,0,9)};
                var roots=entries.Select(x=>Path.GetPathRoot(x.Original)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x).ToList();
                var drive=new ComboBox{ItemsSource=new[]{"全部磁盘"}.Concat(roots),SelectedIndex=0,Width=120,Height=30,VerticalContentAlignment=VerticalAlignment.Center};
                var time=new ComboBox{ItemsSource=new[]{"所有日期","已满 7 天","已满 15 天","已满 30 天"},SelectedIndex=0,Width=133,Height=30,Margin=new Thickness(10,0,15,0),VerticalContentAlignment=VerticalAlignment.Center};
                var scope=new TextBlock{VerticalAlignment=VerticalAlignment.Center};
                filters.Children.Add(drive);filters.Children.Add(time);filters.Children.Add(scope);ui.Add(filters);
                var list=new ListBox{SelectionMode=SelectionMode.Extended,Height=230,FontSize=13};
                Action filter=delegate{
                    list.UnselectAll();
                    var view=MatchVault(entries,drive.SelectedIndex>0?(string)drive.SelectedItem:null,
                        new[]{0,7,15,30}[Math.Max(0,time.SelectedIndex)],DateTime.UtcNow).ToList();
                    list.ItemsSource=view;scope.Text="当前显示 "+view.Count+" 项    "+Format.Size(view.Sum(v=>v.Size));
                };
                filter();drive.SelectionChanged+=delegate{filter();};time.SelectionChanged+=delegate{filter();};
                ui.Add(list);
                var description=ui.Note("请选择文件。");
                bool purge=false;
                ui.Button("选中当前列表","Link",list.SelectAll);
                ui.Button("取消选择","Link",list.UnselectAll);
                var remove=ui.Button("彻底清理","Danger",delegate{purge=true;ui.Dialog.DialogResult=true;});
                var restore=ui.Button("还原所选","Main",delegate{ui.Dialog.DialogResult=true;});
                remove.IsEnabled=restore.IsEnabled=false;
                list.SelectionChanged+=delegate{
                    var chosen=list.SelectedItems.Cast<SafeStore.Entry>().ToArray();
                    remove.IsEnabled=restore.IsEnabled=chosen.Length>0;
                    description.Text=chosen.Length==0?"请选择文件。":chosen.Length+" 个文件    "+Format.Size(chosen.Sum(e=>e.Size))+
                        (chosen.Length==1?"\n"+chosen[0].Reason+"\n"+chosen[0].Original:"");
                };
                ui.Cancel();
                if(!ui.Show())return;
                var batchItems=list.SelectedItems.Cast<SafeStore.Entry>().ToList();
                if(batchItems.Count==0)return;
                if(purge)
                {
                    var ask=new Sheet(this,"永久删除这 "+batchItems.Count+" 个隔离文件？",650);
                    ask.Note("将移除隔离副本，共 "+Format.Size(batchItems.Sum(e=>e.Size))+"。此操作不会放入回收站，无法从轻检还原。",true);
                    ask.Readable(String.Join("\r\n",batchItems.Select(e=>e.Original)),217);
                    var sure=new CheckBox{Content="已核对文件和备份，确认不再需要这些副本",Padding=new Thickness(8,0,0,0),
                        Style=(Style)win.FindResource("Check"),Margin=new Thickness(0,11,0,2)};
                    ask.Add(sure);ask.Cancel("取消");
                    var button=ask.Button("永久删除","Danger",delegate{if(sure.IsChecked==true)ask.Dialog.DialogResult=true;});
                    button.IsEnabled=false;sure.Click+=delegate{button.IsEnabled=sure.IsChecked==true;};
                    if(!ask.Show())continue;
                }
                int done=0;
                long completedBytes=0;
                var failed=new List<string>();
                var delta=new VolumeDelta(batchItems.Select(e=>e.Original));
                StorageWork(purge?"清理隔离副本":"还原文件",delegate(CancellationToken t){
                    using(purge?CleanupBatch.Begin("永久清理隔离文件（仅清单，无法恢复）",batchItems.Select(x=>x.Original)):null)
                    foreach(var e in batchItems)
                    {
                        if(t.IsCancellationRequested)break;
                        try{SafeStore.Finish(e,purge);done++;completedBytes+=e.Size;}
                        catch(Exception ex){failed.Add(e.Original+"    "+ex.Message);}
                    }
                },delegate{return "已完成 "+done+" / "+batchItems.Count+" 项";});
                string report=(purge?"彻底清理":"还原")+"成功 "+done+" 项    ·    失败 "+failed.Count+
                    " 项    ·    未执行 "+(batchItems.Count-done-failed.Count)+" 项\n已处理文件逻辑大小 "+
                    Format.Size(completedBytes)+"。"+CleanupInsights.NetSpace(delta.Measure());
                SafeStore.Log(purge?"隔离区清理效果":"还原结果",report.Replace('\n',' '));
                if(failed.Count>0)report+="\n未完成原因\n"+String.Join("\n",failed.Take(5));
                SpaceResult(purge?"清理效果报告":"还原结果",report,delta);
                FillDisks();RefreshNotices();
                if(done==entries.Count)return;
            }
        }
        void HistoryPage()
        {
            var ui=new Sheet(this,"清理记录与恢复",712);
            var rows=SafeStore.Read("operations.tsv").Split(new[]{'\n'},StringSplitOptions.RemoveEmptyEntries)
                .Select(line=>line.TrimEnd('\r').Split('\t')).Where(r=>r.Length==4).Reverse().ToList();
            long size=0;
            foreach(var row in rows)
            {
                long value;if(row[1]=="彻底清理" && Int64.TryParse(row[2],out value) && value>0 && size<=Int64.MaxValue-value)size+=value;
            }
            ui.Note("累计彻底清理 "+Format.Size(size)+"    ·    已还原 "+rows.Count(r=>r[1]=="还原文件")+" 个文件",true);
            ui.Note("按彻底删除的隔离文件逻辑大小统计。磁盘实际可用空间会受压缩和其他写入影响。隔离与移入回收站不计入。");
            if(rows.Count==0)ui.Note("暂无处理记录。");
            else ui.Readable(String.Join("\r\n\r\n",rows.Take(250).Select(r=>r[0]+"    "+r[1]+"\r\n"+r[3])),255);
            ui.Note("显示最近 250 条。完整记录保存在 "+Path.Combine(SafeStore.Data,"operations.tsv")+"，包含本机路径，请勿随软件分享。");
            bool bin=false;
            ui.Cancel();
            ui.Button("注册表备份与回收站","Btn",delegate{bin=true;ui.Dialog.DialogResult=true;});
            ui.Button("打开隔离区","Main",delegate{ui.Dialog.DialogResult=true;});
            if(ui.Show()){if(bin)Recovery();else VaultPage();}
        }
        void ProtectionPage()
        {
            var ui=new Sheet(this,"保护名单",665);
            ui.Note("将重要文件或文件夹排除在文件扫描和清理之外，文件夹包含所有子目录。名单保存在当前账户，已有扫描结果请重新扫描。");
            ui.Row("注册表忽略名单","查看忽略的登记项，也可取消忽略。",RegistryIgnorePage);
            var items=new ListBox{Height=192,SelectionMode=SelectionMode.Extended,Margin=new Thickness(0,8,0,5)};
            foreach(var s in SafeStore.Exclusions)items.Items.Add(s);
            ui.Add(items);
            Action<string> add=delegate(string path){
                if(String.IsNullOrEmpty(path))return;
                try{var p=SafeStore.Normal(path);if(!items.Items.Contains(p))items.Items.Add(p);}
                catch(Exception ex){Tell(ex.Message);}
            };
            ui.Button("添加文件","Btn",delegate{
                var dialog=new OpenFileDialog{Multiselect=true,DereferenceLinks=false,Title="添加保护文件"};
                if(dialog.ShowDialog(ui.Dialog)==true)foreach(string file in dialog.FileNames)add(file);
            });
            ui.Button("添加文件夹","Btn",delegate{add(StorageFolder("保护此文件夹及其全部内容"));});
            ui.Button("移出名单","Link",delegate{foreach(string name in items.SelectedItems.Cast<string>().ToArray())items.Items.Remove(name);});
            ui.Cancel("取消");
            ui.Button("保存","Main",delegate{
                try{SafeStore.SaveExclusions(items.Items.Cast<string>());ui.Dialog.DialogResult=true;}
                catch(Exception e){Tell("保存失败\n"+e.Message);}
            });
            ui.Show();
        }
        void Guide()
        {
            var ui=new Sheet(this,"轻检 3.4.5 使用说明",780);
            using(var source=Assembly.GetExecutingAssembly().GetManifestResourceStream("Guide.txt"))
            {
                if(source!=null)using(var r=new StreamReader(source))ui.Readable(r.ReadToEnd(),465);
                else ui.Note("请查看软件包中的使用说明。");
            }
            ui.Cancel();ui.Show();
        }
        static string AppLocation {get{return Assembly.GetExecutingAssembly().Location;}}
        static string FileDigest(string path)
        {
            using(var h=SHA256.Create())using(var f=File.OpenRead(path))
                return BitConverter.ToString(h.ComputeHash(f)).Replace("-","");
        }
        internal static string CompareRelease(string version)
        {
            Version v;
            if(!Version.TryParse(version.Trim(),out v))throw new IOException("请提供点分版本号，如 2.0.1。");
            var here=Assembly.GetExecutingAssembly().GetName().Version;
            int cmp=new Version(v.Major,v.Minor,Math.Max(0,v.Build),Math.Max(0,v.Revision)).CompareTo(here);
            return "待核对版本 "+v+"，"+(cmp>0?"比当前版本新。请核对发布者及校验值。":cmp==0?"与本机版本相同。":"早于当前版本。");
        }
        void CustomUpdatePage()
        {
            var ui=new Sheet(this,"其他更新地址 · 仅手动下载",665);
            var here=Assembly.GetExecutingAssembly().GetName().Version;
            ui.Note("当前版本  "+here.ToString(3)+"    ·    请使用发布者提供的固定地址",true);
            ui.Note("此处仅用于兼容其他来源的 latest.txt。保存的地址只在本页使用，一键更新和离线导入都需要通过内置发布公钥验证。");
            var input=new TextBox{Text=SafeStore.Read("update-url.txt").Trim(),MaxLength=1024,Padding=new Thickness(8,6,8,6),Margin=new Thickness(0,6,0,6)};
            ui.Add(input);
            var state=ui.Note("仅在点击检查或下载时联网。只使用你信任的地址，校验值不能证明发布者身份。");
            var cts=new CancellationTokenSource();
            ui.Dialog.Closed+=delegate{cts.Cancel();};
            ReleaseFeed feed=null;
            bool working=false;
            var save=ui.Button("保存地址","Btn",delegate{
                try{
                    string url=String.IsNullOrWhiteSpace(input.Text)?"":ReleaseFeed.Endpoint(input.Text).AbsoluteUri;
                    SafeStore.Write("update-url.txt",url);
                    state.Text=url.Length==0?"已移除更新地址。":"已保存地址。下次可直接检查。";
                }catch(Exception e){state.Text=e.Message;}
            });
            var check=ui.Button("检查更新","Main",delegate{});
            var setup=ui.Button("下载安装版","Btn",delegate{});
            var zip=ui.Button("下载便携版","Btn",delegate{});
            Action refresh=delegate{
                input.IsEnabled=save.IsEnabled=check.IsEnabled=!working;
                setup.IsEnabled=zip.IsEnabled=!working && feed!=null && feed.Setup!=null && feed.Version>here;
            };
            input.TextChanged+=delegate{feed=null;refresh();};
            check.Click+=async delegate{
                if(working)return;
                working=true;feed=null;refresh();state.Text="正在读取版本清单…";
                try
                {
                    feed=await ReleaseFeed.Check(input.Text,cts.Token);
                    state.Text=CompareRelease(feed.Version.ToString())+
                        (feed.Setup==null?" 未提供下载信息。":feed.Version>here?" 选择与现在相同的版本类型下载。":" 暂时无需升级。");
                }
                catch(Exception e){state.Text="检查未完成。"+e.Message;}
                finally{working=false;refresh();}
            };
            Func<bool,Task> download=async delegate(bool installer)
            {
                if(working || feed==null || feed.Version<=here)return;
                string ext=installer?".exe":".zip";
                var picker=new SaveFileDialog{Title="保存到新文件，不覆盖现有程序",FileName="轻检-"+feed.Version.ToString(3)+(installer?"-安装版":"-便携版")+ext,
                    DefaultExt=ext,Filter=installer?"安装程序 (*.exe)|*.exe":"便携包 (*.zip)|*.zip"};
                if(picker.ShowDialog(ui.Dialog)!=true)return;
                if(File.Exists(picker.FileName)){state.Text="文件已存在，请更换保存名称。";return;}
                working=true;refresh();state.Text="正在下载并核对 SHA-256…";
                try
                {
                    await feed.Save(installer,picker.FileName,cts.Token);
                    state.Text="已核对并保存到 "+picker.FileName+"。请关闭轻检后"+(installer?"运行新版安装包，选择更新。":"解压并替换原程序。");
                }
                catch(Exception e){state.Text="下载未完成，请勿使用未完成的文件。"+e.Message;}
                finally{working=false;refresh();}
            };
            setup.Click+=async delegate{await download(true);};
            zip.Click+=async delegate{await download(false);};
            ui.Cancel();refresh();ui.Show();
        }
        void AboutPage()
        {
            var ui=new Sheet(this,"设置与更新",690);
            ui.Note(SafeLaunch.Enabled?"安全模式只临时使用默认偏好。正常重开即可恢复之前的偏好。":"若界面异常，按住 Shift 打开轻检，或用 --safe-mode 临时使用默认偏好。");
            ui.Row("清理规则更新","独立检查应用缓存匹配规则，不用重新安装轻检。",RulesUpdatePage);
            ui.Note("轻检  "+Assembly.GetExecutingAssembly().GetName().Version.ToString(3)+"    ·    "+(Environment.Is64BitProcess?"64 位":"32 位")+"    ·    当前账户",true);
            ui.Note(StartupTiming.Snapshot());
            var onStart=new CheckBox{Content="启动时检查更新",IsChecked=StartupUpdateEnabled,
                Style=(Style)win.FindResource("Check"),Padding=new Thickness(8,0,0,0),Margin=new Thickness(0,10,0,4)};
            onStart.Click+=delegate{
                bool enabled=onStart.IsChecked==true;
                try
                {
                    SafeStore.Write(StartupUpdateFile,enabled?"on":"off");
                    if(!enabled)StopStartupCheck();
                }
                catch(Exception ex){onStart.IsChecked=StartupUpdateEnabled;Tell("无法保存更新设置。\n"+ex.Message);}
            };
            onStart.IsEnabled=!ManualMode;
            ui.Add(onStart);
            var manualHint=ui.Note("极简运行已暂停启动检查。关闭极简运行后恢复原设置。");
            manualHint.Visibility=ManualMode?Visibility.Visible:Visibility.Collapsed;
            ui.Note("打开轻检时只联网查询版本清单。发现新版会提醒你，点击更新后才下载。");
            ui.Row("显示与性能","调整省内存绘制、运行方式、扫描档位和外观。",delegate{DisplayPage();onStart.IsEnabled=!ManualMode;onStart.IsChecked=StartupUpdateEnabled;manualHint.Visibility=ManualMode?Visibility.Visible:Visibility.Collapsed;});
            ui.Row("定时体检与保护","查看计划任务，设置重要文件保护。",delegate{
                var options=new Sheet(this,"定时体检与保护",530);
                options.Row("定时体检","设置或停用每日检查",delegate{SchedulePage(options.Hint);});
                options.Row("保护名单","管理文件、文件夹和注册表忽略项",ProtectionPage);
                options.Cancel();options.Show();
            });
            bool location=false;
            ui.Row("数据存储位置",SafeStore.Data,delegate{location=true;ui.Dialog.DialogResult=true;});
            ui.Row("扫描设置","设置临时文件最低保留天数和注册表检查范围。",delegate{ui.Dialog.DialogResult=true;});
            ui.Note("本机程序 SHA-256",true);
            string hash="";
            try{hash=FileDigest(AppLocation);}catch{}
            ui.Readable(hash.Length==0?"未能读取程序文件":hash,68);
            string issuer;
            try{using(var cert=X509Certificate.CreateFromSignedFile(AppLocation))issuer=cert.Subject;}
            catch{issuer="未检出嵌入签名";}
            ui.Note("签名信息    "+issuer+"\n此处未验证发布者身份。请从独立可信渠道取得校验值。");
            var input=new TextBox{Padding=new Thickness(8,6,8,6),Margin=new Thickness(0,4,0,6),MaxLength=1024};
            ui.Note("粘贴来自可信渠道的 SHA-256，核对正在运行的程序。");
            ui.Add(input);
            var status=ui.Note("也可在本机选择另一份轻检 EXE 来比较版本。不会启动该文件。");
            ui.Button("核对 SHA-256","Btn",delegate{
                string expected=input.Text.Trim().Replace(" ","").Replace("-","");
                status.Text=hash.Length==64 && String.Equals(hash,expected,StringComparison.OrdinalIgnoreCase)?
                    "与输入的 SHA-256 一致。":"校验值不符或格式错误，请核对文件。";
            });
            ui.Button("选择新版文件","Btn",delegate{
                var pick=new OpenFileDialog{Title="比较轻检版本",Filter="轻检程序 (*.exe)|*.exe"};
                if(pick.ShowDialog(ui.Dialog)!=true)return;
                try
                {
                    var f=FileVersionInfo.GetVersionInfo(pick.FileName);
                    if(f.ProductName!="轻检")throw new IOException("所选文件没有轻检的产品标识。");
                    status.Text=CompareRelease(f.FileVersion);
                }catch(Exception ex){status.Text=ex.Message;}
            });
            bool online=false;
            ui.Button("检查更新","Main",delegate{online=true;ui.Dialog.DialogResult=true;});
            ui.Cancel();
            if(ui.Show()){if(online)UpdatePage();else if(location)DataFolderPage();else Preferences();}
        }

        // Task Scheduler runs the current user, interactive token, normal integrity, no stored password.
        const string healthDescription="QingJian.2.HealthCheck.ReadOnly";
        static string TaskName {get{return "QingJian-Health-"+WindowsIdentity.GetCurrent().User.Value;}}
        internal static dynamic Scheduler()
        {
            dynamic service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true));service.Connect();return service;
        }
        internal static bool HasTask(dynamic root,out string status)
        {
            try
            {
                dynamic current=root.GetTask(TaskName);
                if(current.Definition.RegistrationInfo.Description!=healthDescription)
                    throw new InvalidOperationException("同名任务并非由轻检创建，已停止。");
                status="已设置    下次计划时间 "+((DateTime)current.NextRunTime).ToString("yyyy-MM-dd HH:mm")+
                    "\n"+(string)current.Definition.Actions[1].Path;
                return true;
            }
            catch(Exception ex)
            {
                if((uint)ex.HResult!=0x80070002 && (uint)ex.HResult!=0x8004130F)throw;
                status="尚未启用。";return false;
            }
        }
        internal static object HealthDefinition(dynamic service,DateTime time)
        {
            dynamic def=service.NewTask(0);
            def.RegistrationInfo.Description=healthDescription;
            def.Principal.UserId=WindowsIdentity.GetCurrent().Name;
            def.Principal.LogonType=3;def.Principal.RunLevel=0;
            def.Settings.ExecutionTimeLimit="PT30M";def.Settings.MultipleInstances=2;
            def.Settings.DisallowStartIfOnBatteries=false;def.Settings.StopIfGoingOnBatteries=false;
            dynamic start=def.Triggers.Create(2);
            start.DaysInterval=(short)1;
            start.StartBoundary=(time>DateTime.Now?time:time.AddDays(1)).ToString("yyyy-MM-dd'T'HH:mm:ss",CultureInfo.InvariantCulture);
            dynamic action=def.Actions.Create(0);
            action.Path=AppLocation;action.Arguments="--scheduled-health";action.WorkingDirectory=Path.GetDirectoryName(AppLocation);
            return def;
        }
        void Schedules(){SchedulePage(Tell);}
        void SchedulePage(Action<string> completed)
        {
            try
            {
                dynamic service=Scheduler(),root=service.GetFolder(@"\");
                string state;
                bool exists=HasTask((object)root,out state);
                var ui=new Sheet(this,"定时体检",610);
                ui.Note(state,true);
                ui.Note("每天在当前账户已登录时执行一次默认快速检查，仅读取本机信息。摘要在「体检记录」中查看，不会删除、联网或安装驱动。");
                ui.Note("选择每天的本地时间（24 小时制）",true);
                var clock=new TextBox{Text="18:00",Width=140,HorizontalAlignment=HorizontalAlignment.Left,Padding=new Thickness(8,5,8,5)};
                ui.Add(clock);if(ManualMode)ui.Note("极简运行已暂停定时体检。已有 Windows 任务可在这里停用。",true);ui.Note("任务会使用当前程序路径。移动、卸载或删除程序前，请先停用任务。");
                ui.Readable(AppLocation,72);
                bool remove=false;
                ui.Cancel("取消");
                if(exists)ui.Button("停用任务","Btn",delegate{remove=true;ui.Dialog.DialogResult=true;});
                clock.IsEnabled=!ManualMode;
                ui.Button(exists?"更新计划":"开启定时体检","Main",delegate{ui.Dialog.DialogResult=true;}).IsEnabled=!ManualMode;
                if(!ui.Show())return;
                if(remove)
                {
                    if(HasTask((object)root,out state))root.DeleteTask(TaskName,0);
                    completed("已停用定时体检。");return;
                }
                DateTime time;
                if(!DateTime.TryParseExact(clock.Text.Trim(),"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out time))
                    throw new IOException("时间格式应为 HH:mm，例如 18:00。");
                if(!DiskCatalog.IsReady(Path.GetPathRoot(AppLocation)))throw new IOException("请将程序保存在本机固定磁盘后再启用。");
                dynamic def=HealthDefinition((object)service,time);
                root.RegisterTaskDefinition(TaskName,def,exists?4:2,WindowsIdentity.GetCurrent().Name,null,3,null);
                completed("定时体检已保存，每天 "+clock.Text.Trim()+" 运行。");
            }
            catch(Exception e){Tell("无法读取或修改任务计划。\n"+e.Message);}
        }
    }
}
