using System;
using System.IO;
using System.Net;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace QingJian
{
    internal static class DistributionTests
    {
        static int count;
        static readonly CancellationToken token=CancellationToken.None;
        static readonly CancellationToken canceled=new CancellationToken(true);
        static readonly Uri site=new Uri("https://example.test/v/signed.txt");
        static void Expect(bool ok,string name)
        {
            if(!ok)throw new Exception(name);
            count++;
        }
        static void Reject(Action tryIt,string name)
        {
            try{tryIt();}
            catch(Exception){count++;return;}
            throw new Exception(name);
        }
        static IEnumerable<T> Find<T>(DependencyObject obj) where T:DependencyObject
        {
            if(obj is T)yield return (T)obj;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(obj);i++)
                foreach(var child in Find<T>(VisualTreeHelper.GetChild(obj,i)))yield return child;
        }
        static void Dialog(Desktop d,Action action,string title,string button)
        {
            bool ok=false;
            d.win.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(delegate{
                Window w=d.win.OwnedWindows.Cast<Window>().Single();
                try{ok=w.Title.EndsWith(title) && Find<Button>(w).Any(b=>button.Equals(b.Content) && b.IsEnabled);}
                finally{w.DialogResult=false;}
            }));
            action();
            Expect(ok,title);
        }
        static void Ui(string path,ReleaseFeed release)
        {
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            int network=0;
            var d=new Desktop();
            d.CheckChannel=delegate{network++;throw new Exception("unexpected network");};
            d.win.ShowInTaskbar=false;d.win.Opacity=0;
            d.win.WindowStartupLocation=WindowStartupLocation.Manual;d.win.Left=-16000;d.win.Top=-16000;
            bool imported=false;
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(35)};
            if(release!=null)
            {
                d.EnableOfflineImport(path);
                timer.Tick+=delegate{
                    var w=d.win.OwnedWindows.Cast<Window>().FirstOrDefault(v=>v.Title.EndsWith("离线更新"));
                    if(w==null)return;
                    timer.Stop();
                    try
                    {
                        var buttons=Find<Button>(w).ToList();
                        imported=buttons.Any(b=>"一键更新".Equals(b.Content) && b.IsEnabled==release.CanUpgrade) &&
                            buttons.Any(b=>"提取原版安装包给朋友".Equals(b.Content) && b.IsEnabled)==(release.Version>=ReleaseFeed.Current);
                    }
                    finally{w.DialogResult=false;}
                };
                timer.Start();
            }
            d.win.Show();d.win.UpdateLayout();
            d.win.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate{}));
            timer.Stop();
            Expect(release==null || imported,"command import");
            Dialog(d,d.UpdateToolsPage,"更新管理","保存备用地址");
            Dialog(d,d.ShareSetupPage,"生成分享安装包","从离线包提取");
            Dialog(d,d.ReleaseHistoryPage,"更新日志与版本历史","历史文件与恢复");
            Dialog(d,d.UpdateDiagnosticsPage,"更新站连接诊断","开始检查");
            Expect(network==0,"pages started network without action");
            d.win.Close();
            app.Shutdown();
        }
        static void Signed(ReleaseFeed release,string root)
        {
            var exe=release.Fetch(true,token).GetAwaiter().GetResult();
            var zip=release.Fetch(false,token).GetAwaiter().GetResult();
            int downloads=0;
            Func<Uri,CancellationToken,Task<string>> read=(address,t)=>{
                Expect(address==site,"site");return Task.FromResult(release.SignatureText);
            };
            Func<Uri,CancellationToken,Task<byte[]>> fetch=(address,t)=>{
                Expect(address==new Uri(site,"QingJianSetup.exe") || address==new Uri(site,"QingJian.zip"),"package source");
                downloads++;
                return Task.FromResult(address.AbsolutePath.EndsWith(".exe")?exe:zip);
            };
            Expect(UpdateConnection.Probe(site,false,token,read,fetch).Result.Contains("已验证") && downloads==0,"metadata");
            Expect(UpdateConnection.Probe(site,true,token,read,fetch).Result.Contains("均通过") && downloads==2,"packages");
            Expect(UpdateConnection.Probe(site,true,token,read,(u,t)=>Task.FromResult(new byte[1])).Result.Contains("QingJianSetup.exe 检查失败"),"altered exe");
            Reject(()=>SharedSetup.Acquire(release,null,canceled),"canceled acquisition");
            if(release.Version<ReleaseFeed.Current)
            {
                Reject(()=>SharedSetup.Acquire(release,null,token),"downgrade");
                return;
            }
            var sample=SharedSetup.Acquire(release,null,token);
            string output=Path.Combine(root,"朋友的 安装包.exe");
            Reject(()=>sample.Save(output,canceled),"cancel");
            Reject(()=>sample.Save(output+".txt",token),"wrong extension");
            Expect(!File.Exists(output),"premature output");
            sample.Save(output,token);
            Reject(()=>sample.Save(output,token),"overwrite");
            Expect(exe.SequenceEqual(File.ReadAllBytes(output)),"byte preservation");
            var updates=Path.Combine(root,"Updates");
            if(release.Version==ReleaseFeed.Current)
            {
                Expect(SharedSetup.Cached(updates,output,token)!=null,"signed receipt");
                string dir=Directory.CreateDirectory(Path.Combine(updates,Guid.NewGuid().ToString("N"))).FullName;
                File.WriteAllText(Path.Combine(dir,"signed.txt"),release.SignatureText);
                string copy=Path.Combine(dir,"QingJianSetup.exe");
                File.WriteAllBytes(copy,exe);
                Expect(SharedSetup.Cached(updates,null,token)!=null,"cache");
                File.AppendAllText(copy,"x");
                Expect(SharedSetup.Cached(updates,copy,token)==null,"modified local files");
            }
            var altered=ReleaseFeed.Parse(new Uri(ReleaseFeed.DefaultUrl),release.SignatureText);
            altered.Setup=new string('X',64);
            Reject(()=>SharedSetup.Validate(altered),"altered manifest");
        }
        [STAThread]
        static int Main(string[] args)
        {
            string root=Directory.CreateDirectory(Path.GetFullPath("dist-"+Guid.NewGuid().ToString("N").Substring(0,8))).FullName;
            SafeStore.TestRoot=root;
            UpdateConnection.CheckStatus(200);
            foreach(int code in new[]{204,302,403,404,407,429,500})Reject(()=>UpdateConnection.CheckStatus(code),"HTTP "+code);
            Expect(UpdateConnection.Reason(new WebException("",WebExceptionStatus.NameResolutionFailure)).Contains("DNS"),"dns");
            Expect(UpdateConnection.Reason(new WebException("",WebExceptionStatus.TrustFailure)).Contains("HTTPS"),"tls");
            Expect(UpdateConnection.Reason(new TaskCanceledException()).Contains("超时"),"timeout");
            Expect(UpdateConnection.Reason(new UnauthorizedAccessException()).Contains("权限"),"permissions");
            int calls=0;
            Func<Uri,CancellationToken,Task<byte[]>> unexpected=(u,t)=>{calls++;return Task.FromResult(new byte[0]);};
            Expect(UpdateConnection.Probe(site,true,token,(u,t)=>Task.FromResult("1.0"),unexpected).Result.Contains("signed.txt 检查失败") && calls==0,"unsigned probe");
            Reject(()=>UpdateConnection.Probe(site,true,canceled,null,unexpected).Wait(),"cancel");
            Reject(()=>SharedSetup.Validate(ReleaseFeed.Parse(new Uri(ReleaseFeed.Site+"/latest.txt"),"9.0.0.0")),"unsigned");
            string path=args.Length==0?null:Path.GetFullPath(args[0]);
            var release=path==null?null:ReleaseFeed.FromBundle(path);
            if(release!=null)Signed(release,root);
            Ui(path,release);
            Console.WriteLine("Distribution tests passed "+count+"   app "+ReleaseFeed.Current+"   package "+(release==null?"none":release.Version.ToString()));
            return 0;
        }
    }
}
