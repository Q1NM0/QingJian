using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Xml;

namespace QingJian
{
    // A missing preference selects the normal built-in default. Only these
    // three personal, non-operational settings may be retired on confirmation.
    internal sealed class PreferenceCheck
    {
        internal readonly string Title,Problem;
        readonly string path;
        readonly byte[] snapshot;
        internal bool CanRepair {get{return snapshot!=null;}}
        PreferenceCheck(string title,string file,string problem,byte[] content)
        {Title=title;path=file;Problem=problem;snapshot=content;}

        static byte[] Read(string file)
        {
            UpgradeBackup.RequireLocal(file,false);
            using(var input=File.OpenRead(file))
            using(var reader=new BinaryReader(input))
            {
                if(!SafeStore.SingleLink(input) || input.Length>8192 ||
                    (File.GetAttributes(file)&(FileAttributes.System|FileAttributes.ReadOnly))!=0)
                    throw new IOException("无法核对设置文件。");
                return reader.ReadBytes((int)input.Length);
            }
        }
        static bool Display(string text)
        {
            var p=text.Split('|');
            return p.Length==7 && new[]{"True","False","Hidden"}.Contains(p[0]) &&
                p.Skip(1).Take(3).All(x=>x=="True" || x=="False") &&
                new[]{"90","100","110","120","130"}.Contains(p[4]) &&
                new[]{"5","10","15","20"}.Contains(p[5]) && new[]{"7","15","30"}.Contains(p[6]);
        }
        internal static List<PreferenceCheck> Inspect()
        {
            DataLocation.CheckCurrent();
            string folder=SafeStore.Data;
            var issues=new List<PreferenceCheck>();
            Action<string,string,Func<string,bool>,bool> inspect=(name,title,valid,allowed)=>{
                string file=Path.Combine(folder,name);
                try
                {
                    var bytes=Read(file);
                    try{if(valid(new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF').Trim()))return;}
                    catch(DecoderFallbackException){}
                    issues.Add(new PreferenceCheck(title,file,allowed?"内容损坏，可备份后恢复默认":"请在设置中核对",allowed?bytes:null));
                }
                catch(FileNotFoundException){}
                catch(DirectoryNotFoundException){}
                catch(Exception){issues.Add(new PreferenceCheck(title,file,"文件无法安全读取，已保留",null));}
            };
            Func<string,bool> mode=x=>x=="0" || x=="1" || x=="2";
            inspect("appearance.txt","明暗主题",x=>x=="light" || x=="dark",true);
            inspect("accent-31.txt","主题色",Desktop.ValidAccent,true);
            inspect("scan-mode.txt","扫描档位",mode,true);
            inspect("runtime-31.txt","运行方式",mode,false);
            inspect("display-v3.txt","显示与提醒",Display,false);
            inspect(DisplaySettings.RenderFile,"界面绘制",x=>x=="software" || x=="system",true);
            inspect(DisplaySettings.LightFile,"轻量首页",x=>x=="on" || x=="off",true);
            inspect(DisplaySettings.ReturnFile,"返回轻量首页后释放内存",x=>x=="on" || x=="off",true);
            inspect(DisplaySettings.ToolsFile,"轻量工具",x=>x=="on" || x=="off",true);
            inspect("startup-update.txt","启动更新",x=>x=="on" || x=="off",false);
            return issues;
        }
        internal string Repair()
        {
            lock(SafeStore.gate)
            {
                DataLocation.CheckCurrent();
                if(!CanRepair || Path.GetDirectoryName(path)!=SafeStore.Data || !Read(path).SequenceEqual(snapshot))
                    throw new IOException("配置已变化或不支持修复，请重新检查。");
                string backup=path+"."+Guid.NewGuid().ToString("N").Substring(0,12)+".bak";
                if(!UpgradeBackup.LocalSyntax(backup))throw new IOException("备份路径过长。");
                // Same directory, no overwrite. If an edit raced this move,
                // put that exact file back without replacing a newer choice.
                File.Move(path,backup);
                try{
                    if(!Read(backup).SequenceEqual(snapshot) || File.Exists(path))
                        throw new IOException("修复时设置已变化。");
                }
                catch{
                    if(!File.Exists(path))File.Move(backup,path);
                    throw;
                }
                return backup;
            }
        }
    }

    internal static partial class ProgramUpdate
    {
        // The CLR refuses to load the same identity twice for reflection.
        // Reuse metadata only when the entire file digest is unchanged.
        static readonly Dictionary<string,Assembly> images=new Dictionary<string,Assembly>();
        static Assembly Metadata(byte[] bytes)
        {
            using(var sha=SHA256.Create())
            lock(images)
            {
                string id=BitConverter.ToString(sha.ComputeHash(bytes));
                Assembly image;
                if(!images.TryGetValue(id,out image))images[id]=image=Assembly.ReflectionOnlyLoad(bytes);
                return image;
            }
        }
        // Read metadata, never load updater-provided code for execution. Older
        // releases may use different UI resources and still support rollback.
        internal static void InspectImage(byte[] bytes,Version version,bool running)
        {
            var app=Metadata(bytes);
            var identity=app.GetName();
            var self=Assembly.GetExecutingAssembly();
            if(identity.Version!=version || app.EntryPoint==null ||
                identity.Name!=(running?self.GetName().Name:"QingJian") ||
                (running && app.ManifestModule.ModuleVersionId!=self.ManifestModule.ModuleVersionId))
                throw new IOException("程序标识、入口或版本不一致。");
            var info=app.GetManifestResourceInfo("Main.xaml");
            if(info==null && !running && version<new Version(3,3,0,0))return;
            if(info==null || (info.ResourceLocation&ResourceLocation.Embedded)==0)
                throw new IOException("界面资源不完整。");
            if(version>=new Version(3,4,1,0))
            {
                var compiled=app.GetManifestResourceInfo(identity.Name+".g.resources");
                if(compiled==null || (compiled.ResourceLocation&ResourceLocation.Embedded)==0)
                    throw new IOException("缺少预编译界面资源。");
            }
            using(var source=app.GetManifestResourceStream("Main.xaml"))
            using(var reader=XmlReader.Create(source,new XmlReaderSettings{
                DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=4*1024*1024}))
            {
                if(reader.MoveToContent()!=XmlNodeType.Element)throw new IOException("界面资源为空。");
                while(reader.Read()){}
            }
        }
        internal static string InspectLocal()
        {
            var code=UpdateHistory.Read(current,32*1024*1024);
            InspectImage(code,ReleaseFeed.Current,true);
            var kind=Package;
            if(kind==PackageType.NeedsRepair)throw new IOException("安装登记不完整。");
            if(kind==PackageType.Portable)return "便携版  ·  版本、程序入口和界面资源正常";
            var receipt=UpdateHistory.Read(Path.Combine(home,"QingJian.install"),8192);
            var fields=Encoding.UTF8.GetString(ProtectedData.Unprotect(receipt,
                Encoding.UTF8.GetBytes(productId),DataProtectionScope.CurrentUser)).Split('\n');
            if(fields.Length!=7 || fields[0]!=productId || !String.Equals(home,fields[1],StringComparison.OrdinalIgnoreCase))
                throw new IOException("安装记录与目录不一致。");
            var components=new[]{code, UpdateHistory.Read(Path.Combine(home,"卸载轻检.exe"),32*1024*1024),
                UpdateHistory.Read(Path.Combine(home,"使用说明.txt"),4*1024*1024)};
            using(var sha=SHA256.Create())
                for(int i=0;i<components.Length;i++)
                    if(BitConverter.ToString(sha.ComputeHash(components[i])).Replace("-","")!=fields[i+2])
                        throw new IOException("与安装记录不一致。");
            return "安装版  ·  程序、安装助手和使用说明与安装记录一致";
        }
    }

    internal sealed partial class Desktop
    {
        internal void SelfCheckPage()
        {
            if(busy || driverWorking || reviewOnly)return;
            var ui=new Sheet(this,"轻检自检",570);
            ui.Note("运行性能",true);
            ui.Note(StartupTiming.Snapshot());
            ui.Note("首屏从程序入口计至主窗口首次绘制。工作集是当前驻留内存，私有内存是进程独占的提交量，两项不能相加。打开此页时读取一次。");
            ui.Note("主程序    "+ReleaseFeed.Current.ToString(3),true);
            try{ui.Note(ProgramUpdate.InspectLocal());}
            catch{ui.Note("未能核对程序或安装记录。请核实本机位置，必要时使用原发布的安装包修复。");}
            ui.Note("偏好设置",true);
            var issues=new List<PreferenceCheck>();
            try{
                issues=PreferenceCheck.Inspect();
                if(issues.Count==0)ui.Note("已检查主题、扫描、运行、显示与更新偏好，未发现异常。");
                foreach(var issue in issues)ui.Note(issue.Title+"    ·    "+issue.Problem);
            }
            catch{ui.Note("数据目录不可用。请重新连接原磁盘再检查。");}
            var targets=issues.Where(i=>i.CanRepair).ToArray();
            if(targets.Length>0)
            {
                ui.Note("只处理可修复项。原文件在同一目录改名为 .bak，下次启动使用默认值。运行和更新设置保持原样。");
                ui.Button("备份并修复","Main",delegate{
                    if(MessageBox.Show(ui.Dialog,"将恢复默认值："+String.Join("、",targets.Select(x=>x.Title))+
                        "。\n保留原文件备份并继续吗？","轻检自检",MessageBoxButton.YesNo,MessageBoxImage.Question,
                        MessageBoxResult.No)==MessageBoxResult.Yes)ui.Dialog.DialogResult=true;
                });
            }
            ui.Cancel();
            if(!ui.Show())return;
            var results=new List<string>();
            foreach(var issue in targets)
                try{results.Add(issue.Title+"已恢复默认。备份位置\n"+issue.Repair());}
                catch(Exception e){results.Add(issue.Title+"未完成修复，请重新检查。"+e.Message);}
            Tell(String.Join("\n\n",results));
        }
    }
}
