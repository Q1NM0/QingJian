using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace QingJian
{
    // This index is a hint for display only. No mutation path consumes it as proof.
    // We always enumerate the tree and open candidates using the scanner's own safety checks.
    internal sealed class DigestIndex
    {
        const int Capacity=8192, Block=4096, Sample=3*Block;
        const string Name="digest-v3.dat";
        static readonly byte[] purpose=Encoding.UTF8.GetBytes("QingJian SHA256 index v3");
        readonly Dictionary<string,string> known=new Dictionary<string,string>();
        readonly Queue<string> order=new Queue<string>();
        readonly ScanControl progress;
        readonly long budget;
        internal long Remaining {get{return budget-progress.ReadBytes;}}
        bool changed;
        [StructLayout(LayoutKind.Sequential)]
        struct Basic
        {
            public long Created, Access, Written, Change;
            public uint Attributes;
        }
        [StructLayout(LayoutKind.Sequential,Pack=4)]
        struct Identity
        {
            public uint Flags;
            public long Created, Access, Written;
            public uint Volume, High, Low, Links, IdHigh, IdLow;
        }
        [DllImport("kernel32.dll")]static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int kind,out Basic info,int length);
        [DllImport("kernel32.dll")]static extern bool GetFileInformationByHandle(SafeFileHandle handle,out Identity info);

        internal DigestIndex(ScanControl control,long limit)
        {
            progress=control;
            budget=limit;
            if(!progress.UseCache)return;
            try
            {
                DataLocation.CheckCurrent();
                var f=new FileInfo(Path.Combine(SafeStore.Data,Name));
                if(!f.Exists || f.Length>2*1024*1024 || (f.Attributes&FileAttributes.ReparsePoint)!=0)return;
                var bytes=ProtectedData.Unprotect(Convert.FromBase64String(SafeStore.Read(Name)),purpose,DataProtectionScope.CurrentUser);
                using(var reader=new StringReader(Encoding.ASCII.GetString(bytes)))
                {
                    string row;
                    while(order.Count<Capacity && (row=reader.ReadLine())!=null)
                    {
                        if(row.Length!=128 || !row.All(Uri.IsHexDigit))continue;
                        var key=row.Substring(0,64);
                        if(known.ContainsKey(key))continue;
                        known.Add(key,row.Substring(64));
                        order.Enqueue(key);
                    }
                }
            }
            catch(Exception){known.Clear();order.Clear();}
        }

        internal void Save()
        {
            try
            {
                if(!changed || !progress.UseCache || progress.Token.IsCancellationRequested)return;
                // Fixed-width ASCII rows, same on-disk representation without a
                // concatenated UTF-16 string or temporary copies of each row.
                var data=new byte[order.Count*129-1];
                int offset=0;
                foreach(var key in order)
                {
                    if(offset>0)data[offset++]=(byte)'\n';
                    offset+=Encoding.ASCII.GetBytes(key,0,64,data,offset);
                    offset+=Encoding.ASCII.GetBytes(known[key],0,64,data,offset);
                }
                SafeStore.Write(Name,Convert.ToBase64String(ProtectedData.Protect(data,purpose,DataProtectionScope.CurrentUser)));
            }
            catch(Exception){} // An unwritable cache must never invalidate scan results.
            finally{changed=false;known.Clear();order.Clear();buffers.Clear();sampleBuffer=null;}
        }

        static string Hex(byte[] data) {return BitConverter.ToString(data).Replace("-","");}
        static string Stamp(FileStream stream,string path,string sample)
        {
            Identity id;
            Basic b;
            if(!GetFileInformationByHandle(stream.SafeFileHandle,out id) || id.Links!=1 ||
                !GetFileInformationByHandleEx(stream.SafeFileHandle,0,out b,Marshal.SizeOf(typeof(Basic))) ||
                b.Change<=0 || (id.IdLow==0 && id.IdHigh==0))return null;
            string text=String.Join("|",path,id.Volume,id.IdHigh,id.IdLow,stream.Length,b.Created,b.Written,b.Change,sample);
            using(var sha=new SHA256Cng())return Hex(sha.ComputeHash(Encoding.Unicode.GetBytes(text)));
        }

        byte[] sampleBuffer;
        string Fingerprint(FileStream input)
        {
            // Sampling is serial and each read fills all three blocks.
            var data=sampleBuffer??(sampleBuffer=new byte[Sample]);
            for(int position=0;position<3;position++)
            {
                progress.Checkpoint();
                input.Position=(input.Length-Block)/2*position;
                int offset=position*Block,end=offset+Block;
                while(offset<end)
                {
                    int n=input.Read(data,offset,end-offset);
                    if(n==0)throw new EndOfStreamException();
                    offset+=n;
                }
            }
            using(var sha=new SHA256Cng())return Hex(sha.ComputeHash(data));
        }

        sealed class Candidate<T>
        {
            internal T File;
            internal string Path,Sample,Key,Hash;
            internal Exception Failure;
        }

        // Inputs are one same-size group, ordered by the caller. Reserve all reads
        // serially before dispatch, so the byte cap also holds under cancellation.
        internal Dictionary<T,string> Compare<T>(IList<T> files,long size,Func<T,string> path,Func<T,FileStream> open,
            Action<T,Exception> failed,Action<T> limited)
        {
            var all=new List<Candidate<T>>(files.Count);
            var counts=new Dictionary<string,int>();
            var result=new Dictionary<T,string>();
            bool sample=size>=256*1024 && (Remaining-(long)Sample*files.Count)/2>=size;
            foreach(var file in files)
            {
                progress.Checkpoint();
                var entry=new Candidate<T>{File=file,Path=path(file),Sample=""};
                if(sample)
                {
                    if(Remaining<Sample){limited(file);progress.Compared++;continue;}
                    Interlocked.Add(ref progress.ReadBytes,Sample);
                    try
                    {
                        using(var stream=open(file))
                        {
                            entry.Sample=Fingerprint(stream);
                            if(progress.UseCache)entry.Key=Stamp(stream,entry.Path,entry.Sample);
                        }
                    }
                    catch(OperationCanceledException){throw;}
                    catch(Exception e){failed(file,e);progress.Compared++;continue;}
                }
                all.Add(entry);
                int n;counts.TryGetValue(entry.Sample,out n);counts[entry.Sample]=n+1;
            }
            var queue=new List<Candidate<T>>();
            foreach(var entry in all)
            {
                if(counts[entry.Sample]<2){progress.Filtered++;progress.Compared++;continue;}
                if(entry.Key!=null && known.TryGetValue(entry.Key,out entry.Hash))
                {
                    progress.CacheHits++;
                    progress.Compared++;
                    result.Add(entry.File,entry.Hash);
                }
                else if(size>Remaining){limited(entry.File);progress.Compared++;}
                else
                {
                    Interlocked.Add(ref progress.ReadBytes,size);
                    queue.Add(entry);
                }
            }
            Action<Candidate<T>> compute=entry=>{
                try
                {
                    progress.Checkpoint();
                    using(var input=open(entry.File))
                    {
                        if(entry.Key!=null && Stamp(input,entry.Path,entry.Sample)!=entry.Key)
                            throw new IOException("比对过程中内容已变化。");
                        entry.Hash=Digest(input,progress);
                    }
                }
                catch(OperationCanceledException){throw;}
                catch(Exception ex){entry.Failure=ex;}
                finally{Interlocked.Increment(ref progress.Compared);}
            };
            // Avoid competing reads on a single drive or on smaller machines.
            int workers=progress.ActiveWorkers;
            if(queue.Count>=2 && workers>1 && size>=1048576 &&
                queue.Any(x=>x.Path[0]!=queue[0].Path[0]))
            {
                var drives=queue.GroupBy(e=>Char.ToUpperInvariant(e.Path[0]));
                var serial=new object();
                Parallel.ForEach(drives,new ParallelOptions{MaxDegreeOfParallelism=workers,CancellationToken=progress.Token},
                    drive=>{
                        // Respect a pressure change within a long same-size group.
                        // In-flight reads finish normally, new work becomes serial.
                        foreach(var item in drive)
                            if(progress.ActiveWorkers>1)compute(item);
                            else lock(serial)compute(item);
                    });
            }
            else foreach(var entry in queue)compute(entry);
            foreach(var entry in queue)
            {
                if(entry.Failure!=null){failed(entry.File,entry.Failure);continue;}
                result.Add(entry.File,entry.Hash);
                if(entry.Key==null || known.ContainsKey(entry.Key))continue;
                if(order.Count==Capacity)known.Remove(order.Dequeue());
                known.Add(entry.Key,entry.Hash);order.Enqueue(entry.Key);
                changed=true;
            }
            return result;
        }

        // Buffers belong to the scan, not to long-lived pool threads.
        readonly Stack<byte[]> buffers=new Stack<byte[]>();
        string Digest(FileStream stream,ScanControl progress)
        {
            byte[] buffer;
            lock(buffers)buffer=buffers.Count==0?new byte[Economy.LowSpec?64*1024:128*1024]:buffers.Pop();
            try{return Digest(stream,progress,buffer);}
            finally{lock(buffers)buffers.Push(buffer);}
        }
        static string Digest(FileStream stream,ScanControl progress,byte[] buffer)
        {
            using(var sha=new SHA256Cng())
            {
                long left=stream.Length;
                int reads=0;
                while(left>0)
                {
                    progress.Checkpoint();
                    int n=stream.Read(buffer,0,(int)Math.Min(left,buffer.Length));
                    if(n==0)throw new EndOfStreamException();
                    left-=n;
                    sha.TransformBlock(buffer,0,n,buffer,0);
                    progress.AfterRead(++reads);
                }
                sha.TransformFinalBlock(buffer,0,0);
                return Hex(sha.Hash);
            }
        }
    }
}
