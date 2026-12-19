using System;
using System.IO;
using System.Linq;
using System.Threading;
using Sample=QingJian.EmptyKeyScanner.ProductKey;

namespace QingJian
{
    // Simulate the registry observations. Only the test directory and isolated records are real.
    internal static class EmptyKeyUsageTests
    {
        static int checks;
        static void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException(label);
            checks++;
        }
        static KeyUsageInventory Apps(params DesktopApp[] apps)
        {
            return new KeyUsageInventory(apps,new string[0],true);
        }
        static Finding Evaluate(EmptyKeyUsage usage,string path,long written)
        {
            var context=new ScanContext(new Options(),CancellationToken.None);
            var row=new Finding(Category.EmptyKey,"EchoPad",path,"模拟空项",null,DateTime.FromFileTime(written)){Recommended=true};
            context.Add(row);
            Check(!row.AutoPick && !row.Selected,"an empty item cannot nominate itself");
            usage.Assess(row);
            context.ApplyReviewedSelection();
            return row;
        }
        static void Run()
        {
            var home=Directory.CreateDirectory(Path.GetFullPath("key-use-"+Guid.NewGuid().ToString("N"))).FullName;
            SafeStore.TestRoot=Directory.CreateDirectory(Path.Combine(home,"data")).FullName;
            var app=new DesktopApp{Name="EchoPad",Publisher="Skypond",Location=Path.Combine(home,"EchoPad"),
                Key=@"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\EchoPad",Version="4"};
            Directory.CreateDirectory(app.Location);
            var at=DateTime.UtcNow.AddMinutes(-4);
            var old=new Sample{Written=at.AddDays(-2).ToFileTimeUtc(),InstallLocation=app.Location};
            var leaf=new Sample{Written=at.AddMinutes(1).ToFileTimeUtc(),Empty=true};
            Check(EmptyKeyUsage.Begin(app,Apps(app),leaf,at)==null,"previously empty is not evidence");
            Check(EmptyKeyUsage.Begin(app,Apps(),old,at)==null,"no registration");
            Check(EmptyKeyUsage.Begin(app,Apps(app,app),old,at)==null,"conflicting identity");
            var pending=EmptyKeyUsage.Begin(app,Apps(app),old,at);
            Check(pending!=null,"verified before uninstall");
            Check(EmptyKeyUsage.Match(pending,leaf,Apps(),DateTime.UtcNow)==null,"directory remains");
            Directory.Move(app.Location,Path.Combine(home,"removed"));
            Check(EmptyKeyUsage.Match(pending,leaf,Apps(app),DateTime.UtcNow)==null,"registration remains");
            Check(EmptyKeyUsage.Match(pending,old,Apps(),DateTime.UtcNow)==null,"still has values");
            Check(EmptyKeyUsage.Match(pending,new Sample{Empty=true,Written=old.Written},Apps(),DateTime.UtcNow)==null,"unrelated old item");
            var proof=EmptyKeyUsage.Match(pending,leaf,Apps(),DateTime.UtcNow);
            Check(proof!=null && proof.Path==@"HKCU\SOFTWARE\Skypond\EchoPad","precise transition");
            UninstallTrace.Remember(app);
            Check(!Evaluate(EmptyKeyUsage.Read(CancellationToken.None),proof.Path,leaf.Written).Selected,"handoff alone is insufficient");
            EmptyKeyReceipt.Remember(proof);
            var evidence=EmptyKeyReceipt.Load();
            Check(evidence.Count==1,"persist transition");
            var usage=new EmptyKeyUsage(Apps(),evidence);
            var auto=Evaluate(usage,proof.Path,leaf.Written);
            Check(auto.Selected && auto.AutoPick && auto.Badge=="卸载遗留" && auto.Risk=="高","default recommendation retains high risk");
            Check(usage.StillMatches(auto),"can recheck");
            Check(!Evaluate(usage,proof.Path,leaf.Written+1).Selected,"different last write");
            Check(!Evaluate(usage,proof.Path+"\\Extensions",leaf.Written).Selected,"unrelated child");
            Check(!Evaluate(usage,proof.Path.Replace("HKCU","HKLM"),leaf.Written).Selected,"machine scope");
            Check(!Evaluate(usage,@"HKCU\SOFTWARE\AppDataLow\Software\Microsoft\Example",leaf.Written).Selected,"compatibility area");
            foreach(var apps in new[]{Apps(app),new KeyUsageInventory(new DesktopApp[0],new[]{"EchoPad"},true),
                new KeyUsageInventory(new DesktopApp[0],new string[0],false)})
            {
                var changed=new EmptyKeyUsage(apps,evidence);
                Check(!changed.StillMatches(auto) && !Evaluate(changed,proof.Path,leaf.Written).Selected,"reappeared process, registration or partial inventory");
            }
            Directory.CreateDirectory(app.Location);
            Check(!usage.StillMatches(auto) && !Evaluate(usage,proof.Path,leaf.Written).Selected,"directory recreated after selection");
            UninstallTrace.Forget(app);
            Check(EmptyKeyReceipt.Load().Count==0,"forget also clears proof");
        }
        static int Main()
        {
            try{Run();Console.WriteLine("Empty key usage checks passed: "+checks);return 0;}
            catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
