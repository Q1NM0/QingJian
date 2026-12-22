using System;
using System.IO;
using System.Linq;
using System.Threading;
namespace QingJian
{
    internal static class RulePackTests
    {
        static int count;
        static void Test(bool ok,string label){if(!ok)throw new Exception(label);count++;}
        static void Reject(Action act){try{act();}catch(IOException){count++;return;}throw new Exception("unsafe rules accepted");}
        static int Main(string[] args)
        {
            try{
                var root=Directory.CreateDirectory(Path.GetFullPath("rules-"+Guid.NewGuid().ToString("N"))).FullName;
                SafeStore.TestRoot=Path.Combine(root,"prefs");
                var invalid="2|Todoist,Logseq|"+new string('A',512);
                Reject(()=>CachePolicy.Parse(invalid));
                Reject(()=>CachePolicy.Parse(invalid.Replace("Logseq","..")));
                Reject(()=>CachePolicy.FromHtml("empty"));
                Test(CachePolicy.Current().Revision==1,"built in version");
                var names=new[]{"Logseq","Todoist","VSCodium"};
                Test(CachePolicy.Installed("Logseq",names) && !CachePolicy.Installed("Log",names),"exact application identification");
                if(args.Length>0){
                    string html=args[0]=="--live"?CachePolicy.Fetch(CancellationToken.None).GetAwaiter().GetResult():File.ReadAllText(args[0]);
                    var pack=CachePolicy.FromHtml(html);
                    Test(pack.Revision>=2 && pack.Products.Contains("Logseq"),"valid pack");
                    Reject(()=>CachePolicy.FromHtml(html+html));Reject(()=>CachePolicy.Parse(pack.Text.Replace("Logseq","Unknown")));
                    pack.Install();
                    Test(CachePolicy.Current().Revision==pack.Revision,"verified durable rules");
                    Reject(()=>pack.Install());
                    string cache=Path.Combine(root,@"Logseq\GPUCache");
                    Directory.CreateDirectory(cache);
                    File.WriteAllBytes(Path.Combine(cache,"f_abcdef"),new byte[]{1,2});
                    File.WriteAllBytes(Path.Combine(cache,"passwords.db"),new byte[]{1,2});
                    var scan=new ScanContext(new Options{MinAgeDays=7},CancellationToken.None);
                    AppCacheScanner.ScanMatched(scan,null,root,DateTime.UtcNow.AddDays(20),pack,names);
                    Test(scan.Results.Count==1 && !scan.Results[0].Selected && scan.Results[0].Title=="f_abcdef","only cache format");
                    var absent=new ScanContext(new Options{MinAgeDays=7},CancellationToken.None);
                    AppCacheScanner.ScanMatched(absent,null,root,DateTime.UtcNow.AddDays(20),pack,new[]{"Other"});
                    Test(absent.Results.Count==0,"uninstalled candidate");
                    SafeStore.Write(CachePolicy.FileName,invalid);
                    Test(CachePolicy.Current().Revision==1,"ignore corrupt file");
                }
                Console.WriteLine("Rule pack checks passed "+count);return 0;
            }catch(Exception e){Console.WriteLine(e);return 1;}
        }
    }
}
