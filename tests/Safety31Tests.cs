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
    // Synthetic files and text only. Never delete, import or restore an actual registry key.
    internal static class Safety31Tests
    {
        static string root, sample;
        const string name=@"HKCU\SOFTWARE\Sample\Empty";
        static int count;
        static void Check(bool ok,string message){if(!ok)throw new Exception(message);count++;}
        static void Reject(Action act,string message)
        {
            try{act();}catch(Exception){count++;return;}
            throw new Exception(message);
        }
        static ScanContext Context(){return new ScanContext(new Options(),CancellationToken.None);}
        static Finding Row(string path)
        {
            return new Finding(Category.Junk,"样例",path,"临时文件，检查样本",3,DateTime.Now){Recommended=true};
        }
        static Finding Key(string path){return new Finding(Category.EmptyKey,"空项",path,"样例",null,DateTime.Now);}
        static void Modes()
        {
            Check(ScanControl.LoadMode()==1,"balanced by default");
            Reject(()=>ScanControl.SaveMode(3),"invalid mode");
            ScanControl.SaveMode(0);
            var eco=Context();
            ScanControl.SaveMode(2);
            var fast=Context();
            Check(eco.PerformanceMode==0 && eco.Workers==1 && fast.PerformanceMode==2 &&
                fast.Workers==Math.Min(Environment.ProcessorCount,4),"persist profile and freeze during a scan");
            SafeStore.Write("scan-mode.txt","corrupt");
            Check(Context().PerformanceMode==1 && Context().Workers==(Environment.ProcessorCount>=4?2:1),"fall back to balanced");
        }
        static void Safety()
        {
            var ctx=Context();
            foreach(var item in new[]{@"Saved Games\tmp.dat",@"app\SaveGames\slot.tmp",@"Steam\userdata\1\cloud.dat",
                @"xwechat_files\user\db_storage\message.tmp",@"Tencent Files\100\MsgAttach\x.tmp",@"WeChat Files\1\history.tmp",
                "chapter.sav","sheet.et","project.XLSX.tmp","note.Pdf","doc.wps","slides.pptx","history.db-wal"})
            {
                var row=Row(Path.Combine(root,item));
                ctx.Add(row);
                Check(row.InspectOnly && !row.Selected && row.Badge=="已保护","important "+item);
            }
            Check(!SafeStore.Important(Path.Combine(root,@"WeChat Files\User\Cache\cache.tmp"),false),"chat temp cache");
            Check(SafeStore.Important(Path.Combine(root,@"WeChat Files\User\Cache\sheet.xlsx.tmp"),false),"protected within cache");
            Check(SafeStore.Important(Path.Combine(root,@"WeChat Files\User\Cache\photo.jpg"),false),"chat media within cache");
            Check(SafeStore.Important(Path.Combine(root,@"Cache\WeChat Files\User\history.tmp"),false),"cache must be inside chat home");
            Check(!SafeStore.InUse(sample) && !SafeStore.Important(sample,true),"ordinary sample");
            using(File.Open(sample,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            {
                var locked=Row(sample);
                ctx.Add(locked);
                Check(SafeStore.InUse(sample) && locked.InspectOnly && !locked.Selected && locked.Badge=="占用中","locked");
                Reject(()=>SafeStore.Put(sample,3,DateTime.UtcNow,"fixture"),"block isolation while locked");
            }
            Check(!SafeStore.InUse(sample) && File.ReadAllText(sample)=="abc","preserved contents");
            RegistryIgnore.Save(new[]{name,@"HKCU\SOFTWARE\SAMPLE\Empty"});
            Check(RegistryIgnore.Load(true).Count==1,"deduplicate registry paths");
            Reject(()=>RegistryIgnore.Save(new[]{name+"\nfoo"}),"do not split path");
            var next=Context();
            next.Add(Key(name.ToUpperInvariant()));next.Add(Key(name+@"\Other"));
            Check(next.Results.Single().Path==name+@"\Other","exact registry path only");
            using(File.Open(Path.Combine(SafeStore.Data,"registry-ignore.txt"),FileMode.Open,FileAccess.Read,FileShare.None))
                Reject(()=>RegistryIgnore.Load(true),"unreadable registry list");
            RegistryIgnore.Save(new string[0]);
            SafeStore.SaveExclusions(new[]{sample});
            using(File.Open(Path.Combine(SafeStore.Data,"exclude.txt"),FileMode.Open,FileAccess.Read,FileShare.None))
                Reject(()=>SafeStore.ReloadExclusions(true),"unreadable file list");
            Check(SafeStore.IsProtected(sample),"old protection retained");
            SafeStore.SaveExclusions(new string[0]);
        }
        static void Receipts()
        {
            string batch=Guid.NewGuid().ToString("N");
            string folder=Directory.CreateDirectory(Path.Combine(RegistryGuard.Backups,"20261216-112233-"+batch)).FullName;
            string file=Path.Combine(folder,"0001-空项.reg");
            RegistryGuard.SaveCopy(file,"Windows Registry Editor Version 5.00\r\n\r\n["+RegistryGuard.FullName(name)+"]\r\n\r\n");
            var item=new RegistryGuard.Undo{Original=name,BatchId=batch};
            using(File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read))EmptyKeyRecovery.Record(item,file);
            var valid=EmptyKeyRecovery.Load(item.Receipt,batch);
            Check(valid.FromDisk && valid.Original==name && valid.Values.Count==0,"empty HKCU receipt");
            int errors;
            Check(EmptyKeyRecovery.InBatch(batch,CancellationToken.None,out errors).Count==1 && errors==0,"one in batch");
            Reject(()=>EmptyKeyRecovery.Load(item.Receipt,Guid.NewGuid().ToString("N")),"different batch");
            foreach(string path in new[]{@"HKLM\SOFTWARE\Example",@"HKCU\SOFTWARE\Microsoft\Other",@"HKCU\SOFTWARE\System\x"})
                Check(!EmptyKeyRecovery.Eligible(new RegistryGuard.Undo{Original=path,BatchId=batch}),"unsupported "+path);
            item.Values.Add(Tuple.Create("",1,new byte[0]));
            Check(!EmptyKeyRecovery.Eligible(item),"value-bearing backup");
            item.Values.Clear();
            string other=Path.Combine(folder,"0002-空项.qjr");
            File.Copy(item.Receipt,other);File.Copy(file,Path.ChangeExtension(other,".reg"));
            Reject(()=>EmptyKeyRecovery.Load(other,batch),"renamed receipt");
            byte[] data=File.ReadAllBytes(item.Receipt);
            File.WriteAllBytes(item.Receipt,new byte[]{1,2,3});
            Reject(()=>EmptyKeyRecovery.Load(item.Receipt,batch),"corrupt receipt");
            File.WriteAllBytes(item.Receipt,data);
            data=File.ReadAllBytes(file);File.AppendAllText(file,"extra");
            Reject(()=>EmptyKeyRecovery.Load(item.Receipt,batch),"backup changed");
            File.WriteAllBytes(file,data);
            Check(EmptyKeyRecovery.InBatch(batch,CancellationToken.None,out errors).Count==1 && errors==1,"skip bad receipts");
            EmptyKeyRecovery.MarkDone(valid);
            Reject(()=>EmptyKeyRecovery.Load(item.Receipt,batch),"already restored");
        }
        static IEnumerable<T> Nodes<T>(DependencyObject root) where T:DependencyObject
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            {
                var child=VisualTreeHelper.GetChild(root,i);
                if(child is T)yield return (T)child;
                foreach(var node in Nodes<T>(child))yield return node;
            }
        }
        static Button ActionButton(Window dialog,string title)
        {
            return Nodes<Button>(dialog).Single(b=>(string)b.Content==title);
        }
        static void Modal(Desktop desk,Action show,Action<Window> test)
        {
            Exception error=null;
            bool fired=false;
            desk.win.Dispatcher.BeginInvoke(new Action(delegate{
                var dialog=Application.Current.Windows.OfType<Window>().Single(w=>w.IsVisible && w!=desk.win);
                try{fired=true;test(dialog);}
                catch(Exception ex){error=ex;}
                finally{if(dialog.IsVisible)dialog.DialogResult=false;}
            }),DispatcherPriority.ApplicationIdle);
            show();
            if(error!=null)throw error;
            Check(fired,"modal interaction");
        }
        static void Invoke(Desktop desk,string method,params object[] args)
        {
            typeof(Desktop).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Instance).Invoke(desk,args);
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
            desk.ctx=Context();desk.ctx.Add(Row(sample));desk.ctx.Add(Key(name));desk.ctx.Results.Last().Selected=true;
            desk.Present();
            Modal(desk,()=>desk.Confirm(desk.ctx.Results),dialog=>{
                var text=String.Join("\n",Nodes<TextBlock>(dialog).Select(t=>t.Text));
                Check(text.Contains("预计立即释放 0 B") && text.Contains("影响预览") && text.Contains("3 B"),"estimated space and impact");
                Check(!ActionButton(dialog,"确认删除").IsEnabled,"registry review required");
                var recycle=Nodes<CheckBox>(dialog).First(b=>(string)b.Content!=null && ((string)b.Content).Contains("回收站"));
                recycle.IsChecked=true;recycle.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                Check(Nodes<TextBlock>(dialog).Any(t=>t.Text.Contains("清空后才会释放空间")),"recycle changes estimate explanation");
            });
            var delta=new VolumeDelta(new[]{sample});
            Modal(desk,()=>Invoke(desk,"SpaceResult","结果测试","完成",delta),dialog=>{
                var labels=Nodes<TextBlock>(dialog).Where(t=>t.Text=="处理前" || t.Text=="处理后").ToArray();
                Check(labels.Length==2 && labels.All(t=>t.IsVisible && t.ActualWidth>0),"before and after chart visible");
            });
            Modal(desk,()=>Invoke(desk,"IgnoreSelection"),dialog=>{
                Check(Nodes<ListBox>(dialog).Single().Items.Count==2,"review all selected paths");
                ActionButton(dialog,"确认忽略").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            Check(desk.ctx.Results.Count==0 && SafeStore.IsProtected(sample) && RegistryIgnore.Load().Contains(name)
                && File.ReadAllText(sample)=="abc","mixed selection ignored without cleanup");
            Modal(desk,()=>Invoke(desk,"RegistryIgnorePage"),dialog=>{
                var remove=ActionButton(dialog,"移出所选");
                Check(!remove.IsEnabled,"no selection");
                Nodes<ListBox>(dialog).Single().SelectAll();
                Check(remove.IsEnabled,"selected path");
                remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            Check(RegistryIgnore.Load().Count==0 && SafeStore.IsProtected(sample),"removed only selected key");
            desk.win.Close();app.Shutdown();
        }
        [STAThread] static int Main()
        {
            try
            {
                root=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                    "safety-fixtures-"+Guid.NewGuid().ToString("N").Substring(0,8))).FullName;
                SafeStore.TestRoot=Path.Combine(root,"data");
                sample=Path.Combine(root,"ordinary.tmp");
                File.WriteAllText(sample,"abc");
                Modes();Safety();Receipts();UI();
                Console.WriteLine("Safety 3.1 passed {0} fixture checks.",count);
                return 0;
            }
            catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}
