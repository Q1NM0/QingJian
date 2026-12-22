using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace QingJian
{
    // No proxy overrides, redirection, credentials or special certificate rules.
    // The check and real downloads share the same HTTP and signature routines.
    internal static class UpdateConnection
    {
        internal static void CheckStatus(int code)
        {
            if(code==200)return;
            string problem=code>=300 && code<400?"服务器要求跳转。请使用无需跳转的公开直链。":
                code==401 || code==403?"访问受限。请核对下载权限和网络。":
                code==404?"站点没有找到此文件，请确认地址或联系发布者。":
                code==407?"代理服务器要求登录。请检查系统代理设置。":
                code==429?"请求过于频繁，请稍后重试。":
                code>=500?"更新站暂时不可用，请稍后重试。":"未收到完整文件。";
            throw new IOException("HTTP "+code+"    "+problem);
        }
        internal static string Reason(Exception ex)
        {
            const string timeout="连接或下载超时。请检查网络，稍后重试。";
            const string dns="无法解析更新站域名。请检查网络和 DNS。";
            const string tls="无法建立受信任的 HTTPS 连接。请核对系统时间和网络环境，保留证书检查。";
            const string blocked="无法连接更新站。请确认当前网络可访问此地址。";
            for(Exception cause=ex;cause!=null;cause=cause.InnerException)
            {
                if(cause is OperationCanceledException || cause is TimeoutException)return timeout;
                if(cause is System.Security.Authentication.AuthenticationException)return tls;
                var web=cause as WebException;
                if(web!=null)switch(web.Status)
                {
                    case WebExceptionStatus.NameResolutionFailure:return dns;
                    case WebExceptionStatus.ProxyNameResolutionFailure:return "无法解析代理服务器地址，请检查系统代理。";
                    case WebExceptionStatus.Timeout:return timeout;
                    case WebExceptionStatus.SecureChannelFailure:case WebExceptionStatus.TrustFailure:return tls;
                    case WebExceptionStatus.ConnectFailure:return blocked;
                }
                var socket=cause as SocketException;
                if(socket!=null)switch(socket.SocketErrorCode)
                {
                    case SocketError.HostNotFound:case SocketError.NoData:case SocketError.TryAgain:return dns;
                    case SocketError.TimedOut:return timeout;
                    default:return blocked;
                }
            }
            if(ex is HttpRequestException)return "网络请求失败或返回内容超出大小限制，请确认站点返回的文件可以直接下载。";
            if(ex is UnauthorizedAccessException)return "文件不可访问，请核对目录权限和文件占用情况。";
            return ex.GetBaseException().Message;
        }

        internal static async Task<string> Probe(Uri endpoint,bool packages,CancellationToken token,
            Func<Uri,CancellationToken,Task<string>> read,Func<Uri,CancellationToken,Task<byte[]>> fetch)
        {
            string stage="signed.txt";
            try
            {
                token.ThrowIfCancellationRequested();
                var text=await read(endpoint,token);
                token.ThrowIfCancellationRequested();
                var release=ReleaseFeed.Parse(new Uri(ReleaseFeed.DefaultUrl),text);
                var version="已验证发布签名    "+release.Version.ToString(3)+
                    (release.Version<ReleaseFeed.Current?"    低于本机版本":"");
                if(!packages)return version+"。未下载程序包。";
                stage="QingJianSetup.exe";
                ReleaseFeed.VerifyBytes(await fetch(new Uri(endpoint,stage),token),release.Setup);
                token.ThrowIfCancellationRequested();
                stage="QingJian.zip";
                var zip=await fetch(new Uri(endpoint,stage),token);
                token.ThrowIfCancellationRequested();
                ReleaseFeed.VerifyBytes(zip,release.Portable);
                ProgramUpdate.ReadProgram(zip,release.ProgramHash);
                return version+"。安装版、便携包和主程序均通过校验。";
            }
            catch(Exception ex)
            {
                token.ThrowIfCancellationRequested();
                return stage+" 检查失败    "+Reason(ex);
            }
        }
    }

    // Only the publisher-signed setup hash can authorize an export. Never
    // rebuild an executable from a local program tree, user settings or logs.
    internal sealed class SharedSetup
    {
        const string Receipt="share-current-v31.txt";
        internal readonly ReleaseFeed Release;
        readonly byte[] contents;
        internal readonly string Source;
        internal static void Remember(ReleaseFeed release)
        {
            // A fresh installation can share the original helper offline after its
            // first successful check. The saved proof is verified again at export.
            if(release==null || !release.Verified || release.Version!=ReleaseFeed.Current)return;
            try
            {
                if(SafeStore.Read(Receipt)!=release.SignatureText)
                    SafeStore.Write(Receipt,Validate(release).SignatureText);
            }
            catch(Exception){/* An unavailable cache must not block a version check. */}
        }
        SharedSetup(ReleaseFeed release,byte[] bytes,string source)
        {
            Release=Validate(release);
            ReleaseFeed.VerifyBytes(bytes,Release.Setup);
            contents=bytes;
            Source=source;
        }
        internal static ReleaseFeed Validate(ReleaseFeed release)
        {
            if(release==null || !release.Verified || String.IsNullOrEmpty(release.SignatureText))
                throw new IOException("该来源没有轻检发布签名，无法导出。");
            var valid=ReleaseFeed.Parse(new Uri(ReleaseFeed.DefaultUrl),release.SignatureText);
            if(valid.Version<ReleaseFeed.Current)throw new IOException("该安装包低于本机版本，请使用同版或新版。");
            if(valid.Version!=release.Version || valid.Setup!=release.Setup || valid.ProgramHash!=release.ProgramHash)
                throw new IOException("安装包清单已改变，请重新检查。");
            return valid;
        }
        static SharedSetup Local(ReleaseFeed release,string file,string source)
        {
            if(Validate(release).Version!=ReleaseFeed.Current)return null;
            var bytes=UpdateHistory.Read(file,32*1024*1024);
            return new SharedSetup(release,bytes,source);
        }
        internal static SharedSetup Cached(string folder,string application,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string receipt=SafeStore.Read(Receipt);
            if(receipt!="" && application!=null)
            {
                try
                {
                    var current=Local(ReleaseFeed.Parse(new Uri(ReleaseFeed.DefaultUrl),receipt),application,"本机已核验的安装助手");
                    if(current!=null)return current;
                }
                catch(Exception){/* Invalid or obsolete copies never authorize an export. */}
            }
            if(!Directory.Exists(folder))return null;
            UpgradeBackup.RequireLocal(folder,true);
            foreach(string path in Directory.EnumerateDirectories(folder))
            {
                token.ThrowIfCancellationRequested();
                Guid id;
                if(!Guid.TryParseExact(Path.GetFileName(path),"N",out id))continue;
                try
                {
                    var signed=Encoding.UTF8.GetString(UpdateHistory.Read(Path.Combine(path,"signed.txt"),1024));
                    var cached=Local(ReleaseFeed.Parse(new Uri(ReleaseFeed.DefaultUrl),signed),
                        Path.Combine(path,"QingJianSetup.exe"),"本机已核验的更新缓存");
                    if(cached!=null)return cached;
                }
                catch(Exception){/* Try another independently signed copy. */}
            }
            return null;
        }
        internal static SharedSetup Acquire(ReleaseFeed release,string helper,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var valid=Validate(release);
            if(!release.Offline && helper!=null && valid.Version==ReleaseFeed.Current)
            {
                try
                {
                    var local=Local(release,helper,"本机已核验的安装助手");
                    if(local!=null)return local;
                }
                catch(Exception){/* When no verified local copy exists, use the signed release. */}
            }
            var data=release.Fetch(true,token).GetAwaiter().GetResult();
            token.ThrowIfCancellationRequested();
            return new SharedSetup(valid,data,release.Offline?"离线更新包":"官方更新源");
        }
        internal void Save(string file,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(!UpgradeBackup.LocalSyntax(file) || !String.Equals(Path.GetExtension(file),".exe",StringComparison.OrdinalIgnoreCase))
                throw new IOException("请在本机磁盘中指定一个新 .exe 文件。");
            var folder=Path.GetDirectoryName(file);
            UpgradeBackup.RequireLocal(folder,true);
            if(File.Exists(file) || Directory.Exists(file))throw new IOException("目标已存在，请另选文件名。");
            var proof=Validate(Release);
            string staging=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
            if(!UpgradeBackup.LocalSyntax(staging))throw new IOException("请使用较短的保存路径。");
            try
            {
                // Preserve the Windows download marker even for offline exports.
                ReleaseFeed.VerifyAndSave(contents,proof.Setup,staging);
                ProgramUpdate.VerifyFile(staging,proof.Setup,proof.Version,true);
                token.ThrowIfCancellationRequested();
                File.Move(staging,file);
                ProgramUpdate.VerifyFile(file,proof.Setup,proof.Version,true);
            }
            catch
            {
                try{if(File.Exists(staging))UpdateHistory.DeleteChecked(staging,proof.Setup);}catch{}
                throw;
            }
            Remember(proof);
        }
    }

    internal sealed partial class Desktop
    {
        internal void ShareSetupPage()
        {
            if(busy || driverWorking || reviewOnly)return;
            StopStartupCheck();
            var ui=new Sheet(this,"生成分享安装包",625);
            ui.Note("给朋友一份完整的轻检安装程序",true);
            ui.Note("只导出与发布签名一致的原始 EXE。设置、扫描报告、隔离文件和个人资料均不会打包。");
            ui.Note("优先使用本机可校验的同版安装程序。若无可用副本，将联网读取签名清单，按需下载同版或新版。");
            ui.Note("无法联网时，选择一份同版或新版 .qjupdate 文件，可直接提取其中的安装程序。");
            bool offline=false;
            ui.Cancel();
            ui.Button("从离线包提取","Btn",delegate{offline=true;ui.Dialog.DialogResult=true;});
            ui.Button("生成安装包","Main",delegate{ui.Dialog.DialogResult=true;});
            if(!ui.Show())return;
            if(offline)
            {
                var path=PickSignedBundle();
                if(path==null)return;
                ReleaseFeed feed=null;
                if(StorageWork("验证离线包",t=>{feed=ReleaseFeed.FromBundle(path);SharedSetup.Validate(feed);},
                    ()=>"核验发布签名与全部程序文件。"))SaveOfflineSetup(feed);
                return;
            }
            ExportSetup(null);
        }
        void SaveOfflineSetup(ReleaseFeed release){ExportSetup(release);}
        void ExportSetup(ReleaseFeed release)
        {
            var picker=new SaveFileDialog{Title="保存原版安装程序",Filter="轻检安装程序 (*.exe)|*.exe",
                OverwritePrompt=false,FileName=release==null?"轻检-安装版.exe":"轻检-"+release.Version.ToString(3)+"-安装版.exe"};
            if(picker.ShowDialog(win)!=true)return;
            string output=picker.FileName;
            if(File.Exists(output) || Directory.Exists(output)){Tell("未覆盖已有文件，请选择一个新文件名。");return;}
            SharedSetup package=null;
            string stage=release==null?"正在查找可核验的本机副本…":"正在提取安装包…";
            if(!StorageWork("生成分享安装包",token=>{
                try
                {
                    string helper=null;
                    if(release==null)
                    {
                        if(ProgramUpdate.Installed)helper=Path.Combine(Path.GetDirectoryName(ProgramUpdate.current),"卸载轻检.exe");
                        package=SharedSetup.Cached(Path.Combine(SafeStore.Data,"Updates"),helper,token);
                        if(package==null)
                        {
                            stage="正在联网核验更新站…";
                            release=CheckChannel(token).GetAwaiter().GetResult();
                        }
                    }
                    if(package==null)
                    {
                        stage="正在核对原始安装包…";
                        package=SharedSetup.Acquire(release,helper,token);
                    }
                    stage="正在保存并复查签名清单中的 SHA-256…";
                    package.Save(output,token);
                }
                catch(Exception e)
                {
                    token.ThrowIfCancellationRequested();
                    throw new IOException(UpdateConnection.Reason(e));
                }
            },()=>stage))return;
            var ui=new Sheet(this,"安装包已生成",590);
            ui.Note("轻检 "+package.Release.Version.ToString(3)+"   ·   "+package.Source,true);
            ui.Readable(output);
            ui.Note("只需分享这个 EXE。请朋友核对 SHA-256，并遵循 Windows 安全提示。");
            ui.Readable(package.Release.Setup);
            ui.Cancel();ui.Button("打开保存目录","Main",delegate{ui.Dialog.DialogResult=true;});
            if(ui.Show())Open(Path.GetDirectoryName(output));
        }
        internal void ReleaseHistoryPage()
        {
            if(busy || driverWorking || reviewOnly)return;
            var ui=new Sheet(this,"更新日志与版本历史",650);
            ui.Note("本机版本 "+ReleaseFeed.Current.ToString(3)+"    ·    随程序附带的发布记录");
            ui.Note("3.4.5    轻量工具",true);
            ui.Note("使用轻量首页时，可直接浏览「全部工具」、按 Ctrl+K 搜索，或查看磁盘空间、空间趋势和清理记录。启动更新检查沿用原设置。复杂功能仍会加载完整界面，内存占用可能超过 60 MB。可在「显示与性能」取消勾选「轻量工具」，保存后重新打开轻检。");
            ui.Note("3.4.4    返回轻量首页后释放内存",true);
            ui.Note("默认开启。从轻量首页打开工具，再回到首页并在前台静置 4 秒，轻检会准备新的轻量窗口，确认就绪后退出原进程。两个进程会短暂共存，不重复检查更新。有未完成任务或临时扫描选择时保留原窗口。再次打开工具需要短暂加载，经常切换工具时可在「显示与性能」关闭「返回轻量首页后释放内存」。");
            ui.Note("3.4.3    轻量首页",true);
            ui.Note("默认先显示评分和四个常用入口，保留启动更新检查、磁盘提醒和 Ctrl+K。首次打开工具会短暂加载完整界面，本次运行的内存占用会随之增加。可在「显示与性能」取消勾选「轻量首页」，保存后重开生效。");
            ui.Note("3.4.2    降低首页空闲内存",true);
            ui.Note("默认用 CPU 绘制界面，切页时复用工具按钮，省去整页淡入，保留评分环和按钮反馈。需要恢复原绘制方式时，在「显示与性能」取消勾选「省内存绘制」，然后重新打开轻检。");
            ui.Note("3.4.1    更快打开，更少占用",true);
            ui.Note("先显示首页，工具和明细按需加载。扫描会按负载调整速度并估算剩余时间。窗口自动记住大小与位置，最小化时暂停界面刷新。打开设置可查看本次启动耗时和内存。");
            ui.Note("3.4.0    清理预演与健康趋势",true);
            ui.Note("看看哪些软件占用空间，按目标生成方案，确认前先看影响和恢复条件。体检支持周、月趋势和跳过项复查。显卡驱动可按需查厂商来源。全部工具支持切换模式、拖动排序，清理规则可以单独更新。");
            ui.Note("3.3.0    体检对比与局部复查",true);
            ui.Note("在主窗口查看新增和已解决的扣分项，可单独复查异常。清理前查看影响，关闭相关软件后可复查占用文件。扫描时根据负载调整速度。「全部工具」支持收藏和最近使用，搜索「轻检自检」可检查程序与偏好设置。");
            ui.Note("3.2.0    精简首页与结果列表",true);
            ui.Note("首页突出体检评分和「一键体检」。点击评分看扣分原因，其他功能可在「全部工具」中找到。体检和清理扫描完成后先显示结论，需要核对时再打开明细。清理前仍须确认。");
            ui.Note("3.1.8    追踪空注册表项的创建来源",true);
            ui.Note("空项删除后再次出现时，轻检会查找已有的创建记录。点「详情」查看证据，也可以点「追踪来源」，观察接下来 5、10 或 30 分钟内的创建操作。随时可停止，关闭追踪窗口或到时自动结束。");
            ui.Note("3.1.7    保护软件会重新创建的空项",true);
            ui.Note("卸载 Chrome 后，其他软件的内置浏览器仍可能使用它的扩展配置。轻检会核对组件信息，并在删除后和下次扫描时检查同一路径。再次出现、已还原或组件可能用到的空项只供查看。点「详情」查看依据。");
            ui.Note("3.1.6    识别以前卸载的软件留下的空项",true);
            ui.Note("不用提前跟踪卸载。对 Chrome 的扩展空项和部分桌面软件，轻检会比对旧程序记录、安装目录、登记和进程。证据充分且至少 24 小时未写入时，自动勾选「历史遗留」。点「详情」看依据和复查时间。删除前仍需确认并备份。");
            ui.Note("3.1.5    核对空注册表项与软件的关联",true);
            ui.Note("轻检会比对跟踪卸载前后的记录，只在证据充分且复查无冲突时，自动勾选原软件留在当前用户下的专属空项。点「详情」查看推荐或保留的依据。删除前仍须单独确认注册表风险，轻检会先备份。");
            ui.Note("3.1.4    扫描后自动核实，默认仅选推荐",true);
            ui.Note("这一版开始在扫描结束后复核推荐临时文件，只勾选仍符合条件的项目。没有推荐项时，结果页会给出提示。");
            ui.Note("3.1.3    体检扣分明细",true);
            ui.Note("点击首页的体检评分，查看上次体检各项扣了几分、原因和处理建议。系统关键事件按体检前 24 小时的记录核对。");
            ui.Note("3.1.2    深色模式文字显示",true);
            ui.Note("修复「显示与性能」等窗口的下拉框浅底白字问题，增强列表选中项的文字对比度。");
            ui.Note("3.1.1    安装进度与结果提示",true);
            ui.Note("安装助手显示当前步骤和进度。完成后可点「打开轻检」。取消后会显示结果，失败时可点「复制详情」保留错误原因。");
            ui.Note("首次安装默认勾选桌面和开始菜单快捷方式，升级沿用原选择。");
            ui.Note("3.1    轻量运行与分享",true);
            ui.Note("首页展示体检结果与各盘余量。按 Ctrl+K 搜索，常用工具可以调整顺序。极简运行暂停自动检查。");
            ui.Note("新增磁盘地图、下载整理、游戏缓存、软件搬家引导与卸载残留复查。清理前可预览影响，按批次核对和恢复。");
            ui.Note("可导出诊断摘要、分享安装包、诊断更新站连接。安装版关联成功后支持双击 .qjupdate 文件，确认后再更新。");
            ui.Note("3.0    空间管理与恢复",true);
            ui.Note("新增系统盘瘦身、目录变化、暂停扫描、清理前快照和电脑维护。支持离线更新、历史文件核验和安装位置迁移。");
            ui.Note("2.3    自定义位置",true);
            ui.Note("可选择安装路径和数据存储位置，隔离文件保留在原磁盘。");
            ui.Note("2.2    启动更新提醒",true);
            ui.Note("启动时检查签名清单，发现新版本后询问是否升级。");
            ui.Note("2.1    签名更新",true);
            ui.Note("一键更新使用内置发布公钥核对清单和程序文件。");
            ui.Note("2.0 及更早版本需要手动安装。历史文件与恢复仅管理本机可验证的备份。");
            ui.Cancel();ui.Button("历史文件与恢复","Btn",delegate{ui.Dialog.DialogResult=true;});
            if(ui.Show())UpdateHistoryPage();
        }
        internal void UpdateDiagnosticsPage()
        {
            if(busy || driverWorking || reviewOnly)return;
            StopStartupCheck();
            var ui=new Sheet(this,"更新站连接诊断",650);
            ui.Note("主动检查固定地址和已保存的备用地址。每个站点独立核验，连接失败时不会自动替换设置。");
            var thorough=new CheckBox{Content="同时下载并校验安装版和便携版（只读入内存）",
                Style=(Style)win.FindResource("Check"),Padding=new Thickness(6,0,0,0),Margin=new Thickness(0,10,0,12)};
            ui.Add(thorough);
            var output=ui.Readable("点击「开始检查」后才联网。只访问更新站，不安装程序。",250);
            ui.Note("若网络受限，可通过「离线更新」选择来自发布者的 .qjupdate 文件。");
            var cancel=new CancellationTokenSource();
            var token=cancel.Token;
            bool running=false;
            ui.Cancel();
            var start=ui.Button("开始检查","Main",delegate{});
            ui.Dialog.Closing+=delegate{cancel.Cancel();};
            start.Click+=async delegate{
                if(running)return;
                running=true;start.IsEnabled=thorough.IsEnabled=false;
                var text=new StringBuilder();
                try
                {
                    var sites=new List<Uri>{new Uri(ReleaseFeed.DefaultUrl)};
                    try
                    {
                        var mirror=ReleaseFeed.Mirror(SafeStore.Read(ReleaseFeed.MirrorFile));
                        if(mirror!=null)sites.Add(mirror);
                    }
                    catch(IOException){text.AppendLine("备用地址格式有误，请在「更新管理」中更正。");}
                    foreach(Uri endpoint in sites)
                    {
                        text.AppendLine((sites[0]==endpoint?"固定地址    ":"备用地址    ")+endpoint.Host);
                        output.Text=text+"正在核验…";
                        bool deep=thorough.IsChecked==true;
                        var report=await Task.Run(()=>UpdateConnection.Probe(endpoint,deep,token,ReleaseFeed.Manifest,ReleaseFeed.Download),token);
                        token.ThrowIfCancellationRequested();
                        text.AppendLine(report).AppendLine();
                    }
                    if(sites.Count==1 && String.IsNullOrWhiteSpace(SafeStore.Read(ReleaseFeed.MirrorFile)))text.Append("备用地址未设置。");
                    output.Text=text.ToString();
                }
                catch(OperationCanceledException){}
                catch(Exception e){output.Text=UpdateConnection.Reason(e);}
                finally{running=false;start.IsEnabled=thorough.IsEnabled=true;if(token.IsCancellationRequested)cancel.Dispose();}
            };
            ui.Show();
            if(!running)cancel.Dispose();
        }
    }
}
