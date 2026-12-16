using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace QingJian
{
    // Windows Settings is authoritative about whether a particular application
    // can move and which destinations are currently allowed.
    internal sealed class MoveApplication
    {
        internal string Id,Name,Location;
        internal bool Packaged;
        internal long Size;
        internal string Root {get{return UpgradeBackup.LocalSyntax(Location)?Location.Substring(0,3):"";}}
        internal static bool ValidFamily(string id)
        {
            return id!=null && Regex.IsMatch(id,@"\A[A-Za-z0-9.-]{1,50}_[A-Za-z0-9]{13}\z");
        }
        internal string Settings
        {
            get{return Packaged && ValidFamily(Id)?"ms-settings:appsfeatures-app?"+Id:"ms-settings:appsfeatures";}
        }
        public override string ToString()
        {
            return (Root==""?"位置未知":Root)+"    ·    "+Name+"    ·    "+(Packaged?"应用包":"桌面软件")+
                (Size>0?"    ·    "+Format.Size(Size):"");
        }
        internal string Compare(MoveApplication after,string target)
        {
            if(after==null || after.Packaged!=Packaged || !String.Equals(Id,after.Id,StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(Name,after.Name,StringComparison.OrdinalIgnoreCase))
                return "未找到可确认是同一应用的登记，可能正在迁移或已重装。请稍后再检查。";
            string state=Root=="" || after.Root==""?"缺少安装位置，无法确认移动结果。":
                Root.Equals(after.Root,StringComparison.OrdinalIgnoreCase)?"登记盘符未变化。":
                after.Root.Equals(target,StringComparison.OrdinalIgnoreCase)?"登记位置已变更到目标磁盘。":"登记已变更到其他磁盘。";
            return state+"\r\n原位置    "+(Root==""?"未知":Location)+"\r\n现位置    "+(after.Root==""?"未知":after.Location);
        }
    }

    internal sealed class MoveCatalog
    {
        internal readonly List<MoveApplication> Items=new List<MoveApplication>();
        internal int Skipped;
        internal bool PackageListUnavailable;
        internal KeyValuePair<string,string>[] Drives;
        // Resolve WinRT at runtime so unsupported Windows installations keep
        // the desktop software list and the direct Settings entry point.
        static object Property(object instance,string name)
        {
            var info=instance.GetType().GetProperty(name);
            return info==null?null:info.GetValue(instance,null);
        }
        void ReadPackages(CancellationToken token)
        {
            var type=Type.GetType("Windows.Management.Deployment.PackageManager, Windows.Management.Deployment, ContentType=WindowsRuntime",true);
            var manager=Activator.CreateInstance(type);
            var list=(IEnumerable)type.GetMethod("FindPackagesForUser",new[]{typeof(string)}).Invoke(manager,new object[]{""});
            foreach(object package in list)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if(Convert.ToBoolean(Property(package,"IsFramework")) || Convert.ToBoolean(Property(package,"IsResourcePackage")) ||
                        Convert.ToBoolean(Property(package,"IsBundle")) || Convert.ToString(Property(package,"SignatureKind"))=="System")continue;
                    object id=Property(package,"Id");
                    string family=Convert.ToString(Property(id,"FamilyName"));
                    if(!MoveApplication.ValidFamily(family))continue;
                    string name="";
                    try{name=AppSnapshot.Clean(Property(package,"DisplayName"),260);}catch(Exception){}
                    if(name=="")name=AppSnapshot.Clean(Property(id,"Name"),260);
                    string location=AppSnapshot.Clean(Property(Property(package,"InstalledLocation"),"Path"),246);
                    if(name=="" || !UpgradeBackup.LocalSyntax(location)){Skipped++;continue;}
                    Items.Add(new MoveApplication{Name=name,Id=family,Location=location,Packaged=true});
                }
                catch(Exception){Skipped++;}
            }
        }
        internal static MoveCatalog Load(CancellationToken token)
        {
            var result=new MoveCatalog{Drives=DiskCatalog.ReadyRoots()
                .Select(x=>new KeyValuePair<string,string>(x,x+"    "+DiskCatalog.Description(x))).ToArray()};
            try{result.ReadPackages(token);}
            catch(OperationCanceledException){throw;}
            catch(Exception){result.PackageListUnavailable=true;}
            var desktop=AppSnapshot.Load(token);
            result.Skipped+=desktop.Skipped;
            foreach(var app in desktop.Entries)
                result.Items.Add(new MoveApplication{Name=app.Name,Id=app.Key,Location=app.Location,Size=app.Size});
            return result;
        }
        internal IEnumerable<MoveApplication> Filter(string query)
        {
            return Items.Where(v=>v.Name.IndexOf(query,StringComparison.CurrentCultureIgnoreCase)>=0)
                .OrderByDescending(v=>v.Packaged).ThenByDescending(v=>v.Size).ThenBy(v=>v.Name);
        }
        internal MoveApplication Find(MoveApplication before)
        {
            return Items.FirstOrDefault(v=>before.Packaged==v.Packaged && String.Equals(before.Id,v.Id,StringComparison.OrdinalIgnoreCase));
        }
    }

    internal sealed partial class Desktop
    {
        internal void AppMovePage(){ShowAppMove(MoveCatalog.Load,uri=>Open(uri));}
        internal void ShowAppMove(Func<CancellationToken,MoveCatalog> read,Action<string> settings)
        {
            if(busy || driverWorking || reviewOnly)return;
            var ui=new Sheet(this,"软件搬家",736);
            ui.Note("先选应用和目标磁盘，再到 Windows 已安装的应用中点「移动」。具体支持情况和可选磁盘以 Windows 为准。轻检只核对登记位置，不剪切程序。");
            var status=ui.Note("正在读取当前账户的应用包和桌面软件…",true);
            var query=new TextBox{Height=32,Padding=new Thickness(7,4,7,0),ToolTip="按应用名称筛选",Margin=new Thickness(0,3,0,6)};
            var list=new ListBox{Height=158,FontSize=13};
            ui.Add(query);ui.Add(list);
            ui.Note("拟迁往    ·    在系统中还需选一次目标磁盘",true);
            var destination=new ComboBox{Height=32};ui.Add(destination);
            var detail=ui.Readable("选择应用查看可用操作。",115);
            var changes=ui.Note("");
            var cts=new CancellationTokenSource();
            var token=cts.Token;
            ui.Dialog.Closed+=delegate{cts.Cancel();};
            ui.Cancel();
            ui.Button("新内容保存位置","Btn",()=>settings("ms-settings:savelocations"));
            var advanced=ui.Button("应用选项","Btn",delegate{});
            var verify=ui.Button("复查位置","Btn",delegate{});
            var go=ui.Button("去系统移动  ↗","Main",delegate{});
            MoveCatalog catalog=null;
            MoveApplication before=null;
            string target="";
            bool loading=false,watch=false,away=false;
            Action refresh=delegate{
                var app=list.SelectedItem as MoveApplication;
                go.IsEnabled=!loading;
                verify.IsEnabled=!loading && before!=null;
                advanced.IsEnabled=!loading && app!=null && app.Packaged;
                if(app==null){detail.Text="在「已安装的应用」中查找更多应用。";return;}
                var drive=destination.SelectedValue as string;
                string guide=app.Packaged?"在系统列表查找「"+app.Name+"」，展开菜单查看「移动」。也可点「应用选项」核对包信息。":
                    "桌面软件通常需用原安装器的「修改」或软件自己的迁移工具。若不支持，请备份资料后按厂商说明重装。";
                detail.Text=(app.Root==""?"未提供安装路径":app.Location)+"\r\n"+guide+
                    (drive==null?"\r\n当前没有其他可用的固定磁盘。":"");
            };
            list.SelectionChanged+=delegate{
                var app=list.SelectedItem as MoveApplication;
                destination.ItemsSource=catalog==null || app==null?null:catalog.Drives
                    .Where(x=>!x.Key.Equals(app.Root,StringComparison.OrdinalIgnoreCase)).ToArray();
                destination.SelectedIndex=destination.Items.Count==0?-1:0;
                refresh();
            };
            destination.DisplayMemberPath="Value";destination.SelectedValuePath="Key";
            destination.SelectionChanged+=delegate{refresh();};
            Action filter=delegate{
                if(catalog==null)return;
                var rows=catalog.Filter(query.Text.Trim()).ToArray();
                status.Text="按名称搜索    ·    "+rows.Length+" / "+catalog.Items.Count+" 项"+
                    (catalog.PackageListUnavailable?"    ·    应用包列表不可用":"")+(catalog.Skipped==0?"":"    ·    跳过 "+catalog.Skipped+" 项");
                list.ItemsSource=rows;
                var same=before==null?null:catalog.Find(before);
                list.SelectedItem=rows.Contains(same)?same:rows.FirstOrDefault();
            };
            query.TextChanged+=delegate{filter();};
            Func<Task> load=async delegate{
                if(loading || token.IsCancellationRequested)return;
                loading=true;watch=false;
                query.IsEnabled=list.IsEnabled=destination.IsEnabled=false;refresh();
                status.Text="正在核对应用位置…";
                try
                {
                    catalog=await Task.Run(()=>read(token),token);
                    token.ThrowIfCancellationRequested();
                    filter();
                    if(before!=null)
                    {
                        if(destination.Items.Cast<KeyValuePair<string,string>>().Any(v=>v.Key==target))destination.SelectedValue=target;
                        changes.Text=before.Name+"    ·    "+before.Compare(catalog.Find(before),target);
                    }
                }
                catch(OperationCanceledException){}
                catch(Exception e){status.Text="无法读取应用信息。"+e.Message;}
                finally
                {
                    loading=false;
                    query.IsEnabled=list.IsEnabled=destination.IsEnabled=true;refresh();
                }
            };
            ui.Dialog.Loaded+=async delegate{await load();};
            verify.Click+=async delegate{await load();};
            advanced.Click+=delegate{
                var app=list.SelectedItem as MoveApplication;
                if(app!=null)settings(app.Settings);
            };
            go.Click+=delegate{
                before=list.SelectedItem as MoveApplication;
                target=destination.SelectedValue as string??"";
                watch=before!=null;away=false;
                if(watch)changes.Text="等待返回核对    "+before.Name+(target.Length==0?"":"    →    "+target);
                refresh();
                settings("ms-settings:appsfeatures");
            };
            ui.Dialog.Deactivated+=delegate{if(watch)away=true;};
            ui.Dialog.Activated+=async delegate{if(watch && away)await load();};
            ui.Show();
        }
    }
}
