using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace QingJian
{
    internal static class EmbeddedBrowserTests
    {
        const string Folder=@"C:\Program Files";
        const string Nvidia=Folder+@"\NVIDIA Corporation\NVIDIA App\CEF";
        const string Key=@"HKCU\SOFTWARE\Google\Chrome\Extensions";
        const string Beacon="128.0.1234.138";
        static int checks;
        static void Check(bool pass,string reason)
        {
            if(!pass)throw new Exception(reason);
            checks++;
        }
        static string Metadata(string path)
        {
            if(path==Nvidia+@"\libcef.dll")return "128.4.13+gbb+chromium-128.0.1234.138.nv34.36";
            if(path==Nvidia+@"\chrome_elf.dll")return Beacon;
            if(path==Nvidia+@"\NVIDIA App.exe")return "11.0.0.0";
            return null;
        }
        static void Run()
        {
            var result=EmbeddedBrowser.Read(new DesktopApp[0],CancellationToken.None,
                Beacon,new[]{Folder},Metadata);
            string reason=result.Explain(Key);
            Check(reason.Contains("NVIDIA App") && reason.Contains("Chromium") && reason.Contains(Beacon),
                "the shipped CEF engine matches the current user Chromium beacon");
            foreach(string hive in new[]{"HKCU","HKLM"})
            foreach(string node in new[]{"",@"WOW6432Node\",@"WOWAA32Node\"})
            foreach(string suffix in new[]{"",@"\Extensions"})
            {
                string key=hive+@"\SOFTWARE\"+node+@"Google\Chrome"+suffix;
                Check(result.Explain(key)==reason && result.Explain(key.ToLowerInvariant())==reason,
                    "only the exact root and extension container in either view");
            }
            foreach(string key in new[]{null,"",@"HKCU\SOFTWARE\Google\Extensions",@"HKLM\SOFTWARE\Microsoft\Edge\Extensions",
                @"HKCU\SOFTWARE\Google\Chrome\NativeMessagingHosts",Key+@"\sub",Key+"2",
                @"HKCU\SOFTWARE\WOW6432Node\Google",@"HKLM\SOFTWARE\Adobe\Chrome\Extensions",
                @"HKU\SOFTWARE\Google\Chrome",@"HKCU\SOFTWARE\Policies\Google\Chrome\Extensions",
                @"HKCU\SOFTWARE\Google\Chromecast",Key+@"\",Key+" "})
                Check(result.Explain(key)=="","no generic, neighboring or invalid keys");

            var app=new DesktopApp{Name="Sample Companion",Location=@"D:\Apps\Sample Companion"};
            var alternate=EmbeddedBrowser.Read(new[]{app},CancellationToken.None,Beacon,new string[0],
                path=>Metadata(path.Replace(app.Location+@"\CEF",Nvidia)));
            Check(alternate.Explain(Key).Contains(Beacon) && !alternate.Explain(Key).Contains("NVIDIA"),
                "a version-matched CEF pair in another install directory does not imply NVIDIA");
            foreach(string observed in new[]{null,"","128.0.1234.13","128.0.1234.1380","invalid"})
            {
                var missing=EmbeddedBrowser.Read(new DesktopApp[0],CancellationToken.None,observed,new[]{Folder},Metadata);
                Check(missing.Explain(Key).Length>0 && !missing.Explain(Key).Contains("一致"),"version conflict does not prove active ownership");
            }
            foreach(string evidence in new[]{null,"127.0.123.45","128.0.1234.138.bad","not a version"})
            {
                var changed=EmbeddedBrowser.Read(new DesktopApp[0],CancellationToken.None,Beacon,new[]{Folder},
                    p=>p==Nvidia+@"\chrome_elf.dll"?evidence:Metadata(p));
                Check(!changed.Explain(Key).Contains("一致") && changed.Explain(Key)!="","missing or incompatible bootstrap");
            }
            var absent=EmbeddedBrowser.Read(new DesktopApp[0],CancellationToken.None,null,new[]{Folder},p=>null);
            Check(absent.Explain(Key)=="","no evidence");
            var onlyHistory=EmbeddedBrowser.Read(new DesktopApp[0],CancellationToken.None,Beacon,new[]{Folder},p=>null);
            Check(!onlyHistory.Explain(Key).Contains("NVIDIA") && onlyHistory.Explain(Key)!="","beacon alone cannot name the host");
            var blocked=EmbeddedBrowser.Read(new[]{app},CancellationToken.None,null,new string[0],p=>{throw new UnauthorizedAccessException();});
            Check(blocked.Explain(Key).Contains("核实") && blocked.Explain(Key+"2")=="","denied version remains unknown");
            int files=0;
            var unsafePaths=new List<DesktopApp>();
            foreach(string path in new[]{@"\\remote\share\test",@"C:\Bad\..\test",@"C:\",@"%ProgramFiles%\sample",@"file:foo",@"D:\test:stream"})
                unsafePaths.Add(new DesktopApp{Location=path});
            EmbeddedBrowser.Read(unsafePaths,CancellationToken.None,null,new string[0],p=>{files++;return null;});
            Check(files==0,"no probing outside ordinary local paths");
            var apps=new List<DesktopApp>();
            for(int i=0;i<2000;i++)apps.Add(new DesktopApp{Location=@"D:\apps\app"+i});
            var limited=EmbeddedBrowser.Read(apps,CancellationToken.None,null,new string[0],p=>{files++;return null;});
            Check(limited.Explain(Key)!="" && files<=512*3,"bounded search must not clear uncertainty");
            using(var stop=new CancellationTokenSource())
            {
                bool cancelled=false;
                stop.Cancel();
                try{EmbeddedBrowser.Read(apps,stop.Token);}
                catch(OperationCanceledException){cancelled=true;}
                Check(cancelled,"honor cancellation");
            }
        }
        static int Main()
        {
            try{Run();Console.WriteLine("Embedded browser checks passed: "+checks);return 0;}
            catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
