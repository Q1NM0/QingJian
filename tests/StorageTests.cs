using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Reflection;
using System.Collections.Generic;

namespace QingJian
{
    // Only generated fixtures inside build/. No real chat files or shortcut execution.
    internal static class StorageTests
    {
        static int checks;
        static string dir;
        static readonly CancellationToken token=CancellationToken.None;
        static void Check(bool ok,string name){if(!ok)throw new Exception(name);checks++;}
        static void Denied(Action test,string name)
        {
            try{test();}
            catch(IOException){checks++;return;}
            throw new Exception(name);
        }
        static string Sample(string name,string contents,bool old=false)
        {
            string target=Path.Combine(dir,name);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.WriteAllText(target,contents);
            if(old)
            {
                File.SetCreationTimeUtc(target,DateTime.UtcNow.AddDays(-45));
                File.SetLastWriteTimeUtc(target,DateTime.UtcNow.AddDays(-40));
            }
            return target;
        }
        static StorageScan Run(StorageMode mode,string folder)
        {
            var result=new StorageScan(mode,token);result.Run(new[]{folder});return result;
        }
        static void StorageCases()
        {
            Check(!StorageFiles.Local(@"\\example\unavailable\test.txt"),"network path");
            Check(!StorageFiles.Local(@"D:\example\a.txt:data"),"stream");
            Check(!StorageFiles.DirectoryOK(Environment.SystemDirectory,StorageMode.Duplicate),"system");
            string a=Sample(@"docs\a.txt","hello"), b=Sample(@"docs\saved\b.txt","hello"),
                c=Sample(@"docs\saved\c.txt","other");
            var folder=Path.GetDirectoryName(a);
            var sizes=Run(StorageMode.Space,folder);
            Check(sizes.Top==15 && sizes.Sizes[""]==5 && sizes.Sizes[Path.GetDirectoryName(b)]==10,"file sizes");
            Sample(@"docs\unverified.dll","hello");
            Sample(@"docs\OneDrive\remote.txt","hello");
            string hidden=Sample(@"docs\protected\file.txt","hello");
            SafeStore.SaveExclusions(new[]{Path.GetDirectoryName(hidden)});
            var scan=Run(StorageMode.Duplicate,folder);
            Check(scan.Groups==1 && scan.Items.Count==2 && scan.Items.All(x=>x.Path==a || x.Path==b),"duplicate groups");
            Check(scan.Items.First().Keeper && scan.Items.First().Hash.Length==64,"sha256");
            var keep=scan.Items.Single(f=>f.Path==b);
            var copy=scan.Items.Single(f=>f.Path==a);
            copy.Keep(false); keep.Keep(true); keep.Picked=true;copy.Picked=true;
            Check(!keep.Picked && copy.Picked,"keep override");
            Denied(()=>StorageFiles.Quarantine(copy,null,token),"no unverified move");
            File.WriteAllText(a,"other");File.SetLastWriteTimeUtc(a,copy.Modified);
            using(StorageFiles.HoldKeeper(keep,token))
            {
                Denied(()=>StorageFiles.Quarantine(copy,keep,token),"changed source");
                Denied(()=>File.WriteAllText(b,"other"),"keeper must be locked");
            }
            Check(File.ReadAllText(b)=="hello","keeper intact");
            File.WriteAllText(a,"hello");File.SetLastWriteTimeUtc(a,copy.Modified);
            using(StorageFiles.HoldKeeper(keep,token))StorageFiles.Quarantine(copy,keep,token);
            int errors;
            var recover=SafeStore.List(out errors).Single();
            Check(!File.Exists(a) && File.ReadAllText(b)=="hello" && errors==0 && recover.Original==a,"verified quarantine");
            SafeStore.Finish(recover,false);
            Check(File.ReadAllText(a)=="hello","restored");
            string targetFolder=Directory.CreateDirectory(Path.Combine(dir,"target")).FullName;
            var original=StorageFiles.Item(new FileInfo(c),"move");original.Picked=true;
            Denied(()=>StorageFiles.Transfer(original,targetFolder,token),"same volume");
            string target=Path.Combine(targetFolder,"c.txt");
            StorageFiles.CopyAndIsolate(original,target,token);
            Check(!File.Exists(c) && File.ReadAllText(target)=="other","verified copy and isolate");
            SafeStore.Finish(SafeStore.List(out errors).Single(),false);
            Check(File.ReadAllText(c)=="other" && File.ReadAllText(target)=="other","restored migration");
            File.WriteAllText(target,"newer");
            Denied(()=>StorageFiles.CopyAndIsolate(original,target,token),"no overwrite");
            Check(File.ReadAllText(c)=="other" && File.ReadAllText(target)=="newer","contents intact");
            try{new StorageScan(StorageMode.Space,new CancellationToken(true)).Run(new[]{dir});throw new Exception("cancel");}
            catch(OperationCanceledException){checks++;}
        }
        static byte[] Link(string target)
        {
            using(var stream=new MemoryStream())
            using(var w=new BinaryWriter(stream))
            {
                w.Write(76);w.Write(new Guid("00021401-0000-0000-C000-000000000046").ToByteArray());
                w.Write(2);w.Write(new byte[52]);
                var data=Encoding.Default.GetBytes(target+"\0");
                w.Write(28+data.Length+1);w.Write(28);w.Write(1);w.Write(0);w.Write(28);w.Write(0);
                w.Write(28+data.Length);w.Write(data);w.Write((byte)0);
                return stream.ToArray();
            }
        }
        static void Special()
        {
            var files=new StorageScan(StorageMode.Special,token);
            string photo=Sample(@"chat\Image\photo.png","jpeg",true);
            Sample(@"chat\Video\v.mp4","video");
            Sample(@"chat\msg.db","not chat media",true);
            Sample(@"chat\Image\data.dat","?",true);
            Sample(@"chat\Cache\cache.tmp","old",true);
            Sample(@"chat\Cache\chat.db","important",true);
            Sample(@"chat\Cache\fresh.tmp","new");
            files.ScanRoot(Path.Combine(dir,"chat"),"微信");
            Check(files.Items.Count==4 && files.Items.Count(f=>f.Allowed)==2,"media and cache");
            Check(files.Items.Single(f=>f.Kind=="微信图片").Allowed,"old picture");
            Check(!files.Items.Single(f=>f.Kind=="微信图片数据").Allowed,"encrypted chat media");
            Check(!files.Items.Single(f=>f.Kind=="微信视频").Allowed,"recent video");
            files.ScanRoot(Path.Combine(dir,"chat"),"微信");
            Check(files.Items.Count==4,"no duplicates across nested paths");
            Sample(@"games\webcache_123\Default\Cache\Cache_Data\a4e79bc_0","cache",true);
            Sample(@"games\webcache_123\Default\Cache\Cache_Data\local.db","settings",true);
            Sample(@"games\other\Cache\archive.tmp","non webcache",true);
            files.ScanRoot(Path.Combine(dir,"games"),"Epic");
            Check(files.Items.Count==5 && files.Items.Last().Kind=="Epic旧缓存","game cache");
            Sample(@"downloads\EpicInstaller-1.msi","fixture",true);
            Sample(@"downloads\SteamSetup.exe","fixture",true);
            Sample(@"downloads\random.exe","fixture",true);
            files.ScanRoot(Path.Combine(dir,"downloads"),"游戏安装包");
            Check(files.Items.Count==7,"game installers");
            string missing=Path.Combine(dir,"missing.exe");
            Check(StorageLinks.Target(new MemoryStream(Link(missing)))==missing,"local link");
            Check(StorageLinks.Target(new MemoryStream(Link(@"\\server\share\program.exe")))==null,"network link");
            Check(StorageLinks.Missing(missing) && !StorageLinks.Missing(photo),"target check");
            string link=Path.Combine(dir,"missing.lnk");
            File.WriteAllBytes(link,Link(missing));
            var shortcuts=new StorageScan(StorageMode.Special,token);
            shortcuts.ScanRoot(dir,"快捷方式");
            var broken=shortcuts.Items.Single();
            broken.Picked=true;Sample("missing.exe","text fixture");
            Denied(()=>StorageFiles.Quarantine(broken,null,token),"target reappeared");
        }
        static IEnumerable<T> Tree<T>(DependencyObject o) where T:DependencyObject
        {
            if(o is T)yield return (T)o;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(o);i++)
                foreach(T child in Tree<T>(VisualTreeHelper.GetChild(o,i)))yield return child;
        }
        static void UI()
        {
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            EventManager.RegisterClassHandler(typeof(Window),FrameworkElement.LoadedEvent,
                new RoutedEventHandler(delegate(object s,RoutedEventArgs e){var w=(Window)s;w.Opacity=0;w.ShowInTaskbar=false;}));
            var desk=new Desktop();desk.win.Opacity=0;desk.win.ShowInTaskbar=false;desk.win.ShowActivated=false;
            desk.win.WindowStartupLocation=WindowStartupLocation.Manual;desk.win.Top=-15000;desk.win.Left=-15000;
            desk.win.Show();
            var flags=BindingFlags.Instance|BindingFlags.NonPublic;
            var sample=(StorageScan)typeof(Desktop).GetMethod("StorageQuery",flags).Invoke(desk,
                new object[]{StorageMode.Duplicate,new[]{Path.Combine(dir,"docs")},null});
            Check(sample!=null && sample.Groups==1,"modal progress");
            Action<string,object[],bool> open=delegate(string method,object[] args,bool review)
            {
                bool tested=false;
                desk.win.Dispatcher.BeginInvoke(new Action(delegate{
                    var dialog=app.Windows.OfType<Window>().Single(w=>w.IsVisible && w!=desk.win);
                    try
                    {
                        dialog.UpdateLayout();
                        if(review)
                        {
                            var box=Tree<CheckBox>(dialog).Single(b=>b.IsEnabled);
                            var action=Tree<Button>(dialog).Single(b=>Object.Equals(b.Content,"核对隔离清单"));
                            Check(!action.IsEnabled,"no default selection");
                            box.IsChecked=true;
                            Check(action.IsEnabled && sample.Items.Count(f=>f.Picked)==1,"binding");
                        }
                        tested=true;
                    }
                    finally{dialog.DialogResult=false;}
                }),DispatcherPriority.ApplicationIdle);
                typeof(Desktop).GetMethod(method,flags).Invoke(desk,args);
                Check(tested,method);
            };
            foreach(string entry in new[]{"SpacePage","SpecialPage","DuplicatePage","MovePage"})open(entry,null,false);
            open("StorageReview",new object[]{sample},true);
            desk.win.Close();app.Shutdown();
        }
        [STAThread]public static int Main()
        {
            try
            {
                dir=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"storage-fixtures-"+Guid.NewGuid().ToString("N"))).FullName;
                SafeStore.TestRoot=Path.Combine(dir,"vault-data");
                StorageCases();Special();UI();
                Console.WriteLine("Storage tests passed, {0} checks using fixtures and off-screen UI.",checks);
                return 0;
            }
            catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}
