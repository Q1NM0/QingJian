using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace QingJian
{
    // Create all files inside this test's build directory. Never query live cache or Downloads contents.
    internal static class StoragePlusTests
    {
        static int checks;
        static string dir;
        static readonly CancellationToken token=CancellationToken.None;
        static readonly BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        static void Check(bool ok,string name){if(!ok)throw new Exception(name);checks++;}
        static void Denied(Action test,string name)
        {
            try{test();}
            catch(IOException){checks++;return;}
            throw new Exception(name);
        }
        static string Sample(string name,string contents,bool old=true)
        {
            string path=Path.Combine(dir,name);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path,contents);
            if(old)
            {
                File.SetCreationTimeUtc(path,DateTime.UtcNow.AddDays(-41));
                File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-40));
            }
            return path;
        }
        static void Restore(params string[] paths)
        {
            int errors;var rows=SafeStore.List(out errors);
            Check(errors==0 && rows.Count==paths.Length && rows.All(r=>!File.Exists(r.Original) &&
                paths.Contains(r.Original) && !String.IsNullOrEmpty(r.BatchId)) && rows.Select(r=>r.BatchId).Distinct().Count()==1,
                "only selected files quarantined with matching batch ID");
            foreach(var r in rows)SafeStore.Finish(r,false);
            Check(paths.All(File.Exists) && SafeStore.List(out errors).Count==0,"batch restored");
        }
        static StorageScan Downloads()
        {
            string installer=Sample(@"downloads\game.msi","worker"), archive=Sample(@"downloads\bundle.zip","archive"),
                exe=Sample(@"downloads\EditorSetup.exe","editor"),
                busy=Sample(@"downloads\busy.7z","busy"), duplicate=Sample(@"downloads\sample.zip","copied",false),
                extra=Sample(@"downloads\sample (1).zip","copied",false), doc=Sample(@"downloads\notes.docx","notes",false),
                doc2=Sample(@"downloads\notes (2).docx","notes",false), secret=Sample(@"downloads\合同.zip","sensitive");
            Sample(@"downloads\invoice.exe","random");Sample(@"downloads\uninstall.exe","randomA");
            Sample(@"downloads\fresh.msi","new",false);Sample(@"downloads\nested\file.msi","nested");
            Sample(@"downloads\pending.part","incomplete");
            string touched=Sample(@"downloads\changed.rar","changed");
            File.SetLastWriteTimeUtc(touched,DateTime.UtcNow);
            Check(!StorageSources.DownloadLocation(Path.GetPathRoot(dir)),"no drive roots");
            var scan=new StorageScan(StorageMode.Downloads,token){UseCache=false};
            using(File.Open(busy,FileMode.Open,FileAccess.Read,FileShare.Read))
                scan.Run(new[]{Path.GetDirectoryName(installer)});
            var items=scan.Items;
            Check(scan.Groups==2 && items.Count==9 && items.All(i=>!i.Picked),"downloads grouped and unchecked");
            Check(items.Single(i=>i.Path==installer).Kind=="旧安装包" && items.Single(i=>i.Path==archive).Kind=="旧压缩包与镜像" &&
                items.Single(i=>i.Path==exe).Kind=="疑似旧安装程序","old packages separated");
            Check(items.Single(i=>i.Path==busy).Busy && !items.Single(i=>i.Path==busy).Allowed,"locked files");
            Check(items.Single(i=>i.Path==secret).Important && !items.Single(i=>i.Path==secret).Allowed,"sensitive archive");
            Check(items.Where(i=>i.Path==doc || i.Path==doc2).All(i=>i.Group>0 && !i.Allowed),"duplicate documents are view only");
            var pair=items.Where(i=>i.Path==duplicate || i.Path==extra).ToList();
            var keeper=pair.Single(i=>i.Keeper);var copy=pair.Single(i=>i.Allowed);
            Check(pair.All(i=>i.Group==keeper.Group && i.Hash.Length==64 && i.Hash==keeper.Hash),"full hash duplicate");
            var old=items.Single(i=>i.Path==archive);
            old.Picked=copy.Picked=true;
            Denied(()=>StorageFiles.Quarantine(copy,null,token),"keeper must be locked");
            using(CleanupBatch.Begin("下载整理",new[]{archive,copy.Path}))
            {
                using(StorageFiles.HoldKeeper(keeper,token))StorageFiles.Quarantine(copy,keeper,token);
                StorageFiles.Quarantine(old,null,token);
            }
            Check(File.ReadAllText(keeper.Path)=="copied" && File.Exists(installer),"keeper preserved");
            Restore(copy.Path,archive);
            Check(File.ReadAllText(copy.Path)=="copied" && File.ReadAllText(archive)=="archive","restored original bytes");
            old.Picked=copy.Picked=false;
            return scan;
        }
        static void Games()
        {
            var blocked=new StorageScan(StorageMode.Special,token){GameOnly=true,GameInUse=_=>true};
            blocked.Games(true,true);
            Check(blocked.Roots.Count==0 && blocked.ActiveGames.SetEquals(new[]{"Steam","Epic"}),"running launchers skipped");
            var games=new StorageScan(StorageMode.Special,token){GameOnly=true};
            string steam=Sample(@"htmlcache\Default\Cache\Cache_Data\f_123abc","cache"),
                epic=Sample(@"Saved\webcache_123\Default\Cache\Cache_Data\a4e79bc_0","epic"),
                http=Sample(@"httpcache\ab\ab12cd34ef","http");
            Sample(@"Saved\SaveGames\Cache\f_12ade","save");
            Sample(@"Saved\webcache_draft\Cache\data_1","save");
            Sample(@"htmlcache\Default\Cache\personal.jpg","photo");
            Sample(@"htmlcache\Default\Cookies","data");
            Sample(@"htmlcache\Default\GPUCache\data_0","fresh",false);
            Sample(@"httpcache\game\ab12cd34ef","save");
            games.ScanRoot(Path.Combine(dir,"htmlcache"),"Steam");
            games.ScanRoot(Path.Combine(dir,"httpcache"),"Steam");
            games.ScanRoot(Path.Combine(dir,"Saved"),"Epic");
            Check(games.Items.Count==3 && games.Items.All(i=>new[]{steam,epic,http}.Contains(i.Path) && i.Allowed && !i.Picked),
                "strict launcher cache paths and names");
            var target=games.Items.Single(i=>i.Path==epic);
            target.Picked=true;
            Denied(()=>StorageFiles.Quarantine(target,null,token,_=>true),"launcher reopened");
            Check(File.Exists(epic),"reopened cache preserved");
            using(CleanupBatch.Begin("游戏缓存",new[]{target.Path}))StorageFiles.Quarantine(target,null,token,_=>false);
            Restore(epic);
        }
        static void Space()
        {
            var input=new Dictionary<string,long>{{"A",400},{"B",250},{"",150},{"C",200},{"tiny",1},{"empty",0}};
            var tiles=StorageTile.Layout(input,670,300);
            Check(tiles.Count==5 && tiles.Single(t=>t.Key==null).Bytes==1 && tiles.Sum(t=>t.Bytes)==1001,"small tile grouped");
            Check(tiles.All(t=>Math.Abs(t.Bounds.Width*t.Bounds.Height/670/300-t.Bytes/1001.0)<.000001),"area reflects size");
            Check(tiles.All(t=>tiles.Where(n=>n!=t).All(n=>{var r=Rect.Intersect(t.Bounds,n.Bounds);
                return r.IsEmpty || r.Width*r.Height<.00001;})),"tile interiors do not overlap");
            Check(StorageTile.Layout(new Dictionary<string,long>(),700,100).Count==0,"empty map");
            DateTime now=DateTime.UtcNow;
            var first=new FolderHistory{Time=now.AddDays(-3),PathName="abc",Skipped=1};
            var second=new FolderHistory{Time=now,PathName="ABC"};
            var third=new FolderHistory{Time=now.AddDays(-10),PathName="xyz"};
            var fourth=new FolderHistory{Time=now,PathName="xyz"};
            first.Sizes.Add("music",30);first.Sizes.Add("docs",150);
            second.Sizes.Add("music",100);second.Sizes.Add("",120);fourth.Sizes.Add("temp",180);
            var history=new[]{third,first,fourth,second};
            var week=FolderHistory.Growth(history,now,7);
            Check(week.Select(x=>x.Delta).SequenceEqual(new long[]{120,70}) && week.All(x=>x.Partial),"7 day ranking");
            Check(FolderHistory.Growth(history,now,30).First().Delta==180,"30 day ranking");
            Check(!first.Changes(third).Any() && second.Changes(first).Any(x=>x.Delta==-150),"compare same directory only");
        }
        static IEnumerable<T> Tree<T>(DependencyObject o) where T:DependencyObject
        {
            if(o is T)yield return (T)o;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(o);i++)
                foreach(T child in Tree<T>(VisualTreeHelper.GetChild(o,i)))yield return child;
        }
        static void UI(StorageScan scan)
        {
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            EventManager.RegisterClassHandler(typeof(Window),FrameworkElement.LoadedEvent,
                new RoutedEventHandler(delegate(object s,RoutedEventArgs e){var w=(Window)s;w.Opacity=0;w.ShowInTaskbar=false;}));
            var desk=new Desktop();desk.win.Opacity=0;desk.win.ShowInTaskbar=false;desk.win.ShowActivated=false;
            desk.win.WindowStartupLocation=WindowStartupLocation.Manual;desk.win.Top=-15000;desk.win.Left=-15000;
            desk.win.Show();
            var sheet=typeof(Desktop).GetNestedType("Sheet",BindingFlags.NonPublic);
            var ui=Activator.CreateInstance(sheet,new object[]{desk,"磁盘面积图",775});
            string chosen=null;
            typeof(Desktop).GetMethod("AddMap",flags).Invoke(desk,new object[]{ui,
                new Dictionary<string,long>{{"Music",500},{"Programs",350},{"Documents",150}},new Action<string>(s=>chosen=s)});
            var map=(Window)sheet.GetField("Dialog").GetValue(ui);
            map.Show();map.UpdateLayout();
            var buttons=Tree<Canvas>(map).Single(c=>c.Height==300).Children.OfType<Button>().ToList();
            Check(buttons.Count==3 && buttons.All(b=>b.ActualWidth>10 && b.ActualHeight>10),"rendered map buttons");
            buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(chosen=="Music","click on map enters directory");
            map.Close();
            Action<string,object[],Action<Window>> open=delegate(string method,object[] args,Action<Window> check)
            {
                bool tested=false;
                desk.win.Dispatcher.BeginInvoke(new Action(delegate{
                    var dialog=app.Windows.OfType<Window>().Single(w=>w.IsVisible && w!=desk.win);
                    try{dialog.UpdateLayout();check(dialog);tested=true;}
                    finally{dialog.DialogResult=false;}
                }),DispatcherPriority.ApplicationIdle);
                typeof(Desktop).GetMethod(method,flags).Invoke(desk,args);
                Check(tested,method);
            };
            open("GameCachePage",null,dialog=>{
                foreach(var box in Tree<CheckBox>(dialog)){box.IsChecked=false;box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
                Check(!Tree<Button>(dialog).Single(b=>Object.Equals(b.Content,"开始检查")).IsEnabled,"require selected launcher");
            });
            open("StorageReview",new object[]{scan},dialog=>{
                var action=Tree<Button>(dialog).Single(b=>Object.Equals(b.Content,"核对隔离清单"));
                Check(!action.IsEnabled,"no default selection");
                Tree<Button>(dialog).Single(b=>Object.Equals(b.Content,"勾选所示副本")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(action.IsEnabled && scan.Items.Single(i=>i.Picked).Group>0,"batch never auto-selects independent packages");
            });
            desk.win.Close();app.Shutdown();
        }
        [STAThread]public static int Main(string[] args)
        {
            try
            {
                dir=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"storage31-"+Guid.NewGuid().ToString("N"))).FullName;
                SafeStore.TestRoot=Path.Combine(dir,"vault-data");
                var downloads=Downloads();Games();Space();
                if(!args.Contains("--data-only"))UI(downloads);
                Console.WriteLine("Storage Plus passed {0} fixture checks.",checks);return 0;
            }
            catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}
