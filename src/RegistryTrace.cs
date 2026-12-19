using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace QingJian
{
    internal static class RegistryTrace
    {
        // Microsoft-Windows-Kernel-Registry, CreateKey v0. Header bitness controls
        // the payload's pointer size, independently of the consuming program.
        static readonly Guid Provider=new Guid("70eb4f03-c1de-4f73-a051-33d13d5413bd");
        [StructLayout(LayoutKind.Sequential)]
        internal struct Record
        {
            internal ushort Size,Type,Flags,Property;
            internal int ThreadId,Pid;
            internal long Timestamp;
            internal Guid Provider;
            internal ushort Id;
            internal byte Version,Channel,Level,Opcode;
            internal ushort Task;
            internal ulong Keyword,ProcessorTime;
            internal Guid Activity;
            internal uint BufferContext;
            internal ushort ExtendedCount,Length;
            internal IntPtr Extended,Data,Context;
        }

        internal static string Target(string path,string sid)
        {
            if(!EmptyKeyScanner.IsApplicationPath(path))throw new ArgumentException("仅能追踪选定的软件注册表项。");
            return (path.StartsWith("HKLM",StringComparison.Ordinal)?@"\REGISTRY\MACHINE":@"\REGISTRY\USER\"+sid)+path.Substring(4);
        }

        // Relative events can omit BaseName. Resolve them only through a recently
        // observed parent key object in that process. Keep prefix lengths for the
        // chosen key, never a list of unrelated registry names or values.
        internal sealed class Matcher
        {
            struct Prefix { internal int Pid,Length; internal long Time; }
            readonly Dictionary<long,Prefix> parents=new Dictionary<long,Prefix>();
            readonly string target;
            internal Matcher(string target){this.target=target;}
            static long Pointer(IntPtr data,int offset,int size)
            {
                return size==8?Marshal.ReadInt64(data,offset):Marshal.ReadInt32(data,offset);
            }
            internal bool Created(ref Record r)
            {
                if(r.Provider!=Provider || r.Version!=0 || r.Pid<=0 || r.Timestamp<=0 || r.Data==IntPtr.Zero)return false;
                int flags=r.Flags&0x60;
                int size=flags==0x20?4:flags==0x40?8:0;
                if(size==0 || r.Length<size)return false;
                long parentId=Pointer(r.Data,0,size);
                if(r.Id==13 || r.Id==3){parents.Remove(parentId);return false;} // CloseKey, DeleteKey
                int offset=size*2;
                if((r.Id!=1 && r.Id!=2) || r.Length<offset+12 || (r.Length&1)!=0)return false;
                long childId=Pointer(r.Data,size,size);
                parents.Remove(childId);
                if(Marshal.ReadInt32(r.Data,offset)!=0)return false; // STATUS_SUCCESS
                int count=(r.Length-offset-8)/2;
                if(count>target.Length+4)return false;
                string names=Marshal.PtrToStringUni(IntPtr.Add(r.Data,offset+8),count);
                int split=names.IndexOf('\0');
                if(split<0 || split==count-1 || names.IndexOf('\0',split+1)!=count-1)return false;
                string parent=names.Substring(0,split),relative=names.Substring(split+1,count-split-2);
                if(parent.Length==0 && !relative.StartsWith(@"\",StringComparison.Ordinal))
                {
                    Prefix prefix;
                    if(!parents.TryGetValue(parentId,out prefix) || prefix.Pid!=r.Pid ||
                        r.Timestamp<prefix.Time || r.Timestamp-prefix.Time>TimeSpan.TicksPerMinute)return false;
                    parent=target.Substring(0,prefix.Length);
                }
                string path=(parent.Length==0?relative:parent.TrimEnd('\\')+"\\"+relative.TrimStart('\\')).TrimEnd('\\');
                if(path.Length==0 || !target.StartsWith(path,StringComparison.OrdinalIgnoreCase))return false;
                if(path.Length==target.Length)
                {
                    // CreateKey may instead have opened an existing key. Only
                    // REG_CREATED_NEW_KEY establishes a successful creation.
                    return r.Id==1 && Marshal.ReadInt32(r.Data,offset+4)==1;
                }
                if(childId!=0 && target[path.Length]=='\\')
                {
                    if(parents.Count>=256)parents.Clear();
                    parents[childId]=new Prefix{Pid=r.Pid,Length=path.Length,Time=r.Timestamp};
                }
                return false;
            }
        }

        // The same limited handle supplies the start time and executable path.
        // A PID may already have exited or been recycled by the time ETW flushes.
        internal static string Image(int pid,long timestamp)
        {
            using(var process=OpenProcess(0x1000,false,pid)) // PROCESS_QUERY_LIMITED_INFORMATION
            {
                long created,exit,kernel,user;
                if(process.IsInvalid || !GetProcessTimes(process,out created,out exit,out kernel,out user) ||
                    created>timestamp || (exit!=0 && exit<timestamp))return "";
                var text=new StringBuilder(32768);
                int size=text.Capacity;
                return QueryFullProcessImageNameW(process,0,text,ref size)?text.ToString():"";
            }
        }

        // Native EVENT_TRACE_PROPERTIES. Space for the session name follows this header.
        [StructLayout(LayoutKind.Sequential)]
        internal struct Properties
        {
            internal uint Bytes,Provider;
            internal ulong History,Time;
            internal Guid Id;
            internal uint Clock,Flags;
            internal uint BufferKB,MinBuffers,MaxBuffers,MaxFileMB,Mode,FlushSeconds,Enables,Age;
            internal uint Buffers,Free,Lost,Written,FileLost,RealLost;
            internal IntPtr Thread;
            internal uint FileOffset,NameOffset;
        }

        // EVENT_TRACE_LOGFILEW contains an EVENT_TRACE and a TRACE_LOGFILE_HEADER.
        // Keep their alignment and both native-width name pointers even though we
        // only consume EVENT_RECORD callbacks. No log file is opened or written.
        [StructLayout(LayoutKind.Sequential,Size=88)] internal struct CurrentEvent {internal long Header;}
        [StructLayout(LayoutKind.Sequential,Size=172)] internal struct Zone {internal int Bias;}
        [StructLayout(LayoutKind.Sequential)]
        internal struct Log
        {
            internal IntPtr File,Name;
            internal long Time;
            internal uint Buffers,Mode;
            internal CurrentEvent Event;
            internal long Header0,Header1,EndTime,Header3,Header4;
            internal Guid LogId;
            internal IntPtr HeaderName,HeaderFile;
            internal Zone TimeZone;
            internal long BootTime,Frequency,StartTime;
            internal uint Flags,LostBuffers;
            internal IntPtr BufferCallback;
            internal uint Size,Filled,EventsLost;
            internal IntPtr RecordCallback;
            internal uint Kernel;
            internal IntPtr Context;
        }
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        delegate void RecordHandler(ref Record item);

        internal static void Run(string path,CancellationToken token,Action ready,Action<string,int,DateTime> hit)
        {
            Run(path,token,ready,hit,new Etw());
        }
        internal static void Run(string path,CancellationToken token,Action ready,Action<string,int,DateTime> hit,Etw api)
        {
            if(token.IsCancellationRequested)return;
            if(!token.CanBeCanceled || ready==null || hit==null)throw new ArgumentException("追踪必须可以随时停止。");
            string target;
            using(var identity=WindowsIdentity.GetCurrent())target=Target(path,identity.User.Value);
            var id=Guid.NewGuid();
            string name="QingJian.Registry."+id.ToString("N");
            int offset=Marshal.SizeOf(typeof(Properties));
            var settings=new Properties{
                Bytes=(uint)(offset+2048),NameOffset=(uint)offset,Id=id,
                Flags=0x20000,Clock=2, // WNODE_FLAG_TRACED_GUID, system clock
                Mode=0x10000100, // NO_PER_PROCESSOR_BUFFERING | REAL_TIME_MODE
                BufferKB=64,MinBuffers=4,MaxBuffers=16,FlushSeconds=1};
            IntPtr buffer=Marshal.AllocHGlobal((int)settings.Bytes);
            try
            {
                Marshal.Copy(new byte[settings.Bytes],0,buffer,(int)settings.Bytes);
                Marshal.StructureToPtr(settings,buffer,false);
                IntPtr sessionName=IntPtr.Add(buffer,offset);
                Marshal.Copy(name.ToCharArray(),0,sessionName,name.Length);
                ulong session;
                Check(api.Start(out session,name,buffer));
                // Only a successful StartTrace gives ownership. Never stop a
                // different session on a name collision or access failure.
                try
                {
                    if(token.IsCancellationRequested)return;
                    Guid provider=Provider;
                    // Create, open, delete, close. No reads/writes of registry values.
                    Check(api.Enable(session,ref provider,0x7001));
                    if(token.IsCancellationRequested)return;
                    Consume(sessionName,new Matcher(target),token,ready,hit,api);
                }
                finally
                {
                    Marshal.StructureToPtr(settings,buffer,false);
                    uint stopped=api.Stop(session,buffer);
                    if(stopped!=0 && stopped!=4201)Check(stopped); // already stopped
                }
            }
            finally{Marshal.FreeHGlobal(buffer);}
        }

        static void Consume(IntPtr sessionName,Matcher matcher,CancellationToken token,Action ready,Action<string,int,DateTime> hit,Etw api)
        {
            ulong reader=0;
            int closed=0;
            long start=0;
            Exception failure=null;
            Action close=delegate{
                if(Interlocked.Exchange(ref closed,1)==0)api.Close(reader);
            };
            RecordHandler callback=delegate(ref Record item){
                try
                {
                    if(token.IsCancellationRequested || failure!=null || item.Timestamp<start || !matcher.Created(ref item))return;
                    string image=Image(item.Pid,item.Timestamp);
                    if(!token.IsCancellationRequested)hit(image,item.Pid,DateTime.FromFileTime(item.Timestamp));
                }
                catch(Exception e){failure=e;close();} // Never unwind into advapi32.
            };
            var log=new Log{Name=sessionName,Mode=0x10000000 | 0x100, // EVENT_RECORD | REAL_TIME
                RecordCallback=Marshal.GetFunctionPointerForDelegate(callback)};
            reader=api.Open(ref log);
            if(reader==(IntPtr.Size==4?UInt32.MaxValue:UInt64.MaxValue))throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                // CloseTrace wakes a blocked real-time ProcessTrace, including on
                // a quiet system with no event callback to observe cancellation.
                using(token.Register(close))
                {
                    if(token.IsCancellationRequested)return;
                    start=DateTime.UtcNow.ToFileTimeUtc();
                    ready();
                    if(token.IsCancellationRequested)return;
                    uint status=api.Process(reader);
                    if(failure!=null)throw new InvalidOperationException("读取注册表创建事件失败。",failure);
                    if(!token.IsCancellationRequested)
                    {
                        Check(status);
                        throw new InvalidOperationException("Windows 已提前结束本次追踪。");
                    }
                }
            }
            finally{close();GC.KeepAlive(callback);}
        }
        static void Check(uint error){if(error!=0)throw new Win32Exception((int)error);}

        internal class Etw
        {
            internal virtual uint Start(out ulong session,string name,IntPtr buffer){return StartTraceW(out session,name,buffer);}
            internal virtual uint Enable(ulong session,ref Guid provider,ulong keywords)
            {
                return EnableTraceEx2(session,ref provider,1,4,keywords,0,1000,IntPtr.Zero);
            }
            internal virtual ulong Open(ref Log log){return OpenTraceW(ref log);}
            internal virtual uint Process(ulong reader){return ProcessTrace(new[]{reader},1,IntPtr.Zero,IntPtr.Zero);}
            internal virtual void Close(ulong reader){CloseTrace(reader);}
            internal virtual uint Stop(ulong session,IntPtr buffer){return ControlTraceW(session,null,buffer,1);}
        }

        [DllImport("kernel32.dll")] static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int pid);
        [DllImport("kernel32.dll")] static extern bool GetProcessTimes(SafeProcessHandle process,out long created,out long exit,out long kernel,out long user);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern bool QueryFullProcessImageNameW(SafeProcessHandle process,uint flags,StringBuilder image,ref int length);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern uint StartTraceW(out ulong session,string name,IntPtr properties);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern uint ControlTraceW(ulong session,string name,IntPtr properties,uint command);
        [DllImport("advapi32.dll")]
        static extern uint EnableTraceEx2(ulong session,ref Guid provider,uint control,byte level,ulong any,ulong all,uint timeout,IntPtr parameters);
        [DllImport("advapi32.dll",ExactSpelling=true,SetLastError=true)]
        static extern ulong OpenTraceW(ref Log log);
        [DllImport("advapi32.dll")] static extern uint ProcessTrace([In] ulong[] readers,uint count,IntPtr start,IntPtr end);
        [DllImport("advapi32.dll")] static extern uint CloseTrace(ulong reader);
    }
}
