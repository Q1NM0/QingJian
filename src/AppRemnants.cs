using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace QingJian
{
    // Keep a bounded list of explicit handoffs to Windows. Its contents provide
    // search hints only, never authorization for deletion or shell execution.
    internal sealed class UninstallTrace
    {
        const string FileName="uninstall-traces.tsv";
        internal DesktopApp App;
        internal string Date;
        public override string ToString(){return DriverRow.Join(App.Name,App.Version,Date);}
        static bool Valid(DesktopApp app)
        {
            return !String.IsNullOrEmpty(app.Name) && app.Name==AppSnapshot.Clean(app.Name,260) &&
                app.Publisher==AppSnapshot.Clean(app.Publisher,160) && app.Version==AppSnapshot.Clean(app.Version,100) &&
                (app.Location=="" || UpgradeBackup.LocalSyntax(app.Location) && app.Location.Length>3) &&
                !String.IsNullOrEmpty(app.Key) && app.Key==AppSnapshot.Clean(app.Key,512) &&
                new[]{false,true}.Any(machine=>new[]{false,true}.Any(wow=>{
                    var prefix=new LeftoverScanner.Branch(machine,wow,false).Prefix;
                    return app.Key.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) && app.Key.Length>prefix.Length &&
                        app.Key.IndexOf('\\',prefix.Length)<0;
                }));
        }
        internal static List<UninstallTrace> Load()
        {
            var rows=new List<UninstallTrace>();
            foreach(string line in SafeStore.ReadProtection(FileName,true).Take(100))
            {
                var s=line.Split('\t');
                DateTime date;
                if(s.Length!=6 || !DateTime.TryParseExact(s[0],"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None,out date))continue;
                var app=new DesktopApp{Name=s[1],Publisher=s[2],Version=s[3],Location=s[4],Key=s[5]};
                if(Valid(app))rows.Add(new UninstallTrace{Date=s[0],App=app});
            }
            return rows;
        }
        internal static void Remember(DesktopApp app)
        {
            if(!Valid(app))throw new IOException("应用登记不完整。");
            Save(app,true);
        }
        internal static void Forget(DesktopApp app)
        {
            foreach(var row in EmptyKeyReceipt.Load().Where(r=>String.Equals(r.Registration,app.Key,StringComparison.OrdinalIgnoreCase)))
                EmptyKeyReceipt.Forget(row.Path);
            Save(app,false);
        }
        static void Save(DesktopApp app,bool keep)
        {
            lock(SafeStore.gate)
            {
                var rows=Load().Where(v=>!String.Equals(v.App.Key,app.Key,StringComparison.OrdinalIgnoreCase)).ToList();
                if(keep)rows.Insert(0,new UninstallTrace{App=app,Date=DateTime.Today.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture)});
                SafeStore.Write(FileName,String.Join("\r\n",rows.Take(100).Select(v=>String.Join("\t",v.Date,v.App.Name,
                    v.App.Publisher,v.App.Version,v.App.Location,v.App.Key))));
            }
        }
    }

    internal sealed class AppRemnant
    {
        internal string PathName;
        internal bool DirectoryEntry;
        internal bool ReadOnly;
        internal string Match;
        public override string ToString(){return Match+"    ·    "+PathName;}
        internal void Recheck()
        {
            if(ReadOnly)throw new IOException("关联线索仅供核对。");
            UpgradeBackup.RequireLocal(PathName,DirectoryEntry);
            if(SafeStore.IsProtected(PathName))throw new IOException("已在保护范围中。");
        }
        internal void Protect()
        {
            Recheck();
            SafeStore.SaveExclusions(SafeStore.ReadExclusions(true).Concat(new[]{PathName}));
        }
    }
    internal sealed class RemnantReport
    {
        internal readonly List<AppRemnant> Items=new List<AppRemnant>();
        internal int Skipped;
        internal string Status;
        static readonly string[] suffixes={".ini",".config",".json",".xml",".cfg"};
        static IEnumerable<string> Profiles()
        {
            foreach(var id in new[]{Environment.SpecialFolder.LocalApplicationData,Environment.SpecialFolder.ApplicationData,
                Environment.SpecialFolder.CommonApplicationData})
            {
                string path=Environment.GetFolderPath(id);
                if(UpgradeBackup.LocalSyntax(path))yield return path;
                if(id!=Environment.SpecialFolder.LocalApplicationData || !UpgradeBackup.LocalSyntax(path) || path.Length<=3)continue;
                yield return Path.Combine(Path.GetDirectoryName(path),"LocalLow");
            }
        }
        static IEnumerable<string> Programs()
        {
            foreach(var id in new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86,
                Environment.SpecialFolder.LocalApplicationData})
            {
                string path=Environment.GetFolderPath(id);
                if(UpgradeBackup.LocalSyntax(path))yield return id==Environment.SpecialFolder.LocalApplicationData?Path.Combine(path,"Programs"):path;
            }
        }
        internal static RemnantReport Load(DesktopApp app,CancellationToken token)
        {
            SafeStore.ReloadExclusions(true);
            var data=Profiles().ToArray();var programs=Programs().ToArray();
            var report=Inspect(app,AppSnapshot.Load(token),data,programs,token);
            new AppLinks(app,report,programs.Concat(data),token).Read();
            return report;
        }
        internal static bool SearchName(string name)
        {
            return UpgradeBackup.Component(name) && name.Length>=2 && name.Length<=160;
        }
        internal static RemnantReport Inspect(DesktopApp app,AppSnapshot current,IEnumerable<string> data,
            IEnumerable<string> programs,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var result=new RemnantReport();
            var names=AppLinks.Names(app).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var installed=current.Entries.Any(v=>String.Equals(v.Name,app.Name,StringComparison.OrdinalIgnoreCase) ||
                names.Contains(v.Name,StringComparer.OrdinalIgnoreCase) ||
                !String.IsNullOrEmpty(app.Key) && String.Equals(v.Key,app.Key,StringComparison.OrdinalIgnoreCase));
            result.Status=installed?"同名软件或原登记仍在，请避免将使用中的数据当作残留。":
                current.Skipped!=0?"有应用登记无法读取，无法确认是否已卸载。":"未见同名桌面软件登记。仍可能属于其他应用。";
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string,bool,string> check=(path,dir,match)=>{
                token.ThrowIfCancellationRequested();
                if(!UpgradeBackup.LocalSyntax(path) || path.Length<=3 || !seen.Add(path) || SafeStore.IsProtected(path))return;
                try
                {
                    UpgradeBackup.RequireLocal(path,dir);
                    result.Items.Add(new AppRemnant{PathName=path,DirectoryEntry=dir,Match=match});
                }
                catch(FileNotFoundException){}
                catch(DirectoryNotFoundException){}
                catch(IOException){result.Skipped++;}
                catch(UnauthorizedAccessException){result.Skipped++;}
            };
            if(!String.IsNullOrEmpty(app.Key))check(app.Location,true,"原安装位置");
            if(!SearchName(app.Name))return result;
            var profiles=new HashSet<string>(data.Where(UpgradeBackup.LocalSyntax),StringComparer.OrdinalIgnoreCase);
            foreach(var root in profiles.Concat(programs).Where(UpgradeBackup.LocalSyntax).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                bool config=profiles.Contains(root);
                foreach(var name in names)
                {
                    var path=Path.Combine(root,name);
                    check(path,true,config?"同名数据目录":"同名程序目录");
                    if(config)foreach(var suffix in suffixes)check(path+suffix,false,"同名配置");
                }
            }
            return result;
        }
    }

    internal sealed partial class Desktop
    {
        internal void RemnantsPage(){ShowRemnants(RemnantReport.Load);}
        internal void ShowRemnants(Func<DesktopApp,CancellationToken,RemnantReport> inspect)
        {
            if(busy || driverWorking || reviewOnly)return;
            var ui=new Sheet(this,"卸载残留",730);
            ui.Note("选择跟踪过的应用或输入完整软件名。检查常用目录、注册表、服务、第三方计划任务与常见快捷方式。关联只作线索，不能证明已卸载。不会删除或停用任何项目。");
            var history=new ComboBox{Height=33,Margin=new Thickness(0,5,0,6)};
            ui.Add(history);
            var name=new TextBox{Height=32,Padding=new Thickness(7,4,7,0),MaxLength=160,ToolTip="输入完整软件名，例如 Example Editor"};
            ui.Add(name);
            var status=ui.Note("",true);
            var items=new ListBox{Height=157,FontSize=13};ui.Add(items);
            var path=ui.Readable("配置和目录可能包含个人文件。加入保护后，后续扫描会跳过此位置。",92);
            var cts=new CancellationTokenSource();
            var token=cts.Token;
            ui.Dialog.Closed+=delegate{cts.Cancel();};
            ui.Cancel();
            var forget=ui.Button("移除跟踪记录","Link",delegate{});
            var locate=ui.Button("定位","Btn",delegate{});
            var protect=ui.Button("加入保护","Btn",delegate{});
            var scan=ui.Button("复查残留","Main",delegate{});
            bool running=false,selecting=false;
            Action refresh=delegate{
                var row=history.SelectedItem as UninstallTrace;
                var item=items.SelectedItem as AppRemnant;
                forget.IsEnabled=!running && row!=null;
                locate.IsEnabled=protect.IsEnabled=!running && item!=null && !item.ReadOnly;
                scan.IsEnabled=!running && (row!=null || RemnantReport.SearchName(name.Text.Trim()));
                history.IsEnabled=name.IsEnabled=!running;
                path.Text=item==null?"加入保护将排除此路径，目录会连同所有子项一起保护。":
                    item.ReadOnly?"只读关联    ·    "+item.Match+"\r\n"+item.PathName+"\r\n也可能供其他软件使用。":item.PathName;
            };
            Action reset=delegate{
                items.ItemsSource=null;
                status.Text=history.SelectedItem==null?"手动查找    ·    输入至少两个字符的完整软件名，不能包含路径。":"已选中本机跟踪记录，点击「复查残留」开始。";
                refresh();
            };
            history.SelectionChanged+=delegate{
                var row=history.SelectedItem as UninstallTrace;
                selecting=true;name.Text=row==null?"":row.App.Name;selecting=false;reset();
            };
            name.TextChanged+=delegate{
                if(selecting)return;
                string text=name.Text;
                if(history.SelectedItem!=null)
                {
                    history.SelectedItem=null;
                    selecting=true;name.Text=text;name.CaretIndex=text.Length;selecting=false;
                }
                reset();
            };
            items.SelectionChanged+=delegate{refresh();};
            Action reload=delegate{
                try
                {
                    history.ItemsSource=UninstallTrace.Load();
                    history.SelectedIndex=history.Items.Count==0?-1:0;
                    reset();
                }
                catch(Exception e){reset();status.Text="跟踪记录不可用。"+e.Message;}
            };
            forget.Click+=delegate{
                var row=history.SelectedItem as UninstallTrace;
                if(row==null)return;
                try{UninstallTrace.Forget(row.App);reload();status.Text="已移除该软件的跟踪记录。原文件和保护名单保持不变。";}
                catch(Exception e){status.Text=e.Message;}
            };
            locate.Click+=delegate{
                var item=items.SelectedItem as AppRemnant;
                if(item==null)return;
                try{item.Recheck();Locate(item.PathName);}
                catch(Exception e){status.Text="请重新检查。"+e.Message;}
            };
            protect.Click+=delegate{
                var item=items.SelectedItem as AppRemnant;
                if(item==null)return;
                try
                {
                    item.Protect();
                    items.ItemsSource=items.Items.Cast<AppRemnant>().Where(v=>v.ReadOnly || !SafeStore.IsProtected(v.PathName)).ToArray();
                    status.Text="已加入保护名单。已有清理结果请重新扫描。";
                }
                catch(Exception e){status.Text=e.Message;}
            };
            scan.Click+=async delegate{
                if(running)return;
                var row=history.SelectedItem as UninstallTrace;
                var app=row==null?new DesktopApp{Name=name.Text.Trim()}:row.App;
                if(row==null && !RemnantReport.SearchName(app.Name))return;
                running=true;items.ItemsSource=null;refresh();
                status.Text="正在核对路径、登记与系统关联…";
                try
                {
                    var report=await Task.Run(()=>inspect(app,token),token);
                    token.ThrowIfCancellationRequested();
                    items.ItemsSource=report.Items;
                    if(report.Items.Count>0)items.SelectedIndex=0;
                    status.Text="发现 "+report.Items.Count+" 项"+(report.Skipped>0?"，跳过 "+report.Skipped+" 处":"")+"。"+report.Status;
                }
                catch(OperationCanceledException){}
                catch(Exception e){status.Text="复查失败。"+e.Message;}
                finally{running=false;refresh();}
            };
            reload();ui.Show();
        }
    }
}
