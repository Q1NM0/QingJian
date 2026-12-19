using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace QingJian
{
    // A recorded transition is one input to a fresh scan, never authority to remove a key.
    internal sealed class EmptyKeyReceipt
    {
        internal string Path, Registration, Name, Publisher, Location;
        internal long Written;
        internal DateTime RecordedUtc;
        const string FileName="empty-key-receipts-v1.dat";
        const int Limit=100, MaxBytes=1024*1024;
        static readonly UTF8Encoding Strict=new UTF8Encoding(false,true);
        static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
        static readonly byte[] Purpose=Strict.GetBytes("QingJian EmptyKeyReceipt v1|"+Environment.MachineName);

        static bool UninstallEntry(string key)
        {
            if(String.IsNullOrEmpty(key) || key.Length>512)return false;
            foreach(bool machine in new[]{false,true})
            foreach(bool wow in new[]{false,true})
            {
                string prefix=new LeftoverScanner.Branch(machine,wow,false).Prefix;
                if(key.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                    return UpgradeBackup.Component(key.Substring(prefix.Length));
            }
            return false;
        }
        bool Valid(DateTime now)
        {
            string expected=@"HKCU\SOFTWARE\"+Publisher+@"\"+Name;
            return UpgradeBackup.Component(Publisher) && Publisher.Length<=160 && UpgradeBackup.Component(Name) &&
                !Same.Equals(Publisher,"WOW6432Node") && !Same.Equals(Publisher,"WOWAA32Node") &&
                Same.Equals(Path,expected) && EmptyKeyScanner.IsApplicationPath(expected) &&
                UninstallEntry(Registration) && UpgradeBackup.LocalSyntax(Location) && Location.Length>3 &&
                RecordedUtc.Kind==DateTimeKind.Utc && RecordedUtc.Year>=2000 && RecordedUtc<=now &&
                Written>=new DateTime(2000,1,1,0,0,0,DateTimeKind.Utc).ToFileTimeUtc() &&
                Written<=RecordedUtc.ToFileTimeUtc();
        }

        // Read the complete authenticated file or none of it, including when a single row is invalid.
        static List<EmptyKeyReceipt> Read(DateTime now)
        {
            var result=new List<EmptyKeyReceipt>();
            string file=System.IO.Path.Combine(SafeStore.Data,FileName);
            DataLocation.CheckCurrent();
            string encoded;
            try
            {
                SafeStore.CheckDir(SafeStore.Data,false);
                if((File.GetAttributes(file)&(FileAttributes.ReparsePoint|FileAttributes.Directory|FileAttributes.Offline))!=0)
                    throw new InvalidDataException();
                using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    if(!SafeStore.SingleLink(stream) || stream.Length<1 || stream.Length>MaxBytes)
                        throw new InvalidDataException();
                    using(var reader=new BinaryReader(stream))
                        encoded=Strict.GetString(reader.ReadBytes((int)stream.Length));
                }
            }
            catch(FileNotFoundException){return result;}
            catch(DirectoryNotFoundException){return result;}
            // Frame the DPAPI blob explicitly so trailing bytes are rejected too.
            var frame=Convert.FromBase64String(encoded);
            if(frame.Length<=4 || BitConverter.ToInt32(frame,0)!=frame.Length-4 ||
                Convert.ToBase64String(frame)!=encoded)throw new InvalidDataException();
            var cipher=new byte[frame.Length-4];
            Buffer.BlockCopy(frame,4,cipher,0,cipher.Length);
            var plain=ProtectedData.Unprotect(cipher,Purpose,DataProtectionScope.CurrentUser);
            using(var input=new BinaryReader(new MemoryStream(plain,false),Strict))
            {
                int count=input.ReadInt32();
                if(count<0 || count>Limit)throw new InvalidDataException();
                var seen=new HashSet<string>(Same);
                for(int i=0;i<count;i++)
                {
                    var item=new EmptyKeyReceipt{
                        Path=input.ReadString(),Registration=input.ReadString(),Name=input.ReadString(),
                        Publisher=input.ReadString(),Location=input.ReadString(),Written=input.ReadInt64(),
                        RecordedUtc=new DateTime(input.ReadInt64(),DateTimeKind.Utc)
                    };
                    if(!item.Valid(now) || !seen.Add(item.Path))throw new InvalidDataException();
                    if(item.RecordedUtc>=now.AddDays(-90))result.Add(item);
                }
                if(input.BaseStream.Position!=input.BaseStream.Length)throw new InvalidDataException();
            }
            return result;
        }
        internal static List<EmptyKeyReceipt> Load()
        {
            lock(SafeStore.gate)
            {
                try{return Read(DateTime.UtcNow);}
                catch(Exception){return new List<EmptyKeyReceipt>();}
            }
        }
        internal static void Remember(EmptyKeyReceipt item)
        {
            if(item==null)throw new IOException("卸载核实记录无效。");
            Update(item.Path,item);
        }
        internal static void Forget(string path){Update(path,null);}

        static void Update(string path,EmptyKeyReceipt item)
        {
            lock(SafeStore.gate)
            {
                try
                {
                    var now=DateTime.UtcNow;
                    if(item!=null && (!item.Valid(now) || item.RecordedUtc<now.AddDays(-90)))throw new InvalidDataException();
                    var rows=Read(now);
                    if(rows.RemoveAll(r=>Same.Equals(r.Path,path))==0 && item==null)return;
                    if(item!=null)rows.Insert(0,item);
                    using(var stream=new MemoryStream())
                    using(var output=new BinaryWriter(stream,Strict))
                    {
                        output.Write(Math.Min(rows.Count,Limit));
                        foreach(var row in rows.OrderByDescending(r=>r.RecordedUtc).Take(Limit))
                        {
                            output.Write(row.Path);output.Write(row.Registration);output.Write(row.Name);
                            output.Write(row.Publisher);output.Write(row.Location);output.Write(row.Written);
                            output.Write(row.RecordedUtc.Ticks);
                        }
                        output.Flush();
                        var bytes=ProtectedData.Protect(stream.ToArray(),Purpose,DataProtectionScope.CurrentUser);
                        var encoded=Convert.ToBase64String(BitConverter.GetBytes(bytes.Length).Concat(bytes).ToArray());
                        if(encoded.Length>MaxBytes)throw new InvalidDataException();
                        SafeStore.Write(FileName,encoded);
                    }
                }
                catch(Exception ex){throw new IOException("无法安全更新卸载核实记录。",ex);}
            }
        }
    }
}
