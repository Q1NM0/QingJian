using System;
using System.Linq;
using System.IO;
using System.Threading;
namespace QingJian
{
    internal static class AppLinksTests
    {
        static int checks;
        static void Check(bool ok,string msg){if(!ok)throw new Exception(msg);checks++;}
        sealed class Registry : HistoryProbe
        {
            internal override bool Exists(bool machine,string key)
            {
                if(machine && key==@"SOFTWARE\Google\Chrome")throw new IOException("blocked");
                return !machine && key==@"SOFTWARE\Google\Chrome\Extensions";
            }
        }
        static int Main()
        {
            string root=Directory.CreateDirectory(Path.GetFullPath("related-"+Guid.NewGuid().ToString("N"))).FullName;
            SafeStore.TestRoot=Directory.CreateDirectory(Path.Combine(root,"test")).FullName;
            try{
                var app=new DesktopApp{Name="Chrome"};
                var installed=new AppSnapshot();
                installed.Entries.Add(new DesktopApp{Name="Google Chrome"});
                string product=Directory.CreateDirectory(Path.Combine(root,@"Google\Chrome")).FullName;
                string links=Directory.CreateDirectory(Path.Combine(root,"menus")).FullName;
                File.WriteAllText(Path.Combine(links,"Google Chrome.lnk"),"never resolve the shortcut");
                File.WriteAllText(Path.Combine(links,"Google Chrome Beta.lnk"),"unrelated");
                var report=RemnantReport.Inspect(app,installed,new[]{root},new string[0],CancellationToken.None);
                Check(report.Status.Contains("仍在"),"alias still installed");
                Check(report.Items.Any(i=>i.PathName==product),"precise publisher and product");
                var tracker=new AppLinks(app,report,new[]{root},CancellationToken.None);
                tracker.Keys(new Registry());
                Check(report.Items.Any(x=>x.PathName==@"HKCU\SOFTWARE\Google\Chrome\Extensions" && x.ReadOnly),"old key");
                Check(report.Skipped==1,"inaccessible");
                tracker.Start("服务","ChromeDemo",@""""+product+@"\chrome.exe"" --example-token 123");
                tracker.Start("服务","ChromeDemo2",@""""+product+@"Compat\chrome.exe""");
                tracker.Start("计划任务","Updater",Path.Combine(product,"app.exe"));
                tracker.Start("计划任务","Chrome Beta","cmd.exe --Chrome");
                tracker.Start("计划任务","Chrome Cleaner","cmd.exe");
                tracker.Shortcuts(new[]{links});
                Check(report.Items.Count(x=>x.Match.Contains("服务"))==1,"service match at folder boundary");
                Check(report.Items.Count(x=>x.Match.Contains("任务"))==1,"only qualified task");
                Check(report.Items.Count(x=>x.Match.Contains("快捷方式"))==1,"no prefix matching");
                Check(!report.Items.Any(x=>x.ToString().Contains("example-token")),"no arguments");
                var common=new RemnantReport();
                var inherited=new AppLinks(new DesktopApp{Name="Editor",Location=root,Key="test"},common,new[]{root},CancellationToken.None);
                inherited.Start("服务","Other",Path.Combine(product,"chrome.exe"));
                Check(common.Items.Count==0,"shared installation root cannot imply ownership");
                foreach(var item in report.Items.Where(x=>x.ReadOnly))
                {
                    try{item.Protect();throw new Exception("editable cross-reference");}catch(IOException){}
                }
                Check(!SafeStore.IsProtected(Path.Combine(links,"Google Chrome.lnk")),"no protection list writes");
                bool stopped=false;
                try{new AppLinks(app,report,new[]{root},new CancellationToken(true)).Shortcuts(new[]{links});}
                catch(OperationCanceledException){stopped=true;}
                Check(stopped,"cancel");
                Console.WriteLine("App links tests passed: "+checks);return 0;
            }catch(Exception e){Console.WriteLine(e);return 1;}
        }
    }
}
