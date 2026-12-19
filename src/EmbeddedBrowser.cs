using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;

namespace QingJian
{
    // Evidence can protect a shared Chromium location; it cannot identify a writer.
    internal sealed class EmbeddedBrowser
    {
        const string Unknown="未能完整核实内置浏览器组件，已保留此项。";
        const string NvidiaFolder=@"NVIDIA Corporation\NVIDIA App\CEF";
        static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
        static readonly Regex VersionPattern=new Regex(@"\A[0-9]{1,5}(?:\.[0-9]{1,5}){3}\z",RegexOptions.CultureInvariant);
        static readonly Regex EnginePattern=new Regex(@"(?:\A|\+)chromium-([0-9]{1,5}(?:\.[0-9]{1,5}){3})(?=\z|\.[a-zA-Z]|[-+])",
            RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
        readonly string note;
        internal readonly bool MatchedVersion;
        internal EmbeddedBrowser(string note,bool matchedVersion=false){this.note=note??"";MatchedVersion=matchedVersion;}
        internal bool Inconclusive {get{return note==Unknown;}}

        internal static bool Applies(string path)
        {
            if(String.IsNullOrEmpty(path) || path.Length>96)return false;
            string[] p=path.Split('\\');
            if(p.Length<4 || (!Same.Equals(p[0],"HKCU") && !Same.Equals(p[0],"HKLM")) ||
                !Same.Equals(p[1],"SOFTWARE"))return false;
            int vendor=Same.Equals(p[2],"WOW6432Node") || Same.Equals(p[2],"WOWAA32Node")?3:2;
            return (p.Length==vendor+2 || p.Length==vendor+3 && Same.Equals(p[vendor+2],"Extensions")) &&
                Same.Equals(p[vendor],"Google") && Same.Equals(p[vendor+1],"Chrome");
        }
        internal string Explain(string path){return Applies(path)?note:"";}

        static string Metadata(string path)
        {
            // Probe each ancestor before requesting VERSIONINFO. Never load or execute a component.
            var state=LeftoverScanner.Probe(path,false,null);
            if(state==LeftoverScanner.State.Missing)return null;
            if(state!=LeftoverScanner.State.Present)throw new IOException();
            var version=FileVersionInfo.GetVersionInfo(path);
            return version.ProductVersion??version.FileVersion??"";
        }
        static IEnumerable<string> Candidates(IEnumerable<string> programFolders,IEnumerable<DesktopApp> apps,CancellationToken token)
        {
            foreach(string root in programFolders)
            {
                token.ThrowIfCancellationRequested();
                if(!UpgradeBackup.LocalSyntax(root) || root.Length<=3)throw new IOException();
                yield return Path.Combine(root,NvidiaFolder);
                yield return Path.Combine(root,@"Common Files\Adobe\Adobe Desktop Common\CEF");
                yield return Path.Combine(root,@"Autodesk\Genuine Service");
            }
            // Only check fixed relative names under registered local locations. Never
            // enumerate a directory or expand values from a registration into commands.
            int remaining=512;
            var seen=new HashSet<string>(Same);
            foreach(var app in apps)
            {
                token.ThrowIfCancellationRequested();
                if(remaining--<=0)throw new IOException();
                string folder=(app==null?"":app.Location??"").Trim().Trim('"').TrimEnd('\\');
                if(!UpgradeBackup.LocalSyntax(folder) || folder.Length<=3 || !seen.Add(folder))continue;
                yield return folder;
                yield return Path.Combine(folder,"CEF");
                yield return Path.Combine(folder,"bin");
                if(Same.Equals(app.Name,"Steam") || Same.Equals(Path.GetFileName(folder),"Steam"))
                {
                    yield return Path.Combine(folder,@"bin\cef\cef.win64");
                    yield return Path.Combine(folder,@"bin\cef\cef.win7x64");
                }
            }
        }
        internal static EmbeddedBrowser Read(IEnumerable<DesktopApp> apps,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var beacon=new HistoryProbe().ReadString(false,@"SOFTWARE\Chromium\BLBeacon","version");
                var folders=new List<string>{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)};
                if(Environment.Is64BitOperatingSystem)folders.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
                return Read(apps,token,beacon,folders,Metadata);
            }
            catch(OperationCanceledException){throw;}
            catch(Exception){return new EmbeddedBrowser(Unknown);}
        }
        internal static EmbeddedBrowser Read(IEnumerable<DesktopApp> apps,CancellationToken token,
            string beacon,IEnumerable<string> programFolders,Func<string,string> version)
        {
            token.ThrowIfCancellationRequested();
            string note=beacon==null?"":"本机留有 Chromium 版本记录，无法排除其他软件的内置浏览器仍使用此项，已保留。";
            bool uncertain=false;
            try
            {
                foreach(string folder in Candidates(programFolders,apps,token))
                {
                    token.ThrowIfCancellationRequested();
                    if(!UpgradeBackup.LocalSyntax(Path.Combine(folder,"NVIDIA App.exe"))){uncertain=true;continue;}
                    try
                    {
                        string cef=version(Path.Combine(folder,"libcef.dll"));
                        if(cef==null)continue;
                        string elf=version(Path.Combine(folder,"chrome_elf.dll"));
                        if(!VersionPattern.IsMatch(elf??"") || EnginePattern.Match(cef).Groups[1].Value!=elf)
                        {uncertain=true;continue;}
                        if(elf!=beacon)
                        {
                            note="发现内置 Chromium 组件，可能使用此项，已保留。";
                            continue;
                        }
                        bool nvidia=folder.EndsWith(@"\"+NvidiaFolder,StringComparison.OrdinalIgnoreCase) &&
                            !String.IsNullOrEmpty(version(Path.Combine(folder,"NVIDIA App.exe")));
                        return new EmbeddedBrowser((nvidia?"NVIDIA App 内置的":"检测到内置的")+" Chromium "+elf+
                            " 与本机记录的版本一致，可能使用此项，已保留。",true);
                    }
                    catch(OperationCanceledException){throw;}
                    catch(Exception){uncertain=true;}
                }
            }
            catch(OperationCanceledException){throw;}
            catch(Exception){uncertain=true;}
            return new EmbeddedBrowser(note.Length==0 && uncertain?Unknown:note);
        }
    }
}
