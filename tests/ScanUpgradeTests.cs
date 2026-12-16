using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Reflection;

namespace QingJian
{
    // Every sample, including registry backup text, is synthetic. No registry
    // operation or user-data cleanup is required.
    internal static class ScanUpgradeTests
    {
        static string root;
        static int count;
        static void Check(bool ok,string title){if(!ok)throw new Exception(title);count++;}
        static void Reject(Action action,string title)
        {
            try{action();}catch(Exception){count++;return;}
            throw new Exception(title);
        }
        static StorageScan Compare(string path)
        {
            var scan=new StorageScan(StorageMode.Duplicate,CancellationToken.None){UseCache=true};
            scan.Run(new[]{path});
            return scan;
        }
        static void Digests()
        {
            var folder=Directory.CreateDirectory(Path.Combine(root,"samples")).FullName;
            foreach(var file in new[]{"original","copy","sample-diff","full-diff"})
            {
                var bytes=new byte[1048576];
                if(file=="sample-diff")bytes[bytes.Length-1]=1;
                if(file=="full-diff")bytes[310000]=1;
                File.WriteAllBytes(Path.Combine(folder,file+".txt"),bytes);
            }
            var cold=Compare(folder);
            Check(cold.Groups==1 && cold.Items.Count==2 && cold.CacheHits==0 && cold.Filtered==1,"sample and full");
            var warm=Compare(folder);
            Check(warm.Groups==1 && warm.CacheHits==3 && warm.ReadBytes<cold.ReadBytes/10,"warm scan");
            Check(!SafeStore.Read("digest-v3.dat").Contains("original.txt"),"no index path disclosure");
            var context=new ScanContext(new Options(),CancellationToken.None){UseCache=true};
            FolderScanner.Scan(context,folder);
            Check(context.CacheHits==3 && context.Results.Count(f=>f.Reason.Contains("SHA-256"))==1,"shared full scan index");
            var copy=warm.Items.Single(x=>!x.Keeper);
            var keep=warm.Items.Single(x=>x.Keeper);
            copy.Picked=true;
            Thread.Sleep(30);
            using(var stream=new FileStream(copy.Path,FileMode.Open,FileAccess.Write,FileShare.None))
            {stream.Position=350000;stream.WriteByte(17);}
            File.SetLastWriteTimeUtc(copy.Path,copy.Modified);
            using(StorageFiles.HoldKeeper(keep,CancellationToken.None))
                Reject(()=>StorageFiles.Quarantine(copy,keep,CancellationToken.None),"uncached isolation recheck");
            Check(File.Exists(copy.Path),"preserve changed file");
            var changed=Compare(folder);
            Check(changed.Groups==0 && changed.CacheHits==2,"unsampled edit and preserved write date");
            SafeStore.Write("digest-v3.dat","corrupt");
            Check(Compare(folder).CacheHits==0,"recover invalid index");
        }
        static void Pause()
        {
            using(var cancel=new CancellationTokenSource())
            {
                var scan=new ScanContext(new Options(),cancel.Token){Paused=true};
                var job=Task.Run(()=>scan.Visit("test"));
                Check(!job.Wait(175) && scan.Visited==0 && scan.Seconds<0.1,"manual pause");
                scan.Paused=false;
                Check(job.Wait(2000) && scan.Visited==1,"resume");
                scan.BackgroundPaused=()=>true;
                var second=Task.Run(()=>{try{scan.Stage("blocked");}catch(OperationCanceledException){return true;}return false;});
                Check(!second.Wait(100),"background pause");
                cancel.Cancel();
                Check(second.Wait(2000) && second.Result,"cancel while paused");
            }
        }
        static void Batches()
        {
            var sample=Path.Combine(root,"invoice.tmp");
            File.WriteAllText(sample,"demo");
            var delta=new VolumeDelta(new[]{sample,null,@"HKCU\SOFTWARE\Example"});
            string id;
            using(var batch=CleanupBatch.Begin("隔离",new[]{sample}))
            {
                id=batch.Id;
                Check(CleanupBatch.History().Single().Preview().Contains(sample),"recover inventory");
                SafeStore.Put(sample,4,File.GetLastWriteTimeUtc(sample),"test");
            }
            Check(CleanupBatch.Active==null && delta.Report().Contains(Path.GetPathRoot(sample)),"scope and volume");
            int errors;
            var entry=SafeStore.List(out errors).Single();
            Check(errors==0 && entry.BatchId==id,"batch association");
            entry.BatchId=null;
            Reject(()=>SafeStore.Finish(entry,false),"batch cannot be changed");
            entry.BatchId=id;
            SafeStore.Finish(entry,false);
            Check(File.ReadAllText(sample)=="demo","verified restoration");
            var record=CleanupBatch.History().Single();
            File.AppendAllText(record.FileName,"x");
            Reject(()=>record.Preview(),"trailing bytes rejected");
            var folder=Directory.CreateDirectory(Path.Combine(SafeStore.Data,"Backups","20261215-123456-1234abcd")).FullName;
            var file=Path.Combine(folder,"0001-空项.reg");
            var content="Windows Registry Editor Version 5.00\r\n\r\n[HKEY_CURRENT_USER\\SOFTWARE\\Fixture]\r\n";
            RegistryGuard.SaveCopy(file,content);
            Check(RegistryHistory.Directories().Single()==folder && RegistryHistory.Preview(file)==content,"text history");
            File.WriteAllText(file,"broken");
            Reject(()=>RegistryHistory.Preview(file),"unrecognized registry text rejected");
        }
        static void Risk()
        {
            var c=new ScanContext(new Options(),CancellationToken.None);
            foreach(string name in new[]{"data.tmp","draft.docx.tmp","密码.tmp","private.p12.tmp"})
                c.Add(new Finding(Category.Junk,name,Path.Combine(root,name),"temp",4,DateTime.Now){Recommended=true});
            Check(c.Results.Count==4 && c.Results.Count(f=>f.Selected && f.Risk=="低")==1 &&
                c.Results.Count(f=>f.InspectOnly && !f.Recommended)==3,"protected files");
            var file=new Finding(Category.Junk,"x","x","x",0,DateTime.Now);
            var key=new Finding(Category.EmptyKey,"x","x","x",null,DateTime.Now);
            Check(file.Risk=="中" && key.Risk=="高","risk classification");
        }
        static void UI()
        {
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            EventManager.RegisterClassHandler(typeof(Window),FrameworkElement.LoadedEvent,
                new RoutedEventHandler(delegate(object sender,RoutedEventArgs args){
                    var dialog=(Window)sender;dialog.Opacity=0;dialog.ShowInTaskbar=false;
                }));
            var desk=new Desktop();
            desk.win.Opacity=0;desk.win.ShowInTaskbar=false;desk.win.ShowActivated=false;
            desk.win.WindowStartupLocation=WindowStartupLocation.Manual;
            desk.win.Left=-15000;desk.win.Top=-15000;desk.win.Show();
            var pause=desk.Get<Button>("PauseScan");
            var status=desk.Get<TextBlock>("ScanRate");
            var progress=desk.Get<FrameworkElement>("Progress");
            var folder=Path.Combine(root,"samples");
            for(int i=0;i<150;i++)File.WriteAllText(Path.Combine(folder,i+".txt"),"ui");
            desk.RunScan(folder);
            Check(pause.IsVisible && status.IsVisible,"progress UI visible");
            pause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(desk.ctx.Paused && status.Text.Contains("暂停"),"pause UI");
            pause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!desk.ctx.Paused,"resume UI");
            var frame=new DispatcherFrame();
            var tick=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(30)};
            var deadline=DateTime.Now.AddSeconds(15);
            tick.Tick+=delegate{if(!progress.IsVisible || DateTime.Now>deadline)frame.Continue=false;};
            tick.Start();Dispatcher.PushFrame(frame);tick.Stop();
            Check(!progress.IsVisible && !desk.ctx.Cancelled && !desk.ctx.Incomplete,"finished UI");
            foreach(string method in new[]{"RecoveryCenter","RegistryBackupsPage"})
            {
                bool shown=false;
                desk.win.Dispatcher.BeginInvoke(new Action(delegate{
                    var modal=app.Windows.OfType<Window>().Single(w=>w.IsVisible && w!=desk.win);
                    shown=true; modal.DialogResult=false;
                }),DispatcherPriority.ApplicationIdle);
                typeof(Desktop).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Instance).Invoke(desk,null);
                Check(shown,method);
            }
            desk.win.Close();app.Shutdown();
        }
        [STAThread] static int Main()
        {
            try
            {
                root=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                    "scan-fixtures-"+Guid.NewGuid().ToString("N").Substring(0,8))).FullName;
                SafeStore.TestRoot=Path.Combine(root,"data");
                Pause();Risk();Batches();Digests();UI();
                Console.WriteLine("Scan upgrade passed {0} fixture checks.",count);
                return 0;
            }
            catch(Exception e){Console.WriteLine(e);return 1;}
        }
    }
}
