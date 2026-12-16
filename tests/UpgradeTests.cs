using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace QingJian
{
    // Synthetic metadata and test-owned, inert files only. No launcher, uninstall,
    // Windows settings, WMI query, registry change or PnPUtil command is executed.
    internal static class UpgradeTests
    {
        static int checks;
        static void Check(bool test,string id)
        {
            checks++;
            if(!test)throw new InvalidOperationException(id);
        }
        static void Block(Action call,string id)
        {
            try{call();}
            catch(IOException){checks++;return;}
            throw new InvalidOperationException("Unexpectedly accepted: "+id);
        }
        static void FileRules(string root)
        {
            foreach(string bad in new[]{"",@"\\server\share\file.inf",@"C:\..\bad.inf",@"C:\dir\con.inf",@"C:\dir\file.inf:ex",
                @"C:\folder.\a.inf",@"C:\bad\file*.inf","C:\\path\\file\".inf",@"C:\folder\..\file.inf","C:\\root\\test\u202E.inf"})
                Check(!UpgradeBackup.LocalSyntax(bad),"malformed path");
            Check(UpgradeBackup.Arguments(true,@"D:\示例 备份")=="/export-driver * \"D:\\示例 备份\"","export arguments");
            string user=UpgradeBackup.Arguments(false,@"D:\My Folder\pkg.inf");
            Check(user=="/add-driver \"D:\\My Folder\\pkg.inf\" /install"&&!user.Contains("force")&&!user.Contains("reboot"),"recover one INF");
            Block(()=>UpgradeBackup.Arguments(false,@"D:\docs\demo.exe"),"non-INF argument");
            Block(()=>UpgradeBackup.Index(root),"empty backup");
            var pkg=Directory.CreateDirectory(Path.Combine(root,"示例 package")).FullName;
            var inf=Path.Combine(pkg,"sample.inf");
            var desc="[Version]\r\nClass=Net\r\nProvider=Example\r\nDriverVer=03/11/2023,1.0.0.0\r\n";
            File.WriteAllText(inf,desc,Encoding.ASCII);
            var sub=Directory.CreateDirectory(Path.Combine(pkg,"data")).FullName;
            string companion=Path.Combine(sub,"example.dat");
            File.WriteAllText(companion,"Original");
            Check(UpgradeBackup.Index(root)==1,"one indexed package");
            var index=Path.Combine(root,UpgradeBackup.IndexFile);
            var selected=UpgradeBackup.Read(index).Single();
            Check(selected.Inf==inf && selected.Hash.Length==64,"round trip");
            using(var lease=UpgradeBackup.Verify(selected))
            {
                lease.Recheck(selected);
                Check(lease.Files.Count==2 && UpgradeBackup.Details(selected).Contains("1.0.0.0"),"locked all package files");
                Block(()=>File.WriteAllText(companion,"Overwritten"),"companion locked during review");
            }
            File.WriteAllText(companion,"Tampered");
            Block(()=>UpgradeBackup.Verify(selected),"companion changed");
            File.WriteAllText(companion,"Original");
            File.WriteAllText(inf,desc.Replace("=Net","=Firmware"));
            Block(()=>UpgradeBackup.Details(selected),"firmware");
            Block(()=>UpgradeBackup.Verify(selected),"INF changed");
            File.WriteAllText(inf,desc);
            using(var lease=UpgradeBackup.Verify(selected))
            {
                File.WriteAllText(Path.Combine(sub,"added.dat"),"extra");
                Block(()=>lease.Recheck(selected),"new file after review");
            }
            Block(()=>UpgradeBackup.Verify(selected),"new file in package");
            string[] lines=File.ReadAllLines(index);
            File.WriteAllLines(index,new[]{lines[0],selected.Hash+"\t..\\fake.inf"});
            Block(()=>UpgradeBackup.Read(index),"escape");
            File.WriteAllLines(index,new[]{lines[0],lines[1],lines[1]});
            Block(()=>UpgradeBackup.Read(index),"duplicate index");
            File.WriteAllLines(index,new[]{lines[0],selected.Hash+"\tpackage\\program.exe"});
            Block(()=>UpgradeBackup.Read(index),"bad extension");
        }
        static void Info(string root)
        {
            var folder=Path.Combine(root,"action");
            UpgradeInfo.WriteHistory(folder,"Test v1.0 → v2.0");
            UpgradeInfo.WriteHistory(folder,"Test failure");
            var history=UpgradeInfo.ReadHistory(folder);
            Check(history.Contains("v2.0") && history.Contains("Test failure"),"history persisted");
            foreach(var source in UpgradeInfo.Sources)Check(new Uri(source.Url).Scheme==Uri.UriSchemeHttps,"fixed HTTPS URL");
            Check(UpgradeInfo.Sources.Any(s=>s.Name=="AMD" && s.Match("Radeon")),"vendor");
            Check(UpgradeInfo.Category(new DeviceDriver{ClassName="DISPLAY"})=="显卡","display");
            Check(UpgradeInfo.Category(new DeviceDriver{ClassName="Net"}).Contains("网络"),"network");
            Check(UpgradeInfo.Category(new DeviceDriver{ClassName="Media"}).Contains("音频"),"audio");
            Check(UpgradeInfo.Category(new DeviceDriver{ClassName="system"}).Contains("主板"),"board");
            Check(UpgradeInfo.Advice(22).Contains("已禁用") && UpgradeInfo.Advice(28).Contains("缺少"),"advisory");
        }
        static void Apps()
        {
            var values=new Dictionary<string,object>{{"DisplayName","示例应用"},{"Publisher","Example"},{"EstimatedSize",321},
                {"InstallLocation","\"D:\\Example\\App\\\""}};
            Func<string,object> read=delegate(string field)
            {
                Check(field!="UninstallString" && field!="DisplayIcon","does not read commands");
                return values.ContainsKey(field)?values[field]:null;
            };
            var app=AppSnapshot.Read("key","test",read);
            Check(app.Location==@"D:\Example\App" && app.Size==321*1024 && app.Matches("exa"),"desktop registration");
            values["InstallLocation"]=@"\\network\drive\directory";
            Check(AppSnapshot.Read("key","test",read).Location=="","skip network");
            values["SystemComponent"]=1;
            Check(AppSnapshot.Read("key","test",read)==null,"hidden system component");
            values.Remove("SystemComponent");values["DisplayName"]="bad\ntext";
            Check(AppSnapshot.Read("key","test",read)==null,"unsafe name");
            var snapshot=new AppSnapshot();
            Check(snapshot.Registration(app).Contains("未再找到"),"no original record");
            snapshot.Skipped++;
            Check(snapshot.Registration(app).Contains("无法确认"),"unknown");
            snapshot.Entries.Add(app);
            Check(snapshot.Registration(app).Contains("原登记仍在"),"original");
            Check(AppSnapshot.Related(app,new Finding(Category.Leftover,"Demo","key","",null,null)),"uninstall record");
            var related=new Finding(Category.Leftover,"Demo",@"HKLM\SOFTWARE\Test\App Paths\sample.exe",
                @"程序路径指向已缺失的文件 D:\Example\App\sample.exe",null,null);
            Check(AppSnapshot.Related(app,related),"app paths");
            app.Location=@"D:\Example\Ap";
            Check(!AppSnapshot.Related(app,related),"different app with same prefix");
        }
        public static void Main()
        {
            string root=Directory.CreateDirectory("upgrade-test-"+Guid.NewGuid().ToString("N").Substring(0,10)).FullName;
            FileRules(root);Info(root);Apps();
            Console.WriteLine("UpgradeTests passed {0} checks. Synthetic files only. No driver or uninstall actions.",checks);
        }
    }
}
