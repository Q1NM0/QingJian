using System;
using System.Threading;

namespace QingJian
{
    internal static class KeyUsageInventoryTests
    {
        const string Registration=@"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PixelBoard";
        const string Publisher="Example Labs", Name="Pixel Board", Location=@"C:\Apps\PixelBoard";
        const string Key=@"HKCU\SOFTWARE\Example Labs\Pixel Board";
        static int checks;
        static DesktopApp Sample()
        {
            return new DesktopApp{Key=Registration,Name=Name,Publisher=Publisher,Location=Location};
        }
        static KeyUsageInventory Inventory(params DesktopApp[] apps)
        {
            return new KeyUsageInventory(apps,new string[0],true);
        }
        static bool Unique(KeyUsageInventory inventory)
        {
            return inventory.IsUniqueInstalled(Registration,Publisher,Name,Location);
        }
        static bool Conflict(KeyUsageInventory inventory)
        {
            return inventory.HasConflict(Registration,Publisher,Name,Location);
        }
        static void Check(bool ok,string reason)
        {
            if(!ok)throw new Exception(reason);
            checks++;
        }
        static void Run()
        {
            var exact=Inventory(Sample());
            Check(Unique(exact) && Conflict(exact),"one verified registration is present, not uninstalled");
            Check(!Unique(Inventory()) && !Conflict(Inventory()),"no entry is not proof of prior installation");
            Check(!Unique(Inventory(Sample(),Sample())),"duplicate rejected");
            Check(exact.Association(Key).Length>0,"related software");
            Check(exact.Association(@"HKCU\SOFTWARE\Unrelated").Length==0,"unrelated");
            Check(exact.Association(@"HKCU\SOFTWARE\Example Labs").Contains("发布者"),"publisher hint");
            Check(exact.Association(@"HKCU\SOFTWARE\WOW6432Node\PixelBoard\Cache").Contains("同名"),"product hint in alternate view");
            var extensions=Inventory(new DesktopApp{Key=@"HKLM\Adobe",Name="Adobe Components",Publisher="Adobe",Location=@"C:\Apps\Adobe\Extensions"});
            Check(extensions.Association(@"HKCU\SOFTWARE\Google\Chrome\Extensions")=="","unrelated Adobe folder is not Chrome");
            var chrome=Inventory(new DesktopApp{Key=@"HKLM\{GUID}",Name="Google Chrome Beta",Publisher="Google LLC",Location=@"D:\Apps\Application"});
            Check(chrome.Association(@"HKCU\SOFTWARE\Google\Chrome\Extensions")!="","Chrome channel with MSI key and vendor suffix");
            Check(extensions.Association(@"HKCU\SOFTWARE\WOW6432Node\Google\Extensions")=="","ignore generic folder name");
            Check(exact.Association(@"HKCU\SOFTWARE\Other\Tool\PixelBoard")=="","only vendor and product segments");
            Check(exact.Association(@"HKCU\SOFTWARE\WOW6432Node\Other\Tool\PixelBoard")=="","limit alternate view as well");
            Check(exact.Association(null)=="" && exact.Association(@"HKCU\SOFTWARE\Microsoft\PixelBoard")=="","excluded scope");
            Check(exact.IsUniqueInstalled(Registration.ToLowerInvariant(),Publisher,Name,@"c:\apps\PixelBoard\"),"case insensitive install path");
            Check(!exact.IsUniqueInstalled(Registration,"Alias",Name,Location),"publisher mismatch");
            Check(!exact.IsUniqueInstalled(Registration,Publisher,"Alias",Location),"name mismatch");
            Check(!exact.IsUniqueInstalled(Registration,Publisher,Name,@"D:\Elsewhere"),"location mismatch");
            var absent=new KeyUsageInventory(new DesktopApp[0],new string[0],false);
            Check(!absent.Complete && Conflict(absent) && !Unique(absent),"incomplete inventory");
            Check(!new KeyUsageInventory(new[]{Sample()},null,true).Complete,"missing processes");
            Check(!new KeyUsageInventory(null,new string[0],true).Complete,"missing registrations");
            Check(Inventory().HasConflict(Registration,Publisher,Name,@"\\host\share"),"unknown install location");
            foreach(string process in new[]{"PixelBoard","pixelboard.EXE","Pixel Board.exe","PixelBoardHelper.exe"})
            {
                var active=new KeyUsageInventory(new DesktopApp[0],new[]{process},true);
                Check(Conflict(active),"running process veto "+process);
                if(process=="pixelboard.EXE")
                {
                    string hint=active.Association(Key);
                    Check(hint.Contains("进程") && !hint.Contains(process),"process hint without process details");
                }
            }
            foreach(var sibling in new[]{
                new DesktopApp{Key=Registration},
                new DesktopApp{Key=@"HKLM\OTHER\PixelBoard"},
                new DesktopApp{Name="Pixel Board",Publisher="Other"},
                new DesktopApp{Name="Pixel Board (x64)",Publisher="Example Labs"},
                new DesktopApp{Location=@"C:\Apps\PixelBoard\"},
                new DesktopApp{Location=@"C:\Apps\PixelBoard\Addons"},
                new DesktopApp{Location=@"C:\Apps"}})
            {
                Check(Conflict(Inventory(sibling)),"post-uninstall conflict "+sibling.Key+sibling.Location+sibling.Name);
                Check(!Unique(Inventory(Sample(),sibling)),"pre-uninstall conflict");
            }
            var other=new DesktopApp{Key=@"HKLM\Example",Publisher=Publisher,Name="Photo Tool",Location=@"C:\Apps\PixelBoardOther"};
            Check(!Conflict(Inventory(other)) && Unique(Inventory(Sample(),other)),"sibling path and shared publisher alone do not prove ownership");
            var mutable=Sample();
            var frozen=Inventory(mutable);
            mutable.Name="Other";
            Check(Unique(frozen),"snapshot isolation");
            bool stopped=false;
            try{KeyUsageInventory.Read(new CancellationToken(true));}catch(OperationCanceledException){stopped=true;}
            Check(stopped,"cancellation before enumeration");
        }
        static int Main()
        {
            try{Run();Console.WriteLine("Key usage inventory passed: "+checks);return 0;}
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}
