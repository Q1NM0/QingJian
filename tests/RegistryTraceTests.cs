using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace QingJian
{
    // Synthetic EVENT_RECORD payloads only. Do not create a key or enable a provider here.
    internal static class RegistryTraceTests
    {
        const string User=@"HKCU\SOFTWARE\Sample\Extension";
        const string Sid="S-1-5-21-100-200-300-1001";
        const string Base=@"\REGISTRY\USER\"+Sid+@"\Software\Sample";
        const string Machine=@"HKLM\SOFTWARE\WOW6432Node\Sample";
        static int checks;
        static void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException(label);
            checks++;
        }
        static bool Accepts(string path,string parent,string relative,int disposition,int bits=64,
            int status=0,ushort id=1,byte version=0,int truncate=0,bool other=false,
            RegistryTrace.Matcher matcher=null,int parentId=0,int objectId=0,int pid=912)
        {
            // Kernel-Registry/CreateKey v0 has two pointers, two ULONGs, then two UTF-16 strings.
            byte[] names=Encoding.Unicode.GetBytes(parent+"\0"+relative+"\0");
            int offset=bits/4;
            byte[] data=new byte[offset+8+names.Length];
            BitConverter.GetBytes(parentId).CopyTo(data,0);
            BitConverter.GetBytes(objectId).CopyTo(data,offset/2);
            BitConverter.GetBytes(status).CopyTo(data,offset);
            BitConverter.GetBytes(disposition).CopyTo(data,offset+4);
            names.CopyTo(data,offset+8);
            var pin=GCHandle.Alloc(data,GCHandleType.Pinned);
            try
            {
                var item=new RegistryTrace.Record{
                    Provider=other?Guid.Empty:new Guid("70eb4f03-c1de-4f73-a051-33d13d5413bd"),
                    Flags=(ushort)bits,Id=id,Version=version,Pid=pid,Timestamp=DateTime.UtcNow.ToFileTimeUtc(),
                    Data=pin.AddrOfPinnedObject(),Length=checked((ushort)(data.Length-truncate))};
                return (matcher??new RegistryTrace.Matcher(RegistryTrace.Target(path,Sid))).Created(ref item);
            }
            finally{pin.Free();}
        }
        sealed class Events : RegistryTrace.Etw
        {
            internal string Fail="";
            internal readonly CancellationTokenSource Cancel=new CancellationTokenSource();
            internal int Closed,Stopped;
            internal bool Ready;
            internal override uint Start(out ulong session,string name,IntPtr buffer)
            {
                var p=(RegistryTrace.Properties)Marshal.PtrToStructure(buffer,typeof(RegistryTrace.Properties));
                Check(name.StartsWith("QingJian.Registry.") && p.NameOffset>=116 && p.NameOffset+name.Length*2+2<=p.Bytes,
                    "dedicated session and sized name area");
                Check(Marshal.PtrToStringUni(IntPtr.Add(buffer,(int)p.NameOffset))==name,"owned session name is present");
                Check(p.FileOffset==0 && p.Mode==0x10000100 && p.Clock==2 && p.FlushSeconds==1,"system time, real-time only");
                session=97;
                return Fail=="start"?183u:0;
            }
            internal override uint Enable(ulong session,ref Guid provider,ulong keywords)
            {
                Check(session==97 && provider==new Guid("70eb4f03-c1de-4f73-a051-33d13d5413bd") && keywords==0x7001,
                    "only create and parent-key lifecycle keywords");
                return Fail=="enable"?5u:0;
            }
            internal override ulong Open(ref RegistryTrace.Log log)
            {
                Check(log.Mode==0x10000100 && log.File==IntPtr.Zero && log.RecordCallback!=IntPtr.Zero,"realtime records");
                if(Fail=="open")throw new System.ComponentModel.Win32Exception(5);
                return 52;
            }
            internal override uint Process(ulong reader)
            {
                Check(Ready && reader==52,"reader starts after ready");
                if(Fail=="process")return 6;
                Cancel.Cancel();
                Check(Closed==1,"cancellation wakes blocked real-time reader");
                return 0;
            }
            internal override void Close(ulong reader){Check(reader==52,"only close owned reader");Closed++;}
            internal override uint Stop(ulong session,IntPtr properties){Check(session==97,"only stop owned session");Stopped++;return 0;}
        }
        static void Lifetime(string fail,int closed,int stopped)
        {
            var events=new Events{Fail=fail};
            bool failed=false;
            using(events.Cancel)
            {
                try
                {
                    RegistryTrace.Run(User,events.Cancel.Token,delegate{
                        if(fail=="ready")throw new System.ComponentModel.Win32Exception(6);
                        events.Ready=true;
                    },delegate{throw new InvalidOperationException("unexpected hit");},events);
                }
                catch(System.ComponentModel.Win32Exception){failed=true;}
                Check(failed==(fail!="") && events.Closed==closed && events.Stopped==stopped,"owned resources released once: "+fail);
            }
        }
        static int Main()
        {
            try
            {
                Check(Accepts(User,Base,"Extension",1),"new key under the same user");
                Check(!Accepts(User,Base,"Extension",2),"open existing key does not establish creation");
                var m=new RegistryTrace.Matcher(RegistryTrace.Target(User,Sid));
                Check(!Accepts(User,"",Base,0,id:2,matcher:m,objectId:13),"opening a parent is not a hit");
                Check(Accepts(User,"","Extension",1,matcher:m,parentId:13),"resolve a relative key under an observed parent");
                Check(!Accepts(User,"","Extension",1,matcher:m,parentId:13,pid:913),"parent from a different process");
                Check(!Accepts(User,"","",0,id:13,matcher:m,parentId:13),"close is not a creation");
                Check(!Accepts(User,"","Extension",1,matcher:m,parentId:13),"closed parent must not be reused");
                Check(!Accepts(User,"","Extension",1),"missing parent is not a match");
                Check(Accepts(User,"",Base+@"\Extension",1,32),"explicit full name with 32-bit pointers");
                Check(Accepts(Machine,@"\registry\machine\software\wow6432node","sample",1),"machine key path");
                Check(!Accepts(Machine,@"\registry\machine\software","sample",1),"distinct machine view");
                Check(!Accepts(User,Base.Replace("1001","1002"),"Extension",1),"different user");
                Check(!Accepts(User,Base+"_Classes","Extension",1),"different base");
                Check(!Accepts(User,Base,"Extension2",1),"same prefix is not the same key");
                Check(!Accepts(User,Base,"Extension",1,status:5),"failed operation");
                Check(!Accepts(User,Base,"Extension",0),"unknown disposition");
                Check(!Accepts(User,Base,"Extension",1,id:2),"OpenKey is not CreateKey");
                Check(!Accepts(User,Base,"Extension",1,id:5),"setting a value is not creating a key");
                Check(!Accepts(User,Base,"Extension",1,version:1),"unknown schema");
                Check(!Accepts(User,Base,"Extension",1,other:true),"unrelated provider");
                Check(!Accepts(User,Base,"Extension",1,truncate:1),"odd payload length");
                Check(!Accepts(User,Base,"Extension",1,truncate:2),"missing terminator");
                Check(!Accepts(User,Base,"Extension\0",1),"extra strings");
                Check(!Accepts(User,Base,"Extension",1,pid:0),"unknown process id");
                bool denied=false;
                try{RegistryTrace.Target(@"HKLM\SYSTEM\Sample",Sid);}catch(ArgumentException){denied=true;}
                Check(denied,"outside application scope");
                bool wide=IntPtr.Size==8;
                Check(Marshal.OffsetOf(typeof(RegistryTrace.Record),"Length").ToInt32()==86 &&
                    Marshal.OffsetOf(typeof(RegistryTrace.Record),"Data").ToInt32()==(wide?96:92),"EVENT_RECORD data offsets");
                Check(Marshal.SizeOf(typeof(RegistryTrace.Log))==(wide?448:416) &&
                    Marshal.OffsetOf(typeof(RegistryTrace.Log),"RecordCallback").ToInt32()==(wide?424:400),"EVENT_TRACE_LOGFILEW layout");
                Check(Marshal.OffsetOf(typeof(RegistryTrace.Properties),"NameOffset").ToInt32()==(wide?116:112),
                    "EVENT_TRACE_PROPERTIES layout");
                Lifetime("",1,1);
                Lifetime("start",0,0);
                Lifetime("enable",0,1);
                Lifetime("open",0,1);
                Lifetime("ready",1,1);
                Lifetime("process",1,1);
                var cancelled=new CancellationToken(true);
                bool ready=false,hit=false;
                RegistryTrace.Run(User,cancelled,delegate{ready=true;},delegate{hit=true;});
                Check(!ready && !hit,"cancelled request creates no session");
                using(var self=System.Diagnostics.Process.GetCurrentProcess())
                {
                    Check(RegistryTrace.Image(self.Id,DateTime.UtcNow.ToFileTimeUtc()).EndsWith(".exe",StringComparison.OrdinalIgnoreCase),
                        "query only our test executable through a limited process handle");
                    Check(RegistryTrace.Image(self.Id,1)=="","PID started later than event must not be attributed");
                }
                Console.WriteLine("Registry trace checks passed: "+checks);
                return 0;
            }
            catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
