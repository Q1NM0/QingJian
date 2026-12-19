using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace QingJian
{
    internal static class ScanReviewTests
    {
        static int checks;
        static readonly string Root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"review-"+Guid.NewGuid().ToString("N"));
        static readonly string Local = Path.Combine(Root,"Local");
        static readonly string Windows = Path.Combine(Root,"Windows");
        static readonly DateTime Now = DateTime.UtcNow;
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern bool CreateHardLinkW(string link,string existing,IntPtr security);

        static void Check(bool success,string label)
        {
            if(!success)throw new InvalidOperationException(label);
            checks++;
        }

        static bool Eligible(Finding item,int days,out bool recommended)
        {
            return FileScanner.Recheck(item,days,out recommended,Local,Windows,Now);
        }

        static string Make(string name)
        {
            var file=Path.Combine(Local,"Temp",name);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file,"test");
            File.SetCreationTimeUtc(file,Now.AddDays(-12));
            File.SetLastWriteTimeUtc(file,Now.AddDays(-10));
            return file;
        }

        static void Run()
        {
            SafeStore.TestRoot=Directory.CreateDirectory(Path.Combine(Root,"data")).FullName;
            string good=Make("old.tmp"),changed=Make("changed.tmp"),busy=Make("busy.tmp");
            string kept=Make("keep.tmp"),linked=Make("linked.tmp"),manual=Make("trace.log");
            string renamed=Make("renamed.tmp"),newer=Make("newer.tmp"),important=Make("report.docx.tmp");
            var ctx=new ScanContext(new Options(),CancellationToken.None);
            FileScanner.ScanAt(ctx,Local,Windows,Now);
            var empty=new Finding(Category.EmptyKey,"fixture",@"HKCU\SOFTWARE\Fixture\Empty","fixture",null,Now);
            var leftover=new Finding(Category.Leftover,"fixture","invalid path","fixture",null,Now);
            var personal=new Finding(Category.Personal,"fixture",Path.Combine(Root,"photo.jpg"),"fixture",1,Now);
            ctx.Add(empty);ctx.Add(leftover);ctx.Add(personal);
            SafeStore.Write("exclude.txt",kept);
            RegistryIgnore.Save(new[]{empty.Path});
            bool hardLink=CreateHardLinkW(Path.Combine(Root,"second-link.tmp"),linked,IntPtr.Zero);
            File.AppendAllText(changed,"new");
            File.Move(renamed,renamed+".new");
            File.SetLastWriteTimeUtc(newer,Now.AddDays(-9));
            using(File.Open(busy,FileMode.Open,FileAccess.Read,FileShare.None))
                ScanReview.Verify(ctx,Eligible);
            var item=ctx.Results.Single(f=>f.Path==good);
            Check(item.AutoPick && !String.IsNullOrEmpty(item.ReviewNote),"eligible temporary file verified");
            Check(ctx.Results.Single(f=>f.Path==changed).InspectOnly,"changed file blocked");
            Check(ctx.Results.Single(f=>f.Path==busy).Badge=="占用中","excluded lock after initial scan");
            Check(ctx.Results.Single(f=>f.Path==kept).Badge=="已保护","protection added after scan honored");
            Check(ctx.Results.Single(f=>f.Path==important).Badge=="已保护","existing protection preserved");
            Check(ctx.Results.Single(f=>f.Path==renamed).InspectOnly,"disappeared file blocked");
            Check(ctx.Results.Single(f=>f.Path==newer).InspectOnly,"timestamp-only change blocked");
            if(hardLink)Check(ctx.Results.Single(f=>f.Path==linked).InspectOnly,"multiple hard links blocked");
            else Console.WriteLine("Fixture volume has no hard links.");
            var log=ctx.Results.Single(f=>f.Path==manual);
            Check(!log.Selected && log.Selectable && !log.AutoPick && log.ReviewNote!=null,"verification does not promote logs");
            Check(empty.Badge=="已忽略" && empty.InspectOnly,"new registry exclusion honored");
            Check(leftover.InspectOnly && leftover.Badge=="未通过","invalid uninstall record blocked");
            Check(personal.InspectOnly && personal.ReviewNote==null,"personal files skipped");
            Check(ctx.Results.All(f=>!f.Selected || f.AutoPick),"no blocked items selected");
            Check(File.ReadAllText(good)=="test" && File.ReadAllText(busy)=="test","read-only probes");

            var invalid=new ScanContext(new Options(),CancellationToken.None);
            FileScanner.ScanAt(invalid,Local,Windows,Now);
            SafeStore.Write("exclude.txt","invalid");
            ScanReview.Verify(invalid,Eligible);
            Check(invalid.Results.Count>0 && invalid.Results.All(f=>f.InspectOnly),"unreadable protection list blocks selection");

            var cancelled=new ScanContext(new Options(),new CancellationToken(true));
            cancelled.Results.Add(item);
            try{ScanReview.Verify(cancelled);throw new Exception("Cancellation lost");}
            catch(OperationCanceledException){checks++;}
        }
        static int Main()
        {
            try{Run();Console.WriteLine("Scan review passed: "+checks);return 0;}
            catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
