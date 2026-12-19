using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace QingJian
{
    // A local snapshot can veto a recommendation, never establish ownership on its own.
    internal sealed class KeyUsageInventory
    {
        static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
        static readonly RegistryView View=Environment.Is64BitOperatingSystem?RegistryView.Registry64:RegistryView.Registry32;
        static readonly HashSet<string> Generic=new HashSet<string>(new[]{"Settings","Extensions","Extension","Update",
            "Updates","Updater","Plugins","Plugin","Common","Software","Install","Installer","Cache","Data","Options",
            "Config","Configuration","Preferences","Default","Client","Launcher","Tools","Service","Services","System",
            "App","Apps","Bin","ProgramFiles","ProgramFilesx86","Programs","WOW6432Node","WOWAA32Node"},Same);
        readonly List<DesktopApp> apps=new List<DesktopApp>();
        readonly HashSet<string> running=new HashSet<string>(Same);
        readonly HashSet<string> products=new HashSet<string>(Same);
        readonly HashSet<string> vendors=new HashSet<string>(Same);
        internal readonly bool Complete;
        internal EmbeddedBrowser Browser(CancellationToken token)
        {
            return EmbeddedBrowser.Read(apps,token);
        }

        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int RegOpenKeyExW(SafeRegistryHandle parent,string name,int options,int access,out SafeRegistryHandle child);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int RegQueryValueExW(SafeRegistryHandle key,string field,IntPtr reserved,out int type,[Out] byte[] value,ref int bytes);

        // Optional metadata can be absent. Do not silently treat an unreadable field as absent.
        static string ReadField(RegistryKey key,string field,byte[] buffer)
        {
            int type,bytes=buffer.Length;
            int status=RegQueryValueExW(key.Handle,field,IntPtr.Zero,out type,buffer,ref bytes);
            if(status==2)return "";
            if(status!=0 || (type!=1 && type!=2) || bytes<0 || bytes>buffer.Length || bytes%2!=0)
                throw new IOException("软件登记信息无法核实。");
            // REG_SZ ends at its first NUL. Some installers include unused buffer space.
            string raw=Encoding.Unicode.GetString(buffer,0,bytes);
            int end=raw.IndexOf('\0');
            raw=(end<0?raw:raw.Substring(0,end)).Trim();
            if(raw.Length==0)return "";
            if(AppSnapshot.Clean(raw,2048)!=raw)throw new IOException("软件登记信息无法核实。");
            return raw;
        }

        static SafeRegistryHandle OpenPart(SafeRegistryHandle parent,string name)
        {
            if(String.IsNullOrEmpty(name) || name.IndexOfAny(new[]{'\\','\0'})>=0)throw new IOException("无效的应用登记名称。");
            const int openLink=8,readValues=1,enumerate=8;
            SafeRegistryHandle child;
            int status=RegOpenKeyExW(parent,name,openLink,readValues|enumerate|(View==RegistryView.Registry64?0x100:0),out child);
            if(status==0)return child;
            if(child!=null)child.Dispose();
            if(status==2 || status==3)return null;
            throw new IOException("无法读取软件登记。");
        }

        // A managed base key's Handle getter can request write access. Use the predefined
        // non-owning hive handle and open each path component directly, read-only.
        internal static RegistryKey OpenUninstall(LeftoverScanner.Branch branch)
        {
            var hive=branch.Machine?RegistryHive.LocalMachine:RegistryHive.CurrentUser;
            var current=new SafeRegistryHandle(new IntPtr((int)hive),false);
            try
            {
                foreach(string part in branch.Key.Split('\\'))
                {
                    var next=OpenPart(current,part);
                    if(next==null)return null;
                    current.Dispose();current=next;
                }
                var folder=RegistryKey.FromHandle(current,View);
                current=null;
                return folder;
            }
            finally{if(current!=null)current.Dispose();}
        }
        internal static RegistryKey OpenChild(RegistryKey root,string name)
        {
            var handle=OpenPart(root.Handle,name);
            return handle==null?null:RegistryKey.FromHandle(handle,View);
        }
        internal static KeyUsageInventory Read(CancellationToken token)
        {
            var rows=new List<DesktopApp>();
            var processes=new List<string>();
            var buffer=new byte[4098];
            bool complete=true;
            foreach(bool machine in new[]{false,true})
            foreach(bool wow in new[]{false,true})
            {
                if(wow && !Environment.Is64BitOperatingSystem)continue;
                token.ThrowIfCancellationRequested();
                var branch=new LeftoverScanner.Branch(machine,wow,false);
                try
                {
                    using(var root=OpenUninstall(branch))
                    {
                        if(root==null)continue;
                        var keys=root.GetSubKeyNames();
                        foreach(var name in keys)
                        {
                            token.ThrowIfCancellationRequested();
                            try
                            {
                                using(var key=OpenChild(root,name))
                                {
                                    if(key==null){complete=false;continue;}
                                    // Include hidden components and entries without display names.
                                    rows.Add(new DesktopApp{Key=branch.Prefix+name,Name=ReadField(key,"DisplayName",buffer),
                                        Publisher=ReadField(key,"Publisher",buffer),Location=ReadField(key,"InstallLocation",buffer)});
                                }
                            }
                            catch(OperationCanceledException){throw;}
                            catch(Exception){complete=false;}
                        }
                        if(root.SubKeyCount!=keys.Length)complete=false;
                    }
                }
                catch(OperationCanceledException){throw;}
                catch(Exception){complete=false;}
            }
            token.ThrowIfCancellationRequested();
            try
            {
                var all=Process.GetProcesses();
                try
                {
                    foreach(var p in all)
                    {
                        token.ThrowIfCancellationRequested();
                        try{processes.Add(p.ProcessName);}
                        catch(Exception){complete=false;}
                    }
                }
                finally{foreach(var p in all)p.Dispose();}
            }
            catch(OperationCanceledException){throw;}
            catch(Exception){complete=false;}
            return new KeyUsageInventory(rows,processes,complete);
        }

        static string DirectoryName(string path)
        {
            return (path??"").Trim().Trim('"').Replace('/','\\').TrimEnd('\\');
        }
        static string Leaf(string path)
        {
            var s=DirectoryName(path);
            return s.Substring(s.LastIndexOf('\\')+1);
        }
        static string Label(string s)
        {
            if(String.IsNullOrEmpty(s))return "";
            if(s.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))s=s.Substring(0,s.Length-4);
            return new string(s.Where(Char.IsLetterOrDigit).ToArray());
        }
        internal KeyUsageInventory(IEnumerable<DesktopApp> entries,IEnumerable<string> processes,bool complete)
        {
            Complete=complete && entries!=null && processes!=null;
            foreach(var source in entries??Enumerable.Empty<DesktopApp>())
            {
                if(source==null){Complete=false;continue;}
                var row=new DesktopApp{Key=source.Key,Name=source.Name,Publisher=source.Publisher,Location=DirectoryName(source.Location)};
                apps.Add(row);
                products.Add(Label(row.Name));products.Add(Label(Leaf(row.Key)));products.Add(Label(Leaf(row.Location)));
                vendors.Add(Label(row.Publisher));
            }
            foreach(var process in processes??Enumerable.Empty<string>())running.Add(Label(Leaf(process)));
        }
        // A directory association is a hint only. Never open files named by an event.
        internal string InstallHint(string image)
        {
            if(!RegistryOrigin.SafeImage(image))return "";
            string found=null;
            foreach(var row in apps)
            {
                if(row.Location.Length<5 || !image.StartsWith(row.Location+"\\",StringComparison.OrdinalIgnoreCase))continue;
                string name=row.Name;
                if(Generic.Contains(Label(Leaf(row.Location))) || String.IsNullOrWhiteSpace(name) ||
                    name.Length>100 || name.Any(c=>Char.IsControl(c) || Char.GetUnicodeCategory(c)==
                    System.Globalization.UnicodeCategory.Format || c=='\u2028' || c=='\u2029') ||
                    (found!=null && !Same.Equals(found,name)))return "";
                found=name;
            }
            return found==null?"":"安装目录关联    "+found+"\n";
        }

        internal string Association(string path)
        {
            if(!EmptyKeyScanner.IsApplicationPath(path))return "";
            var parts=path.Split('\\');
            int first=Same.Equals(parts[2],"WOW6432Node") || Same.Equals(parts[2],"WOWAA32Node")?3:2;
            // A subkey like Chrome\Extensions must never match another product's Extensions folder.
            var labels=parts.Skip(first).Take(2).Select(Label).Where(x=>x.Length>=2 && !Generic.Contains(x)).ToArray();
            if(labels.Any(running.Contains))return "发现同名进程正在运行，建议保留。";
            if(parts.Length>first+1 && Same.Equals(parts[first],"Google") && Same.Equals(parts[first+1],"Chrome") &&
                ProductConflict("Chrome"))return "发现与 Chrome 相关的进程、软件登记或安装路径，建议保留。";
            if(labels.Any(products.Contains))return "发现同名软件登记或安装目录，建议保留。";
            if(labels.Any(vendors.Contains))return "发现同一发布者的其他软件登记，建议保留。";
            return "";
        }
        internal static bool DistinctName(string raw)
        {
            string name=Label(raw);
            return name.Length>=4 && name.Any(Char.IsLetter) && !Generic.Contains(name) &&
                !raw.EndsWith(".exe",StringComparison.OrdinalIgnoreCase);
        }
        // Broad matching can only veto a history-based suggestion. Display names and MSI
        // registration names often include vendor, architecture or channel affixes.
        internal bool ProductConflict(string raw)
        {
            string name=Label(raw);
            if(name.Length<4)return true;
            Func<string,bool> matches=s=>s.IndexOf(name,StringComparison.OrdinalIgnoreCase)>=0;
            return running.Any(matches) || products.Any(matches) ||
                apps.Any(a=>a.Location.Split('\\').Any(c=>matches(Label(c))));
        }
        static bool Related(string left,string right)
        {
            // Versions, helper processes and architecture suffixes only ever veto a match.
            if(left.Length==0 || right.Length==0)return false;
            if(Same.Equals(left,right))return true;
            return Math.Min(left.Length,right.Length)>=5 &&
                (left.StartsWith(right,StringComparison.OrdinalIgnoreCase) ||
                 right.StartsWith(left,StringComparison.OrdinalIgnoreCase));
        }
        static bool Overlaps(string left,string right)
        {
            return left.Length>2 && right.Length>2 && (Same.Equals(left,right) ||
                left.StartsWith(right+"\\",StringComparison.OrdinalIgnoreCase) ||
                right.StartsWith(left+"\\",StringComparison.OrdinalIgnoreCase));
        }
        bool Clear(string registration,string publisher,string name,string location,bool before)
        {
            location=DirectoryName(location);
            if(!Complete || String.IsNullOrWhiteSpace(registration) || String.IsNullOrWhiteSpace(publisher) ||
                String.IsNullOrWhiteSpace(name) || !UpgradeBackup.LocalSyntax(location) || location.Length<=3)return false;
            string product=Label(name),folder=Label(Leaf(location)),key=Label(Leaf(registration));
            if(product.Length==0 || folder.Length==0 || key.Length==0)return false;
            if(!before && (running.Contains(folder) || running.Contains(key) || running.Any(s=>Related(s,product))))return false;
            bool matched=false;
            foreach(var app in apps)
            {
                if(Same.Equals(app.Key,registration))
                {
                    if(!before || matched || !Same.Equals(app.Name,name) || !Same.Equals(app.Publisher,publisher) ||
                        !Same.Equals(app.Location,location))return false;
                    matched=true;
                }
                else if(Overlaps(app.Location,location) || Related(Label(app.Name),product) ||
                    Same.Equals(Label(Leaf(app.Key)),key) || Same.Equals(Label(Leaf(app.Key)),product) ||
                    (!Generic.Contains(product) && Same.Equals(Label(Leaf(app.Location)),product)))return false;
            }
            return matched==before;
        }
        internal bool HasConflict(string registration,string publisher,string name,string location)
        {
            return !Clear(registration,publisher,name,location,false);
        }
        internal bool IsUniqueInstalled(string registration,string publisher,string name,string location)
        {
            return Clear(registration,publisher,name,location,true);
        }
    }
}
