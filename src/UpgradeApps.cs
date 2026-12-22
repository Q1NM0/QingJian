using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace QingJian
{
    internal sealed class DesktopApp
    {
        internal string Name, Publisher, Version, Key, Location, Scope;
        internal long Size;
        internal string SizeText {get{return Size>0?Format.Size(Size):"大小未知";}}
        public override string ToString(){return DriverRow.Join(Name,Version,Publisher,SizeText);}
        internal bool Matches(string text){return (Name+" "+Publisher+" "+Version).IndexOf(text,StringComparison.CurrentCultureIgnoreCase)>=0;}
    }
    internal sealed class AppSnapshot
    {
        internal readonly List<DesktopApp> Entries=new List<DesktopApp>();
        internal int Skipped;
        internal readonly List<string> Dirs=new List<string>();
        internal ScanContext Residue;
        internal static string Clean(object raw,int limit)
        {
            var s=raw as string;
            if(String.IsNullOrWhiteSpace(s) || s.Length>limit || Regex.IsMatch(s,@"[\p{Cc}\p{Cf}]"))return "";
            return s.Trim();
        }
        internal static DesktopApp Read(string key,string scope,Func<string,object> value)
        {
            string name=Clean(value("DisplayName"),260);
            if(name=="" || Convert.ToString(value("SystemComponent"))=="1" ||
                value("ParentKeyName")!=null || value("ReleaseType")!=null)return null;
            long size;
            if(!Int64.TryParse(Convert.ToString(value("EstimatedSize")),out size) || size<0 || size>UInt32.MaxValue)size=0;
            string location=Clean(value("InstallLocation"),248);
            if(location.Length>1 && location.First()=='"' && location.Last()=='"')
                location=location.Substring(1,location.Length-2);
            location=location.TrimEnd('\\');
            if(!UpgradeBackup.LocalSyntax(location))location="";
            return new DesktopApp{Name=name,Publisher=Clean(value("Publisher"),160),Version=Clean(value("DisplayVersion"),100),
                Location=location,Key=key,Scope=scope,Size=size*1024};
        }
        // Only read desktop registration metadata. UninstallString and DisplayIcon are
        // never executed. Removal happens entirely in Windows Settings.
        internal static AppSnapshot Load(CancellationToken token)
        {
            var result=new AppSnapshot();
            foreach(bool machine in new[]{false,true})
            foreach(bool wow in new[]{false,true})
            {
                if(wow && !Environment.Is64BitOperatingSystem)continue;
                var branch=new LeftoverScanner.Branch(machine,wow,false);
                token.ThrowIfCancellationRequested();
                try
                {
                    using(var root=KeyUsageInventory.OpenUninstall(branch))
                    {
                        if(root==null)continue;
                        foreach(string name in root.GetSubKeyNames())
                        {
                            token.ThrowIfCancellationRequested();
                            try
                            {
                                if(Clean(name,255)!=name || name.Contains("\\"))continue;
                                using(var key=KeyUsageInventory.OpenChild(root,name))
                                {
                                    if(key==null)continue;
                                    var item=Read(branch.Prefix+name,machine?"本机":"当前用户",
                                        field=>key.GetValue(field,null,RegistryValueOptions.DoNotExpandEnvironmentNames));
                                    if(item!=null)result.Entries.Add(item);
                                }
                            }
                            catch(OperationCanceledException){throw;}
                            catch(Exception){result.Skipped++;}
                        }
                    }
                }
                catch(OperationCanceledException){throw;}
                catch(Exception){result.Skipped++;}
            }
            result.Entries.Sort((a,b)=>StringComparer.CurrentCultureIgnoreCase.Compare(a.Name,b.Name));
            return result;
        }
        internal static IEnumerable<string> Candidates(DesktopApp app)
        {
            if(UpgradeBackup.LocalSyntax(app.Location) && app.Location.Length>3)yield return app.Location;
            if(!UpgradeBackup.Component(app.Name) || app.Name.Length<3)yield break;
            foreach(var id in new[]{Environment.SpecialFolder.LocalApplicationData,Environment.SpecialFolder.ApplicationData,
                Environment.SpecialFolder.CommonApplicationData})
            {
                string root=Environment.GetFolderPath(id);
                if(!UpgradeBackup.LocalSyntax(root))continue;
                yield return Path.Combine(root,app.Name);
                if(UpgradeBackup.Component(app.Publisher) && !String.Equals(app.Name,app.Publisher,StringComparison.OrdinalIgnoreCase))
                    yield return Path.Combine(root,app.Publisher,app.Name);
            }
        }
        internal static List<string> PresentDirs(DesktopApp app)
        {
            var result=new List<string>();
            foreach(string dir in Candidates(app).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if(SafeStore.IsProtected(dir))continue;
                try{UpgradeBackup.RequireLocal(dir,true);result.Add(dir);}
                catch(Exception){}
            }
            return result;
        }
        internal static bool Related(DesktopApp app,Finding item)
        {
            if(item.Category!=Category.Leftover)return false;
            if(String.Equals(app.Key,item.Path,StringComparison.OrdinalIgnoreCase))return true;
            return !String.IsNullOrEmpty(app.Location) && item.Path.IndexOf(@"\App Paths\",StringComparison.OrdinalIgnoreCase)>=0 &&
                item.Reason.StartsWith("程序路径指向已缺失的文件 "+app.Location+"\\",StringComparison.OrdinalIgnoreCase);
        }
        internal static AppSnapshot Capture(DesktopApp app,CancellationToken token)
        {
            var result=Load(token);
            result.Dirs.AddRange(PresentDirs(app));
            var scan=new ScanContext(new Options{Junk=false,EmptyKey=false,Leftover=true},token);
            scan.Run();
            token.ThrowIfCancellationRequested();
            scan.Results.RemoveAll(item=>!Related(app,item));
            scan.Found=scan.Results.Count;
            result.Residue=scan;
            return result;
        }
        internal static string Changes(string title,IEnumerable<string> oldItems,IEnumerable<string> newItems)
        {
            var oldSet=new HashSet<string>(oldItems,StringComparer.OrdinalIgnoreCase);
            var newSet=new HashSet<string>(newItems,StringComparer.OrdinalIgnoreCase);
            int retained=oldSet.Count(newSet.Contains);
            var output=new List<string>{title+"    "+oldSet.Count+" → "+newSet.Count+" 项    ·    仍可见 "+retained+" 项"};
            foreach(var path in newSet.Where(p=>!oldSet.Contains(p)).Take(50))output.Add("  新发现    "+path);
            foreach(var path in oldSet.Where(p=>!newSet.Contains(p)).Take(50))output.Add("  未再检出    "+path);
            if(oldSet.Count-retained>50 || newSet.Count-retained>50)output.Add("每类变化只显示前 50 条。");
            return String.Join("\r\n",output);
        }
        internal string Compare(AppSnapshot before)
        {
            bool limited=before.Residue.Incomplete || Residue.Incomplete || before.Residue.Skipped+Residue.Skipped+before.Skipped+Skipped>0;
            return Changes("安装及同名目录",before.Dirs,Dirs)+"\r\n"+
                Changes("疑似登记残留",before.Residue.Results.Select(x=>x.Path),Residue.Results.Select(x=>x.Path))+"\r\n"+
                (limited?"部分信息未能核实。":"")+"未再检出也可能是权限或路径变化。目录可能包含个人文件或共用数据，仅供查看。";
        }
        internal string Registration(DesktopApp app)
        {
            var now=Entries.FirstOrDefault(v=>String.Equals(v.Key,app.Key,StringComparison.OrdinalIgnoreCase));
            if(now!=null)return now.Name==app.Name && now.Version==app.Version?"原登记仍在。可能尚未卸载、卸载未结束或登记未移除。":"原登记的名称或版本已变化，请检查是否为更新或重装。";
            if(Skipped!=0)return "部分登记无法读取，无法确认卸载状态。";
            if(Entries.Any(v=>String.Equals(v.Name,app.Name,StringComparison.OrdinalIgnoreCase)))return "原登记已消失，但仍有同名应用。请核对版本和安装位置。";
            return "未再找到原应用登记。请在系统中确认卸载是否完成。";
        }
    }
    internal sealed partial class Desktop
    {
        void AppsPage()
        {
            if(busy || driverWorking)return;
            var ui=new Sheet(this,"软件卸载与残留检查",740);
            ui.Note("选择应用后点击「跟踪卸载」。由 Windows 处理卸载，返回轻检后自动复查相关登记和目录。此处仅列出有卸载登记的桌面软件，其他应用见系统列表。");
            var state=ui.Note("正在读取软件清单…",true);
            var query=new TextBox{Height=34,Padding=new Thickness(8,5,6,0),ToolTip="输入软件名称、版本或发布者",Margin=new Thickness(0,4,0,7)};
            ui.Add(query);
            var box=new ListBox{Height=217,FontSize=13,Padding=new Thickness(4)};
            ui.Add(box);
            var detail=ui.Readable("选择一款软件查看登记信息。",104);
            var cts=new CancellationTokenSource();
            ui.Dialog.Closed+=delegate{cts.Cancel();};
            ui.Cancel();
            ui.Button("系统应用列表  ↗","Btn",delegate{Open("ms-settings:appsfeatures");});
            var reload=ui.Button("刷新","Btn",delegate{});
            AppSnapshot data=null;
            ScanContext handoff=null;
            var track=ui.Button("跟踪卸载","Main",delegate{});track.IsEnabled=false;
            Action filter=delegate
            {
                if(data==null)return;
                var shownApps=data.Entries.Where(v=>v.Matches(query.Text.Trim())).ToArray();
                state.Text="按名称、发布者或版本搜索    ·    "+shownApps.Length+" / "+data.Entries.Count+" 个应用"+
                    (data.Skipped==0?"":"    ·    跳过 "+data.Skipped+" 处");
                box.ItemsSource=shownApps;
                if(shownApps.Length>0)box.SelectedIndex=0;
                else detail.Text="没有可显示的应用。";
            };
            box.SelectionChanged+=delegate
            {
                var app=box.SelectedItem as DesktopApp;
                track.IsEnabled=app!=null;
                if(app!=null)detail.Text=DriverRow.Join(app.Name,app.Version,app.Publisher,app.Scope,"估计占用 "+app.SizeText)+
                    "\r\n"+(String.IsNullOrEmpty(app.Location)?"未登记可核对的本机安装目录。":app.Location);
            };
            query.TextChanged+=delegate{filter();};
            Func<Task> load=async delegate
            {
                query.IsEnabled=reload.IsEnabled=box.IsEnabled=track.IsEnabled=false;
                state.Text="正在读取软件清单…";
                try
                {
                    data=await Task.Run(()=>AppSnapshot.Load(cts.Token));
                    if(!cts.IsCancellationRequested)filter();
                }
                catch(OperationCanceledException){}
                catch(Exception ex){state.Text="读取清单失败。"+ex.Message;}
                finally
                {
                    reload.IsEnabled=query.IsEnabled=box.IsEnabled=true;
                    track.IsEnabled=box.SelectedItem!=null;
                }
            };
            ui.Dialog.Loaded+=async delegate{await load();};
            reload.Click+=async delegate{await load();};
            track.Click+=async delegate
            {
                var app=box.SelectedItem as DesktopApp;
                if(app==null)return;
                handoff=TrackUninstall(ui.Dialog,app);
                if(handoff!=null)ui.Dialog.DialogResult=true;
                else await load();
            };
            if(ui.Show() && handoff!=null)
            {
                if(Get<Grid>("Results").IsVisible &&
                    MessageBox.Show(win,"当前扫描列表会被替换。继续查看本次复查结果吗？","轻检",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                ctx=handoff;
                Present();
                Txt("Summary").Text="卸载后复查    ·    "+ctx.Results.Count+" 项待核对";
            }
        }
        ScanContext TrackUninstall(Window owner,DesktopApp app)
        {
            var ui=new Sheet(this,"跟踪卸载",715);ui.Dialog.Owner=owner;
            ui.Note(DriverRow.Join(app.Name,app.Version,app.Publisher),true);
            ui.Note("点「去系统卸载」后，轻检将在本机记录该应用的名称、版本、发布者和登记位置，以后可在「卸载残留」复查或移除记录。请在 Windows 里自行确认卸载，切回本窗口将自动复查一次。");
            ui.Note("若能核实此软件的专属注册表项随卸载变空，轻检会在本机加密保存核实记录，最长 90 天。下次扫描会再次核对。");
            var status=ui.Note("正在记录卸载前的应用登记、程序路径和同名目录…",true);
            var list=new ListBox{Height=91,FontSize=13,Padding=new Thickness(4)};
            ui.Add(list);
            var show=ui.Readable("现存目录可能包含资料、设置或其他程序的共用文件。仅供查看，轻检不会删除这些目录。",136);
            ui.Cancel();
            var locate=ui.Button("定位目录","Btn",delegate
            {
                string dir=list.SelectedItem as string;
                if(dir==null)return;
                try
                {
                    UpgradeBackup.RequireLocal(dir,true);
                    if(!SafeStore.IsProtected(dir))Locate(dir);
                }
                catch(Exception e){Tell("目录已变化。"+e.Message);}
            });
            locate.IsEnabled=false;list.SelectionChanged+=delegate{locate.IsEnabled=list.SelectedItem!=null;};
            var review=ui.Button("核对残留","Btn",delegate{ui.Dialog.DialogResult=true;});
            var again=ui.Button("重新检查","Btn",delegate{});
            var uninstall=ui.Button("去系统卸载  ↗","Main",delegate{});
            uninstall.IsEnabled=again.IsEnabled=review.IsEnabled=false;
            AppSnapshot after=null;
            AppSnapshot before=null;
            EmptyKeyUsage.Pending pending=null;
            bool checking=false,watch=false,switched=false;
            var cts=new CancellationTokenSource();
            ui.Dialog.Closed+=delegate{cts.Cancel();};
            ui.Dialog.Loaded+=async delegate
            {
                returningTasks++;
                try
                {
                    before=await Task.Run(()=>AppSnapshot.Capture(app,cts.Token));
                    if(cts.IsCancellationRequested)return;
                    list.ItemsSource=before.Dirs;
                    status.Text="卸载前发现 "+before.Dirs.Count+" 个安装或同名数据目录，"+before.Residue.Results.Count+" 条疑似登记残留。";
                    uninstall.IsEnabled=again.IsEnabled=true;
                }
                catch(OperationCanceledException){}
                catch(Exception ex){status.Text="未能完成卸载前记录，请关闭后重试。"+ex.Message;}
                finally{returningTasks--;PlanReturn();}
            };
            Action refresh=async delegate
            {
                if(checking || cts.IsCancellationRequested)return;
                checking=true;watch=false;
                uninstall.IsEnabled=again.IsEnabled=review.IsEnabled=false;
                status.Text="正在重新检查应用登记、程序路径和同名目录…";
                try
                {
                    bool recorded=false;
                    returningTasks++;
                    after=await Task.Run(delegate{
                        var result=AppSnapshot.Capture(app,cts.Token);
                        recorded=EmptyKeyUsage.Complete(pending,cts.Token);
                        return result;
                    });
                    if(cts.IsCancellationRequested)return;
                    var scan=after.Residue;
                    status.Text=after.Registration(app)+"\n当前发现 "+after.Dirs.Count+" 个目录，"+scan.Results.Count+" 条疑似登记残留。";
                    if(recorded)
                    {
                        pending=null;
                        status.Text+="\n已记录 1 个随卸载变空的专属项。下次清理扫描会复核后再推荐。";
                    }
                    list.ItemsSource=after.Dirs;
                    show.Text=after.Compare(before);
                    review.IsEnabled=scan.Results.Count>0;
                }
                catch(OperationCanceledException){}
                catch(Exception ex){status.Text="复查未完成。"+ex.Message;}
                finally{returningTasks--;PlanReturn();checking=false;uninstall.IsEnabled=again.IsEnabled=true;}
            };
            uninstall.Click+=async delegate
            {
                if(checking || cts.IsCancellationRequested)return;
                checking=true;watch=false;pending=null;
                uninstall.IsEnabled=again.IsEnabled=review.IsEnabled=false;
                status.Text="正在核对软件登记和专属注册表项…";
                returningTasks++;
                try{pending=await Task.Run(()=>EmptyKeyUsage.Begin(app,cts.Token));}
                catch(OperationCanceledException){return;}
                finally
                {
                    returningTasks--;PlanReturn();
                    checking=false;
                    if(!cts.IsCancellationRequested)uninstall.IsEnabled=again.IsEnabled=true;
                }
                if(cts.IsCancellationRequested)return;
                string note="";
                try{UninstallTrace.Remember(app);}
                catch(Exception ex)
                {
                    pending=null;
                    note="未保存跨次跟踪记录，仅本次可复查。"+ex.Message+"\n";
                }
                watch=true;switched=false;status.Text=note+"等待从 Windows 返回。请在系统中核对名称和版本。";
                Open("ms-settings:appsfeatures");
            };
            ui.Dialog.Deactivated+=delegate{if(watch)switched=true;};
            ui.Dialog.Activated+=delegate{if(watch && switched)refresh();};
            again.Click+=delegate{refresh();};
            return ui.Show() && after!=null ? after.Residue : null;
        }
    }
}
