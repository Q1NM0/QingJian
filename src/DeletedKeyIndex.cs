using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace QingJian
{
    // Veto only. Previous successful deletion never grants permission to remove or restore.
    internal sealed class DeletedKeyIndex
    {
        sealed class Entry
        {
            internal int Count;
            internal DateTime Last;
            internal bool Restored;
        }
        static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
        static readonly Regex LogPath=new Regex(
            @"\A(.{1,2048}?)    [a-z]:\\.{1,246}\\Backups\\([0-9]{8}-[0-9]{6}-(?:[a-f0-9]{8}|[a-f0-9]{32})\\[0-9]{4,7}-空项\.reg)\z",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        readonly Dictionary<string,Entry> rows=new Dictionary<string,Entry>(Same);
        bool incomplete;

        internal DeletedKeyIndex(){}
        internal DeletedKeyIndex(string path,DateTime removed,bool restored){Add(path,removed,restored);}
        void Add(string path,DateTime when,bool restored)
        {
            Entry entry;
            if(!rows.TryGetValue(path,out entry))rows.Add(path,entry=new Entry());
            entry.Count++;
            if(when>=entry.Last)
            {
                entry.Restored=restored || (entry.Restored && when==entry.Last);
                entry.Last=when;
            }
        }
        static bool Exists(string path,bool directory)
        {
            FileAttributes flags;
            try{flags=File.GetAttributes(path);}
            catch(FileNotFoundException){return false;}
            catch(DirectoryNotFoundException){return false;}
            if((flags&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0 ||
                ((flags&FileAttributes.Directory)!=0)!=directory)throw new IOException();
            return true;
        }
        sealed class Record
        {
            internal string Path;
            internal DateTime Time;
            internal bool Restored;
        }
        // Only the final "注册表备份" event follows a successful transaction. A .reg file
        // alone may have been written before a rollback. Never open paths from the log.
        void Operations(Dictionary<string,Record> log,CancellationToken token)
        {
            string file=Path.Combine(SafeStore.Data,"operations.tsv");
            if(!Exists(file,false))return;
            var recent=new Dictionary<string,Record>(Same);
            using(var input=File.OpenRead(file))
            {
                if(input.Length>16*1024*1024 || !SafeStore.SingleLink(input))throw new IOException();
                using(var reader=new StreamReader(input,new UTF8Encoding(false,true),false))
                {
                    string line;
                    while((line=reader.ReadLine())!=null)
                    {
                        token.ThrowIfCancellationRequested();
                        if(!line.Contains("\t注册表备份\t") && !line.Contains("\t还原注册表\t"))continue;
                        var fields=line.Split('\t');
                        DateTime when;
                        if(fields.Length!=4 || fields[2]!="0" || !DateTime.TryParseExact(fields[0],"yyyy-MM-dd HH:mm:ss",
                            CultureInfo.InvariantCulture,DateTimeStyles.None,out when)){incomplete=true;continue;}
                        Record record;
                        if(fields[1]=="还原注册表")
                        {
                            if(recent.TryGetValue(fields[3],out record))record.Restored=true;
                            continue;
                        }
                        if(fields[1]!="注册表备份" || fields[3].EndsWith("-卸载残留.reg",StringComparison.OrdinalIgnoreCase))continue;
                        var match=LogPath.Match(fields[3]);
                        string key=match.Groups[1].Value,identity=match.Groups[2].Value;
                        if(!match.Success || !EmptyKeyScanner.IsApplicationPath(key)){incomplete=true;continue;}
                        if(log.TryGetValue(identity,out record))
                        {
                            if(!Same.Equals(record.Path,key))incomplete=true;
                            continue;
                        }
                        if(log.Count>=16384)throw new IOException();
                        recent[key]=log[identity]=new Record{Path=key,Time=when};
                    }
                }
            }
        }
        void Receipts(Dictionary<string,Record> log,CancellationToken token)
        {
            string root=RegistryGuard.Backups;
            if(!Exists(root,true))return;
            int folders=0,files=0;
            foreach(string folder in Directory.EnumerateDirectories(root))
            {
                token.ThrowIfCancellationRequested();
                if(++folders>512)throw new IOException();
                string name=Path.GetFileName(folder);
                if(!Regex.IsMatch(name,@"\A[0-9]{8}-[0-9]{6}-[a-f0-9]{32}\z"))continue;
                if(!Exists(folder,true))throw new IOException();
                string batch=name.Substring(16);
                foreach(string receipt in Directory.EnumerateFiles(folder,"*.qjr"))
                {
                    token.ThrowIfCancellationRequested();
                    if(++files>1024)throw new IOException();
                    try
                    {
                        string path=EmptyKeyRecovery.ConfirmedPath(receipt,batch);
                        string marker=receipt+".done";
                        bool restored=Exists(marker,false);
                        if(restored)
                            using(var f=File.OpenRead(marker))
                                if(!SafeStore.SingleLink(f) || f.Length!=0)throw new IOException();
                        string identity=Path.Combine(name,Path.GetFileNameWithoutExtension(receipt)+".reg");
                        // A move to a new data directory may change file timestamps.
                        DateTime when=File.GetLastWriteTime(receipt);
                        Record record;
                        if(log.TryGetValue(identity,out record))
                        {
                            log.Remove(identity);
                            if(!Same.Equals(record.Path,path))incomplete=true;
                            else {restored|=record.Restored;when=record.Time;}
                        }
                        Add(path,when,restored);
                    }
                    catch(OperationCanceledException){throw;}
                    catch(Exception){incomplete=true;}
                }
            }
        }
        internal static DeletedKeyIndex Read(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var result=new DeletedKeyIndex();
            try
            {
                DataLocation.CheckCurrent();
                try{UpgradeBackup.RequireLocal(SafeStore.Data,true);}
                catch(FileNotFoundException){return result;}
                catch(DirectoryNotFoundException){return result;}
                var log=new Dictionary<string,Record>(Same);
                try{result.Operations(log,token);}
                catch(OperationCanceledException){throw;}
                catch(Exception){result.incomplete=true;}
                try{result.Receipts(log,token);}
                catch(OperationCanceledException){throw;}
                catch(Exception){result.incomplete=true;}
                foreach(var record in log.Values)result.Add(record.Path,record.Time,record.Restored);
            }
            catch(OperationCanceledException){throw;}
            catch(Exception){result.incomplete=true;}
            return result;
        }
        internal DateTime? LastRemoval(string path)
        {
            Entry row;
            return !incomplete && rows.TryGetValue(path,out row) && !row.Restored?(DateTime?)row.Last:null;
        }
        internal string Explain(string path,out string badge)
        {
            Entry row;
            if(rows.TryGetValue(path,out row))
            {
                badge=row.Restored?"已还原":"再次出现";
                return "轻检有 "+row.Count+" 次删除该空项的记录，最近一次在 "+row.Last.ToString("yyyy-MM-dd HH:mm:ss")+"。"+
                    (row.Restored?"有还原记录，已保护。":"同一路径再次出现，可能被程序使用或由用户还原，已保护。");
            }
            if(incomplete)
            {
                badge="待核实";
                return "删除与还原记录未能完整核实，已暂时保留。";
            }
            badge="";
            return "";
        }
    }
}
