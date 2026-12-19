using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace QingJian
{
    // Query only named locations. Use Windows views for shared machine registration.
    // Only ERROR_FILE_NOT_FOUND denotes absence. Other failures must veto recommendation.
    internal class HistoryProbe
    {
        const int Missing=2, OpenLink=8, QueryValue=1, StringType=1, LinkType=6;
        static readonly int Access=QueryValue | (Environment.Is64BitOperatingSystem?0x100:0);

        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int RegOpenKeyExW(SafeRegistryHandle parent,string name,int options,int access,out SafeRegistryHandle child);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int RegQueryValueExW(SafeRegistryHandle key,string name,IntPtr reserved,out int type,[Out] byte[] data,ref int bytes);

        static void ValidateName(string name)
        {
            if(String.IsNullOrEmpty(name) || name.Length>16383 || name.IndexOf('\0')>=0)
                throw new IOException("无法核实登记名称。");
        }
        static int ValueType(SafeRegistryHandle key,string name,bool requireHistory=false)
        {
            int type,bytes=0;
            int status=RegQueryValueExW(key,name,IntPtr.Zero,out type,null,ref bytes);
            if(status==Missing)return -1;
            if(status!=0 || type<0 || bytes<0)throw new IOException("无法核实登记信息。");
            if(requireHistory && (type!=3 || bytes==0))throw new IOException("历史路径记录格式无效。");
            return type;
        }
        static SafeRegistryHandle Open(bool machine,string key)
        {
            if(String.IsNullOrEmpty(key) || key.Length>2048 ||
                !key.StartsWith(@"SOFTWARE\",StringComparison.OrdinalIgnoreCase))
                throw new IOException("超出软件登记核实范围。");
            bool wow=Environment.Is64BitOperatingSystem &&
                key.StartsWith(@"SOFTWARE\WOW6432Node\",StringComparison.OrdinalIgnoreCase);
            var hive=machine?RegistryHive.LocalMachine:RegistryHive.CurrentUser;
            int access=Access;
            if(machine && wow)
            {
                key=@"SOFTWARE\"+key.Substring(@"SOFTWARE\WOW6432Node\".Length);
                // WOW64 aliases of these shared Windows branches are themselves links.
                // Query their canonical native locations; other branches are redirected.
                if(!key.StartsWith(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\",StringComparison.OrdinalIgnoreCase) &&
                    !key.StartsWith(@"SOFTWARE\Policies\",StringComparison.OrdinalIgnoreCase) &&
                    !key.StartsWith(@"SOFTWARE\Clients\",StringComparison.OrdinalIgnoreCase) &&
                    !key.Equals(@"SOFTWARE\RegisteredApplications",StringComparison.OrdinalIgnoreCase))
                    access=QueryValue|0x200;
            }
            // HKCU\Software\Classes is a system link. Query the merged classes hive for
            // application vetoes, without following arbitrary user-controlled links.
            if(key.StartsWith(@"SOFTWARE\Classes\",StringComparison.OrdinalIgnoreCase))
            {
                hive=RegistryHive.ClassesRoot;
                key=key.Substring(@"SOFTWARE\Classes\".Length);
            }
            var parts=key.Split('\\');
            foreach(string part in parts)
                if(String.IsNullOrWhiteSpace(part) || part.Length>255 || part.IndexOf('\0')>=0 ||
                    part=="." || part==".." || part.Contains("/"))
                    throw new IOException("无法核实登记路径。");
            var current=new SafeRegistryHandle(new IntPtr((int)hive),false);
            try
            {
                foreach(string part in parts)
                {
                    SafeRegistryHandle child;
                    int status=RegOpenKeyExW(current,part,OpenLink,access,out child);
                    if(status!=0)
                    {
                        if(child!=null)child.Dispose();
                        if(status==Missing)return null;
                        throw new IOException("无法核实软件登记。");
                    }
                    current.Dispose();
                    current=child;
                    // Stop before descending. A link's missing child is not evidence of absence.
                    if(ValueType(current,"SymbolicLinkValue")==LinkType)
                        throw new IOException("登记路径包含链接。");
                }
                var result=current;
                current=null;
                return result;
            }
            finally{if(current!=null)current.Dispose();}
        }
        internal virtual bool Exists(bool machine,string key)
        {
            using(var handle=Open(machine,key))return handle!=null;
        }
        internal virtual bool Value(bool machine,string key,string name)
        {
            ValidateName(name);
            // The history store uses non-empty REG_BINARY values. Never read the contents.
            using(var handle=Open(machine,key))return handle!=null && ValueType(handle,name,
                key.EndsWith(@"\AppCompatFlags\Compatibility Assistant\Store",StringComparison.OrdinalIgnoreCase))>=0;
        }
        internal virtual string ReadString(bool machine,string key,string name)
        {
            ValidateName(name);
            using(var handle=Open(machine,key))
            {
                if(handle==null)return null;
                var data=new byte[2*(64+1)];
                int type,bytes=data.Length;
                int status=RegQueryValueExW(handle,name,IntPtr.Zero,out type,data,ref bytes);
                if(status==Missing)return null;
                if(status!=0 || type!=StringType || bytes<2 || bytes>data.Length || bytes%2!=0 ||
                    data[bytes-1]!=0 || data[bytes-2]!=0)
                    throw new IOException("历史标记格式无效。");
                string value=new UnicodeEncoding(false,false,true).GetString(data,0,bytes-2);
                if(value.IndexOf('\0')>=0)throw new IOException("历史标记格式无效。");
                return value;
            }
        }
        internal virtual LeftoverScanner.State DirectoryState(string path)
        {
            if(!UpgradeBackup.LocalSyntax(path) || path.Length<=3)return LeftoverScanner.State.Unknown;
            return LeftoverScanner.Probe(path,true,null);
        }
    }
}
