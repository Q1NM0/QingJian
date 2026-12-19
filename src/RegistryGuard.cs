using System;
using System.IO;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Collections.Generic;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace QingJian
{
    internal sealed class RegistryGuard
    {
        internal static string Backups
        {
            get
            {
                string local = SafeStore.Data;
                if (String.IsNullOrEmpty(local) || local.Length < 3 || local[1] != ':' ||
                    new DriveInfo(local.Substring(0,3)).DriveType != DriveType.Fixed)
                    throw new IOException("未找到本地备份目录");
                return Path.Combine(local, "Backups");
            }
        }

        internal static string OpenBackups()
        {
            DataLocation.CheckCurrent();
            string path = Backups;
            string current = Path.GetPathRoot(path);
            foreach (string segment in path.Substring(current.Length).Split('\\'))
            {
                current = Path.Combine(current, segment);
                Directory.CreateDirectory(current);
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("备份目录包含链接，已停止写入");
            }
            return path;
        }

        string batch;
        int index;
        internal string Batch { get { return batch; } }
        internal string LastBackup { get; private set; }
        internal Undo LastUndo {get;private set;}
        // Value-bearing backups are only restored from this process's original snapshot.
        // Never interpret a .reg file as commands.
        internal sealed class Undo
        {
            internal string Original,BatchId,Receipt;
            internal bool FromDisk;
            internal List<Tuple<string,int,byte[]>> Values=new List<Tuple<string,int,byte[]>>();
            public override string ToString(){return Original;}
            internal void Restore()
            {
                FullName(Original);
                if(FromDisk)EmptyKeyRecovery.VerifyAgain(this);
                using(var tx=CreateTransaction(IntPtr.Zero,IntPtr.Zero,0,0,0,0,null))
                {
                    if(tx.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
                    Stage(tx);
                    if(!CommitTransaction(tx))throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                EmptyKeyRecovery.MarkDone(this);
            }
            internal void Stage(SafeFileHandle tx)
            {
                var hive=Original.StartsWith("HKCU\\",StringComparison.Ordinal)?RegistryHive.CurrentUser:RegistryHive.LocalMachine;
                using(var root=new SafeRegistryHandle(new IntPtr((int)hive),false))
                    Create(root,Original.Substring(5).Split('\\'),0,tx);
            }
            void Create(SafeRegistryHandle parent,string[] parts,int i,SafeFileHandle tx)
            {
                SafeRegistryHandle key;
                if(i<parts.Length-1)
                {
                    Check(RegOpenKeyExW(parent,parts[i],8,View | (i==parts.Length-2?13:9),out key));
                    using(key)Create(key,parts,i+1,tx);
                    return;
                }
                if(parts[i].Length==0)throw new IOException("无效的备份名称。");
                int disposition;
                Check(RegCreateKeyTransactedW(parent,parts[i],0,null,0,View|3,IntPtr.Zero,out key,out disposition,tx,IntPtr.Zero));
                using(key)
                {
                    if(disposition!=1)throw new IOException("同名项已存在，未覆盖。");
                    foreach(var value in Values)
                        Check(RegSetValueExW(key,value.Item1,0,value.Item2,value.Item3,value.Item3.Length));
                }
            }
        }
        static readonly int View = Environment.Is64BitOperatingSystem ? 0x100 : 0;
        // A guard belongs to one confirmed batch only. Never reuse the scan's evidence.
        DeletedKeyIndex removed;
        EmptyKeyUsage manual;
        bool Allowed(Finding item)
        {
            if(RegistryIgnore.Load(true).Contains(item.Path))return false;
            var token=System.Threading.CancellationToken.None;
            if(removed==null)removed=DeletedKeyIndex.Read(token);
            if(item.Recommended || item.KeyEvidence!=null || item.HistoryEvidence!=null || EmbeddedBrowser.Applies(item.Path))
                return EmptyKeyUsage.Read(token,removed).AllowsRemoval(item);
            if(manual==null)manual=EmptyKeyUsage.Read(token,removed);
            return manual.AllowsRemoval(item);
        }

        internal void Remove(Finding item)
        {
            if(item!=null && item.Category==Category.EmptyKey && !Allowed(item))
                throw new IOException("软件关联、重建记录或保护状态已变化，已保留此项。请重新扫描。");
            if (item == null || item.InspectOnly || !item.Selected || !item.ModifiedLocal.HasValue ||
                !(item.Category == Category.EmptyKey ? EmptyKeyScanner.CanRemove(item)
                  : item.Category == Category.Leftover && LeftoverScanner.CanRemove(item)))
                throw new IOException("注册表项已改变或已不符合条件");

            string name = FullName(item.Path);
            IntPtr hive = new IntPtr((int)(item.Path.StartsWith("HKCU\\", StringComparison.Ordinal)
                ? RegistryHive.CurrentUser : RegistryHive.LocalMachine));
            string[] parts = item.Path.Substring(5).Split('\\');
            using (var root = new SafeRegistryHandle(hive, false))
                AtParent(root, parts, 0, name, item);
        }

        void AtParent(SafeRegistryHandle parent, string[] parts, int index, string name, Finding item)
        {
            if (index == parts.Length - 1)
            {
                RemoveLeaf(parent, parts[index], name, item);
                return;
            }
            SafeRegistryHandle child;
            Check(RegOpenKeyExW(parent, parts[index], 8, View | 9, out child));
            using (child) AtParent(child, parts, index + 1, name, item);
        }

        void RemoveLeaf(SafeRegistryHandle parent, string subkey, string name, Finding item)
        {
            if (subkey.Length == 0 || subkey.IndexOf('\\') >= 0 || !item.Selected || item.InspectOnly)
                throw new IOException("不是可处理的单项");
            using (SafeFileHandle tx = CreateTransaction(IntPtr.Zero, IntPtr.Zero, 0, 0, 0, 0, null))
            {
                if (tx.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                StageLeaf(parent, subkey, name, item, tx, delegate {
                    if (!CommitTransaction(tx)) throw new Win32Exception(Marshal.GetLastWin32Error());
                });
            }
        }

        // The test supplies an uncommitted synthetic leaf and never calls CommitTransaction.
        void StageLeaf(SafeRegistryHandle parent, string subkey, string name, Finding item, SafeFileHandle tx, Action finish)
        {
            SafeRegistryHandle key;
            Check(RegOpenKeyTransactedW(parent, subkey, 0, View | 0x10009, out key, tx, IntPtr.Zero));
            using (key)
            {
                var undo=new Undo{Original=item.Path,BatchId=CleanupBatch.Active};
                string content = Snapshot(key, name, item,undo);
                string target = Backup(content, item.Category);
                using (var guard = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var reader = new StreamReader(guard, Encoding.Unicode, true))
                {
                    if (!String.Equals(reader.ReadToEnd(), content, StringComparison.Ordinal))
                        throw new IOException("无法验证备份，已保留原项");
                    Check(RegDeleteKeyTransactedW(parent, subkey, View, 0, tx, IntPtr.Zero));
                    finish();
                    LastUndo=undo;
                    if(item.Category==Category.EmptyKey && EmptyKeyRecovery.Eligible(undo))
                    {
                        try{EmptyKeyRecovery.Record(undo,target);}
                        catch(Exception){SafeStore.Log("仅支持本次撤销","无法写入跨启动还原凭据    "+item.Path);}
                    }
                }
            }
        }

        string Backup(string content, Category category)
        {
            if (batch == null)
            {
                string name = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" +
                    (CleanupBatch.Active ?? Guid.NewGuid().ToString("N").Substring(0, 8));
                batch = Path.Combine(OpenBackups(), name);
                Directory.CreateDirectory(batch);
            }
            if ((File.GetAttributes(batch) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("无法验证备份目录");
            string target = Path.Combine(batch, (++index).ToString("0000") +
                (category == Category.EmptyKey ? "-空项" : "-卸载残留") + ".reg");
            SaveCopy(target, content);
            LastBackup = target;
            return target;
        }

        internal static void SaveCopy(string target, string content)
        {
            using (FileStream file = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] data = new UnicodeEncoding(false, false, true).GetBytes("\uFEFF" + content);
                file.Write(data, 0, data.Length);
                file.Flush(true);
            }
        }

        static void Check(int code) { if (code != 0) throw new Win32Exception(code); }
        static bool UnsafeName(string text)
        {
            foreach (char c in text) if (Char.IsControl(c) || c == '\u2028' || c == '\u2029') return true;
            return false;
        }

        internal static string FullName(string path)
        {
            if (String.IsNullOrEmpty(path) || (!path.StartsWith("HKCU\\SOFTWARE\\", StringComparison.Ordinal)
                && !path.StartsWith("HKLM\\SOFTWARE\\", StringComparison.Ordinal)) || UnsafeName(path)
                || path.IndexOfAny(new char[] { '[', ']', '/' }) >= 0 || path.EndsWith("\\", StringComparison.Ordinal)
                || path.Length > 2048) throw new IOException("项名称无法安全备份");
            return (path.StartsWith("HKCU\\", StringComparison.Ordinal) ? "HKEY_CURRENT_USER" : "HKEY_LOCAL_MACHINE")
                + path.Substring(4);
        }

        internal static string Snapshot(SafeRegistryHandle key, string name, Finding item,Undo undo=null)
        {
            int children, values, nameMax, dataMax;
            long time;
            IntPtr z = IntPtr.Zero;
            Check(RegQueryInfoKeyW(key,z,z,z,out children,z,z,out values,out nameMax,out dataMax,z,out time));
            if (children != 0 || (item.Category == Category.EmptyKey && values != 0) ||
                !item.ModifiedLocal.HasValue || item.ModifiedLocal.Value.ToFileTime() != time)
                throw new IOException("项已更改或含子项，已跳过");
            if (values < 0 || values > 512 || nameMax < 0 || nameMax > 4096 || dataMax < 0 || dataMax > 1048576)
                throw new IOException("数据超出备份范围");
            StringBuilder result = new StringBuilder("Windows Registry Editor Version 5.00\r\n\r\n[");
            result.Append(name).Append("]\r\n");
            byte[] data = new byte[dataMax + 1];
            for (int i = 0; i < values; i++)
            {
                int length = nameMax + 1, count = data.Length, type;
                StringBuilder field = new StringBuilder(length);
                Check(RegEnumValueW(key, i, field, ref length, z, out type, data, ref count));
                if (length != field.Length || result.Length > 8388608)
                    throw new IOException("无法完整读取注册表数据");
                AppendValue(result, field.ToString(), type, data, count);
                if(undo!=null)
                {
                    var raw=new byte[count];Array.Copy(data,raw,count);
                    undo.Values.Add(Tuple.Create(field.ToString(),type,raw));
                }
            }
            return result.Append("\r\n").ToString();
        }

        // Raw hex preserves the actual data (e.g. unexpanded strings, binary and multi-strings).
        internal static void AppendValue(StringBuilder result, string field, int type, byte[] data, int count)
        {
            if (UnsafeName(field) || (type != 0 && type != 1 && type != 2 && type != 3 &&
                type != 4 && type != 7 && type != 11)) throw new IOException("含不支持的注册表数据，已保留");
            if (field.Length == 0) result.Append('@');
            else result.Append('"').Append(field.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append('"');
            result.Append("=hex(").Append(type.ToString("x")).Append("):");
            for (int j = 0; j < count; j++)
            {
                if (j != 0) result.Append(j % 24 == 0 ? ",\\\r\n  " : ",");
                result.Append(data[j].ToString("x2"));
            }
            result.Append("\r\n");
        }

        [DllImport("advapi32.dll", CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int RegCreateKeyTransactedW(SafeRegistryHandle root,string sub,int reserved,string cls,
            int options,int rights,IntPtr security,out SafeRegistryHandle key,out int disposition,SafeFileHandle tx,IntPtr ext);
        [DllImport("advapi32.dll", CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int RegSetValueExW(SafeRegistryHandle key,string field,int zero,int type,byte[] data,int length);
        [DllImport("KtmW32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        static extern SafeFileHandle CreateTransaction(IntPtr attr, IntPtr guid, int opts, int level, int flags, int timeout, string description);
        [DllImport("KtmW32.dll", SetLastError = true)]
        static extern bool CommitTransaction(SafeFileHandle transaction);
        [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int RegOpenKeyExW(SafeRegistryHandle parent, string subkey, int options, int access, out SafeRegistryHandle key);
        [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int RegOpenKeyTransactedW(SafeRegistryHandle hive, string path, int options, int access, out SafeRegistryHandle key, SafeFileHandle tx, IntPtr reserved);
        [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int RegDeleteKeyTransactedW(SafeRegistryHandle hive, string path, int view, int reserved, SafeFileHandle tx, IntPtr ext);
        [DllImport("advapi32.dll", ExactSpelling = true)]
        static extern int RegQueryInfoKeyW(SafeRegistryHandle key, IntPtr cls, IntPtr clsLength, IntPtr reserved,
            out int subkeys, IntPtr maxKey, IntPtr maxClass, out int values, out int maxName,
            out int maxData, IntPtr sd, out long written);
        [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int RegEnumValueW(SafeRegistryHandle key, int index, StringBuilder field,
            ref int length, IntPtr reserved, out int type, byte[] data, ref int bytes);
    }
}
