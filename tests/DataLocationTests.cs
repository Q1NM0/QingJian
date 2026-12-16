using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

namespace QingJian
{
    internal static class DataLocationTests
    {
        static int count;
        static void Check(bool ok,string label){if(!ok)throw new Exception(label);count++;}
        static void Block(Action action,string label)
        {
            try{action();}catch(IOException){count++;return;}
            throw new Exception("Expected refusal: "+label);
        }
        static int Main(string[] args)
        {
            try
            {
                if(args.Length==2 && args[0]=="--shared")
                {
                    Guid marker;
                    if(!Guid.TryParseExact(args[1],"N",out marker))return 2;
                    SafeStore.TestRoot=Path.GetFullPath("data-tests-"+args[1]+@"\legacy");
                    DataLocation.Initialize();
                    Check(SafeStore.Read("appearance.txt")=="dark","parallel read");
                    Block(()=>DataLocation.Change(Path.Combine(Path.GetDirectoryName(SafeStore.TestRoot),"unused")),"reject parallel migration");
                    return 0;
                }
                string id=Guid.NewGuid().ToString("N");
                var dir=Directory.CreateDirectory(Path.GetFullPath("data-tests-"+id)).FullName;
                var old=Path.Combine(dir,"legacy");var dest=Path.Combine(dir,"数据");var next=Path.Combine(dir,"next");
                SafeStore.TestRoot=old;
                DataLocation.Initialize();
                Check(SafeStore.Data==old && !Directory.Exists(old),"old empty account");
                SafeStore.Write("appearance.txt","dark");SafeStore.History("fixture","test");
                using(var process=Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,"--shared "+id)
                {UseShellExecute=false,WindowStyle=ProcessWindowStyle.Hidden,CreateNoWindow=true}))
                    Check(process.WaitForExit(15000) && process.ExitCode==0,"parallel startup allowed, migration blocked");
                string item=Path.Combine(dir,"demo.txt"),protectedName=Path.Combine(dir,"protected.txt");
                SafeStore.SaveExclusions(new[]{protectedName});
                string backups=RegistryGuard.OpenBackups();
                File.WriteAllText(Path.Combine(backups,"test.reg"),"test");
                UpgradeInfo.WriteHistory(UpgradeInfo.HistoryPath,"history fixture");
                Directory.CreateDirectory(Path.Combine(old,"Updates"));
                File.WriteAllText(Path.Combine(old,"Updates","transient"),"not copied");
                File.WriteAllText(item,"demo");
                SafeStore.Put(item,4,File.GetLastWriteTimeUtc(item),"fixture");
                int errors;
                var entry=SafeStore.List(out errors).Single();
                Check(errors==0 && entry.Folder==Path.Combine(old,"Vault"),"old vault");
                Block(()=>DataLocation.Change(Path.GetPathRoot(dest)),"drive root");
                Block(()=>DataLocation.Change(Path.Combine(old,"inside")),"inside source");
                Block(()=>DataLocation.Change(dir),"above source");
                Block(()=>DataLocation.Change(@"\\invalid-host\path\test"),"network");
                Block(()=>DataLocation.Change(Path.Combine(dir,"AUX")),"device path");
                Block(()=>DataLocation.Change(dest+new string('a',151)),"too long");
                string occupied=Directory.CreateDirectory(Path.Combine(dir,"occupied")).FullName;
                var existing=Path.Combine(occupied,"original.txt"); File.WriteAllText(existing,"keep");
                Block(()=>DataLocation.Change(occupied),"do not merge user files");
                Check(File.ReadAllText(existing)=="keep" && SafeStore.Data==old,"unchanged source and target");
                var scope=(string)typeof(DataLocation).GetProperty("Scope",BindingFlags.NonPublic|BindingFlags.Static).GetValue(null,null);
                using(var lease=EventWaitHandle.OpenExisting(scope+".Session"))
                    Block(()=>DataLocation.Change(dest),"another instance is active");
                Check(!Directory.Exists(dest),"blocked before writing");
                using(File.Open(Path.Combine(old,"appearance.txt"),FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                    Block(()=>DataLocation.Change(Path.Combine(dir,"in-use")),"in-use file");
                Check(SafeStore.Data==old && DataLocation.ConfiguredDirectory==old && !Directory.Exists(Path.Combine(dir,"in-use")),"failed copy keeps original");
                DataLocation.Change(dest);
                Check(SafeStore.Data==dest && DataLocation.ConfiguredDirectory==dest,"changed live");
                Check(Directory.GetAccessControl(dest).AreAccessRulesProtected &&
                    Directory.GetAccessControl(dest).GetOwner(typeof(SecurityIdentifier)).Equals(WindowsIdentity.GetCurrent().User),"private directory");
                Check(SafeStore.Read("appearance.txt")=="dark" && SafeStore.Read("operations.tsv").Contains("fixture"),"history and settings");
                Check(SafeStore.IsProtected(old) && SafeStore.IsProtected(dest) && SafeStore.IsProtected(protectedName),"data protection");
                Check(File.ReadAllText(Path.Combine(RegistryGuard.Backups,"test.reg"))=="test" && RegistryGuard.Backups==Path.Combine(dest,"Backups"),"registry backup");
                Check(UpgradeInfo.HistoryPath==Path.Combine(dest,"DriverHistory") &&
                    UpgradeInfo.ReadHistory(UpgradeInfo.HistoryPath).Contains("history fixture"),"driver history");
                Check(!Directory.Exists(Path.Combine(dest,"Vault")) && !Directory.Exists(Path.Combine(dest,"Updates")),"vault and updater excluded");
                Check(SafeStore.List(out errors).Single().Payload==entry.Payload && errors==0,"vault retained");
                SafeStore.Finish(entry,false);Check(File.ReadAllText(item)=="demo","restore in original volume");
                SafeStore.Write("appearance.txt","light");
                Check(File.ReadAllText(Path.Combine(old,"appearance.txt"))=="dark","backup unchanged");
                DataLocation.Initialize();Check(SafeStore.Data==dest && SafeStore.Read("appearance.txt")=="light","reinitialize");
                Block(DataLocation.ResetToDefault,"nonempty original");
                DataLocation.Change(next);
                Check(SafeStore.Data==next && SafeStore.IsProtected(dest) && SafeStore.Read("appearance.txt")=="light","second switch");
                SafeStore.Write("appearance.txt","alternate");
                Block(()=>DataLocation.UseExisting(occupied),"unowned directory");
                Block(()=>DataLocation.UseExisting(old),"default requires explicit fallback");
                using(File.Open(Path.Combine(dest,"appearance.txt"),FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                    Block(()=>DataLocation.UseExisting(dest),"locked old file");
                Check(SafeStore.Data==next,"failed reopen keeps active");
                DataLocation.UseExisting(dest);
                Check(SafeStore.Data==dest && SafeStore.Read("appearance.txt")=="light" && SafeStore.IsProtected(next),"resume prior data");
                DataLocation.UseExisting(next);
                Check(SafeStore.Read("appearance.txt")=="alternate","no merge or overwrite");
                Directory.Move(next,next+".moved");
                Block(()=>SafeStore.Write("appearance.txt","missing"),"do not create an unowned replacement");
                Block(()=>RegistryGuard.OpenBackups(),"missing backup directory");
                Block(()=>UpgradeInfo.WriteHistory(UpgradeInfo.HistoryPath,"missing"),"missing history directory");
                Block(DataLocation.Initialize,"missing data folder");
                Check(!Directory.Exists(next) && DataLocation.ConfiguredDirectory==next,"no silent recreation");
                Directory.Move(next+".moved",next);
                File.WriteAllText(Path.Combine(next,".qingjian-data"),"invalid");
                Block(DataLocation.Initialize,"bad receipt");
                DataLocation.RecoverDefault();
                Check(SafeStore.Data==old && SafeStore.Read("appearance.txt")=="dark","explicit fallback");
                Block(()=>DataLocation.UseExisting(next),"invalid receipt");
                SafeStore.TestRoot=Path.Combine(dir,"clean-current-user");
                DataLocation.Initialize();DataLocation.Change(Path.Combine(dir,"fresh"));
                Check(SafeStore.Exclusions.Length==0,"fresh account");
                DataLocation.ResetToDefault();
                Check(SafeStore.Data==SafeStore.TestRoot,"return to empty default");
                Console.WriteLine("Data location: "+count+" checks passed in isolated directories; no registry writes.");
                return 0;
            }
            catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
