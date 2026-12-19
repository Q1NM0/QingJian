using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace QingJian
{
    internal static class PastInstallTests
    {
        const string Chrome=@"HKCU\SOFTWARE\Google\Chrome\Extensions";
        const string Editor=@"HKCU\SOFTWARE\Foxbridge\SkyEdit";
        const string Store=@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store";
        const string StateKey=@"SOFTWARE\Google\Update\ClientState\{8A69D345-D564-463C-AFF1-A69D9E530F96}";
        static readonly string Root=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        static readonly DateTime Now=new DateTime(2026,8,1,12,0,0,DateTimeKind.Utc);
        static readonly KeyUsageInventory Clear=new KeyUsageInventory(new DesktopApp[0],new string[0],true);
        sealed class History : HistoryProbe
        {
            internal HashSet<string> Paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase){
                Root+@"\Google\Chrome\Application\chrome.exe"};
            internal string Run=(Now.AddDays(-45).ToFileTimeUtc()/10).ToString();
            internal string Registration,Marker,Folder;
            internal bool Denied,Hosts;
            internal LeftoverScanner.State State=LeftoverScanner.State.Present;
            internal override string ReadString(bool machine,string key,string name)
            {
                return !machine && key==StateKey && name=="lastrun"?Run:null;
            }
            internal override bool Value(bool machine,string key,string name)
            {
                return (!machine && key==Store && Paths.Contains(name)) || (machine && name==Marker);
            }
            internal override bool Exists(bool machine,string key)
            {
                if(Denied)throw new IOException();
                if(!machine && key==@"SOFTWARE\Google\Chrome\NativeMessagingHosts")return Hosts;
                return machine && String.Equals(key,Registration,StringComparison.OrdinalIgnoreCase);
            }
            internal override LeftoverScanner.State DirectoryState(string path)
            {return path==Folder?State:LeftoverScanner.State.Missing;}
        }
        static int checks;
        static void Check(bool condition,string label)
        {
            if(!condition)throw new InvalidOperationException(label);
            checks++;
        }
        static Finding Scan(History history,string key=Chrome,KeyUsageInventory apps=null,DateTime? stamp=null)
        {
            var ctx=new ScanContext(new Options(),CancellationToken.None);
            var f=new Finding(Category.EmptyKey,Path.GetFileName(key),key,"sample",null,(stamp??Now.AddDays(-8)).ToLocalTime());
            ctx.Add(f);
            new EmptyKeyUsage(apps??Clear,new EmptyKeyReceipt[0],history,Now).Assess(f);
            ctx.ApplyReviewedSelection();
            return f;
        }
        static bool Recheck(Finding row,History history,KeyUsageInventory apps=null)
        {
            return new EmptyKeyUsage(apps??Clear,new EmptyKeyReceipt[0],history,Now).StillMatches(row);
        }
        static void ChromeCases(Finding row)
        {
            Check(row.Risk=="高" && row.HistoryEvidence!=null && Recheck(row,new History()),"explicit high risk with matching history");
            var usage=new EmptyKeyUsage(Clear,new EmptyKeyReceipt[0],new History(),Now,new DeletedKeyIndex(),
                new EmbeddedBrowser("检测到 NVIDIA App 的内置 Chromium，可能使用此项。"));
            var old=Scan(new History());
            usage.Assess(old);
            old.Selected=true;
            Check(!old.Selected && !old.Selectable && !old.AutoPick && old.ReviewNote.Contains("NVIDIA App") &&
                !usage.StillMatches(row),"embedded browser overrides historical recommendation, even after a week");
            var again=Scan(new History());
            var gone=new DeletedKeyIndex(Chrome,Now.AddDays(-40),false);
            var repeat=new EmptyKeyUsage(Clear,new EmptyKeyReceipt[0],new History(),Now,gone);
            repeat.Assess(again);
            again.Selected=true;
            Check(again.ProtectedKey && !again.Selected && again.Badge=="再次出现" && !repeat.StillMatches(row),
                "one documented deletion vetoes both manual and automatic repeats indefinitely");
            var refreshed=Scan(new History());
            new EmptyKeyUsage(Clear,new EmptyKeyReceipt[0],new History(),Now,new DeletedKeyIndex(Chrome,Now.AddDays(-4),true)).Assess(refreshed);
            Check(refreshed.Badge=="已还原" && !refreshed.Selected,"protect restored key");
            Check(!usage.AllowsRemoval(row),"previously recommended before component arrived");
            var manual=new Finding(Category.EmptyKey,"Extensions",Chrome,"",null,Now.ToLocalTime()){Selected=true};
            Check(!usage.AllowsRemoval(manual) && !repeat.AllowsRemoval(manual),"manual selection gets fresh protection check");
            Check(new EmptyKeyUsage(Clear,new EmptyKeyReceipt[0],new History(),Now).AllowsRemoval(manual),
                "unrelated manual review policy preserved");
            var hosts=new History{Hosts=true};
            Check(Scan(hosts).ReviewNote.Contains("通信配置") && !Recheck(row,hosts),"changed neighboring configuration, re-evaluate");
            Check(!Scan(hosts,@"HKCU\SOFTWARE\Google\Chrome\NativeMessagingHosts").AutoPick,"do not touch messaging registrations");
            var fresh=Scan(new History(),Chrome,null,Now.AddHours(-24).AddTicks(1));
            Check(!fresh.AutoPick && !fresh.Selected && fresh.Badge=="近期变动" && fresh.ReviewNote.Contains("重新扫描"),"fresh key");
            Check(Scan(new History(),Chrome,null,Now.AddHours(-24)).Selected,"quiet period inclusive");
            Check(!Scan(new History(),Chrome,null,Now.AddHours(2)).Selected,"future timestamp");
            foreach(string key in new[]{@"HKLM\SOFTWARE\Google\Chrome\Extensions",@"HKLM\SOFTWARE\WOW6432Node\Google\Chrome",
                @"HKCU\SOFTWARE\Google\Chrome",@"HKCU\SOFTWARE\Google\Chrome\NativeMessagingHosts",
                @"HKCU\SOFTWARE\Google\Chrome\Extensions\Other",@"HKCU\SOFTWARE\Other\Chrome\Extensions",
                @"HKCU\SOFTWARE\WOW6432Node\Google\Chrome\Extensions",@"HKCU\SOFTWARE\Microsoft\Chrome\Extensions"})
                Check(!Scan(new History(),key).Selected,"unrelated, shared or protected "+key);
            var absent=new History();absent.Paths.Clear();
            Check(!Scan(absent).Selected && !Recheck(row,absent),"history lost");
            var repeated=new History();
            repeated.Paths.Add(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)+@"\Google\Chrome\Application\chrome.exe");
            Check(!Scan(repeated).Selected,"multiple historical roots");
            foreach(string time in new[]{null,"","-1","0","9.99","9223372036854775807",
                (Now.AddHours(1).ToFileTimeUtc()/10).ToString(),(Now.AddDays(-6).ToFileTimeUtc()/10).ToString()})
            {
                var h=new History{Run=time};
                Check(!Scan(h).Selected && !Recheck(row,h),"invalid, recent or future run marker");
            }
            var changed=new History{Run=(Now.AddDays(-42).ToFileTimeUtc()/10).ToString()};
            Check(Scan(changed).Selected && !Recheck(row,changed),"new qualifying evidence cannot replace original");
            foreach(var app in new[]{
                new KeyUsageInventory(new DesktopApp[0],new string[0],false),
                new KeyUsageInventory(new DesktopApp[0],new[]{"GoogleChromePortable.exe"},true),
                new KeyUsageInventory(new DesktopApp[0],new[]{"chrome_proxy"},true),
                new KeyUsageInventory(new[]{new DesktopApp{Name="Google Chrome Canary"}},new string[0],true),
                new KeyUsageInventory(new[]{new DesktopApp{Location=@"D:\Tools\Chrome\Application"}},new string[0],true)})
                Check(!Scan(new History(),Chrome,app).Selected && !Recheck(row,new History(),app),"registration, partial inventory or process");
            foreach(string registration in new[]{@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe",
                @"SOFTWARE\Classes\ChromeHTML",@"SOFTWARE\Policies\Google\Chrome",@"SOFTWARE\Clients\StartMenuInternet\Google Chrome",
                @"SOFTWARE\Google\Update\Clients\{8A69D345-D564-463C-AFF1-A69D9E530F96}"})
            {
                var h=new History{Registration=registration};
                Check(!Scan(h).Selected && !Recheck(row,h),"active registry marker "+registration);
            }
            if(Environment.Is64BitOperatingSystem)
                Check(!Scan(new History{Registration=@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Google Chrome"}).Selected,"wow registration");
            foreach(var h in new[]{new History{Denied=true},new History{Marker="pv"},new History{Marker="Google Chrome"},
                new History{Folder=Root+@"\Google\Chrome SxS\Application"},
                new History{Folder=Root+@"\Google\Chrome\Application",State=LeftoverScanner.State.Unknown}})
                Check(!Scan(h).Selected && !Recheck(row,h),"directory, policy, or unreadable evidence");
            var cancelled=new ScanContext(new Options(),CancellationToken.None);
            cancelled.Results.Add(Scan(new History()));
            cancelled.Cancelled=true;cancelled.ApplyReviewedSelection();
            Check(!cancelled.Results[0].Selected && !cancelled.Results[0].AutoPick,"cancelled scan");
            var stale=Scan(new History());
            stale.Protect("需重扫","已变化");
            Check(!stale.Selected && !stale.AutoPick && stale.HistoryEvidence==null && !Recheck(stale,new History()),"stale evidence revoked");
            var reused=new ScanContext(new Options(),CancellationToken.None);
            reused.Add(row);
            Check(!row.Selected && !row.AutoPick && row.HistoryEvidence==null,"reading a result into a new scan drops history");
        }
        static int Main()
        {
            try{
                SafeStore.TestRoot=Directory.CreateDirectory(Path.GetFullPath("past-"+Guid.NewGuid().ToString("N"))).FullName;
                var f=Scan(new History());
                Check(f.Selected && f.AutoPick && f.KeyEvidence==null && f.Badge=="历史遗留","previously uninstalled, no tracking");
                var history=new History();
                history.Paths.Add(Root+@"\Foxbridge\SkyEdit\SkyEdit.exe");
                Check(!Scan(history,Editor).Selected,"application path alone");
                history.Paths.Add(Root+@"\Foxbridge\SkyEdit\unins000.exe");
                var editor=Scan(history,Editor);
                Check(editor.Selected && editor.ReviewNote.Contains("卸载程序"),"matching app and uninstaller under the same publisher/product directory");
                Check(Recheck(editor,history),"same history at confirmation");
                history.Registration=@"SOFTWARE\Foxbridge\SkyEdit";
                Check(!Scan(history,Editor).Selected && !Recheck(editor,history),"shared product settings");
                history.Registration=null;
                history.Folder=Root+@"\Foxbridge\SkyEdit";
                Check(!Scan(history,Editor).Selected && !Recheck(editor,history),"product reinstalled");
                history.Folder=null;
                history.Paths.Remove(Root+@"\Foxbridge\SkyEdit\unins000.exe");
                history.Paths.Add(Root+@"\Foxbridge\SkyEdit\uninstall.exe");
                Check(Scan(history,Editor).Selected && !Recheck(editor,history),"changed uninstaller marker");
                history.Paths.Add(Root+@"\Foxbridge\Settings\Settings.exe");
                history.Paths.Add(Root+@"\Foxbridge\Settings\uninstall.exe");
                Check(!Scan(history,@"HKCU\SOFTWARE\Foxbridge\Settings").Selected,"generic names rejected");
                history.Paths.Remove(Root+@"\Foxbridge\SkyEdit\uninstall.exe");
                history.Paths.Add(Root+@"\Other\SkyEdit\uninstall.exe");
                Check(!Scan(history,Editor).Selected,"mismatched publisher");
                ChromeCases(f);
                Console.WriteLine("Past install checks passed: "+checks);return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
