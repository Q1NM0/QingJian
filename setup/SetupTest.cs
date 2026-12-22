using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Security.Cryptography;
using System.Reflection;
using System.Reflection.Emit;
using System.Diagnostics;
using System.Text;
using System.Threading;
namespace QingJianSetup {
    internal class SetupTest {
        static int checks;
        static readonly string Root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"install-fixture-"+Guid.NewGuid().ToString("N"));
        static Package Fixture(){return new Package(Path.Combine(Root,"App"),Path.Combine(Root,"Desktop","轻检.lnk"),Path.Combine(Root,"Programs","轻检.lnk"));}
        static void Check(bool c,string reason){if(!c)throw new Exception(reason);checks++;}
        static void Denied(Action a,string reason){try{a();}catch(IOException){checks++;return;}catch(CryptographicException){checks++;return;}throw new Exception(reason);}
        static void Apply(Package p,bool remove=false,bool desktop=true,bool menu=true)
        {
            bool invoked=false;
            p.Apply(remove,desktop,menu,delegate(bool v){Check(remove==v,"registration");invoked=true;},()=>new byte[]{1,2,3});
            Check(invoked,"registration callback");
        }
        static void Draw(Package p,bool uninstall,string name) {
            using(var win=new SetupWindow(p,uninstall)) {
                win.StartPosition=FormStartPosition.Manual;win.ShowInTaskbar=false;win.Opacity=0;win.Left=-15000;win.Top=-12000;
                win.Show(); Application.DoEvents();
                Check(win.Controls.OfType<TextBox>().Single().Text==p.Folder,"visible full location");
                Check(win.Controls.OfType<Button>().Single(b=>b.Text=="更改位置").Visible==(!p.Installed && !p.Residual),"browse only on fresh install");
                Check(win.Controls.OfType<Button>().Single(b=>b.Text=="迁移位置").Visible==(p.Installed && !uninstall),"managed location button");
                Check(win.Controls.OfType<Button>().Single(b=>b.Text=="恢复上版").Visible==(p.Installed && !uninstall && p.PreviousVersion!=null),"restore only if supported");
                using(var pix=new Bitmap(win.Width,win.Height)){win.DrawToBitmap(pix,new Rectangle(0,0,pix.Width,pix.Height));pix.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,name+".png"),System.Drawing.Imaging.ImageFormat.Png);}
                win.Close();
            }
        }
        static void CancelAtCommit(Package package,Action operation)
        {
            using(var source=new CancellationTokenSource())
            {
                int last=0;
                package.Token=source.Token;
                package.Progress=(n,s)=>{last=n;if(n>=70)source.Cancel();};
                try{operation();throw new Exception("cancellation did not stop commit");}
                catch(OperationCanceledException e){Check(last==70 && e.CancellationToken==source.Token,"last cancellation boundary");}
                finally{package.Progress=null;package.Token=CancellationToken.None;}
            }
        }
        static void ProgressCases()
        {
            string folder=Path.Combine(Root,"steps","QingJian");
            Func<Package> load=()=>new Package(folder,Path.Combine(Root,"Desktop","steps.lnk"),Path.Combine(Root,"Programs","steps.lnk"));
            var p=load();
            Denied(p.VerifyLaunch,"cannot launch before installation");
            using(var source=new CancellationTokenSource())
            {
                source.Cancel();
                p.Token=source.Token;
                try{Apply(p);throw new Exception("already cancelled");}
                catch(OperationCanceledException){Check(!Directory.Exists(folder),"early cancellation creates no folders");}
                p.Token=CancellationToken.None;
            }
            CancelAtCommit(p,()=>Apply(p));
            Check(!load().Installed && !Directory.GetFileSystemEntries(folder).Any() && !p.Links.Any(File.Exists),"cancel clears staging and shortcuts");
            Denied(p.VerifyLaunch,"cannot launch after cancellation");
            Denied(()=>p.Apply(false,false,false,x=>{throw new IOException("registration");},null),"registration rollback");
            Denied(p.VerifyLaunch,"cannot launch after failed registration");
            var stages=new System.Collections.Generic.List<int>();
            bool registered=false,labels=true;
            using(var source=new CancellationTokenSource())
            {
                p.Token=source.Token;
                p.Progress=(n,label)=>{
                    stages.Add(n);
                    if(String.IsNullOrWhiteSpace(label))labels=false;
                    if(n>70)source.Cancel();
                };
                p.Apply(false,true,false,remove=>{registered=!remove && File.Exists(p.App);},()=>new byte[]{9,8,7});
                Check(registered && source.IsCancellationRequested,"late cancellation cannot interrupt registration");
                p.Progress=null;p.Token=CancellationToken.None;
            }
            Check(labels && stages.SequenceEqual(stages.OrderBy(x=>x)) && stages.Count>=6 && stages.Contains(70)
                && stages.Min()>=0 && stages.Max()<100 && stages.Last()>90,"ordered progress until UI takes over");
            p.VerifyLaunch();
            var current=load();
            Denied(current.VerifyLaunch,"another session has no launch approval");
            Check(current.ExistingLink(0) && !current.ExistingLink(1),"preserve original choices");
            File.Move(p.Links[0],p.Links[0]+".prior");
            Check(!current.ExistingLink(0),"do not recreate deleted shortcuts by default");
            File.WriteAllText(p.Links[0],"user");
            Check(!current.ExistingLink(0),"leave edited shortcuts alone");
            var app=File.ReadAllBytes(p.App);
            File.AppendAllText(p.App,"tamper");
            Denied(p.VerifyLaunch,"do not launch changed program");
            File.WriteAllBytes(p.App,app);
            foreach(string component in new[]{p.Guide,p.Helper})
            {
                byte[] componentBytes=File.ReadAllBytes(component);
                File.AppendAllText(component,"tamper");
                Denied(p.VerifyLaunch,"do not launch after installation component changed");
                File.WriteAllBytes(component,componentBytes);
            }
            var receipt=File.ReadAllBytes(p.Record);
            File.AppendAllText(p.Record,"tamper");
            Denied(p.VerifyLaunch,"launch requires original receipt");
            File.WriteAllBytes(p.Record,receipt);
            p.VerifyLaunch();
            CancelAtCommit(current,()=>Apply(current,true));
            Check(load().Installed && File.ReadAllBytes(p.Record).SequenceEqual(receipt),"cancelled removal retained application");
            Apply(load(),true);
            Denied(p.VerifyLaunch,"cannot launch uninstalled program");
        }
        static void LocationCases()
        {
            string drive=Path.GetPathRoot(Root);
            Check(Package.TargetForSelection(drive)==Path.Combine(drive,"Programs","QingJian"),"volume target");
            string parent=Directory.CreateDirectory(Path.Combine(Root,"中文 自定义")).FullName;
            string target=Package.TargetForSelection(parent);
            Check(target==Path.Combine(parent,"QingJian"),"custom parent");
            Check(!Directory.Exists(target),"picking a location does not create it");
            Package.CheckDestination(target,null,null);
            Denied(()=>Package.CheckDestination(drive,null,null),"no volume root install");
            Denied(()=>Package.CheckDestination(Path.Combine(drive,"Windows","QingJian"),null,null),"no system directory install");
            Denied(()=>Package.CheckDestination(Path.Combine(drive,"Program Files","QingJian"),null,null),"no program files");
            Denied(()=>Package.CheckDestination(Path.Combine(parent,"other"),null,null),"dedicated folder");
            Denied(()=>Package.CheckDestination(target,parent,null),"in data");
            Denied(()=>Package.CheckDestination(target,Path.Combine(target,"data"),null),"parent of data");
            Denied(()=>Package.CheckDestination(target,null,Path.Combine(target,"Publisher")),"parent of keys");
            Denied(()=>Package.CheckDestination(target,null,parent),"in key folder");
            Denied(()=>Package.CheckDestination(target,target,null),"data overlap");
            Denied(()=>Package.CheckDestination(Path.Combine(parent,"..","QingJian"),null,null),"noncanonical");
            Denied(()=>Package.TargetForSelection(@"\\example.invalid\share"),"no share");
            Denied(()=>Package.TargetForSelection(""),"empty selection");
            Directory.CreateDirectory(target);
            Check(Package.TargetForSelection(target)==target,"selected dedicated folder");
            string command="\""+Path.Combine(target,"卸载轻检.exe")+"\" --uninstall";
            Check(Package.RegisteredLocation(Package.Id,target,command)==target,"registration location");
            Denied(()=>Package.RegisteredLocation("alien",target,command),"wrong owner");
            Denied(()=>Package.RegisteredLocation(Package.Id,parent,command),"wrong folder");
            Denied(()=>Package.RegisteredLocation(Package.Id,target,command+" --other"),"changed uninstall command");
            Func<Package> load=()=>new Package(target,Path.Combine(Root,"Desktop","custom.lnk"),Path.Combine(Root,"Programs","custom.lnk"));
            File.WriteAllText(Path.Combine(target,"other.txt"),"keep");
            Denied(()=>Apply(load()),"do not install in a populated directory");
            Check(File.ReadAllText(Path.Combine(target,"other.txt"))=="keep","preexisting content intact");
            File.Move(Path.Combine(target,"other.txt"),Path.Combine(parent,"other.txt"));
            Denied(()=>load().Apply(false,false,false,x=>{throw new IOException("write failed");},null),"registration failure");
            Check(!Directory.EnumerateFileSystemEntries(target).Any(),"rollback newly installed files");
            Apply(load());
            var p=load();
            Check(p.Installed && p.HasLink(0) && p.HasLink(1),"custom setup persisted");
            var moved=Path.Combine(Root,"move-test","QingJian");
            Denied(()=>p.Migrate(target,x=>{},null),"identical move");
            Denied(()=>p.Migrate(Path.Combine(target,"QingJian"),x=>{},null),"nested move");
            Directory.CreateDirectory(moved);
            var occupied=Path.Combine(moved,"other.txt");File.WriteAllText(occupied,"other");
            Denied(()=>p.Migrate(moved,x=>{},null),"occupied move");
            Check(File.ReadAllText(occupied)=="other" && load().Installed,"keep occupied target");
            File.Move(occupied,Path.Combine(Root,"occupied.txt"));
            CancelAtCommit(p,()=>p.Migrate(moved,x=>{throw new Exception("cancelled move registered");},()=>new byte[]{4,5,6}));
            Check(load().Installed && !Directory.GetFileSystemEntries(moved).Any(),"cancelled migration cleared staged files");
            Denied(()=>p.Migrate(moved,x=>{throw new IOException("write failed");},()=>new byte[]{4,5,6}),"rollback move");
            Check(!Directory.EnumerateFileSystemEntries(moved).Any() && load().Installed &&
                p.Links.All(l=>File.ReadAllBytes(l).SequenceEqual(new byte[]{1,2,3})),"move rollback files and links");
            bool registered=false;
            p.Migrate(moved,x=>registered=x.Folder==moved && File.Exists(x.App),()=>new byte[]{4,5,6});
            var migrated=new Package(moved,p.Links[0],p.Links[1]);
            Check(migrated.Installed && !Directory.Exists(target) && registered,"move verified");
            Check(migrated.Links.All(l=>File.ReadAllBytes(l).SequenceEqual(new byte[]{4,5,6})),"only owned links updated");
            migrated.Migrate(target,x=>{},()=>new byte[]{1,2,3});
            p=load();
            Check(p.Installed && p.HasLink(0) && p.HasLink(1) && !Directory.Exists(moved),"round trip move");
            string copied=Directory.CreateDirectory(Path.Combine(Root,"copied")).FullName;
            File.Copy(p.Record,Path.Combine(copied,"QingJian.install"));
            Denied(()=>new Package(copied,"",""),"receipt cannot be replayed in another location");
            Denied(()=>p.Apply(true,false,false,x=>{throw new IOException("remove failed");},null),"unregistration failure");
            Check(load().Installed && File.Exists(p.App) && p.Links.All(File.Exists),"rollback uninstall");
            Apply(load(),true);
            Check(!Directory.Exists(target) && File.Exists(Path.Combine(parent,"other.txt")),"custom folder removed, neighbor kept");
        }
        static void UpdateCases(int minor,int major=2,int build=0)
        {
            // Use an isolated old-version assembly containing only metadata. No old
            // executable, task, shortcut, registry operation or real installer is run.
            var old=new Version(major,minor,build,0);
            string root=Path.Combine(Root,"handoff"+old,"QingJian");
            string desktop=Path.Combine(Root,"Desktop","update"+old+".lnk");
            string menu=Path.Combine(Root,"Programs","update"+old+".lnk");
            Func<Package> read=()=>new Package(root,desktop,menu);
            var empty=read();
            Denied(()=>empty.CheckUpgrade(old),"missing installation");
            Check(!Directory.Exists(root),"upgrade never creates a target folder");
            Apply(empty,false,true,false);
            var previous=new AssemblyName("QingJian"){Version=old};
            var builder=AppDomain.CurrentDomain.DefineDynamicAssembly(previous,AssemblyBuilderAccess.Save,Root);
            string filename="old"+old+".exe";
            builder.DefineDynamicModule("QingJian",filename);
            builder.DefineVersionInfoResource("轻检",old.ToString(),"轻检","","");
            builder.Save(filename);
            File.Copy(Path.Combine(Root,filename),empty.App,true);
            byte[] purpose=Encoding.UTF8.GetBytes(Package.Id);
            byte[] receipt=ProtectedData.Unprotect(File.ReadAllBytes(empty.Record),purpose,DataProtectionScope.CurrentUser);
            string[] fields=Encoding.UTF8.GetString(receipt).Split('\n');
            using(var sha=SHA256.Create())fields[2]=BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(empty.App))).Replace("-","");
            File.WriteAllBytes(empty.Record,ProtectedData.Protect(Encoding.UTF8.GetBytes(String.Join("\n",fields)),purpose,DataProtectionScope.CurrentUser));
            var p=read();p.CheckUpgrade(old);
            Denied(()=>p.CheckUpgrade(new Version(1,9,0,0)),"incorrect old version");
            Denied(()=>p.CheckUpgrade(Package.Version),"no equal version");
            Denied(()=>p.CheckUpgrade(new Version(4,0,0,0)),"no downgrade");
            string[] request={"--update-from","4321",old.ToString()};
            Func<int,Process> exited=id=>{throw new ArgumentException("not running");};
            Denied(()=>UpdateRequest.Open(p,new[]{"--update-from","-1",old.ToString()},exited),"bad PID");
            Denied(()=>UpdateRequest.Open(p,new[]{"--update-from","4321","2.0"},exited),"partial version");
            Denied(()=>UpdateRequest.Open(p,new[]{"--update-from","4321",old.ToString(),"arbitrary"},exited),"extra args");
            Denied(()=>UpdateRequest.Open(p,request,id=>Process.GetCurrentProcess()),"running path differs");
            using(var handoff=UpdateRequest.Open(p,request,exited))
            {
                Check(handoff.Ready && handoff.From==old,"old process already closed");
                var before=File.ReadAllBytes(p.App);
                File.AppendAllText(p.App,"changed");
                Denied(()=>p.Apply(false,true,false,v=>{throw new Exception("registration forbidden");},null,handoff.From),"old application changed after handoff");
                File.WriteAllBytes(p.App,before);
                var data=File.ReadAllBytes(p.Record);File.AppendAllText(p.Record,"changed");
                Denied(()=>p.CheckUpgrade(old),"receipt modified");
                File.WriteAllBytes(p.Record,data);
                File.Move(p.Guide,p.Guide+".tmp");
                Denied(()=>p.CheckUpgrade(old),"missing package file");
                File.Move(p.Guide+".tmp",p.Guide);
                File.WriteAllText(desktop,"customized");
                File.WriteAllText(Path.Combine(root,"settings.txt"),"preserved");
                Denied(()=>p.Apply(false,true,false,v=>{throw new IOException("registration failed");},null,handoff.From),"failed upgrade");
                Check(read().PreviousVersion==null && AssemblyName.GetAssemblyName(p.App).Version==old,"failed update restored");
                Check(p.Notes.Any(line=>line.Contains("已自动恢复并核对旧版文件")),"confirm the rollback after checking the prior snapshot");
                p.Notes.Clear();
                if(major==3 && minor==2)
                {
                    bool intercepted=false;
                    p.Progress=(percent,description)=>{
                        if(percent>70 && percent<90 && !intercepted)
                        {
                            File.Move(Path.Combine(root,"qj-previous-app.bak"),Path.Combine(root,"removed-by-fixture.bin"));
                            intercepted=true;
                        }
                    };
                    Denied(()=>p.Apply(false,true,false,v=>{throw new Exception("unverified recovery set registered");},
                        null,handoff.From),"missing rollback snapshot");
                    p.Progress=null;
                    Check(intercepted && p.Notes.Any(line=>line.Contains("已自动恢复并核对旧版文件")) &&
                        File.ReadAllBytes(p.App).SequenceEqual(before),"missing previous image halted update and restored app");
                    p.Notes.Clear();
                }
                CancelAtCommit(p,()=>p.Apply(false,true,false,v=>{throw new Exception("cancelled update registered");},null,handoff.From));
                Check(read().PreviousVersion==null && AssemblyName.GetAssemblyName(p.App).Version==old,"cancelled update preserved version");
                bool invoked=false;
                p.Apply(false,true,false,remove=>{invoked=!remove;},()=>{throw new Exception("must not change shortcuts");},handoff.From);
                p.VerifyLaunch();
                Check(invoked && AssemblyName.GetAssemblyName(p.App).Version==Package.Version,"upgraded");
                Check(File.ReadAllText(desktop)=="customized" && !File.Exists(menu),"shortcuts untouched");
                Check(File.ReadAllText(Path.Combine(root,"settings.txt"))=="preserved","other data retained");
                var verified=read();
                Check(verified.Installed && verified.HasLink(0) && !verified.HasLink(1),"receipt preserves choices");
                Denied(()=>verified.CheckUpgrade(old),"cannot replay upgrade");
                Check(verified.PreviousVersion==old,"older version retained");
                if(minor==3)Draw(verified,false,"setup-restore");
                string migrated=Path.Combine(Root,"migrated"+old,"QingJian");
                verified.Migrate(migrated,x=>{},()=>{throw new Exception("user link must be protected");});
                var moved=new Package(migrated,desktop,menu);
                Check(moved.Installed && !moved.HasLink(0) && !File.Exists(p.App) && File.ReadAllText(desktop)=="customized","migrate and preserve edited shortcut");
                Check(File.ReadAllText(Path.Combine(root,"settings.txt"))=="preserved" && moved.PreviousVersion==old,"move rollback data and protect unknown file");
                var backup=Path.Combine(migrated,"qj-previous-app.bak");
                var safe=File.ReadAllBytes(backup);
                File.AppendAllText(backup,"changed");
                Denied(()=>moved.Restore(x=>{}),"altered backup cannot restore");
                File.WriteAllBytes(backup,safe);
                Denied(()=>moved.Restore(x=>{throw new IOException("registration failed");}),"restore rollback");
                Check(moved.PreviousVersion==old && AssemblyName.GetAssemblyName(moved.App).Version==Package.Version,"rollback backup and program");
                CancelAtCommit(moved,()=>moved.Restore(x=>{throw new Exception("cancelled restore registered");}));
                Check(moved.PreviousVersion==old && AssemblyName.GetAssemblyName(moved.App).Version==Package.Version,"cancelled restore preserved versions");
                Version version=null;
                moved.Restore(v=>version=v);
                var restored=new Package(migrated,desktop,menu);
                Check(version==old && restored.PreviousVersion==null && AssemblyName.GetAssemblyName(moved.App).Version==old,"restored old version");
                restored.CheckUpgrade(old);
                Denied(()=>restored.Restore(x=>{}),"backup consumed");
                Apply(restored,false,false,false);
                Check(new Package(migrated,desktop,menu).PreviousVersion==old,"manual upgrade retains backup");
                Apply(new Package(migrated,desktop,menu),true);
                Check(!Directory.Exists(migrated) && File.ReadAllText(desktop)=="customized","uninstall only managed files");
            }
        }
        sealed class MemoryStore : OfflineAssociation.Store
        {
            public bool Other;
            public int Changes;
            public string Fail;
            public readonly System.Collections.Generic.Dictionary<string,string> Values=new System.Collections.Generic.Dictionary<string,string>();
            public bool OtherDefault(){return Other;}
            public bool Exists(string key){return Values.Keys.Any(n=>n.StartsWith(key+"|") || n.StartsWith(key+"\\"));}
            public string Get(string key,string name){string value;Values.TryGetValue(key+"|"+name,out value);return value;}
            public void Set(string key,string name,string value)
            {
                if(Fail==key && name=="")throw new IOException("fixture");
                Values[key+"|"+name]=value;
            }
            public void Forget(string key,string name,string value){if(Get(key,name)==value)Values.Remove(key+"|"+name);}
            public void Prune(string key){}
            public void Refresh(){Changes++;}
        }
        static void Associations()
        {
            string a=@"D:\测试 文件夹\QingJian\轻检.exe",b=@"E:\Programs\QingJian\轻检.exe";
            var s=new MemoryStore();
            Check(OfflineAssociation.Change(s,a,a),"new offline type");
            Check(s.Get(".qjupdate","")==OfflineAssociation.Type && s.Get(OfflineAssociation.Command,"")==
                "\""+a+"\" --offline-update \"%1\"","quoted handler and path");
            Check(OfflineAssociation.Change(s,a,a) && s.Changes==1,"existing repair no-op");
            Check(OfflineAssociation.Change(s,a,b) && s.Get(OfflineAssociation.Command,"").Contains(b),"migration follows installation");
            OfflineAssociation.Change(s,a,null);
            Check(s.Get(OfflineAssociation.Command,"").Contains(b),"old uninstaller cannot remove new handler");
            OfflineAssociation.Change(s,b,null);
            Check(s.Values.Count==0,"rollback or uninstall removes handler");
            s.Other=true;
            Check(!OfflineAssociation.Change(s,a,a) && s.Values.Count==0,"existing user or machine choice respected");
            s.Other=false;
            s.Set(".qjupdate","","Other");
            Check(!OfflineAssociation.Change(s,a,a) && s.Values.Count==1 && s.Get(".qjupdate","")=="Other","foreign type retained");
            s.Values.Clear();s.Fail=OfflineAssociation.Extension;
            Denied(()=>OfflineAssociation.Change(s,a,a),"partial registration must abort");
            Check(s.Values.Count==0,"partial type removed");
            s.Fail=null;
            Check(!OfflineAssociation.Change(s,a,@"C:\100%\QingJian\轻检.exe") && s.Values.Count==0,"reserved template");
            OfflineAssociation.Change(s,a,a);
            s.Set(".qjupdate","","Custom");s.Set(OfflineAssociation.Type,"custom","keep");
            OfflineAssociation.Change(s,a,null);
            Check(s.Values.Count==2 && s.Get(".qjupdate","")=="Custom" && s.Get(OfflineAssociation.Type,"custom")=="keep","preserve custom registrations");
            s.Values.Clear();
            OfflineAssociation.Change(s,a,a);
            s.Set(OfflineAssociation.Command,"","Custom");
            Check(!OfflineAssociation.Change(s,a,b) && s.Get(OfflineAssociation.Command,"")=="Custom","never replace changed handler");
            OfflineAssociation.Change(s,a,null);
            Check(s.Get(OfflineAssociation.Command,"")=="Custom","never remove changed handler");
        }
        [STAThread] static int Main()
        {
            try{
                Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
                Directory.CreateDirectory(Path.Combine(Root,"Desktop"));Directory.CreateDirectory(Path.Combine(Root,"Programs"));
                var p=Fixture();Check(!p.Installed && !p.Residual,"new");
                Draw(p,false,"setup-first");
                Directory.CreateDirectory(p.Folder); File.WriteAllText(p.Guide,"user");
                Denied(()=>Apply(p),"unknown file");Check(!File.Exists(p.App) && File.ReadAllText(p.Guide)=="user","no overwrite");File.Move(p.Guide,Path.Combine(Root,"guide.my"));
                Apply(p);p=Fixture();Check(p.Installed && !p.Residual,"installed");
                File.Move(Path.Combine(Root,"guide.my"),p.Guide+".my");
                Check(File.Exists(p.App) && File.Exists(p.Helper) && File.Exists(p.Guide) && p.Links.All(File.Exists),"files");
                Check(p.LinkAvailable(0) && p.LinkAvailable(1) && p.HasLink(0) && p.HasLink(1),"links");
                Draw(p,false,"setup-update");Draw(p,true,"setup-remove");
                Apply(p,false,false,true);p=Fixture();
                Check(!File.Exists(p.Links[0]) && File.Exists(p.Links[1]) && p.Installed,"update choices");
                File.WriteAllText(p.Links[0],"another shortcut");File.WriteAllText(p.Links[1],"edited shortcut");
                Check(!p.LinkAvailable(0) && !p.LinkAvailable(1),"edited shortcut");
                File.Move(p.App,p.App+".own");File.WriteAllText(p.App,"user");
                Denied(()=>Apply(p,true),"unrecognized app");Check(File.ReadAllText(p.App)=="user","unrecognized kept");
                File.Move(p.App,p.App+".user");File.Move(p.App+".own",p.App);
                File.Move(p.Record,p.Record+".save");File.WriteAllText(p.Record,"bad");
                Denied(()=>Fixture(),"tamper");File.Move(p.Record,p.Record+".tamper");File.Move(p.Record+".save",p.Record);
                p=Fixture();Apply(p,true);
                Check(!File.Exists(p.App) && !File.Exists(p.Guide) && !File.Exists(p.Helper) && !File.Exists(p.Record),"removed");
                Check(File.Exists(p.App+".user") && File.Exists(p.Guide+".my") && File.Exists(p.Record+".tamper"),"kept user data");
                Check(p.Links.All(File.Exists),"kept user shortcuts");
                ProgressCases();
                LocationCases();
                Associations();
                foreach(int minor in new[]{0,1,2,3})UpdateCases(minor);
                UpdateCases(0,3);
                if(Package.Version>new Version(3,1,0,0))UpdateCases(1,3);
                if(Package.Version>new Version(3,2,0,0))UpdateCases(2,3);
                if(Package.Version>new Version(3,3,0,0))UpdateCases(3,3);
                if(Package.Version>new Version(3,4,0,0))UpdateCases(4,3);
                if(Package.Version>new Version(3,4,1,0))UpdateCases(4,3,1);
                if(Package.Version>new Version(3,4,2,0))UpdateCases(4,3,2);
                if(Package.Version>new Version(3,4,3,0))UpdateCases(4,3,3);
                if(Package.Version>new Version(3,4,4,0))UpdateCases(4,3,4);
                Console.WriteLine("Setup synthetic tests passed, {0} checks. No registry or shell changes.",checks);
                return 0;
            }catch(Exception e){Console.WriteLine(e);return 1;}
        }
    }
}
