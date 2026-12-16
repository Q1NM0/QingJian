using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace QingJian
{
    internal static class StorageSources
    {
        [DllImport("shell32.dll",ExactSpelling=true)]
        static extern int SHGetKnownFolderPath(ref Guid folder,uint flags,IntPtr token,out IntPtr path);
        internal static string Downloads()
        {
            // Honor redirected Downloads directories. Do not create a missing folder.
            var folder=new Guid("374DE290-123F-4565-9164-39C4925E467B");
            IntPtr buffer=IntPtr.Zero;
            try
            {
                if(SHGetKnownFolderPath(ref folder,0x4000,IntPtr.Zero,out buffer)!=0)return null;
                string path=Marshal.PtrToStringUni(buffer);
                return DownloadLocation(path)?path:null;
            }
            catch{return null;}
            finally{if(buffer!=IntPtr.Zero)Marshal.FreeCoTaskMem(buffer);}
        }
        internal static bool DownloadLocation(string path)
        {
            return !String.IsNullOrWhiteSpace(path) && path.Length>3 && StorageFiles.Local(path) &&
                !path.Equals(StorageFiles.Folder(Environment.SpecialFolder.UserProfile),StorageFiles.Same) &&
                !Path.GetFileName(path).Equals("Users",StorageFiles.Same);
        }
        static readonly HashSet<string> installers=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {".msi",".msix",".msixbundle",".appx",".appxbundle",".msp"};
        static readonly HashSet<string> archives=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {".zip",".7z",".rar",".tar",".gz",".bz2",".xz",".tgz",".iso"};
        internal static string PackageName(string path)
        {
            string ext=Path.GetExtension(path);
            if(archives.Contains(ext))return "旧压缩包与镜像";
            if(installers.Contains(ext))return "旧安装包";
            if(ext.Equals(".exe",StorageFiles.Same) && Regex.IsMatch(Path.GetFileNameWithoutExtension(path),
                @"(?:setup|install(?:er)?|安装包|安装程序)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant) &&
                Path.GetFileName(path).IndexOf("uninstall",StorageFiles.Same)<0)return "疑似旧安装程序";
            return null;
        }
        internal static bool DownloadCandidate(StorageItem item)
        {
            return item.DownloadRoot!=null && item.Bytes>0 &&
                String.Equals(Path.GetDirectoryName(item.Path),item.DownloadRoot,StorageFiles.Same) &&
                (PackageName(item.Path)!=null || StorageFiles.PersonalFile(item.Path) ||
                    String.Equals(Path.GetExtension(item.Path),".exe",StorageFiles.Same));
        }
        internal static bool OldPackage(StorageItem item)
        {
            DateTime cutoff=DateTime.UtcNow.AddDays(-30);
            return item.Modified<=cutoff && item.Created<=cutoff && PackageName(item.Path)!=null;
        }

        internal static bool GameRunning(string brand)
        {
            try
            {
                foreach(string name in brand=="Steam" ? new[]{"Steam","steamwebhelper","GameOverlayUI"} :
                    new[]{"EpicGamesLauncher","EpicWebHelper","EpicGamesLauncherService"})
                {
                    var processes=Process.GetProcessesByName(name);
                    foreach(var process in processes)process.Dispose();
                    if(processes.Length!=0)return true;
                }
                return false;
            }
            catch{return true;}
        }
        internal static IEnumerable<string> SteamCacheRoots()
        {
            var roots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var local=StorageFiles.Folder(Environment.SpecialFolder.LocalApplicationData);
            if(!String.IsNullOrEmpty(local))roots.Add(Path.Combine(local,@"Steam\htmlcache"));
            foreach(var folder in new[]{Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.ProgramFiles})
            {
                string dir=StorageFiles.Folder(folder);
                if(!String.IsNullOrEmpty(dir))roots.Add(Path.Combine(dir,@"Steam\appcache\httpcache"));
            }
            // Only inspect the specific known subfolder, never a game library or entire installation.
            try
            {
                string basePath=Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam","SteamPath",null) as string;
                if(!String.IsNullOrWhiteSpace(basePath))
                {
                    basePath=basePath.Replace('/','\\').TrimEnd('\\');
                    if(basePath.Length>3 && StorageFiles.Local(basePath) && StorageFiles.DirectoryOK(basePath,StorageMode.Special) &&
                        File.Exists(Path.Combine(basePath,"steam.exe")))
                        roots.Add(Path.Combine(basePath,@"appcache\httpcache"));
                }
            }
            catch{}
            return roots;
        }

        // Match Chromium cache paths relative to the specific launcher. Stop traversing
        // as soon as a segment is outside the allowlist, including Saved\SaveGames.
        internal static bool GameFolder(string game,string root,string dir,bool isFileParent)
        {
            if(root==null || !StorageFiles.Inside(dir,root))return false;
            string relative=dir.Substring(root.Length).TrimStart('\\');
            string[] parts=relative.Split(new[]{'\\'},StringSplitOptions.RemoveEmptyEntries);
            if(game=="Steam" && Path.GetFileName(root).Equals("httpcache",StorageFiles.Same))
                return parts.Length<=2 && parts.All(x=>Regex.IsMatch(x,@"\A[0-9a-fA-F]{1,2}\z"));
            int i=0;
            if(game=="Epic")
            {
                if(parts.Length==0)return !isFileParent;
                if(!Regex.IsMatch(parts[i++],@"\Awebcache(?:[-_]?[0-9]{1,8})?\z",
                    RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))return false;
            }
            if(i<parts.Length && parts[i].Equals("Default",StorageFiles.Same))i++;
            if(i==parts.Length)return !isFileParent;
            string type=parts[i++].ToLowerInvariant();
            if(type=="gpucache" || type=="dawncache" || type=="dawngraphitecache")return i==parts.Length;
            if(type=="cache")return i==parts.Length || (i+1==parts.Length && parts[i].Equals("Cache_Data",StorageFiles.Same));
            if(type=="code cache")return i==parts.Length || (i+1==parts.Length &&
                (parts[i].Equals("js",StorageFiles.Same) || parts[i].Equals("wasm",StorageFiles.Same)));
            return false;
        }
        internal static bool CacheName(string name)
        {
            return Regex.IsMatch(name,@"\A(?:f_[a-f0-9]{5,16}|data_[0-3]|[a-f0-9]{6,64}_[01]|[a-f0-9]{8,64}(?:\.tmp|\.cache)?)\z",
                RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
        }
    }
}
