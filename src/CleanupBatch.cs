using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using System.Threading;

namespace QingJian
{
    internal sealed class VolumeDelta
    {
        readonly SortedDictionary<string,long> start=new SortedDictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        internal sealed class Measurement
        {
            internal string Drive;
            internal long Before,After,Capacity;
            internal bool Valid {get{return Before>=0 && After>=0 && Capacity>0;}}
            internal string Change
            {
                get
                {
                    if(!Valid)return "无法核对";
                    long delta=After-Before;
                    return delta==0?"无变化":(delta>0?"增加 ":"减少 ")+Format.Size(Math.Abs(delta));
                }
            }
        }
        List<Measurement> measurements;
        internal List<Measurement> Measure()
        {
            if(measurements!=null)return measurements;
            var result=new List<Measurement>();
            foreach(var pair in start)
            {
                var m=new Measurement{Drive=pair.Key,Before=pair.Value,After=-1};
                try
                {
                    var info=new DriveInfo(pair.Key);
                    m.Capacity=info.TotalSize;
                    m.After=info.AvailableFreeSpace;
                }
                catch(Exception){}
                result.Add(m);
            }
            return measurements=result;
        }
        internal VolumeDelta(IEnumerable<string> paths)
        {
            foreach(string path in paths)
            {
                if(String.IsNullOrEmpty(path) || path.Length<3 || path[1]!=':' || path[2]!='\\')continue;
                string root=path.Substring(0,3);
                if(start.ContainsKey(root))continue;
                try{start.Add(root,new DriveInfo(root).AvailableFreeSpace);}
                catch(Exception){start.Add(root,-1);}
            }
        }
        internal string Report()
        {
            var labels=Measure().Select(m=>m.Drive+" "+m.Change).ToList();
            return labels.Count==0?"未测得可用空间变化":"可用空间实测变化    "+String.Join("    ·    ",labels)+
                "。同时运行的程序和备份写入也会影响结果。";
        }
    }

    // Save a preflight inventory before the first mutation. Neither names nor
    // paths from this file are ever used as instructions to restore anything.
    internal sealed class CleanupBatch : IDisposable
    {
        [ThreadStatic] static string active;
        internal static string Active {get{return active;}}
        internal readonly string Id;
        readonly string name;
        internal static string Root {get{return Path.Combine(SafeStore.Data,"Snapshots");}}
        internal string FileName {get{return Path.Combine(Root,name);}}
        internal string Display {get{return name.Substring(0,4)+"-"+name.Substring(4,2)+"-"+name.Substring(6,2)+
            "   "+name.Substring(9,2)+":"+name.Substring(11,2)+":"+name.Substring(13,2)+"    ·    "+Id.Substring(0,8);}}
        CleanupBatch(string name,string id){this.name=name;Id=id;}
        public void Dispose(){if(active==Id)active=null;}

        static byte[] Purpose(string name,int block)
        {
            return Encoding.ASCII.GetBytes("QingJian inventory v3|"+name+"|"+block);
        }
        void WriteBlock(BinaryWriter writer,int block,string text)
        {
            byte[] record=ProtectedData.Protect(Encoding.UTF8.GetBytes(text),Purpose(name,block),DataProtectionScope.CurrentUser);
            writer.Write(record.Length);writer.Write(record);
        }
        internal static CleanupBatch Begin(string kind,IEnumerable<string> paths)
        {
            if(active!=null)throw new InvalidOperationException("已有正在处理的批次。");
            string id=Guid.NewGuid().ToString("N");
            var record=new CleanupBatch(DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+id+".qjs",id);
            SafeStore.CheckDir(Root,true);
            string temp=record.FileName+".new";
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var writer=new BinaryWriter(stream,Encoding.UTF8))
            {
                int block=0;
                var lines=new StringBuilder(kind+"\r\n");
                foreach(string line in paths)
                {
                    lines.AppendLine(line.Replace('\r',' ').Replace('\n',' '));
                    if(lines.Length<32768)continue;
                    record.WriteBlock(writer,block++,lines.ToString());
                    lines.Clear();
                }
                if(lines.Length!=0)record.WriteBlock(writer,block++,lines.ToString());
                record.WriteBlock(writer,block,"");
                writer.Flush();stream.Flush(true);
            }
            File.Move(temp,record.FileName);
            // Read every encrypted block and the end marker before enabling any mutation.
            record.Preview();
            active=id;
            return record;
        }

        internal static List<CleanupBatch> History()
        {
            var list=new List<CleanupBatch>();
            DataLocation.CheckCurrent();
            if(!Directory.Exists(Root))return list;
            SafeStore.CheckDir(Root,false);
            foreach(var file in new DirectoryInfo(Root).EnumerateFiles("*.qjs"))
            {
                string name=file.Name;
                if((file.Attributes&FileAttributes.ReparsePoint)!=0 || name.Length!=52 || name[15]!='-')continue;
                DateTime date;
                Guid id;
                if(DateTime.TryParseExact(name.Substring(0,15),"yyyyMMdd-HHmmss",System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None,out date) && Guid.TryParseExact(name.Substring(16,32),"N",out id))
                    list.Add(new CleanupBatch(name,id.ToString("N")));
            }
            return list.OrderByDescending(x=>x.name,StringComparer.Ordinal).ToList();
        }

        internal string Preview(CancellationToken token=default(CancellationToken))
        {
            DataLocation.CheckCurrent();
            SafeStore.CheckDir(Root,false);
            if((File.GetAttributes(FileName)&FileAttributes.ReparsePoint)!=0)throw new IOException("无法验证快照文件。");
            using(var stream=new FileStream(FileName,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var reader=new BinaryReader(stream,Encoding.UTF8))
            {
                if(stream.Length>256*1024*1024 || !SafeStore.SingleLink(stream))throw new IOException("快照大小或文件属性异常。");
                var preview=new StringBuilder();
                bool limited=false;
                for(int block=0; ;block++)
                {
                    token.ThrowIfCancellationRequested();
                    int length=reader.ReadInt32();
                    if(length<=0 || length>1024*1024 || length>stream.Length-stream.Position)throw new IOException("快照损坏。");
                    byte[] plain=ProtectedData.Unprotect(reader.ReadBytes(length),Purpose(name,block),DataProtectionScope.CurrentUser);
                    if(plain.Length==0)
                    {
                        if(block==0 || stream.Position!=stream.Length)throw new IOException("快照内容不完整。");
                        return preview.ToString()+(limited?"\r\n仅预览前部分清单。":"");
                    }
                    if(preview.Length<64000)preview.Append(Encoding.UTF8.GetString(plain));else limited=true;
                }
            }
        }
    }
}
