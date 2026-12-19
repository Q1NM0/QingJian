using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace QingJian
{
    // One user-initiated trace, one exact key. No persistent IPC endpoint or files.
    internal static class TraceHost
    {
        internal sealed class Creation
        {
            internal readonly string Image;
            internal readonly int Pid;
            internal readonly DateTime When;
            internal Creation(string image,int pid,DateTime when){Image=image;Pid=pid;When=when;}
        }
        internal delegate void Capture(string path,CancellationToken token,Action ready,Action<string,int,DateTime> hit);
        const string Prefix="QingJian.Trace.";
        internal const string Switch="--trace-key";
        [DllImport("kernel32.dll")]static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out int pid);
        [DllImport("kernel32.dll")]static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out int pid);
        static readonly Encoding Utf8=new UTF8Encoding(false,true);
        static SecurityIdentifier Account(){using(var id=WindowsIdentity.GetCurrent())return id.User;}
        internal static bool Allowed(string path,int minutes)
        {
            return (minutes==5 || minutes==10 || minutes==30) && EmptyKeyScanner.IsApplicationPath(path);
        }
        internal static Process Start(string args)
        {
            return Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,args){
                UseShellExecute=true,Verb="runas",WorkingDirectory=Environment.SystemDirectory});
        }
        static string Read(StreamReader input,int timeout)
        {
            var read=input.ReadLineAsync();
            if(!read.Wait(timeout))throw new TimeoutException();
            string line=read.GetAwaiter().GetResult();
            if(line==null || line.Length>8192)throw new EndOfStreamException();
            return line;
        }
        static string State(StreamReader input,StreamWriter output,CancellationToken token,TimeSpan timeout)
        {
            var pending=input.ReadLineAsync();
            var duration=Stopwatch.StartNew();
            while(!pending.Wait(100))
            {
                if(token.IsCancellationRequested || duration.Elapsed>=timeout)
                {
                    try{output.WriteLine("STOP");}catch(IOException){}
                    if(!pending.Wait(8000))throw new TimeoutException();
                    break;
                }
            }
            return pending.GetAwaiter().GetResult();
        }
        internal static Creation Observe(string path,int minutes,CancellationToken token,Action ready,Func<string,Process> launch)
        {
            if(!Allowed(path,minutes))throw new ArgumentException("仅支持应用空项和 5、10、30 分钟。");
            if(token.IsCancellationRequested)return null;
            string nonce=Guid.NewGuid().ToString("N");
            SecurityIdentifier user=Account();
            var acl=new PipeSecurity();
            acl.SetAccessRuleProtection(true,false);
            acl.AddAccessRule(new PipeAccessRule(user,PipeAccessRights.FullControl,AccessControlType.Allow));
            using(var self=Process.GetCurrentProcess())
            using(var pipe=new NamedPipeServerStream(Prefix+nonce,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,8192,8192,acl))
            using(var child=launch(Switch+" "+nonce+" "+self.Id))
            {
                if(child==null)throw new IOException("未启动追踪。");
                if(token.IsCancellationRequested)return null;
                var connection=pipe.WaitForConnectionAsync();
                var wait=Stopwatch.StartNew();
                while(!connection.Wait(100))
                {
                    if(token.IsCancellationRequested)return null;
                    if(child.HasExited || wait.Elapsed.TotalSeconds>10)throw new IOException("请使用同一 Windows 账户授权追踪。");
                }
                int pid;
                if(!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out pid) || pid!=child.Id)throw new UnauthorizedAccessException();
                using(var input=new StreamReader(pipe,Utf8,false,4096,true))
                using(var output=new StreamWriter(pipe,Utf8,4096,true){AutoFlush=true})
                {
                    if(token.IsCancellationRequested)return null;
                    output.WriteLine(user.Value);
                    output.WriteLine(minutes.ToString(CultureInfo.InvariantCulture));
                    output.WriteLine(path);
                    string state=State(input,output,token,TimeSpan.FromSeconds(15));
                    if(state=="READY")
                    {
                        if(!token.IsCancellationRequested)ready();
                        state=State(input,output,token,TimeSpan.FromMinutes(minutes));
                    }
                    if(state=="END")return null;
                    if(state=="HIT")
                    {
                        var when=DateTime.FromBinary(Int64.Parse(Read(input,3000),CultureInfo.InvariantCulture));
                        int id=Int32.Parse(Read(input,3000),CultureInfo.InvariantCulture);
                        var image=Read(input,3000);
                        return new Creation(RegistryOrigin.SafeImage(image)?image:"",id,when);
                    }
                    if(state!=null && state.StartsWith("WIN "))throw new Win32Exception(Int32.Parse(state.Substring(4),CultureInfo.InvariantCulture));
                    throw new IOException("未能完成追踪，请核对系统权限。");
                }
            }
        }

        // No settings, UI, startup tasks or scan routines are run in the elevated process.
        internal static void Worker(string[] args,Capture capture)
        {
            Guid nonce;
            int parent;
            if(args.Length!=3 || args[0]!=Switch || !Guid.TryParseExact(args[1],"N",out nonce) ||
                !Int32.TryParse(args[2],out parent) || parent<=0)return;
            try
            {
                using(var pipe=new NamedPipeClientStream(".",Prefix+nonce.ToString("N"),PipeDirection.InOut,
                    PipeOptions.Asynchronous,TokenImpersonationLevel.Identification))
                {
                    pipe.Connect(4000);
                    int owner;
                    if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out owner) || owner!=parent)return;
                    using(var peer=Process.GetProcessById(owner))
                        if(!String.Equals(peer.MainModule.FileName,Assembly.GetExecutingAssembly().Location,StringComparison.OrdinalIgnoreCase))return;
                    using(var input=new StreamReader(pipe,Utf8,false,4096,true))
                    using(var output=new StreamWriter(pipe,Utf8,4096,true){AutoFlush=true})
                    {
                        if(Read(input,5000)!=Account().Value)return;
                        int duration=Int32.Parse(Read(input,5000),CultureInfo.InvariantCulture);
                        string path=Read(input,5000);
                        if(!Allowed(path,duration))return;
                        using(var cancel=new CancellationTokenSource(TimeSpan.FromMinutes(duration)))
                        using(var found=new ManualResetEvent(false))
                        {
                            Creation first=null;
                            // STOP and loss of the foreground process both close the trace.
                            var disconnect=input.ReadLineAsync();
                            var control=Task.Run(delegate {
                                while(!cancel.IsCancellationRequested && !disconnect.IsCompleted && !found.WaitOne(100)){}
                                cancel.Cancel();
                                if(disconnect.IsFaulted)GC.KeepAlive(disconnect.Exception);
                            });
                            try
                            {
                                try
                                {
                                    capture(path,cancel.Token,()=>output.WriteLine("READY"),delegate(string image,int id,DateTime when) {
                                        if(cancel.IsCancellationRequested)return;
                                        if(Interlocked.CompareExchange(ref first,new Creation(image,id,when),null)==null)found.Set();
                                    });
                                }
                                finally {found.Set();control.GetAwaiter().GetResult();}
                                if(first==null)output.WriteLine("END");
                                else
                                {
                                    output.WriteLine("HIT");
                                    output.WriteLine(first.When.ToBinary().ToString(CultureInfo.InvariantCulture));
                                    output.WriteLine(first.Pid.ToString(CultureInfo.InvariantCulture));
                                    output.WriteLine(RegistryOrigin.SafeImage(first.Image)?first.Image:"");
                                }
                            }
                            catch(Win32Exception error){output.WriteLine("WIN "+error.NativeErrorCode);}
                            catch(Exception){output.WriteLine("ERROR");}
                        }
                    }
                }
            }
            catch(Exception){ /* Bad caller, canceled UAC or lost pipe. No standalone work. */ }
        }
    }
}
