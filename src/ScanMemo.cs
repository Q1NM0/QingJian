using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace QingJian
{
    // Only negative matches for pure name + metadata rules can be reused. The live
    // walk, path protection, mutable companion files and all deletion checks stay live.
    internal sealed class ScanMemo
    {
        internal const string FileName="file-index-34.dat";
        const int Limit=8192;
        static readonly byte[] Purpose=Encoding.UTF8.GetBytes("QingJian/scan/3.4/miss/v1");
        readonly HashSet<string> before=new HashSet<string>(StringComparer.Ordinal);
        readonly List<string> next=new List<string>();
        readonly int days;
        int pass;
        long start=DateTime.UtcNow.Ticks;
        internal ScanMemo(int minDays)
        {
            days=minDays;
            try{
                var file=new FileInfo(Path.Combine(SafeStore.Data,FileName));
                if(!file.Exists || file.Length>6500000 || (file.Attributes&FileAttributes.ReparsePoint)!=0)return;
                var blob=Convert.FromBase64String(SafeStore.Read(FileName));
                using(var r=new BinaryReader(new MemoryStream(ProtectedData.Unprotect(blob,Purpose,DataProtectionScope.CurrentUser))))
                {
                    var stamp=r.ReadInt64();var round=r.ReadInt32();
                    if(stamp>start || stamp<start-TimeSpan.TicksPerDay*7 || round<1 || round>=5 || r.ReadInt32()!=days)return;
                    int count=r.ReadInt32();
                    if(count<0 || count>Limit)return;
                    for(int i=0;i<count;i++)before.Add(r.ReadString());
                    if(r.BaseStream.Position!=r.BaseStream.Length)throw new IOException();
                    pass=round;start=stamp;
                }
            }catch{before.Clear();}
        }
        internal string Stamp(FileInfo file,string kind,DateTime limit)
        {
            if(next.Count>=Limit || file.FullName.Length>=260)return null;
            var created=file.CreationTimeUtc;var modified=file.LastWriteTimeUtc;
            return String.Join("|",kind,file.FullName,(int)file.Attributes,file.Length,created.Ticks,modified.Ticks,
                created<=limit && modified<=limit?1:0);
        }
        internal bool Known(string key)
        {
            if(key==null || !before.Contains(key))return false;
            next.Add(key);return true;
        }
        internal void Miss(string key){if(key!=null && next.Count<Limit)next.Add(key);}
        internal void Save()
        {
            if(next.Count==0 && pass==0 && !File.Exists(Path.Combine(SafeStore.Data,FileName)))return;
            using(var buf=new MemoryStream())
            using(var w=new BinaryWriter(buf))
            {
                w.Write(start);w.Write(pass+1);w.Write(days);w.Write(next.Count);
                foreach(string s in next)w.Write(s);
                w.Flush();
                if(buf.Length>4500000)return;
                SafeStore.Write(FileName,Convert.ToBase64String(ProtectedData.Protect(buf.ToArray(),Purpose,DataProtectionScope.CurrentUser)));
            }
        }
    }
    internal sealed partial class ScanContext
    {
        ScanMemo memo;
        internal int ReusedFiles;
        internal void BeginFileIndex(){if(UseCache && Options.Junk && !Options.FullMatch)memo=new ScanMemo(Options.MinAgeDays);}
        internal bool SkipKnown(FileInfo f,string category,DateTime limit,out string key)
        {
            key=memo==null?null:memo.Stamp(f,category,limit);
            if(key==null || !memo.Known(key))return false;
            ReusedFiles++;CacheHits++;return true;
        }
        internal void StoreMiss(string key){if(key!=null && memo!=null)memo.Miss(key);}
        internal void FinishFileIndex()
        {
            var current=memo;memo=null;
            if(current==null || Incomplete || Cancelled || Token.IsCancellationRequested)return;
            try{current.Save();}catch{DriveLog.Add("本次没有保留增量索引，下次会重新核对。");}
        }
    }
}
