using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace QingJian
{
    // Only a confirmed, empty, ordinary HKCU software leaf may be restored across launches.
    // The text backup is compared byte for byte and never interpreted as commands or values.
    internal static class EmptyKeyRecovery
    {
        static readonly UTF8Encoding Strict=new UTF8Encoding(false,true);
        internal static bool Eligible(RegistryGuard.Undo item)
        {
            Guid id;
            return item!=null && item.Values.Count==0 && Guid.TryParseExact(item.BatchId,"N",out id) &&
                item.Original!=null && item.Original.StartsWith(@"HKCU\SOFTWARE\",StringComparison.Ordinal)
                && EmptyKeyScanner.IsApplicationPath(item.Original);
        }
        internal static bool IsElevated()
        {
            using(var user=WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator);
        }
        static string FolderName(string receipt,string batch)
        {
            string folder=Path.GetDirectoryName(receipt);
            RegistryHistory.Check(folder);
            string name=Path.GetFileName(folder);
            if(!Regex.IsMatch(name,@"\A[0-9]{8}-[0-9]{6}-[a-f0-9]{32}\z") ||
                !name.EndsWith("-"+batch,StringComparison.Ordinal) ||
                !Regex.IsMatch(Path.GetFileName(receipt),@"\A[0-9]{4,7}-空项\.qjr\z"))
                throw new IOException("无法验证还原凭据的批次。");
            return name;
        }

        static byte[] Purpose(string receipt,string batch)
        {
            return Strict.GetBytes("QingJian HKCU empty leaf 3.1|"+Environment.MachineName+"|"+
                FolderName(receipt,batch)+"|"+Path.GetFileName(receipt));
        }
        static byte[] Read(string path)
        {
            if((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.Directory))!=0)
                throw new IOException("无法核实备份属性。");
            using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(!SafeStore.SingleLink(file) || file.Length<1 || file.Length>32768)throw new IOException("备份内容异常。");
                using(var reader=new BinaryReader(file))
                {
                    int length=(int)file.Length;
                    var bytes=reader.ReadBytes(length);
                    if(bytes.Length!=length)throw new IOException("无法完整读取备份。");
                    return bytes;
                }
            }
        }
        static void VerifyBackup(string receipt,RegistryGuard.Undo item)
        {
            if(!Eligible(item))throw new IOException("此项目不允许跨启动恢复。");
            string expected="\uFEFFWindows Registry Editor Version 5.00\r\n\r\n["+RegistryGuard.FullName(item.Original)+"]\r\n\r\n";
            if(!Read(Path.ChangeExtension(receipt,".reg")).SequenceEqual(Encoding.Unicode.GetBytes(expected)))
                throw new IOException("空项备份已更改，已停止还原。");
        }

        // Called only after Windows confirms deletion. A failed receipt cannot authorize a restore.
        internal static void Record(RegistryGuard.Undo item,string reg)
        {
            if(!Eligible(item))throw new IOException("不支持此备份。");
            string receipt=Path.ChangeExtension(reg,".qjr");
            byte[] purpose=Purpose(receipt,item.BatchId);
            VerifyBackup(receipt,item);
            byte[] bytes=ProtectedData.Protect(Strict.GetBytes(item.Original),purpose,DataProtectionScope.CurrentUser);
            using(var file=new FileStream(receipt,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                file.Write(bytes,0,bytes.Length);file.Flush(true);
            }
            item.Receipt=receipt;
        }
        // Reading a completed backup for recurrence protection grants no restore authority.
        internal static string ConfirmedPath(string receipt,string batch)
        {
            byte[] purpose=Purpose(receipt,batch);
            byte[] plain=ProtectedData.Unprotect(Read(receipt),purpose,DataProtectionScope.CurrentUser);
            var item=new RegistryGuard.Undo{Original=Strict.GetString(plain),BatchId=batch,Receipt=receipt,FromDisk=true};
            VerifyBackup(receipt,item);
            return item.Original;
        }
        internal static RegistryGuard.Undo Load(string receipt,string batch)
        {
            string original=ConfirmedPath(receipt,batch);
            if(File.Exists(receipt+".done"))throw new IOException("此项已经恢复过。");
            return new RegistryGuard.Undo{Original=original,BatchId=batch,Receipt=receipt,FromDisk=true};
        }
        internal static void VerifyAgain(RegistryGuard.Undo item)
        {
            if(!Eligible(item) || IsElevated())throw new IOException("请用普通权限，在原机原账户还原本人空项。");
            var verified=Load(item.Receipt,item.BatchId);
            if(verified.Original!=item.Original)throw new IOException("备份内容已变化，未还原。");
        }
        internal static void MarkDone(RegistryGuard.Undo item)
        {
            if(item.Receipt==null)return;
            try
            {
                FolderName(item.Receipt,item.BatchId);
                using(var marker=new FileStream(item.Receipt+".done",FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    marker.Flush(true);
            }
            catch(Exception){SafeStore.Log("注册表已还原","无法标记恢复状态，请勿再次还原。");}
        }
        internal static List<RegistryGuard.Undo> InBatch(string batch,CancellationToken token,out int errors)
        {
            var result=new List<RegistryGuard.Undo>();
            errors=0;
            foreach(string folder in RegistryHistory.Directories().Where(n=>n.EndsWith("-"+batch,StringComparison.Ordinal)))
            {
                RegistryHistory.Check(folder);
                foreach(string receipt in Directory.EnumerateFiles(folder,"*.qjr"))
                {
                    token.ThrowIfCancellationRequested();
                    if(File.Exists(receipt+".done"))continue;
                    try{result.Add(Load(receipt,batch));}
                    catch(Exception){errors++;}
                }
            }
            return result;
        }
    }
}
