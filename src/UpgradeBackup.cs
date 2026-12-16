using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace QingJian
{
    // The index is an integrity check, not a signature. Recovery never invokes an
    // installer from the selected directory. Windows chooses eligible devices.
    internal static class UpgradeBackup
    {
        internal const string IndexFile="轻检-驱动备份.sha256";
        const string Header="QingJian-Driver-Packages-SHA256-v1";
        static readonly StringComparer Ignore=StringComparer.OrdinalIgnoreCase;
        static readonly Regex Control=new Regex(@"[\p{Cc}\p{Cf}]");
        static readonly Regex Firmware=new Regex(@"firmware|\bbios\b|uefi|microcode|固件|韌體|f2e7dd72-6468-4e36-b6f1-6488f42c1b52",
            RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
        internal static bool Component(string name)
        {
            return !String.IsNullOrWhiteSpace(name) && name.Length<=235 && name==name.Trim() &&
                !name.EndsWith(".") && name.IndexOfAny(Path.GetInvalidFileNameChars())<0 &&
                !Control.IsMatch(name) && !Regex.IsMatch(name,@"^(?:CON|PRN|NUL|AUX|LPT[0-9]|COM[0-9])(?:\.|$)",RegexOptions.IgnoreCase);
        }
        internal static bool LocalSyntax(string path)
        {
            if(String.IsNullOrEmpty(path)||path.Length>246||!Regex.IsMatch(path,@"^[A-Za-z]:\\"))return false;
            return path.Length==3 || path.Substring(3).Split('\\').All(Component);
        }
        internal static void RequireLocal(string path,bool directory)
        {
            if(!LocalSyntax(path) || !Ignore.Equals(Path.GetFullPath(path),path) ||
                new DriveInfo(path.Substring(0,3)).DriveType!=DriveType.Fixed)
                throw new IOException("请选择本机固定磁盘上的普通路径，避免网络位置、特殊字符和过长路径。");
            // Verify ancestors before probing a child to avoid reading through a junction.
            string current=path.Substring(0,3);
            var parts=path.Substring(3).Split(new[]{'\\'},StringSplitOptions.RemoveEmptyEntries);
            for(int n=0;n<=parts.Length;n++)
            {
                if(n>0)current=Path.Combine(current,parts[n-1]);
                bool folder=n<parts.Length || directory;
                var attrs=File.GetAttributes(current);
                if((attrs & (FileAttributes.ReparsePoint | FileAttributes.Offline))!=0 ||
                    ((attrs & FileAttributes.Directory)!=0)!=folder)
                    throw new IOException("不能通过链接、离线位置或非普通文件进行此操作。");
            }
        }
        internal sealed class Package
        {
            public string Inf, Hash;
            public override string ToString(){return Path.GetFileName(Inf)+"    ·    "+Path.GetFileName(Path.GetDirectoryName(Inf));}
        }
        internal sealed class Lease : IDisposable
        {
            internal readonly List<FileStream> Files=new List<FileStream>();
            internal void Recheck(Package package)
            {
                var current=Contents(Path.GetDirectoryName(package.Inf),0).Take(Files.Count+1)
                    .OrderBy(p=>p,StringComparer.Ordinal);
                if(!current.SequenceEqual(Files.Select(f=>f.Name),Ignore))
                    throw new IOException("核对期间驱动文件列表发生变化，已停止。");
            }
            public void Dispose() { foreach(var f in Files)f.Dispose();Files.Clear(); }
        }
        static IEnumerable<string> Contents(string root,int depth)
        {
            if(depth>24)throw new IOException("驱动目录层级过深。");
            RequireLocal(root,true);
            foreach(var file in Directory.EnumerateFiles(root))
            {
                RequireLocal(file,false);
                yield return file;
            }
            foreach(var dir in Directory.EnumerateDirectories(root))
                foreach(var file in Contents(dir,depth+1))yield return file;
        }
        static string Fingerprint(string root,Lease lease)
        {
            var files=Contents(root,0).Take(16385).OrderBy(p=>p,StringComparer.Ordinal).ToArray();
            if(files.Length==0 || files.Length>16384)throw new IOException("备份目录为空或文件过多。");
            using(var plain=new MemoryStream())
            using(var output=new BinaryWriter(plain,Encoding.UTF8,true))
            using(var sha=SHA256.Create())
            {
                foreach(var path in files)
                {
                    var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan);
                    if(lease!=null)lease.Files.Add(input);
                    try
                    {
                        output.Write(path.Substring(root.Length+1));
                        output.Write(input.Length);
                        output.Write(sha.ComputeHash(input));
                    }
                    finally {if(lease==null)input.Dispose();}
                }
                output.Flush();
                plain.Position=0;
                return BitConverter.ToString(sha.ComputeHash(plain)).Replace("-","");
            }
        }
        internal static int Index(string root)
        {
            RequireLocal(root,true);
            var lines=new List<string>{Header};
            foreach(var dir in Directory.EnumerateDirectories(root))
            {
                RequireLocal(dir,true);
                var infs=Directory.EnumerateFiles(dir).Where(x=>Ignore.Equals(Path.GetExtension(x),".inf")).ToList();
                if(infs.Count==0)continue;
                var hash=Fingerprint(dir,null);
                foreach(string inf in infs)lines.Add(hash+"\t"+inf.Substring(root.Length+1));
            }
            if(lines.Count==1)throw new IOException("未找到已导出的 INF 驱动包。请确认系统中有第三方驱动且备份目录可写。");
            using(var file=new FileStream(Path.Combine(root,IndexFile),FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var writer=new StreamWriter(file,new UTF8Encoding(false)))
                foreach(var line in lines)writer.WriteLine(line);
            return lines.Count-1;
        }
        internal static List<Package> Read(string index)
        {
            RequireLocal(index,false);
            if(!Ignore.Equals(Path.GetFileName(index),IndexFile) || new FileInfo(index).Length>8*1024*1024)
                throw new IOException("请选择导出时生成的 "+IndexFile+" 文件。");
            string root=Path.GetDirectoryName(index);
            var result=new List<Package>();
            var seen=new HashSet<string>(Ignore);
            string[] lines=File.ReadAllLines(index,new UTF8Encoding(false,true));
            if(lines.Length<2 || lines[0]!=Header)throw new IOException("备份清单格式不正确。");
            foreach(string line in lines.Skip(1))
            {
                var fields=line.Split('\t');
                if(fields.Length!=2||!Regex.IsMatch(fields[0],@"\A[0-9A-F]{64}\z"))
                    throw new IOException("备份校验信息不完整。");
                var parts=fields[1].Split('\\');
                if(parts.Length!=2 || !parts.All(Component) || !Ignore.Equals(Path.GetExtension(parts[1]),".inf") ||
                    !seen.Add(fields[1])) throw new IOException("清单中有重复或不受支持的路径。");
                var path=Path.Combine(root,fields[1]);
                if(!LocalSyntax(path))throw new IOException("备份路径过长或包含特殊字符。");
                result.Add(new Package{Inf=path,Hash=fields[0]});
            }
            return result.OrderBy(p=>Path.GetFileName(p.Inf),Ignore).ToList();
        }
        internal static Lease Verify(Package package)
        {
            RequireLocal(package.Inf,false);
            if(!Ignore.Equals(Path.GetExtension(package.Inf),".inf"))throw new IOException("只可选择备份中的单个 INF。");
            var lease=new Lease();
            try
            {
                if(Fingerprint(Path.GetDirectoryName(package.Inf),lease)!=package.Hash)
                    throw new IOException("驱动包校验失败。文件已变化或不完整，已停止。");
                return lease;
            }
            catch {lease.Dispose();throw;}
        }
        internal static string Details(Package package)
        {
            RequireLocal(package.Inf,false);
            if(new FileInfo(package.Inf).Length>16*1024*1024)throw new IOException("此 INF 文件过大，请使用系统工具复核。");
            var text=File.ReadAllText(package.Inf,Encoding.Default);
            if(text.IndexOf('\0')>=0 || Firmware.IsMatch(package.Inf+" "+text))
                throw new IOException("检测到可能的固件包或无法识别的格式。请按硬件厂商说明处理。");
            string section="";
            var details=new List<string>();
            bool hasClass=false;
            foreach(string line in text.Split('\n'))
            {
                var trimmed=line.Split(';')[0].Trim();
                if(trimmed.StartsWith("[")){section=trimmed;continue;}
                if(!Ignore.Equals(section,"[Version]"))continue;
                var parts=trimmed.Split(new[]{'='},2);
                if(parts.Length!=2)continue;
                string key=parts[0].Trim(),value=parts[1].Trim().Trim('"');
                if(Ignore.Equals(key,"Class") && Regex.IsMatch(value,@"\A[A-Za-z0-9_-]+\z"))hasClass=true;
                if(new[]{"Class","Provider","DriverVer"}.Contains(key,Ignore) && !Control.IsMatch(value) && value.Length<=128 && details.Count<5)
                    details.Add(key+"    "+value);
            }
            if(!hasClass)throw new IOException("无法核实此驱动的设备类别，请改用设备管理器。");
            return String.Join("\r\n",details);
        }
        internal static string Arguments(bool backup,string path)
        {
            if(!LocalSyntax(path) || path.Length<=3 || (!backup && !Ignore.Equals(Path.GetExtension(path),".inf")))
                throw new IOException("驱动路径无效。");
            return backup?"/export-driver * \""+path+"\"":"/add-driver \""+path+"\" /install";
        }
        internal static int Run(bool backup,string path)
        {
            RequireLocal(path,backup);
            string program=Path.Combine(Environment.SystemDirectory,"pnputil.exe");
            if(!File.Exists(program))throw new IOException("未找到 Windows 驱动工具 PnPUtil。");
            var info=new ProcessStartInfo(program,Arguments(backup,path)){UseShellExecute=true,Verb="runas",
                WorkingDirectory=Environment.SystemDirectory,WindowStyle=ProcessWindowStyle.Hidden};
            try
            {
                using(var proc=Process.Start(info))
                {
                    if(proc==null)throw new IOException("Windows 未启动驱动工具。");
                    proc.WaitForExit();
                    int code=proc.ExitCode;
                    if(code!=0 && code!=3010)throw new IOException("PnPUtil 返回 "+code+"。未能确认操作成功，请检查权限、驱动签名和系统兼容性。");
                    return code;
                }
            }
            catch(Win32Exception ex){if(ex.NativeErrorCode==1223)throw new OperationCanceledException("已取消管理员授权。");throw;}
        }
    }
}
