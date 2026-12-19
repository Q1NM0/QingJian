using System;
using System.IO;

namespace QingJian
{
    // Only query public OS metadata. No registry writes, user history or application data.
    internal static class HistoryProbeTests
    {
        const string VersionKey=@"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        static int checks;
        static void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException(label);
            checks++;
        }
        static void Reject(Action read,string label)
        {
            try{read();}
            catch(IOException){checks++;return;}
            throw new InvalidOperationException(label);
        }
        static void Run()
        {
            var probe=new HistoryProbe();
            var absent="Missing-"+Guid.NewGuid().ToString("N");
            Check(probe.Exists(true,VersionKey),"public system key");
            Check(!probe.Exists(false,@"SOFTWARE\Classes\Applications\"+absent+".exe"),"user classes uses the system classes view");
            if(Environment.Is64BitOperatingSystem)
            {
                Check(!probe.Exists(true,@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\"+absent+".exe"),
                    "shared App Paths uses the Windows 32-bit view");
            }
            Check(!probe.Exists(true,VersionKey+"\\"+absent+@"\Leaf"),"absent intermediate key");
            Check(!probe.Exists(false,@"SOFTWARE\"+absent),"absent user key");
            Check(probe.Value(true,VersionKey,"InstallDate"),"DWORD metadata without data");
            Check(!probe.Value(true,VersionKey,absent),"absent value");
            Check(!probe.Value(true,VersionKey+"\\"+absent,"CurrentBuildNumber"),"absent key for metadata");
            int build;
            Check(Int32.TryParse(probe.ReadString(true,VersionKey,"CurrentBuildNumber"),out build) &&
                build>=10240,"short numeric REG_SZ");
            Check(probe.ReadString(true,VersionKey,absent)==null,"absent string");
            Check(probe.ReadString(true,VersionKey+"\\"+absent,"CurrentBuildNumber")==null,"absent key for string");
            Reject(()=>probe.ReadString(true,VersionKey,"InstallDate"),"non-string value is not missing");
            Reject(()=>probe.Exists(true,VersionKey+"\0ignored"),"no NUL truncation of paths");
            Reject(()=>probe.Value(true,VersionKey,"InstallDate\0ignored"),"no NUL truncation of value names");
            Reject(()=>probe.ReadString(true,VersionKey+"\\"+absent,null),"invalid name even when key missing");
            Reject(()=>probe.Exists(false,@"SOFTWARE\\Missing"),"empty path segment");
            Reject(()=>probe.Exists(true,@"SYSTEM\Select"),"scope restricted to SOFTWARE");
            Check(probe.DirectoryState(Environment.CurrentDirectory)==LeftoverScanner.State.Present,"local directory");
            Check(probe.DirectoryState(Path.GetFullPath(absent))==LeftoverScanner.State.Missing,"missing directory");
            foreach(string path in new[]{null,"",@"..\Other",@"\\host\share",@"C:\Foo\..\Bar"})
                Check(probe.DirectoryState(path)==LeftoverScanner.State.Unknown,"unsafe path stays unknown");
        }
        static int Main()
        {
            try{Run();Console.WriteLine("History probe checks passed: "+checks);return 0;}
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}
