using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace QingJian
{
    // Only negative matches for pure name + metadata rules can be reused. The live
    // walk, path protection, mutable companion files and all deletion checks stay live.
    internal sealed class ScanMemo : IDisposable
    {
        internal const string FileName="file-index-34.dat";
        const int Limit=8192;
        // Earlier versions retained two complete text keys per match. Keep only
        // the 32-byte digest, including on disk. A v1 index simply costs one full pass.
        static readonly byte[] Purpose=Encoding.UTF8.GetBytes("QingJian/scan/3.4/miss/v2");
        internal struct Key : IEquatable<Key>
        {
            readonly long a,b,c,d;
            internal Key(BinaryReader r){a=r.ReadInt64();b=r.ReadInt64();c=r.ReadInt64();d=r.ReadInt64();}
            internal Key(byte[] h){a=BitConverter.ToInt64(h,0);b=BitConverter.ToInt64(h,8);c=BitConverter.ToInt64(h,16);d=BitConverter.ToInt64(h,24);}
            internal void Write(BinaryWriter w){w.Write(a);w.Write(b);w.Write(c);w.Write(d);}
            internal bool Valid{get{return (a|b|c|d)!=0;}}
            public bool Equals(Key x){return a==x.a && b==x.b && c==x.c && d==x.d;}
            public override bool Equals(object obj){return obj is Key && Equals((Key)obj);}
            public override int GetHashCode(){return a.GetHashCode();}
        }
        readonly HashSet<Key> before=new HashSet<Key>();
        readonly List<Key> next=new List<Key>();
        // File and app-cache enumeration are sequential within each scan.
        readonly MemoryStream buffer=new MemoryStream(1024);
        readonly BinaryWriter writer;
        readonly SHA256 sha;
        readonly int days;
        int pass;
        long start=DateTime.UtcNow.Ticks;
        internal ScanMemo(int minDays)
        {
            days=minDays;
            writer=new BinaryWriter(buffer,new UTF8Encoding(false,true));
            sha=new SHA256Cng();
            try{
                var file=new FileInfo(Path.Combine(SafeStore.Data,FileName));
                if(!file.Exists || file.Length>360000 || (file.Attributes&FileAttributes.ReparsePoint)!=0)return;
                var blob=Convert.FromBase64String(SafeStore.Read(FileName));
                using(var r=new BinaryReader(new MemoryStream(ProtectedData.Unprotect(blob,Purpose,DataProtectionScope.CurrentUser))))
                {
                    var stamp=r.ReadInt64();var round=r.ReadInt32();
                    if(stamp>start || stamp<start-TimeSpan.TicksPerDay*7 || round<1 || round>=5 || r.ReadInt32()!=days)return;
                    int count=r.ReadInt32();
                    if(count<0 || count>Limit)return;
                    if(r.BaseStream.Length-r.BaseStream.Position!=count*32)return;
                    next.Capacity=count;
                    for(int i=0;i<count;i++)before.Add(new Key(r));
                    pass=round;start=stamp;
                }
            }catch{before.Clear();}
        }
        public void Dispose(){sha.Dispose();writer.Dispose();}
        internal Key Stamp(FileInfo file,string kind,DateTime limit)
        {
            if(next.Count>=Limit || file.FullName.Length>=260)return default(Key);
            var created=file.CreationTimeUtc;var modified=file.LastWriteTimeUtc;
            try
            {
                buffer.Position=0;
                writer.Write(kind);writer.Write(file.FullName);writer.Write((int)file.Attributes);
                writer.Write(file.Length);writer.Write(created.Ticks);writer.Write(modified.Ticks);
                writer.Write(created<=limit && modified<=limit);
                return new Key(sha.ComputeHash(buffer.GetBuffer(),0,(int)buffer.Position));
            }
            catch(EncoderFallbackException){return default(Key);}
            catch(CryptographicException){return default(Key);}
        }
        internal bool Known(Key key)
        {
            if(!key.Valid || !before.Contains(key))return false;
            next.Add(key);return true;
        }
        internal void Miss(Key key){if(key.Valid && next.Count<Limit)next.Add(key);}
        internal void Save()
        {
            if(next.Count==0 && pass==0 && !File.Exists(Path.Combine(SafeStore.Data,FileName)))return;
            using(var buf=new MemoryStream(20+next.Count*32))
            using(var w=new BinaryWriter(buf))
            {
                w.Write(start);w.Write(pass+1);w.Write(days);w.Write(next.Count);
                foreach(Key k in next)k.Write(w);
                w.Flush();
                if(buf.Length!=buf.Capacity)throw new IOException("索引长度不符。");
                SafeStore.Write(FileName,Convert.ToBase64String(ProtectedData.Protect(buf.GetBuffer(),Purpose,DataProtectionScope.CurrentUser)));
            }
        }
    }
    internal sealed partial class ScanContext
    {
        ScanMemo memo;
        internal int ReusedFiles;
        internal void BeginFileIndex()
        {
            if(!UseCache || !Options.Junk || Options.FullMatch || Token.IsCancellationRequested)return;
            try{memo=new ScanMemo(Options.MinAgeDays);}
            catch(CryptographicException){DriveLog.Add("索引不可用，已改为完整核对。");}
        }
        internal bool SkipKnown(FileInfo f,string category,DateTime limit,out ScanMemo.Key key)
        {
            key=memo==null?default(ScanMemo.Key):memo.Stamp(f,category,limit);
            if(memo==null || !memo.Known(key))return false;
            ReusedFiles++;CacheHits++;return true;
        }
        internal void StoreMiss(ScanMemo.Key key){if(memo!=null)memo.Miss(key);}
        internal void FinishFileIndex()
        {
            var current=memo;memo=null;
            if(current==null)return;
            using(current)
            {
                if(Incomplete || Cancelled || Token.IsCancellationRequested)return;
                try{current.Save();}catch{DriveLog.Add("本次没有保留增量索引，下次会重新核对。");}
            }
        }
    }
}
