using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace QingJian
{
    // Read only the bounded LinkInfo structure of an ordinary local .lnk.
    // MS-SHLLINK 2.1–2.3. Never invoke the shell, resolve a shortcut or probe UNC targets.
    internal static class StorageLinks
    {
        static string Field(byte[] b,int start,int length,bool wide)
        {
            if(start<28 || start>=b.Length || length<0 || length>b.Length-start)return null;
            int end=start;
            while(end<start+length)
            {
                if(wide && end+1>=start+length)return null;
                if(b[end]==0 && (!wide || b[end+1]==0))
                    return (wide?Encoding.Unicode:Encoding.Default).GetString(b,start,end-start);
                end+=wide?2:1;
            }
            return null;
        }

        internal static string Target(Stream stream)
        {
            if(stream.Length<104 || stream.Length>1024*1024)return null;
            var reader=new BinaryReader(stream);
            if(reader.ReadUInt32()!=76 || new Guid(reader.ReadBytes(16))!=new Guid("00021401-0000-0000-C000-000000000046"))return null;
            uint flags=reader.ReadUInt32();
            if((flags&2)==0 || (flags&0x5300)!=0)return null; // No link info, environment, MSI or suppressed target.
            stream.Position=76;
            if((flags&1)!=0)
            {
                int size=reader.ReadUInt16();
                if(size<2 || stream.Position+size+28>stream.Length)return null;
                stream.Position+=size;
            }
            int len=reader.ReadInt32();
            if(len<28 || len>stream.Length-stream.Position+4)return null;
            stream.Position-=4; byte[] b=reader.ReadBytes(len);
            int header=BitConverter.ToInt32(b,4);
            if((header!=28 && header<36) || header>len || BitConverter.ToUInt32(b,8)!=1)return null;
            bool wide=header>=36 && BitConverter.ToUInt32(b,28)>0;
            int offset=BitConverter.ToInt32(b,wide?28:16), suffix=BitConverter.ToInt32(b,wide?32:24);
            if(offset<header || offset>=len || suffix<header || suffix>=len)return null;
            string target=Field(b,offset,len-offset,wide);
            string rest=Field(b,suffix,len-suffix,wide);
            if(String.IsNullOrWhiteSpace(target) || rest==null || rest.Length!=0 ||
                target.Length<4 || target[1]!=':' || target[2]!='\\' || target.Contains("%") ||
                target.IndexOfAny(new[]{'?','*','"','|','<','>','\ufffd'})>=0)return null;
            return target;
        }

        internal static bool Missing(string path)
        {
            if(!StorageFiles.Local(path) || SafeStore.IsProtected(path)) return false;
            string at=path.Substring(0,3);
            foreach(var name in path.Substring(3).Split('\\'))
            {
                if(name.Length==0 || name.EndsWith(".") || name.EndsWith(" "))return false;
                at=Path.Combine(at,name);
                try
                {
                    var flags=File.GetAttributes(at);
                    if((flags&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)return false;
                    if(!at.Equals(path,StorageFiles.Same) && (flags&FileAttributes.Directory)==0)return false;
                }
                catch(FileNotFoundException){return DiskCatalog.IsReady(path.Substring(0,3));}
                catch(DirectoryNotFoundException){return DiskCatalog.IsReady(path.Substring(0,3));}
                catch(Exception){return false;}
            }
            return false;
        }
    }

    internal sealed class StorageScan : ScanControl
    {
        internal const long MB=1048576;
        internal readonly StorageMode Mode;
        internal readonly List<StorageItem> Items=new List<StorageItem>();
        internal readonly Dictionary<string,long> Sizes=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        internal readonly List<string> Roots=new List<string>();
        internal long Top;
        internal int Visited,Skipped,Groups,Accessible;
        internal bool Limited;
        internal volatile string Status="正在检查文件夹";
        internal bool GameOnly;
        internal readonly HashSet<string> ActiveGames=new HashSet<string>();
        internal Func<string,bool> GameInUse=StorageSources.GameRunning;
        readonly DateTime cutoff=DateTime.UtcNow.AddDays(-30);
        readonly List<StorageItem> index=new List<StorageItem>();
        readonly HashSet<string> seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal void ReleaseScratch()
        {
            // The results window needs only Items, Sizes, Roots and the counters.
            // Drop the temporary path set and the non-matching duplicate candidates.
            seen.Clear();seen.TrimExcess();
            index.Clear();index.TrimExcess();
        }
        string source,sourceRoot;
        bool Game {get{return source=="Steam" || source=="Epic";}}
        bool CompareFiles {get{return Mode==StorageMode.Duplicate || Mode==StorageMode.Downloads;}}
        bool multi;
        internal StorageScan(StorageMode mode,CancellationToken token) : base(token){Mode=mode;}

        internal string Summary
        {
            get {return "检查 "+Visited.ToString("N0")+" 处，跳过 "+Skipped.ToString("N0")+" 处"+
                (CompareFiles?"，抽样排除 "+Filtered+" 项，复用摘要 "+CacheHits+" 项":"")+
                (Limited?"。已到检查或读取上限，结果不完整。":"。");}
        }
        internal void Run(string[] roots)
        {
            multi=roots.Length>1 || roots.Any(r=>r.Length==3);
            foreach(string root in roots)ScanRoot(root,"");
            if(CompareFiles)
            {
                Compare();
                if(Mode==StorageMode.Downloads)
                {
                    foreach(var f in index.Where(f=>f.Group==0 && StorageSources.OldPackage(f)).OrderByDescending(f=>f.Bytes))
                    {
                        f.Hash=null;
                        f.Kind=StorageSources.PackageName(f.Path);
                        Items.Add(f);
                    }
                }
                index.Clear();
            }
            else Items.Sort((a,b)=>b.Bytes.CompareTo(a.Bytes));
            foreach(var f in Items){Checkpoint();f.CheckUsage();}
        }
        internal void ScanRoot(string path,string area)
        {
            Checkpoint();
            try
            {
                if(String.IsNullOrEmpty(path))return;
                if(path.Length>3)path=path.TrimEnd('\\');
                if(Mode==StorageMode.Downloads && !StorageSources.DownloadLocation(path)){Skipped++;return;}
                if(!StorageFiles.DirectoryOK(path,Mode)){Skipped++;return;}
                source=area;sourceRoot=path;
                Roots.Add(path);
                Walk(path,0,null);
            }
            catch(OperationCanceledException){throw;}
            catch(Exception){Skipped++;}
        }
        internal void Standard(string chat)
        {
            var app=StorageFiles.Folder(Environment.SpecialFolder.ApplicationData);
            var local=StorageFiles.Folder(Environment.SpecialFolder.LocalApplicationData);
            var docs=StorageFiles.Folder(Environment.SpecialFolder.MyDocuments);
            Games(true,true);
            foreach(var kind in new[]{Environment.SpecialFolder.DesktopDirectory,Environment.SpecialFolder.CommonDesktopDirectory,
                Environment.SpecialFolder.StartMenu,Environment.SpecialFolder.CommonStartMenu})
                ScanRoot(StorageFiles.Folder(kind),"快捷方式");
            if(!String.IsNullOrEmpty(chat))ScanRoot(chat,"自选聊天目录");
            ScanRoot(StorageSources.Downloads(),"游戏安装包");
            foreach(var root in new[]{app,local})
                foreach(string service in new[]{"WeChat","Weixin","QQ","QQNT"})
                    ScanRoot(Path.Combine(root,"Tencent",service),service.StartsWith("QQ")?"QQ":"微信");
            foreach(string name in new[]{"WeChat Files","xwechat_files","Tencent Files"})
                ScanRoot(Path.Combine(docs,name),name=="Tencent Files"?"QQ":"微信");
            Items.Sort((a,b)=>b.Bytes.CompareTo(a.Bytes));
        }

        internal void Games(bool steam,bool epic)
        {
            if(steam)
            {
                if(GameInUse("Steam"))ActiveGames.Add("Steam");
                else foreach(var root in StorageSources.SteamCacheRoots())ScanRoot(root,"Steam");
            }
            if(epic)
            {
                if(GameInUse("Epic"))ActiveGames.Add("Epic");
                else
                {
                    var local=StorageFiles.Folder(Environment.SpecialFolder.LocalApplicationData);
                    if(!String.IsNullOrEmpty(local))ScanRoot(Path.Combine(local,@"EpicGamesLauncher\Saved"),"Epic");
                }
            }
            Items.Sort((a,b)=>b.Bytes.CompareTo(a.Bytes));
        }

        void Walk(string dir,int level,string bucket)
        {
            if(level>32){Skipped++;Limited=true;return;}
            try
            {
                foreach(var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                {
                    Checkpoint();
                    if(Visited>=1000000 || Items.Count>=100000 ||
                        (CompareFiles && index.Count>=100000)){Limited=true;return;}
                    Visited++;
                    if((Visited%128)==1)Status="已检查 "+Visited.ToString("N0")+" 处";
                    try
                    {
                        var path=entry.FullName;
                        bool folder=entry is DirectoryInfo;
                        var mask=StorageFiles.Unsafe;
                        if(Mode==StorageMode.Space && folder &&
                            (entry.Name.Equals("AppData",StorageFiles.Same) || entry.Name.Equals("ProgramData",StorageFiles.Same)))
                            mask&=~FileAttributes.Hidden;
                        if(!StorageFiles.AllowedName(path,Mode) || (entry.Attributes&mask)!=0)
                        {Skipped++; continue;}
                        if(folder)
                        {
                            if(Mode==StorageMode.Downloads || Mode==StorageMode.Special && source=="游戏安装包")continue;
                            if(Mode==StorageMode.Special && Game && !StorageSources.GameFolder(source,sourceRoot,path,false))continue;
                            Walk(path,level+1,bucket??path);
                            continue;
                        }
                        var file=(FileInfo)entry;
                        if(Mode==StorageMode.Space)
                        {
                            var key=bucket??"";
                            long total; Sizes.TryGetValue(key,out total);
                            Sizes[key]=total+file.Length; Top+=file.Length;Accessible++;
                        }
                        else if(Mode==StorageMode.Special)Consider(file);
                        else if(Mode==StorageMode.Downloads && file.Length>0)
                        {
                            var item=StorageFiles.Item(file,"");
                            item.DownloadRoot=sourceRoot;
                            if(!StorageSources.DownloadCandidate(item) || !seen.Add(path))continue;
                            if(StorageSources.PackageName(path)==null)item.ReviewOnly=true;
                            index.Add(item);
                        }
                        else if(StorageFiles.PersonalFile(path) && file.Length>0)
                        {
                            if(Mode==StorageMode.Duplicate && (!multi || file.Length>=MB) && seen.Add(path))
                                index.Add(StorageFiles.Item(file,""));
                            if(Mode==StorageMode.Move && file.Length>=100*MB && seen.Add(path))
                                Items.Add(StorageFiles.Item(file,"个人大文件"));
                        }
                    }
                    catch(OperationCanceledException){throw;}
                    catch(Exception){Skipped++;}
                }
            }
            catch(OperationCanceledException){throw;}
            catch(Exception){Skipped++;}
        }

        void Compare()
        {
            const long limit=16L*1024*MB;
            var digests=new DigestIndex(this,limit);
            var sizes=index.GroupBy(f=>f.Bytes).Where(g=>g.Count()>1).OrderBy(g=>g.Key).ToList();
            BeginDigests(sizes.Sum(g=>g.Count()));
            foreach(var size in sizes)
            {
                Checkpoint();
                Status="核对 SHA-256  ·  读取预算已用 "+Format.Size(ReadBytes);
                var hashes=new Dictionary<string,List<StorageItem>>();
                if(limit-ReadBytes<size.Key){Limited=true;break;}
                var results=digests.Compare(size.ToList(),size.Key,f=>f.Path,f=>StorageFiles.Read(f,Mode),
                    (f,e)=>Skipped++, f=>Limited=true);
                foreach(var file in size)
                {
                    if(!results.TryGetValue(file,out file.Hash))continue;
                    List<StorageItem> group;
                    if(!hashes.TryGetValue(file.Hash,out group))hashes[file.Hash]=group=new List<StorageItem>();
                    group.Add(file);
                }
                foreach(var group in hashes.Values.Where(g=>g.Count>1))
                {
                    Groups++;
                    var ordered=group.OrderByDescending(f=>f.ReviewOnly).ThenBy(f=>f.Created)
                        .ThenBy(f=>f.Path,StringComparer.OrdinalIgnoreCase).ToList();
                    ordered[0].Keep(true);
                    foreach(var f in ordered){f.Group=Groups;f.Kind="重复组 "+Groups.ToString("D3");Items.Add(f);}
                }
            }
            digests.Save();
            Items.Reverse();
            Items.Sort((a,b)=>a.Group!=b.Group?b.Group.CompareTo(a.Group):
                a.Keeper!=b.Keeper?b.Keeper.CompareTo(a.Keeper):StringComparer.OrdinalIgnoreCase.Compare(a.Path,b.Path));
        }

        static readonly HashSet<string> Images=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {".jpg",".jpeg",".png",".gif",".bmp",".webp",".heic",".heif"};
        static readonly HashSet<string> Videos=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {".mp4",".mov",".mkv",".avi",".webm",".wmv",".m4v",".3gp"};

        void Consider(FileInfo f)
        {
            string ext=f.Extension.ToLowerInvariant(), name=f.Name.ToLowerInvariant(), reason=null, note=null;
            string[] parts=f.DirectoryName.ToLowerInvariant().Split('\\');
            bool old=f.LastWriteTimeUtc<=cutoff && f.CreationTimeUtc<=cutoff;
            bool inspect=false;
            if(source=="快捷方式")
            {
                if(ext!=".lnk")return;
                using(var stream=StorageFiles.Read(StorageFiles.Item(f,""),Mode))note=StorageLinks.Target(stream);
                if(!StorageLinks.Missing(note))return;
                reason="疑似失效快捷方式";
            }
            else if(source=="游戏安装包")
            {
                if(old && ((name.StartsWith("steamsetup") && ext==".exe") ||
                    (name.StartsWith("epicinstaller") && ext==".msi")))reason="旧游戏安装包";
            }
            else if(Game)
            {
                if(old && f.Length>0 && StorageSources.GameFolder(source,sourceRoot,f.DirectoryName,true) &&
                    StorageSources.CacheName(f.Name))reason=source+"旧缓存";
            }
            else
            {
                bool cache=parts.Any(s=>s=="cache" || s=="gpucache" || s=="code cache" ||
                    s=="httpcache" || s=="dawncache" || s=="cache_data" || s=="cachestorage");
                bool data=ext==".cache" || ext==".tmp" || ext==".temp" ||
                    (ext=="" && (name.StartsWith("f_") || name.StartsWith("data_") ||
                        name.EndsWith("_0") || name.EndsWith("_1") || name.All(Uri.IsHexDigit)));
                if(Images.Contains(ext))reason=source+"图片";
                else if(Videos.Contains(ext))reason=source+"视频";
                else if(ext==".dat" && parts.Any(s=>s=="image" || s=="img" || s=="thumb"))
                {reason=source+"图片数据"; inspect=true;note="可能是应用专用格式，交由聊天软件管理。";}
                else if(old && data && cache)reason=source+"旧缓存";
                if(reason!=null && !old)
                {inspect=true;note="创建或修改不足 30 天，仅供查看。";}
            }
            if(reason==null || !seen.Add(f.FullName))return;
            var item=StorageFiles.Item(f,reason);
            item.Game=Game?source:source=="游戏安装包"?(name.StartsWith("steamsetup")?"Steam":"Epic"):null;
            if(item.Game!=null && ActiveGames.Contains(item.Game))return;
            item.Note=note;item.ReviewOnly|=inspect;
            item.CheckUsage();
            Items.Add(item);
        }
    }
}
