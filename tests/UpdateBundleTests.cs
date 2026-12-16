using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace QingJian
{
    internal static class UpdateBundleTests
    {
        static int checks;
        static readonly CancellationToken token=CancellationToken.None;
        static readonly Uri mirror=ReleaseFeed.Mirror("https://downloads.example.org/qingjian/signed.txt");
        static readonly Uri primary=new Uri(ReleaseFeed.DefaultUrl);
        static string root;
        static void Check(bool ok,string reason)
        {
            if(!ok)throw new Exception(reason);
            checks++;
        }
        static void Denied(Action action)
        {
            try{action();}
            catch(IOException){checks++;return;}
            catch(InvalidDataException){checks++;return;}
            throw new Exception("Expected rejection");
        }
        static byte[] Change(byte[] source)
        {
            var bytes=(byte[])source.Clone();
            bytes[bytes.Length-1]^=1;
            return bytes;
        }
        static void Add(ZipArchive archive,string name,byte[] bytes)
        {
            using(var target=archive.CreateEntry(name).Open())target.Write(bytes,0,bytes.Length);
        }
        static string Bundle(string text,byte[] setup,byte[] portable,string extra=null)
        {
            var file=Path.Combine(root,Guid.NewGuid().ToString("N")+".qjupdate");
            using(var zip=ZipFile.Open(file,ZipArchiveMode.Create))
            {
                Add(zip,"signed.txt",Encoding.UTF8.GetBytes(text));
                Add(zip,"QingJianSetup.exe",setup);
                if(portable!=null)Add(zip,"QingJian.zip",portable);
                if(extra!=null)Add(zip,extra,setup);
            }
            return file;
        }
        static void Basics()
        {
            Check(ReleaseFeed.Mirror("")==null,"disable backup");
            foreach(string bad in new[]{"http://test.example.org/signed.txt","https://localhost/signed.txt",
                "https://example.org/signed.txt?x","https://a@example.org/signed.txt","https://example.org/latest.txt",ReleaseFeed.DefaultUrl})
                Denied(()=>ReleaseFeed.Mirror(bad));
            int calls=0;
            Denied(()=>ReleaseFeed.CheckSignedChannel(mirror,(u,t)=>{calls++;return Task.FromResult("4.0.0.0");},token).GetAwaiter().GetResult());
            Check(calls==2,"unsigned mirror rejected");
            var cts=new CancellationTokenSource();
            calls=0;
            try
            {
                ReleaseFeed.CheckSignedChannel(mirror,(u,t)=>{calls++;cts.Cancel();throw new IOException();},cts.Token).GetAwaiter().GetResult();
                throw new Exception("expected cancellation");
            }
            catch(OperationCanceledException){Check(calls==1,"no retry on user cancellation");}
            var bytes=new byte[]{1,2,3};
            Denied(()=>ReleaseFeed.FromBundle(Bundle("4.0.0.0",bytes,bytes)));
            Denied(()=>ReleaseFeed.FromBundle(Bundle("4.0.0.0",bytes,bytes,"extra.txt")));
            Denied(()=>ReleaseFeed.FromBundle(Bundle("4.0.0.0",bytes,null,"../QingJian.zip")));
            Denied(()=>ReleaseFeed.FromBundle(Bundle("4.0.0.0",bytes,null,"QingJianSetup.exe")));
            string original=Path.Combine(root,"current.exe"),next=Path.Combine(root,"update.exe"),backup=original+".bak";
            File.WriteAllText(original,"old");File.WriteAllText(next,"new");
            Denied(()=>ProgramUpdate.Swap(original,next,backup,()=>{throw new IOException("post-write mismatch");}));
            Check(File.ReadAllText(original)=="old" && File.ReadAllText(next)=="new" && !File.Exists(backup),"automatic rollback");
            File.WriteAllText(backup,"other");
            Denied(()=>ProgramUpdate.Swap(original,next,backup));
            Check(File.ReadAllText(backup)=="other" && File.ReadAllText(original)=="old","no overwrite");
        }
        static void Signed(string path,bool historical)
        {
            var feed=ReleaseFeed.FromBundle(Path.GetFullPath(path));
            Check(feed.Verified && feed.Offline && (historical?feed.Version<ReleaseFeed.Current:feed.Version==ReleaseFeed.Current),"signed release version");
            Denied(feed.RequireUpgrade);
            var text=feed.SignatureText;
            Func<Uri,CancellationToken,Task<byte[]>> noNetwork=(u,t)=>{throw new Exception("unexpected network");};
            var setup=feed.FetchFrom(true,token,noNetwork).GetAwaiter().GetResult();
            var portable=feed.FetchFrom(false,token,noNetwork).GetAwaiter().GetResult();
            var program=ProgramUpdate.ReadProgram(portable,feed.ProgramHash);
            Denied(()=>ReleaseFeed.FromBundle(Bundle(text,Change(setup),portable)));
            Denied(()=>ReleaseFeed.FromBundle(Bundle(text,setup,Change(portable))));
            Denied(()=>ReleaseFeed.FromBundle(Bundle("9"+text,setup,portable)));
            Denied(()=>ReleaseFeed.FromBundle(Bundle(text,setup,null,"QingJianSetup.exe")));
            Denied(()=>ReleaseFeed.FromBundle(Bundle(text,setup,null,"../QingJian.zip")));
            Denied(()=>ReleaseFeed.FromBundle(Bundle(text,setup,portable,"extra")));
            int calls=0;
            var release=ReleaseFeed.CheckSignedChannel(mirror,(u,t)=>{
                calls++;
                if(u==primary)throw new IOException("primary failed");
                return Task.FromResult(text);
            },token).GetAwaiter().GetResult();
            Check(calls==2 && release.Verified && release.Source==mirror && release.Address==primary,"manifest fallback");
            calls=0;
            var payload=release.FetchFrom(true,token,(u,t)=>{
                calls++;
                Check(u==new Uri(calls==1?mirror:primary,"QingJianSetup.exe"),"return to origin");
                return Task.FromResult(calls==1?Change(setup):setup);
            }).GetAwaiter().GetResult();
            Check(calls==2 && payload.SequenceEqual(setup),"retry corrupted package against same hash");
            var online=ReleaseFeed.CheckSignedChannel(mirror,(u,t)=>Task.FromResult(text),token).GetAwaiter().GetResult();
            calls=0;
            Denied(()=>online.FetchFrom(false,token,(u,t)=>{
                calls++;
                Check(u==new Uri(calls==1?primary:mirror,"QingJian.zip"),"package fallback");
                return Task.FromResult(Change(portable));
            }).GetAwaiter().GetResult());
            Check(calls==2,"no corrupted download accepted");
            string updates=Path.Combine(root,"Updates");
            var dir=Directory.CreateDirectory(Path.Combine(updates,Guid.NewGuid().ToString("N"))).FullName;
            var installer=Path.Combine(dir,"QingJianSetup.exe");
            File.WriteAllBytes(installer,setup);
            File.WriteAllText(Path.Combine(dir,"signed.txt"),text);
            var unrelated=Path.Combine(dir,"other.txt");File.WriteAllText(unrelated,"preserve");
            var item=UpdateHistory.Find(updates,true,token).Single();
            Check(item.Setup && item.Hash==feed.Setup && !item.CanRestore,"cache provenance");
            File.WriteAllBytes(installer,Change(setup));
            Denied(item.Remove);
            Check(!UpdateHistory.Find(updates,true,token).Any() && File.Exists(installer),"changed item rejected");
            File.WriteAllBytes(installer,setup);
            item.Remove();
            Check(!File.Exists(installer) && File.ReadAllText(unrelated)=="preserve","explicit cleanup keeps neighbors");
            if(!historical)
            {
                var test=Path.Combine(root,"portable.exe");
                var bak=ProgramUpdate.current+"."+feed.Version.ToString(3)+"-"+Guid.NewGuid().ToString("N").Substring(0,8)+".bak";
                File.WriteAllBytes(test,program);
                UpdateHistory.Track(test,bak);
                File.Move(test,bak);
                var copy=UpdateHistory.Find(updates,false,token).Single(f=>f.FileName==bak);
                Check(!copy.CanRestore && copy.Hash==feed.ProgramHash,"same version restore rejected");
                Denied(()=>copy.Restore());
                copy.Remove();
                Check(!File.Exists(bak) && !File.Exists(bak+".qj-version"),"tracked backup cleanup");
            }
            Console.WriteLine("Verified signed offline bundle {0}. Same/older version blocked.",feed.Version);
        }
        static int Main(string[] args)
        {
            try
            {
                root=Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Bundle-"+Guid.NewGuid().ToString("N"))).FullName;
                SafeStore.TestRoot=root;
                Basics();
                if(args.Length>0)Signed(args[0],args.Length==2 && args[1]=="--historical");
                Console.WriteLine("Update bundle tests passed ({0} checks). No network, registration or setup process.",checks);
                return 0;
            }
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}
