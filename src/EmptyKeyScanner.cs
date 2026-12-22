using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace QingJian
{
    internal static class EmptyKeyScanner
    {
        // 只遍历原生视图一次，包含原生路径中的 32 位分支，避免重复扫描共享键。
        private const int MaxDepth = 48;
        private const int MaxPerHive = 100000;
        private enum Scope { Omit, Root, Wow, Application, Microsoft, Inspect }
        private static readonly HashSet<string> Excluded = new HashSet<string>(
            new[] { "Classes", "Clients", "Policies", "RegisteredApplications", "ODBC",
                    "Windows", "Windows NT", "DefaultUserEnvironment", "OEM", "Setup",
                    "Security", "System", "Partner", "OpenSSH" }, StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> SystemAreas = new HashSet<string>(
            new[] { "Active Setup", "AppModel", "COM3", "Cryptography", "EnterpriseCertificates",
                    "Group Policy", "Installer", "PolicyManager", "Protected Storage",
                    "SystemCertificates", "SystemCertificates2" }, StringComparer.OrdinalIgnoreCase);

        private static Scope ChildScope(Scope parent, string name, bool deep)
        {
            if (parent == Scope.Root || parent == Scope.Wow)
            {
                if (IsWow(name)) return parent == Scope.Root ? Scope.Wow : Scope.Omit;
                if (Excluded.Contains(name)) return Scope.Omit;
                if (name.Equals("Microsoft", StringComparison.OrdinalIgnoreCase))
                    return deep ? Scope.Microsoft : Scope.Omit;
                return Scope.Application;
            }
            if (parent == Scope.Microsoft)
            {
                if (name.StartsWith("Windows", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("Security", StringComparison.OrdinalIgnoreCase) ||
                    SystemAreas.Contains(name)) return Scope.Omit;
                return Scope.Inspect;
            }
            return parent;
        }

        private static bool IsWow(string name)
        {
            return name.Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase) ||
                   name.Equals("WOWAA32Node", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsApplicationPath(string path)
        {
            if (String.IsNullOrEmpty(path) || path.Length > 2048 || path.IndexOf('\0') >= 0) return false;
            string[] parts = path.Split('\\');
            if (parts.Length < 3 || parts.Length > MaxDepth + 2 ||
                (parts[0] != "HKCU" && parts[0] != "HKLM") || parts[1] != "SOFTWARE") return false;
            Scope scope = Scope.Root;
            for (int i = 2; i < parts.Length; i++)
            {
                string name = parts[i];
                if (name.Length > 255 || String.IsNullOrWhiteSpace(name) ||
                    name == "." || name == ".." || name.IndexOf('/') >= 0 ||
                    name.IndexOf('[') >= 0 || name.IndexOf(']') >= 0 || name.Trim() != name) return false;
                foreach (char c in name)
                    if (Char.IsControl(c) || (c >= '\u2028' && c <= '\u202E') ||
                        (c >= '\u2066' && c <= '\u2069')) return false;
                scope = ChildScope(scope, name, false);
            }
            return scope == Scope.Application;
        }

        public static void Scan(ScanContext context)
        {
            ScanHive(context, "HKCU", RegistryHive.CurrentUser);
            ScanHive(context, "HKLM", RegistryHive.LocalMachine);
        }

        private static void ScanHive(ScanContext context, string alias, RegistryHive hive)
        {
            context.Token.ThrowIfCancellationRequested();
            context.Stage(hive == RegistryHive.CurrentUser ? "当前用户的注册表" : "本机软件注册表");
            int remaining = MaxPerHive;
            string path = alias + @"\SOFTWARE";
            using (var root = new SafeRegistryHandle(new IntPtr((int)hive), false))
            {
                if (!Walk(context, root, "SOFTWARE", path, Scope.Root, 0, ref remaining, new StringBuilder(256)))
                    context.Skip(path, "本分支已检查 10 万项，剩余部分未检查");
            }
        }

        private static bool Walk(ScanContext context, SafeRegistryHandle parent, string name,
            string path, Scope scope, int depth, ref int remaining, StringBuilder buffer)
        {
            if (remaining-- <= 0) return false;
            context.Visit(path);
            SafeRegistryHandle key;
            int error = Open(parent, name, out key);
            using (key)
            {
                int children = 0, values = 0;
                long written = 0;
                if (error == 0) error = Query(key, out children, out values, out written);
                if (error != 0)
                {
                    context.Skip(path, new Win32Exception(error).Message);
                    return true;
                }
                if (IsEmpty(children, values) && (scope == Scope.Application || scope == Scope.Inspect))
                {
                    DateTime? modified = ToLocal(written);
                    bool inspect = !modified.HasValue || !IsApplicationPath(path);
                    string reason = "无子项，也没有任何值。应用可能用空项标记状态。";
                    if (inspect) reason = "无子项，也没有任何值。此项仅供查看。";
                    context.Add(new Finding(Category.EmptyKey, name, path, reason, null, modified)
                        { InspectOnly = inspect });
                }
                if (children == 0) return true;
                if (depth == MaxDepth)
                {
                    context.Skip(path, "注册表层级超过检查范围");
                    return true;
                }
                // Recursion uses immutable child names. One native name buffer suffices per hive.
                for (int i = 0; i < children; i++)
                {
                    context.Token.ThrowIfCancellationRequested();
                    buffer.Clear();
                    int length = buffer.Capacity;
                    error = RegEnumKeyExW(key, i, buffer, ref length, IntPtr.Zero, IntPtr.Zero,
                        IntPtr.Zero, IntPtr.Zero);
                    if (error != 0 || length != buffer.Length || length <= 0)
                    {
                        context.Skip(path, error == 0 ? "发现无法解析的子项名称" :
                            "无法继续列举子项，" + new Win32Exception(error).Message);
                        break;
                    }
                    string child = buffer.ToString();
                    Scope next = ChildScope(scope, child, context.Options.DeepRegistry);
                    if (next == Scope.Omit) continue;
                    if (next == Scope.Wow)
                        child = child.Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase)
                            ? "WOW6432Node" : "WOWAA32Node";
                    if (!Walk(context, key, child, path + "\\" + child, next, depth + 1,
                              ref remaining, buffer)) return false;
                }
            }
            return true;
        }

        internal static bool IsEmpty(int children, int values)
        {
            // 值数据为空字符串也要计入值总数。
            return children == 0 && values == 0;
        }

        private static DateTime? ToLocal(long written)
        {
            if (written <= 0) return null;
            try { return DateTime.FromFileTime(written); }
            catch (ArgumentOutOfRangeException) { return null; }
        }

        internal static bool CanRemove(Finding item)
        {
            if (item == null || item.Category != Category.EmptyKey || item.InspectOnly ||
                !item.ModifiedLocal.HasValue || !IsApplicationPath(item.Path)) return false;
            string[] parts = item.Path.Split('\\');
            RegistryHive hive = parts[0] == "HKCU" ? RegistryHive.CurrentUser : RegistryHive.LocalMachine;
            using (var root = new SafeRegistryHandle(new IntPtr((int)hive), false))
                return CheckCurrent(root, parts, 1, item.ModifiedLocal.Value);
        }

        // Restricted to a single per-user product branch identified by the tracked installer.
        // Use the same no-follow handles as the scanner, including every parent component.
        internal static ProductKey Product(string path)
        {
            if(!IsApplicationPath(path) || !path.StartsWith(@"HKCU\SOFTWARE\",StringComparison.Ordinal))return null;
            var p=path.Split('\\');
            if(p.Length!=4)return null;
            using(var root=new SafeRegistryHandle(new IntPtr((int)RegistryHive.CurrentUser),false))
                return ReadProduct(root,p,1);
        }
        internal sealed class ProductKey
        {
            internal long Written;
            internal string InstallLocation;
            internal bool Empty;
        }
        static ProductKey ReadProduct(SafeRegistryHandle parent,string[] p,int index)
        {
            SafeRegistryHandle handle;
            int status=Open(parent,p[index],out handle);
            using(handle)
            {
                int children,values;
                long time;
                if(status!=0 || Query(handle,out children,out values,out time)!=0)return null;
                if(index<p.Length-1)return children>0?ReadProduct(handle,p,index+1):null;
                if(children!=0 || !ToLocal(time).HasValue)return null;
                if(values==0)return new ProductKey{Empty=true,Written=time};
                string location=null;
                using(var key=RegistryKey.FromHandle(handle,Environment.Is64BitOperatingSystem?RegistryView.Registry64:RegistryView.Registry32))
                {
                    foreach(string name in new[]{"InstallLocation","InstallDir","InstallPath","Install_Dir"})
                    {
                        object raw=key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                        if(raw==null)continue;
                        string dir=(raw as string??"").TrimEnd('\\');
                        if(!UpgradeBackup.LocalSyntax(dir) || (location!=null && !String.Equals(location,dir,StringComparison.OrdinalIgnoreCase)))return null;
                        location=dir;
                    }
                    long check;
                    if(Query(handle,out children,out values,out check)!=0 || check!=time || children!=0 || values==0)return null;
                }
                return location==null?null:new ProductKey{Written=time,InstallLocation=location};
            }
        }

        private static bool CheckCurrent(SafeRegistryHandle parent, string[] parts, int i, DateTime expected)
        {
            SafeRegistryHandle key;
            int error = Open(parent, parts[i], out key);
            using (key)
            {
                if (error != 0) return false;
                int children, values;
                long written;
                if (Query(key, out children, out values, out written) != 0) return false;
                if (i + 1 < parts.Length)
                    return children > 0 && CheckCurrent(key, parts, i + 1, expected);
                return IsEmpty(children, values) && written > 0 && ToLocal(written) == expected &&
                       expected.ToFileTime() == written;
            }
        }

        // 逐级打开链接本身，不跟随符号链接。请求的权限只有查询和枚举。
        private static int Open(SafeRegistryHandle parent, string name, out SafeRegistryHandle key)
        {
            const int OpenLink = 0x8, QueryValue = 0x1, EnumSubKeys = 0x8, View64 = 0x100;
            int access = QueryValue | EnumSubKeys | (Environment.Is64BitOperatingSystem ? View64 : 0);
            return RegOpenKeyExW(parent, name, OpenLink, access, out key);
        }

        // 同一次调用读取两项计数和写入时间，无需读取任何注册表值的数据。
        private static int Query(SafeRegistryHandle key, out int children, out int values, out long written)
        {
            return RegQueryInfoKeyW(key, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out children,
                IntPtr.Zero, IntPtr.Zero, out values, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out written);
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int RegOpenKeyExW(SafeRegistryHandle parent, string name,
            int options, int access, out SafeRegistryHandle key);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int RegEnumKeyExW(SafeRegistryHandle key, int index, StringBuilder name,
            ref int length, IntPtr reserved, IntPtr keyClass, IntPtr classLen, IntPtr time);

        [DllImport("advapi32.dll", ExactSpelling = true)]
        private static extern int RegQueryInfoKeyW(SafeRegistryHandle key, IntPtr keyClass,
            IntPtr classLen, IntPtr reserved, out int children, IntPtr maxKeyLen, IntPtr maxClassLen,
            out int values, IntPtr maxValueLen, IntPtr maxDataLen, IntPtr descriptor, out long written);
    }
}
