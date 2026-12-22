using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace QingJian
{
    internal static partial class ProgramUpdate
    {
        internal static readonly string current=Assembly.GetExecutingAssembly().Location;
        internal const string productId="QingJian.15a18e90-9bbd-490e-8f85-d3e6568bdd4b";
        static readonly string home=Path.GetDirectoryName(current);
        internal enum PackageType { Portable, Installed, NeedsRepair }
        internal static PackageType Identify(string path,bool receipt,string owner,string registered,string command)
        {
            string dir=Path.GetDirectoryName(path);
            if(!String.Equals(dir,registered,StringComparison.OrdinalIgnoreCase))
                return receipt?PackageType.NeedsRepair:PackageType.Portable;
            if(!receipt || owner!=productId || !String.Equals(Path.GetFileName(path),"轻检.exe",StringComparison.OrdinalIgnoreCase) ||
               !String.Equals(command,"\""+Path.Combine(dir,"卸载轻检.exe")+"\" --uninstall",StringComparison.OrdinalIgnoreCase))
                return PackageType.NeedsRepair;
            return PackageType.Installed;
        }
        static PackageType Package
        {
            get
            {
                bool receipt=File.Exists(Path.Combine(home,"QingJian.install"));
                if(SafeStore.TestRoot!=null)return receipt?PackageType.NeedsRepair:PackageType.Portable;
                try
                {
                    using(var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\"+productId))
                    {
                        Func<string,string> read=name=>key==null?null:key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                        return Identify(current,receipt,read("QingJianPackage"),read("InstallLocation"),read("UninstallString"));
                    }
                }
                catch{return PackageType.NeedsRepair;}
            }
        }
        // A missing registration must never cause a managed installation to be overwritten as a portable copy.
        internal static bool Installed {get{return Package!=PackageType.Portable;}}
        internal static void VerifyFile(string file,string expected,Version version,bool installer)
        {
            if((File.GetAttributes(file)&(FileAttributes.Directory|FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                throw new IOException("无法核实本地更新文件。");
            using(var stream=File.OpenRead(file))
            using(var sha=SHA256.Create())
            {
                if(!SafeStore.SingleLink(stream) || BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","")!=expected)
                    throw new IOException("文件已变化，请重新检查更新。");
                var name=AssemblyName.GetAssemblyName(file);
                if(name.Name!=(installer?"QingJianSetup":"QingJian") || name.Version!=version ||
                   FileVersionInfo.GetVersionInfo(file).ProductName!=(installer?"轻检安装助手":"轻检"))
                    throw new IOException("程序类型或版本与签名清单不符。");
            }
        }
        internal static byte[] ReadProgram(byte[] zip,string expected)
        {
            using(var archive=new ZipArchive(new MemoryStream(zip,false),ZipArchiveMode.Read))
            {
                var matches=archive.Entries.Where(e=>e.FullName=="轻检.exe").ToArray();
                if(matches.Length!=1 || matches[0].Length<1 || matches[0].Length>32*1024*1024)
                    throw new IOException("便携程序不完整。");
                var bytes=new byte[(int)matches[0].Length];
                using(var stream=matches[0].Open())
                {
                    int at=0,read;
                    while(at<bytes.Length && (read=stream.Read(bytes,at,bytes.Length-at))>0)at+=read;
                    if(at!=bytes.Length || stream.ReadByte()!=-1)throw new IOException("便携程序大小不符。");
                }
                ReleaseFeed.VerifyBytes(bytes,expected);
                return bytes;
            }
        }
        internal static string Stage(ReleaseFeed release,byte[] data,bool installed)
        {
            release.RequireUpgrade();
            ReleaseFeed.VerifyBytes(data,installed?release.Setup:release.Portable);
            var folder=installed?Path.Combine(SafeStore.Data,"Updates",Guid.NewGuid().ToString("N")):Path.GetDirectoryName(current);
            SafeStore.CheckDir(folder,installed);
            if(!DiskCatalog.IsReady(Path.GetPathRoot(folder)))throw new IOException("一键更新需要本机固定磁盘，请改用手动下载。");
            var name=Path.Combine(folder,installed?"QingJianSetup.exe":"QingJian-"+Guid.NewGuid().ToString("N")+".exe");
            var hash=installed?release.Setup:release.ProgramHash;
            if(installed)
            {
                var record=System.Text.Encoding.UTF8.GetBytes(release.SignatureText);
                using(var file=new FileStream(Path.Combine(folder,"signed.txt"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {file.Write(record,0,record.Length);file.Flush(true);}
            }
            ReleaseFeed.VerifyAndSave(installed?data:ReadProgram(data,hash),hash,name);
            VerifyFile(name,hash,release.Version,installed);
            return name;
        }
        // Only run a signed release of this product. Do not accept paths or commands from the server.
        internal static void StartInstalled(ReleaseFeed release,string setup)
        {
            release.RequireUpgrade();
            if(Package!=PackageType.Installed)throw new IOException("安装记录不完整，请用原安装包核对安装位置后手动更新。");
            SafeStore.CheckDir(Path.GetDirectoryName(setup),false);
            using(File.OpenRead(setup))
            {
                VerifyFile(setup,release.Setup,release.Version,true);
                using(var self=Process.GetCurrentProcess())
                using(var child=Process.Start(new ProcessStartInfo(setup,"--update-from "+self.Id+" "+ReleaseFeed.Current.ToString(4)){
                    WorkingDirectory=Path.GetDirectoryName(setup),UseShellExecute=true}))
                {
                    if(child==null)throw new IOException("更新窗口未打开，请重新尝试。");
                }
            }
        }
        internal static string ReplacePortable(ReleaseFeed release,string staged)
        {
            release.RequireUpgrade();
            if(Installed || !String.Equals(Path.GetDirectoryName(current),Path.GetDirectoryName(staged),StringComparison.OrdinalIgnoreCase))
                throw new IOException("请使用安装版更新。");
            return Replace(staged,release.ProgramHash,release.Version);
        }
        internal static string Replace(string staged,string hash,Version version)
        {
            if(Installed || !String.Equals(Path.GetDirectoryName(current),Path.GetDirectoryName(staged),StringComparison.OrdinalIgnoreCase))
                throw new IOException("请选择便携版程序所在目录中的备份。");
            SafeStore.CheckDir(home,false);
            VerifyFile(staged,hash,version,false);
            var before=AssemblyName.GetAssemblyName(current);
            if(before.Name!="QingJian" || before.Version!=ReleaseFeed.Current ||
                (File.GetAttributes(current)&(FileAttributes.ReadOnly|FileAttributes.ReparsePoint|FileAttributes.System))!=0)
                throw new IOException("当前程序位置或版本已改变，请改用手动更新。");
            string backup=current+"."+ReleaseFeed.Current.ToString(3)+"-"+Guid.NewGuid().ToString("N").Substring(0,8)+".bak";
            using(var locked=new FileStream(staged,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
            using(var h=SHA256.Create())
            {
                if(BitConverter.ToString(h.ComputeHash(locked)).Replace("-","")!=hash)
                    throw new IOException("便携程序已变化。");
                string oldHash=UpdateHistory.Track(current,backup);
                try
                {
                    Swap(current,staged,backup,delegate{
                        VerifyFile(backup,oldHash,ReleaseFeed.Current,false);
                        VerifyFile(current,hash,version,false);
                        if(version>ReleaseFeed.Current)
                        {
                            var bytes=UpdateHistory.Read(current,32*1024*1024);
                            ReleaseFeed.VerifyBytes(bytes,hash);
                            InspectImage(bytes,version,false);
                        }
                    },oldHash,hash);
                }
                catch
                {
                    UpdateHistory.ForgetUnused(backup,oldHash);
                    throw;
                }
            }
            return backup;
        }
        static string FileDigest(string path)
        {
            using(var sha=SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(UpdateHistory.Read(path,32*1024*1024))).Replace("-","");
        }
        internal static void Swap(string original,string next,string backup,Action verify=null,
            string priorHash=null,string nextHash=null)
        {
            // Both renames are on the same volume. Never overwrite a new conflicting file.
            priorHash=priorHash??FileDigest(original);
            nextHash=nextHash??FileDigest(next);
            File.Move(original,backup);
            bool moved=false;
            try
            {
                if(FileDigest(backup)!=priorHash)throw new IOException("原文件已变化。");
                File.Move(next,original);moved=true;
                if(verify!=null)verify();
            }
            catch(Exception failure)
            {
                try
                {
                    if(FileDigest(backup)!=priorHash)throw new IOException("旧版备份已变化。");
                    if(moved && File.Exists(original))
                    {
                        if(FileDigest(original)!=nextHash)throw new IOException("原位置的文件已变化。");
                        File.Move(original,next);
                    }
                    File.Move(backup,original);
                    if(FileDigest(original)!=priorHash)throw new IOException("恢复后校验未通过。");
                }
                catch(Exception recovery)
                {
                    throw new IOException("未能确认旧版已恢复。"+recovery.Message+
                        "\n请核对原位置和备份路径："+backup+"\n更新失败原因："+failure.Message);
                }
                throw new IOException("已自动恢复并核对原程序。更新失败原因："+failure.Message);
            }
        }
    }

    internal sealed partial class Desktop
    {
        internal Func<CancellationToken,Task<ReleaseFeed>> CheckChannel = CheckRelease;
        internal static async Task<ReleaseFeed> CheckRelease(CancellationToken token)
        {
            var feed=await ReleaseFeed.CheckSignedChannel(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            SharedSetup.Remember(feed);
            return feed;
        }
        const string StartupUpdateFile="startup-update.txt";
        internal static bool StartupUpdateEnabled {get{return SafeStore.Read(StartupUpdateFile).Trim()!="off";}}
        CancellationTokenSource startupCancel;
        Task<ReleaseFeed> startupRequest;

        internal void EnableStartupUpdateCheck()
        {
            win.ContentRendered+=StartupRendered;
            win.Closed+=delegate{StopStartupCheck();};
        }
        void StopStartupCheck()
        {
            win.ContentRendered-=StartupRendered;
            startupRequest=null;
            if(startupCancel!=null)startupCancel.Cancel();
        }
        async void StartupRendered(object sender,EventArgs args)
        {
            win.ContentRendered-=StartupRendered;
            if(reviewOnly || ManualMode || !StartupUpdateEnabled){StopStartupCheck();return;}
            ReleaseFeed latest;
            using(var source=startupCancel??new CancellationTokenSource())
            {
                startupCancel=source;
                var token=source.Token;
                try
                {
                    // DNS, TLS and signature checks must never hold up the first window.
                    if(startupRequest==null)startupRequest=Task.Run(()=>CheckChannel(token),token);
                    var request=startupRequest;
                    // Let the user's command run first, even if the light window already received
                    // a response. A manual update can take ownership during ContentRendered.
                    await Task.Yield();
                    latest=await request;
                    if(latest==null || !latest.CanUpgrade)return;
                    // Do not interrupt a scan, another dialog or a user working in another app.
                    while(startupRequest!=null && !token.IsCancellationRequested &&
                          (busy || driverWorking || !win.IsActive || win.WindowState==WindowState.Minimized ||
                           win.OwnedWindows.Cast<Window>().Any(w=>w.IsVisible)))
                        await Task.Delay(600,token);
                    if(startupRequest==null || token.IsCancellationRequested || reviewOnly)return;
                }
                catch(Exception)
                {
                    // Manual checks surface connection and signature errors. Startup stays quiet.
                    return;
                }
                finally{startupCancel=null;startupRequest=null;PlanReturn();}
            }
            ShowUpdatePage(latest,null);
        }
        void UpdatePage()
        {
            if(busy || driverWorking || reviewOnly)return;
            // Take over any in-flight lookup so there is one request and one prompt.
            win.ContentRendered-=StartupRendered;
            var pending=startupRequest;
            startupRequest=null;
            ShowUpdatePage(null,pending);
        }
        void ShowUpdatePage(ReleaseFeed initial,Task<ReleaseFeed> pending)
        {
            bool automatic=initial!=null;
            bool offline=automatic && initial.Offline;
            var ui=new Sheet(this,offline?"离线更新":automatic?"轻检有新版本":"检查轻检更新",automatic?540:732);
            bool installed=ProgramUpdate.Installed;
            ui.Note("轻检 "+ReleaseFeed.Current.ToString(3)+"    ·    "+(installed?"安装版":"便携版"),true);
            if(!automatic)ui.Note("固定更新地址    "+ReleaseFeed.Site);
            var heading=ui.Note("正在检查新版本…",true);
            var progress=new ProgressBar{Height=5,Margin=new Thickness(0,10,0,10),IsIndeterminate=true,
                Foreground=Paint("#00846E"),BorderThickness=new Thickness(0)};
            ui.Add(progress);
            var note=ui.Note("正在核对发布者签名。检查时不会安装任何文件。");
            var cts=new CancellationTokenSource();
            var token=cts.Token;
            bool active=false,committing=false,custom=false,import=false,quit=false;
            Action after=null;
            ReleaseFeed release=null;
            Button action=null;
            if(offline)
            {
                if(initial.Version>=ReleaseFeed.Current)
                {
                    action=new Button{Content="提取原版安装包给朋友",Style=(Style)win.FindResource("Link"),HorizontalAlignment=HorizontalAlignment.Left};
                    action.Click+=delegate{
                        after=delegate{SaveOfflineSetup(initial);};ui.Dialog.DialogResult=true;
                    };
                    ui.Add(action);
                }
            }
            else if(!automatic)
            {
                action=new Button{Content="更新站连接诊断",Style=(Style)win.FindResource("Link"),HorizontalAlignment=HorizontalAlignment.Left};
                action.Click+=delegate{after=UpdateDiagnosticsPage;ui.Dialog.DialogResult=true;};
                ui.Add(action);
            }
            var more=automatic?null:ui.Button("更新管理","Link",delegate{custom=true;ui.Dialog.DialogResult=true;});
            var open=automatic?null:ui.Button("导入离线包","Btn",delegate{import=true;ui.Dialog.DialogResult=true;});
            var check=automatic?null:ui.Button("重新检查","Btn",delegate{});
            var download=ui.Button(offline?"另存程序包":"手动下载","Btn",delegate{});
            if(automatic)ui.Cancel("稍后再说");
            var apply=ui.Button("一键更新","Main",delegate{});
            if(!automatic)ui.Cancel();
            Action refresh=delegate{
                bool newer=release!=null && release.CanUpgrade;
                if(!automatic)
                {
                    check.IsEnabled=!active;
                    // Keep offline options available during a slow or blocked network lookup.
                    more.IsEnabled=open.IsEnabled=action.IsEnabled=!active || release==null;
                }
                download.IsEnabled=apply.IsEnabled=!active && newer;
                if(offline && action!=null)action.IsEnabled=!active;
                progress.Visibility=active?Visibility.Visible:Visibility.Collapsed;
            };
            ui.Dialog.Closing+=delegate(object s,System.ComponentModel.CancelEventArgs e){
                if(committing){e.Cancel=true;return;}
                StopStartupCheck();
                cts.Cancel();
            };
            Action<ReleaseFeed> display=delegate(ReleaseFeed latest){
                if(!latest.Verified)throw new IOException("未取得签名清单。");
                release=latest;
                if(latest.CanUpgrade)
                {
                    heading.Text="发现新版本 "+latest.Version.ToString(3)+"    ·    发布签名已验证";
                    note.Text=(offline?"离线包内容已核验。请先保存报告，确认更新后将关闭轻检。":"请先保存报告。「一键更新」将下载并校验新版，完成后关闭轻检。")+
                        (installed?"安装器会在原位置更新，保留设置和备份。":"将替换本目录的主程序，旧版另存为 .bak。请从原位置重新打开，说明以新版程序内为准。");
                }
                else
                {
                    heading.Text=latest.Version==ReleaseFeed.Current?"你正在使用当前发布的版本":"本机版本高于当前发布版本";
                    note.Text="发布签名已验证。"+(offline?"离线包":"更新站")+"版本为 "+latest.Version.ToString(3)+"，无需更新。";
                }
                if(!offline && latest.Source!=null && latest.Source!=latest.Address)
                    note.Text+="\n已使用备用地址 "+latest.Source.Host+"。";
            };
            Func<Task> search=async delegate{
                if(active)return;
                release=null;active=true;refresh();
                heading.Text="正在检查新版本…";note.Text="正在核对签名清单，请稍候。";
                try
                {
                    var request=pending??CheckChannel(token);
                    pending=null;
                    var latest=await request;
                    if(!token.IsCancellationRequested)display(latest);
                }
                catch(Exception ex){heading.Text="未能确认最新版本";note.Text=UpdateConnection.Reason(ex)+"\n可运行「更新站连接诊断」或导入离线包。";}
                finally{active=false;refresh();}
            };
            if(automatic)display(initial);
            else
            {
                ui.Dialog.ContentRendered+=async delegate{await search();};
                check.Click+=async delegate{await search();};
            }
            Func<bool,Task> upgrade=async delegate(bool manual){
                if(active || release==null)return;
                string output=null;
                if(manual)
                {
                    var save=new SaveFileDialog{Title="保存到新文件",Filter=installed?"安装程序 (*.exe)|*.exe":"便携版 (*.zip)|*.zip",
                        FileName="轻检-"+release.Version.ToString(3)+(installed?"-安装版.exe":"-便携版.zip")};
                    if(save.ShowDialog(ui.Dialog)!=true)return;
                    output=save.FileName;
                }
                active=true;refresh();
                try
                {
                    release.RequireUpgrade();
                    heading.Text=offline?"正在读取离线包…":"正在下载并核对新版文件…";
                    note.Text="请等待校验完成。";
                    if(manual)
                    {
                        await release.Save(installed,output,token);
                        heading.Text="已核对并保存更新包";note.Text="请关闭轻检后"+(installed?"运行安装包。":"解压更新包。")+"\n"+output;return;
                    }
                    var bytes=await release.Fetch(installed,token);
                    token.ThrowIfCancellationRequested();
                    committing=true;
                    heading.Text="正在核对程序版本…";note.Text="请不要关闭电脑。";
                    string staged=await Task.Run(()=>ProgramUpdate.Stage(release,bytes,installed));
                    if(installed)ProgramUpdate.StartInstalled(release,staged);
                    else
                    {
                        var backup=ProgramUpdate.ReplacePortable(release,staged);
                        Tell("便携版主程序已更新。请从原位置重新打开轻检。\n旧版保存在 "+backup);
                    }
                    quit=true;committing=false;ui.Dialog.DialogResult=true;
                }
                catch(Exception ex){heading.Text="更新未完成";note.Text=UpdateConnection.Reason(ex)+"\n可选择「"+(offline?"另存程序包":"手动下载")+"」，退出程序后再更新。";}
                finally{active=false;committing=false;refresh();}
            };
            download.Click+=async delegate{await upgrade(true);};
            apply.Click+=async delegate{await upgrade(false);};
            refresh();
            ui.Show();
            if(quit)win.Close();
            else if(after!=null)after();
            else if(custom)UpdateToolsPage();
            else if(import)OfflineUpdatePage();
        }
    }
}
