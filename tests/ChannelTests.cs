using System;
using System.IO;
using System.Reflection;
using System.Threading;

namespace QingJian
{
    internal static class ChannelTests
    {
        static void Require(bool value,string label)
        {
            if(!value)throw new InvalidDataException(label);
        }
        static void Denied(Action action)
        {
            try{action();}catch(IOException){return;}
            throw new Exception("Expected rejection");
        }
        static int Main(string[] args)
        {
            try
            {
                var token=CancellationToken.None;
                var legacyAddress=ReleaseFeed.Site+"/latest.txt";
                Denied(ReleaseFeed.Parse(new Uri(legacyAddress),"99.99.0.0").RequireUpgrade);
                if(args.Length==0)
                {
                    Console.WriteLine("Unsigned upgrade blocked. Use a release web directory or --live for a full check.");
                    return 0;
                }
                bool live=args[0]=="--live";
                bool fixture=args.Length==2 && args[1]=="--portable-fixture";
                Func<string,ReleaseFeed> load=url=>live?ReleaseFeed.Check(url,token).GetAwaiter().GetResult():
                    ReleaseFeed.Parse(new Uri(url), File.ReadAllText(Path.Combine(args[0],Path.GetFileName(url))));
                var feed=load(ReleaseFeed.DefaultUrl);
                var legacy=load(legacyAddress);
                Require(feed.Verified && !legacy.Verified && legacy.Version==feed.Version && legacy.Setup==feed.Setup &&
                    legacy.Portable==feed.Portable,"Feed mismatch");
                Denied(legacy.RequireUpgrade);
                var self=Assembly.GetExecutingAssembly().Location;
                var path=Path.GetDirectoryName(self);
                if(fixture)
                {
                    Require(Path.GetFileName(self)=="QingJian.exe" && Path.GetFileName(path)=="build" &&
                        Directory.GetParent(path).Name.StartsWith("fixture-") && File.Exists(Path.Combine(path,"fixture-only.txt")) &&
                        !ProgramUpdate.Installed,"Use isolated test fixture only");
                    feed.RequireUpgrade();
                }
                else
                {
                    Require(feed.Version==ReleaseFeed.Current,"Unexpected release version");
                    Denied(feed.RequireUpgrade);
                }
                var temp=Path.Combine(path,"Channel-"+Guid.NewGuid().ToString("N"));
                SafeStore.TestRoot=Directory.CreateDirectory(temp).FullName;
                foreach(bool setup in new[]{true,false})
                {
                    var file=setup?"QingJianSetup.exe":"QingJian.zip";
                    var data=live?feed.Fetch(setup,token).GetAwaiter().GetResult():File.ReadAllBytes(Path.Combine(args[0],file));
                    string hash=setup?feed.Setup:feed.Portable;
                    ReleaseFeed.VerifyBytes(data,hash);
                    var corrupt=(byte[])data.Clone();
                    corrupt[corrupt.Length-1]^=1;
                    Denied(()=>ReleaseFeed.VerifyBytes(corrupt,hash));
                    if(fixture)
                    {
                        Denied(()=>ProgramUpdate.Stage(feed,corrupt,setup));
                        var staged=ProgramUpdate.Stage(feed,data,setup);
                        if(!setup)
                        {
                            var backup=ProgramUpdate.ReplacePortable(feed,staged);
                            Require(AssemblyName.GetAssemblyName(backup).Version==ReleaseFeed.Current,"Backup version");
                            ProgramUpdate.VerifyFile(self,feed.ProgramHash,feed.Version,false);
                            Console.WriteLine("Live process swapped in isolated folder. Old executable backed up.");
                        }
                    }
                    else
                    {
                        var target=Path.Combine(temp,setup?file:"QingJian.exe");
                        var payload=setup?data:ProgramUpdate.ReadProgram(data,feed.ProgramHash);
                        string expected=setup?hash:feed.ProgramHash;
                        ReleaseFeed.VerifyAndSave(payload,expected,target);
                        ProgramUpdate.VerifyFile(target,expected,feed.Version,setup);
                        Denied(()=>ProgramUpdate.VerifyFile(target,expected,feed.Version,!setup));
                    }
                    Console.WriteLine("Verified {0} ({1} bytes)",file,data.Length);
                }
                Console.WriteLine("Verified signed release {0} from {1}. No setup process started.",feed.Version,live?ReleaseFeed.Site:"local artifacts");
                return 0;
            }
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}
