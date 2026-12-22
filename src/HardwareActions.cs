using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace QingJian
{
    internal static class PackageUpdates
    {
        const string Family="Microsoft.DesktopAppInstaller_8wekyb3d8bbwe";
        internal const string Arguments="list --upgrade-available --source winget --disable-interactivity";
        const int BufferTooSmall=122;
        const int MaxChars=256*1024;

        // Resolve Microsoft's registered app package rather than searching
        // PATH, the working directory or an editable app execution alias.
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int GetPackagesByPackageFamily(string family,ref uint count,IntPtr names,ref uint length,IntPtr buffer);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int GetPackagePathByFullName(string fullName,ref uint length,StringBuilder path);
        internal static string Client()
        {
            IntPtr names=IntPtr.Zero,buffer=IntPtr.Zero;
            try
            {
                uint count=0,size=0;
                if(GetPackagesByPackageFamily(Family,ref count,IntPtr.Zero,ref size,IntPtr.Zero)!=BufferTooSmall ||
                    count==0 || count>128 || size==0 || size>65536)return null;
                names=Marshal.AllocHGlobal((int)count*IntPtr.Size);
                buffer=Marshal.AllocHGlobal((int)size*2);
                if(GetPackagesByPackageFamily(Family,ref count,names,ref size,buffer)!=0)return null;
                for(int i=0;i<count;i++)
                {
                    var name=Marshal.PtrToStringUni(Marshal.ReadIntPtr(names,i*IntPtr.Size));
                    if(String.IsNullOrEmpty(name) || !name.StartsWith("Microsoft.DesktopAppInstaller_",StringComparison.OrdinalIgnoreCase) ||
                        !name.EndsWith("__8wekyb3d8bbwe",StringComparison.OrdinalIgnoreCase))continue;
                    uint pathLength=0;
                    if(GetPackagePathByFullName(name,ref pathLength,null)!=BufferTooSmall || pathLength==0 || pathLength>260)continue;
                    var builder=new StringBuilder((int)pathLength);
                    if(GetPackagePathByFullName(name,ref pathLength,builder)!=0)continue;
                    string folder=builder.ToString();
                    if(!String.Equals(Path.GetFileName(folder),name,StringComparison.OrdinalIgnoreCase) ||
                        !String.Equals(Path.GetFileName(Path.GetDirectoryName(folder)),"WindowsApps",StringComparison.OrdinalIgnoreCase))continue;
                    string exe=Path.Combine(folder,"winget.exe");
                    try{UpgradeBackup.RequireLocal(exe,false);return exe;}
                    catch(IOException){}
                    catch(UnauthorizedAccessException){}
                }
            }
            catch(EntryPointNotFoundException){}
            finally
            {
                if(names!=IntPtr.Zero)Marshal.FreeHGlobal(names);
                if(buffer!=IntPtr.Zero)Marshal.FreeHGlobal(buffer);
            }
            return null;
        }
        internal static string CleanLine(string raw)
        {
            if(String.IsNullOrEmpty(raw))return "";
            string line=Regex.Replace(raw,@"\x1B\[[0-9;?]*[A-Za-z]","");
            line=Regex.Replace(line,@"[\p{Cc}\p{Cf}]","").TrimEnd();
            if(line.Length==0 || Regex.IsMatch(line,@"^\s*[-/\\|]$"))return "";
            return line;
        }
        internal static string ListUpdates(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string exe=Client();
            if(exe==null)return "未找到可用的 Microsoft WinGet。请在 Microsoft Store 中核对「应用安装程序」是否已安装和更新。";
            var text=new StringBuilder();
            using(var process=new Process{StartInfo=new ProcessStartInfo(exe,Arguments){
                UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe),CreateNoWindow=true,
                RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true,
                StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8}})
            {
                DataReceivedEventHandler output=delegate(object sender,DataReceivedEventArgs e)
                {
                    string line=CleanLine(e.Data);
                    if(line.Length==0)return;
                    lock(text)
                    {
                        if(text.Length<MaxChars)text.AppendLine(line.Length>4096?line.Substring(0,4096)+"…":line);
                    }
                };
                process.OutputDataReceived+=output;
                process.ErrorDataReceived+=output;
                token.ThrowIfCancellationRequested();
                if(!process.Start())return "无法启动 WinGet，请检查应用安装程序。";
                try
                {
                    process.StandardInput.Close();
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    var timer=Stopwatch.StartNew();
                    while(!process.WaitForExit(150))
                    {
                        token.ThrowIfCancellationRequested();
                        if(timer.Elapsed.TotalSeconds>60)return "查询超过 60 秒，已停止等待。请检查网络或软件源后重试。";
                    }
                    process.WaitForExit();
                    token.ThrowIfCancellationRequested();
                    var head=process.ExitCode==0?"以下为 WinGet 的查询结果。":
                        "查询未成功，返回码 0x"+process.ExitCode.ToString("X8")+"。请检查软件源、网络或 WinGet 版本。";
                    return head+"\r\n\r\n"+(text.Length==0?"未返回清单，无法确认更新情况。":text.ToString())+
                        (text.Length>=MaxChars?"\r\n输出过长，仅显示前一部分。":"");
                }
                finally
                {
                    try{if(!process.HasExited)process.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
                }
            }
        }
        internal static async Task<string> Connectivity(CancellationToken token)
        {
            const string host="www.microsoft.com";
            string dns;
            try
            {
                var task=Dns.GetHostAddressesAsync(host);
                if(await Task.WhenAny(task,Task.Delay(6000,token))!=task)dns="DNS 查询超时。";
                else dns=(await task).Length>0?"DNS 解析成功。":"未返回地址，请核对 DNS 配置。";
            }
            catch(System.Net.Sockets.SocketException){dns="DNS 查询失败，请核对 DNS 配置。";}
            token.ThrowIfCancellationRequested();
            try
            {
                using(var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,UseDefaultCredentials=false}))
                using(var request=new HttpRequestMessage(HttpMethod.Head,"https://"+host+"/"))
                {
                    client.Timeout=TimeSpan.FromSeconds(8);
                    using(var result=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token))
                        return dns+"\r\nHTTPS 已收到响应，状态码 "+(int)result.StatusCode+"。"+
                            (result.IsSuccessStatusCode?"":"服务器返回重定向或错误，请在浏览器中核对访问限制。");
                }
            }
            catch(OperationCanceledException){token.ThrowIfCancellationRequested();return dns+"\r\nHTTPS 请求超时，请核对网络或代理。";}
            catch(HttpRequestException){return dns+"\r\nHTTPS 请求失败，请核对系统时间、网络和代理配置。";}
        }
    }

    internal sealed partial class Desktop
    {
        void MaintenanceHub()
        {
            var ui=new Sheet(this,"电脑维护",685);
            Action next=null;
            Action<string,string,Action> entry=(title,desc,run)=>ui.Row(title,desc,delegate{next=run;ui.Dialog.DialogResult=true;});
            entry("启动项管理","查看登录时启动的应用，在 Windows 中管理开关。",StartupPage);
            entry("软件更新检测","通过 WinGet 查询可以升级的桌面软件，核对商店应用。",SoftwareUpdatesPage);
            entry("卸载前后对比","跟踪所选应用，对比登记、目录与疑似残留。",AppsPage);
            entry("硬盘健康","查看物理磁盘状态、温度、磨损与错误记录。",DiskHealthPage);
            entry("电池损耗","按电池比较设计容量和满充容量，查看循环次数。",BatteryPage);
            entry("蓝屏与系统异常","分析近 30 天的停止代码、异常重启与应用错误。",CrashPage);
            entry("网络诊断","检查网卡、地址、网关和 DNS，可选择测试外网。",NetworkPage);
            entry("系统还原点","查看本机还原点，通过 Windows 创建、管理或还原。",RestorePointsPage);
            ui.Cancel();
            if(ui.Show() && next!=null)next();
        }
        void DiskHealthPage()
        {
            MachinePage("硬盘健康","SSD 剩余耐久度按设备磨损估算，无法预测故障日期。支持的 NVMe 设备另列主机累计写入量。设备未提供或权限受限时不估填。",
                MachineHealth.DiskHealth,false,"存储设置",delegate{Open("ms-settings:storagesense");});
        }
        void BatteryPage()
        {
            MachinePage("电池损耗","根据满充容量和设计容量估算，充电限制和读数校准会影响结果。电量表示当前剩余电量。",
                MachineHealth.BatteryDetails,false,"电源设置",delegate{Open("ms-settings:powersleep");});
        }
        void CrashPage()
        {
            MachinePage("蓝屏与系统异常","近 30 天每类最多读取 400 条记录，关联最近 5 组异常。核对异常前 15 分钟、记录后 5 分钟和此前一天的驱动配置。缺少关机时间时参考日志时间，不能单凭记录断定原因。",
                MachineHealth.CrashHistory,false,"可靠性历史",delegate{Open(Path.Combine(Environment.SystemDirectory,"perfmon.exe"),"/rel");});
        }
        void RestorePointsPage()
        {
            MachinePage("系统还原点","点击「系统保护」后，在 Windows 中选择系统盘，用「配置」管理保护和空间，用「创建」保存还原点，或用「系统还原」打开向导。完成后请刷新。",
                MachineHealth.RestorePoints,false,"系统保护",SystemProtection);
        }
        void NetworkPage()
        {
            MachinePage("网络诊断","这里只读取本机网络配置，不更改网络设置。网卡速率表示链路速度。如需诊断外网，请选择「联网测试」。",
                MachineHealth.NetworkStatus,false,"网络设置",delegate{Open("ms-settings:network-status");},"联网测试",NetworkTest);
        }
        void NetworkTest()
        {
            OnlineCheck("外网连通性","点击「开始测试」后解析 www.microsoft.com，并向该站点发送 HTTPS 请求，只检查响应头。单个站点的访问结果不能代表所有网络。",
                "开始测试",PackageUpdates.Connectivity,false);
        }
        void SoftwareUpdatesPage()
        {
            OnlineCheck("软件更新检测","点击「联网检查」后，使用 Microsoft WinGet 的 winget 源列出可升级的软件。只查询，不安装或自动同意协议。未匹配的软件请在应用内核对。",
                "联网检查",token=>Task.Run(()=>PackageUpdates.ListUpdates(token),token),true);
        }
        void OnlineCheck(string title,string note,string verb,Func<CancellationToken,Task<string>> run,bool software)
        {
            var ui=new Sheet(this,title,software?846:635);
            foreach(Window open in Application.Current.Windows)if(open.IsActive && open!=ui.Dialog){ui.Dialog.Owner=open;break;}
            ui.Note(note);
            var output=ui.Readable("尚未联网。",software?350:165);
            output.MinHeight=software?205:96;
            if(software)
            {
                output.FontFamily=new FontFamily("Consolas, Microsoft YaHei UI");
                output.TextWrapping=TextWrapping.NoWrap;
                output.HorizontalScrollBarVisibility=ScrollBarVisibility.Auto;
            }
            var cts=new CancellationTokenSource();
            ui.Dialog.Closed+=delegate{cts.Cancel();};
            ui.Cancel();
            if(software)ui.Button("商店更新  ↗","Btn",delegate{Open("ms-windows-store://downloadsandupdates");});
            var start=ui.Button(verb,"Main",delegate{});
            start.Click+=async delegate
            {
                if(!start.IsEnabled)return;
                start.IsEnabled=false;
                output.Text=software?"正在查询 WinGet，最多等待 60 秒…":"正在检查 DNS 与 HTTPS…";
                try
                {
                    string result=await run(cts.Token);
                    if(!cts.IsCancellationRequested){output.Text=result;output.ScrollToHome();}
                }
                catch(OperationCanceledException){}
                catch(Exception){if(!cts.IsCancellationRequested)output.Text="本次查询未能完成，请检查网络和系统支持后重试。";}
                finally{if(!cts.IsCancellationRequested)start.IsEnabled=true;}
            };
            ui.Show();
        }
    }
}
