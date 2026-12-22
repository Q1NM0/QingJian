using System;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace QingJian
{
    // Legacy feeds are download-only. A mirror and an offline archive must both
    // pass exactly the same publisher-key verification as the primary channel.
    internal sealed class ReleaseFeed
    {
        internal const string Site="https://qingjian-updates.mighty-cream-5687.chatgpt.site";
        internal const string DefaultUrl=Site+"/signed.txt";
        internal static readonly Version Current=Assembly.GetExecutingAssembly().GetName().Version;
        internal string ProgramHash {get;private set;}
        internal bool Verified {get;private set;}
        internal Version Version;
        internal Uri Address;
        internal string Setup,Portable;
        internal const string MirrorFile="update-mirror.txt";
        const int PackageLimit=32*1024*1024;
        internal string SignatureText {get;private set;}
        internal Uri Source {get;private set;}
        Uri secondary;
        byte[] setupBytes,portableBytes;
        internal bool Offline {get{return setupBytes!=null;}}
        internal static Uri Mirror(string text)
        {
            if(String.IsNullOrWhiteSpace(text))return null;
            var uri=Endpoint(text);
            if(uri==new Uri(DefaultUrl) || !uri.AbsolutePath.EndsWith("/signed.txt",StringComparison.Ordinal) ||
               uri.HostNameType!=UriHostNameType.Dns || !uri.DnsSafeHost.Contains(".") || uri.AbsoluteUri.Length>1024)
                throw new IOException("请填写另一个 HTTPS 域名下的 signed.txt 直链，留空可关闭备用线路。");
            return uri;
        }
        internal static Uri Endpoint(string raw)
        {
            Uri uri;
            if(String.IsNullOrWhiteSpace(raw) || !Uri.TryCreate(raw.Trim(),UriKind.Absolute,out uri) || uri.Scheme!=Uri.UriSchemeHttps ||
                uri.UserInfo.Length>0 || uri.IsLoopback || uri.Query.Length>0 || uri.Fragment.Length>0 || uri.IsDefaultPort==false)
                throw new IOException("请输入可信的 HTTPS 版本文件直链，不带账号、参数或片段。");
            return uri;
        }
        internal static ReleaseFeed Parse(Uri address,string data)
        {
            var lines=data.Trim().TrimStart('\uFEFF').Replace("\r","").Split('\n');
            if(address==new Uri(DefaultUrl))
            {
                FeedSignature.Verify(lines);
                return new ReleaseFeed{Address=address,Version=new Version(lines[0]),Setup=lines[1],Portable=lines[2],
                    ProgramHash=lines[3],Verified=true,SignatureText=String.Join("\n",lines),Source=address};
            }
            Version version;
            if((lines.Length!=1 && lines.Length!=3) || !System.Version.TryParse(lines[0].Trim(),out version))
                throw new IOException("无法读取版本信息。请确认链接指向 latest.txt 文件。");
            var feed=new ReleaseFeed { Address=address, Version=new Version(version.Major,version.Minor,Math.Max(0,version.Build),Math.Max(0,version.Revision)) };
            if(lines.Length==3)
            {
                for(int i=1;i<=2;i++)
                {
                    if(lines[i].Length!=64 || !System.Text.RegularExpressions.Regex.IsMatch(lines[i],"^[0-9A-Fa-f]{64}$"))
                        throw new IOException("更新包校验值格式有误。");
                }
                feed.Setup=lines[1].ToUpperInvariant();
                feed.Portable=lines[2].ToUpperInvariant();
            }
            return feed;
        }
        internal static HttpClient Client(long limit)
        {
            var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,UseDefaultCredentials=false,
                SslProtocols=System.Security.Authentication.SslProtocols.Tls12})
            {
                Timeout=TimeSpan.FromSeconds(limit>1024?60:12),MaxResponseContentBufferSize=limit
            };
            client.DefaultRequestHeaders.CacheControl=new CacheControlHeaderValue{NoCache=true,NoStore=true};
            return client;
        }
        internal static async Task<string> Manifest(Uri uri,CancellationToken token)
        {
            using(var client=Client(1024))
            using(var response=await client.GetAsync(uri,token))
            {
                UpdateConnection.CheckStatus((int)response.StatusCode);
                string data=await response.Content.ReadAsStringAsync();
                token.ThrowIfCancellationRequested();
                return data;
            }
        }
        internal static async Task<ReleaseFeed> Check(string address,CancellationToken token)
        {
            var uri=Endpoint(address);
            return Parse(uri,await Manifest(uri,token));
        }
        internal static Task<ReleaseFeed> CheckSignedChannel(CancellationToken token)
        {
            Uri mirror=null;
            try{mirror=Mirror(SafeStore.Read(MirrorFile));}catch(IOException){}
            return CheckSignedChannel(mirror,Manifest,token);
        }
        internal static async Task<ReleaseFeed> CheckSignedChannel(Uri mirror,
            Func<Uri,CancellationToken,Task<string>> read,CancellationToken token)
        {
            var main=new Uri(DefaultUrl);
            token.ThrowIfCancellationRequested();
            try
            {
                var feed=Parse(main,await read(main,token));
                token.ThrowIfCancellationRequested();
                feed.secondary=mirror;
                return feed;
            }
            catch(Exception ex)
            {
                token.ThrowIfCancellationRequested();
                if(mirror==null || !Retryable(ex))throw;
            }
            var backup=Parse(main,await read(mirror,token));
            token.ThrowIfCancellationRequested();
            backup.Source=mirror;backup.secondary=main;
            return backup;
        }
        static bool Retryable(Exception ex)
        {
            return ex is IOException || ex is HttpRequestException || ex is OperationCanceledException || ex is InvalidDataException;
        }
        static byte[] Entry(ZipArchive archive,string name,int limit)
        {
            var entry=archive.GetEntry(name);
            if(entry==null || entry.Length<=0 || entry.Length>limit)throw new IOException("离线包中的文件缺失或大小异常。");
            byte[] bytes=new byte[(int)entry.Length];
            using(var file=entry.Open())
            {
                int at=0,count;
                while(at<bytes.Length && (count=file.Read(bytes,at,bytes.Length-at))>0)at+=count;
                if(at!=bytes.Length || file.ReadByte()!=-1)throw new IOException("离线包未下载完整。");
            }
            return bytes;
        }
        internal static ReleaseFeed FromBundle(string path)
        {
            if(!String.Equals(Path.GetExtension(path),".qjupdate",StringComparison.OrdinalIgnoreCase))
                throw new IOException("请选择轻检专用的 .qjupdate 更新包。");
            UpgradeBackup.RequireLocal(path,false);
            using(var input=File.OpenRead(path))
            {
                if(input.Length<22 || input.Length>2*PackageLimit+65536)throw new IOException("更新包大小无效。");
                // Our three-entry format has no ZIP64 directory, archive comment or split disks.
                input.Position=input.Length-22;
                var tail=new byte[22];
                if(input.Read(tail,0,22)!=22 || BitConverter.ToUInt32(tail,0)!=0x06054b50 ||
                   BitConverter.ToUInt32(tail,4)!=0 || BitConverter.ToUInt16(tail,8)!=3 ||
                   BitConverter.ToUInt16(tail,10)!=3 || BitConverter.ToUInt32(tail,12)>16384 ||
                   (long)BitConverter.ToUInt32(tail,16)+BitConverter.ToUInt32(tail,12)!=input.Length-tail.Length ||
                   BitConverter.ToUInt16(tail,20)!=0)throw new IOException("更新包结构无效。");
                input.Position=0;
                using(var zip=new ZipArchive(input,ZipArchiveMode.Read))
                {
                    if(zip.Entries.Count!=3)throw new IOException("更新包必须仅包含签名清单、安装包和便携包。");
                    var text=new UTF8Encoding(false,true).GetString(Entry(zip,"signed.txt",1024));
                    var feed=Parse(new Uri(DefaultUrl),text);
                    feed.setupBytes=Entry(zip,"QingJianSetup.exe",PackageLimit);
                    VerifyBytes(feed.setupBytes,feed.Setup);
                    feed.portableBytes=Entry(zip,"QingJian.zip",PackageLimit);
                    VerifyBytes(feed.portableBytes,feed.Portable);
                    ProgramUpdate.ReadProgram(feed.portableBytes,feed.ProgramHash);
                    return feed;
                }
            }
        }
        internal static void VerifyAndSave(byte[] data,string expected,string fileName)
        {
            VerifyBytes(data,expected);
            SafeStore.CheckDir(Path.GetDirectoryName(fileName),false);
            using(var stream=new FileStream(fileName,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {stream.Write(data,0,data.Length);stream.Flush(true);}
            MarkDownload(fileName);
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,EntryPoint="CreateFileW",ExactSpelling=true)]
        static extern SafeFileHandle OpenZone(string path,uint access,uint share,IntPtr security,uint mode,uint flags,IntPtr template);
        // Framework File.WriteAllText rejects alternate streams. Use the native file handle
        // to retain Windows' internet zone on the downloaded file before a handoff.
        static void MarkDownload(string path)
        {
            using(var h=OpenZone(path+":Zone.Identifier",0x40000000,0,IntPtr.Zero,2,0x00200000,IntPtr.Zero))
            {
                if(h.IsInvalid)throw new IOException("磁盘不支持 Windows 下载来源标记，请通过浏览器下载。");
                using(var stream=new FileStream(h,FileAccess.Write))
                {
                    var bytes=Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n");
                    stream.Write(bytes,0,bytes.Length);
                }
            }
        }
        internal static void VerifyBytes(byte[] data,string expected)
        {
            using(var h=SHA256.Create())
            {
                if(data.Length<2 || BitConverter.ToString(h.ComputeHash(data)).Replace("-","")!=expected)
                    throw new IOException("更新包与清单中的 SHA-256 不一致，未保存。");
            }
        }
        internal bool CanUpgrade {get{return Verified && Address==new Uri(DefaultUrl) && Version>Current;}}
        internal void RequireUpgrade()
        {
            if(!CanUpgrade)
                throw new IOException("只可安装通过签名验证且版本更高的轻检更新。");
        }
        internal static async Task<byte[]> Download(Uri uri,CancellationToken token)
        {
            using(var client=Client(PackageLimit))
            using(var response=await client.GetAsync(uri,token))
            {
                UpdateConnection.CheckStatus((int)response.StatusCode);
                return await response.Content.ReadAsByteArrayAsync();
            }
        }
        internal Task<byte[]> Fetch(bool installer,CancellationToken token)
        {
            return FetchFrom(installer,token,Download);
        }
        internal async Task<byte[]> FetchFrom(bool installer,CancellationToken token,Func<Uri,CancellationToken,Task<byte[]>> read)
        {
            string name=installer?"QingJianSetup.exe":"QingJian.zip";
            string hash=installer?Setup:Portable;
            token.ThrowIfCancellationRequested();
            try
            {
                var data=Offline?(installer?setupBytes:portableBytes):await read(new Uri(Source??Address,name),token);
                token.ThrowIfCancellationRequested();
                VerifyBytes(data,hash);
                return data;
            }
            catch(Exception ex)
            {
                token.ThrowIfCancellationRequested();
                if(Offline || !Verified || secondary==null || !Retryable(ex))throw;
            }
            var backup=await read(new Uri(secondary,name),token);
            token.ThrowIfCancellationRequested();
            VerifyBytes(backup,hash);
            return backup;
        }
        internal async Task Save(bool installer,string target,CancellationToken token)
        {
            string expected=installer?Setup:Portable;
            if(String.IsNullOrEmpty(expected) || !String.Equals(Path.GetExtension(target),installer?".exe":".zip",StringComparison.OrdinalIgnoreCase))
                throw new IOException("文件类型错误或缺少校验值。");
            var data=await Fetch(installer,token);
            token.ThrowIfCancellationRequested();
            VerifyAndSave(data,expected,target);
        }
    }
}
