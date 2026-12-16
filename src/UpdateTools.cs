using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace QingJian
{
    // The cache is never searched outside Updates/<guid> and the current portable
    // directory. Filename matches alone do not authorize deletion or replacement.
    internal sealed class UpdateHistory
    {
        internal string FileName,Hash;
        string record,recordHash;
        internal Version Version;
        internal bool Setup;
        internal long Length;
        const string Tag=".qj-version";
        static readonly byte[] entropy=Encoding.UTF8.GetBytes(ProgramUpdate.productId+".PortableBackup");
        static string Digest(byte[] bytes)
        {
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","");
        }
        internal static byte[] Read(string path,int limit)
        {
            UpgradeBackup.RequireLocal(path,false);
            using(var input=File.OpenRead(path))
            {
                if(!SafeStore.SingleLink(input) || input.Length<=0 || input.Length>limit)
                    throw new IOException("文件大小或链接状态不符合预期。");
                var data=new byte[(int)input.Length];
                int offset=0,n;
                while(offset<data.Length && (n=input.Read(data,offset,data.Length-offset))>0)offset+=n;
                if(offset!=data.Length)throw new IOException("读取备份不完整。");
                return data;
            }
        }
        internal static string Track(string path,string backup)
        {
            var hash=Digest(Read(path,32*1024*1024));
            ProgramUpdate.VerifyFile(path,hash,ReleaseFeed.Current,false);
            var bytes=ProtectedData.Protect(Encoding.UTF8.GetBytes(backup+"\n"+hash),entropy,DataProtectionScope.CurrentUser);
            using(var file=new FileStream(backup+Tag,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {file.Write(bytes,0,bytes.Length);file.Flush(true);}
            return hash;
        }
        internal static void ForgetUnused(string backup,string hash)
        {
            try
            {
                if(File.Exists(backup))return;
                byte[] stamp=Read(backup+Tag,8192);
                if(Encoding.UTF8.GetString(ProtectedData.Unprotect(stamp,entropy,DataProtectionScope.CurrentUser))==backup+"\n"+hash)
                    DeleteChecked(backup+Tag,Digest(stamp));
            }
            catch{/* A changed or inaccessible record must never prevent recovery. */}
        }
        // Published hashes for the pre-3.0 clients that kept no manifest beside
        // their download. No other unrecorded historical file is eligible.
        static readonly string[] oldSetups={
            "2F66BC38E0CFCC5C8D26EBD54094DA5E28773CEEB7ADD12B0569458087C06C54",
            "F6196C8D983BBF62DB550F14961B545DAE7D12ADD7E03AA9CE8B5123ACA0ADA4",
            "A0721801BB623CD5C25723FE181B2C7F7E35D063012C20B8BC48ABE15438DD2C"};
        static readonly string[] oldPrograms={
            "210DF632AD5BB747E262C6511BA428CE877AF9D3BFCD2CC73880846C83C4F057",
            "016E76F2E9D6F233D3D6937D73897BE0F66C3A9E7061A2EADB5742131FF19E69",
            "CC040EBE2B381BDD53B6EA3089075184BE6DBE1A8024546C27524B4D351F3462"};
        static bool InstalledHelper(string digest)
        {
            var home=Path.GetDirectoryName(ProgramUpdate.current);
            var receipt=Read(Path.Combine(home,"QingJian.install"),8192);
            var fields=Encoding.UTF8.GetString(ProtectedData.Unprotect(receipt,
                Encoding.UTF8.GetBytes(ProgramUpdate.productId),DataProtectionScope.CurrentUser)).Split('\n');
            return fields.Length==7 && fields[0]==ProgramUpdate.productId &&
                String.Equals(fields[1],home,StringComparison.OrdinalIgnoreCase) && fields[3]==digest &&
                Digest(Read(Path.Combine(home,"卸载轻检.exe"),32*1024*1024))==digest;
        }
        static UpdateHistory Inspect(string path,bool setup)
        {
            var data=Read(path,32*1024*1024);
            string hash=Digest(data);
            string proof=setup?Path.Combine(Path.GetDirectoryName(path),"signed.txt"):path+Tag;
            var result=new UpdateHistory{FileName=path,Hash=hash,Length=data.Length,Setup=setup};
            if(File.Exists(proof))
            {
                var bytes=Read(proof,setup?1024:8192);
                result.record=proof;result.recordHash=Digest(bytes);
                if(setup)
                {
                    var feed=ReleaseFeed.Parse(new Uri(ReleaseFeed.DefaultUrl),Encoding.UTF8.GetString(bytes));
                    if(feed.Setup!=hash)throw new IOException("安装包已变化。");
                    result.Version=feed.Version;
                }
                else
                {
                    string stamp=Encoding.UTF8.GetString(ProtectedData.Unprotect(bytes,entropy,DataProtectionScope.CurrentUser));
                    if(stamp!=path+"\n"+hash)throw new IOException("备份与本机记录不一致。");
                }
            }
            else if(!(setup?oldSetups:oldPrograms).Contains(hash) && !(setup && InstalledHelper(hash)))
                throw new IOException("没有匹配的更新记录。");
            if(result.Version==null)result.Version=AssemblyName.GetAssemblyName(path).Version;
            if(!setup && !Regex.IsMatch(path,"^"+Regex.Escape(ProgramUpdate.current+"."+result.Version.ToString(3))+@"-[0-9a-f]{8}\.bak$"))
                throw new IOException("备份名称不匹配。");
            ProgramUpdate.VerifyFile(path,hash,result.Version,setup);
            return result;
        }
        internal static IEnumerable<UpdateHistory> Find(string updates,bool installed,CancellationToken token)
        {
            var items=new List<UpdateHistory>();
            Action<string,bool> inspect=(file,setup)=>{
                token.ThrowIfCancellationRequested();
                try{items.Add(Inspect(file,setup));}
                catch(Exception){/* Unverified files are never offered for removal. */}
            };
            if(Directory.Exists(updates))
            {
                UpgradeBackup.RequireLocal(updates,true);
                foreach(string folder in Directory.EnumerateDirectories(updates))
                {
                    token.ThrowIfCancellationRequested();
                    Guid id;
                    if(Guid.TryParseExact(Path.GetFileName(folder),"N",out id))
                        inspect(Path.Combine(folder,"QingJianSetup.exe"),true);
                }
            }
            if(!installed)
            {
                var dir=Path.GetDirectoryName(ProgramUpdate.current);
                UpgradeBackup.RequireLocal(dir,true);
                foreach(string file in Directory.EnumerateFiles(dir,"*.bak"))
                    if(file.StartsWith(ProgramUpdate.current+".",StringComparison.OrdinalIgnoreCase))inspect(file,false);
            }
            return items.OrderByDescending(i=>i.Version);
        }
        internal bool CanRestore {get{return !Setup && Version<ReleaseFeed.Current;}}
        internal string Restore()
        {
            if(!CanRestore || Inspect(FileName,false).Hash!=Hash)throw new IOException("备份无法恢复。");
            var backup=ProgramUpdate.Replace(FileName,Hash,Version);
            try{RemoveRecord();}catch{/* Retain changed metadata. */}
            return backup;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint mode,uint flags,IntPtr template);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle,StringBuilder path,uint capacity,uint flags);
        [DllImport("kernel32.dll")]
        static extern bool SetFileInformationByHandle(SafeFileHandle handle,int kind,byte[] data,int length);
        // Verify and retire the same object under an exclusive handle, even if
        // a different process tries to exchange a path after the confirmation.
        internal static void DeleteChecked(string path,string digest)
        {
            UpgradeBackup.RequireLocal(path,false);
            using(var handle=CreateFileW(path,0x80010000,0,IntPtr.Zero,3,0x00200000,IntPtr.Zero))
            {
                if(handle.IsInvalid)throw new IOException("无法独占打开历史文件，已保留。");
                using(var file=new FileStream(handle,FileAccess.Read))
                using(var sha=SHA256.Create())
                {
                    var final=new StringBuilder(512);
                    uint n=GetFinalPathNameByHandleW(handle,final,512,0);
                    if(n==0 || n>=512 || !String.Equals(final.ToString(),@"\\?\"+path,StringComparison.OrdinalIgnoreCase) ||
                        !SafeStore.SingleLink(file) || file.Length>32*1024*1024 ||
                        BitConverter.ToString(sha.ComputeHash(file)).Replace("-","")!=digest)
                        throw new IOException("文件位置或内容已变化，已保留。");
                    if(!SetFileInformationByHandle(handle,4,new byte[]{1},1))throw new IOException("文件正在使用，已保留。");
                }
            }
        }
        void RemoveRecord()
        {
            if(record!=null)DeleteChecked(record,recordHash);
        }
        internal void Remove()
        {
            if(Inspect(FileName,Setup).Hash!=Hash)throw new IOException("文件已更改，请重新检查。");
            DeleteChecked(FileName,Hash);
            RemoveRecord();
            // Leave directories in place if any other file was added.
            if(Setup)try
            {
                string parent=Path.GetDirectoryName(FileName);
                UpgradeBackup.RequireLocal(parent,true);
                Directory.Delete(parent,false);
            }
            catch(IOException){}
        }
        public override string ToString()
        {
            return (Setup?"安装包":"便携备份")+"  "+Version.ToString(3)+"    ·    "+(Length/1024.0).ToString("N0")+" KB    ·    "+
                (Setup?Path.GetFileName(Path.GetDirectoryName(FileName)).Substring(0,8):Path.GetFileName(FileName));
        }
    }

    internal sealed partial class Desktop
    {
        internal void OfflineUpdatePage()
        {
            if(busy || driverWorking || reviewOnly)return;
            StopStartupCheck();
            var path=PickSignedBundle();
            if(path!=null)OpenOfflineBundle(path);
        }
        string PickSignedBundle()
        {
            var picker=new OpenFileDialog {Title="选择轻检离线更新包",Filter="轻检离线更新包 (*.qjupdate)|*.qjupdate",
                CheckFileExists=true,Multiselect=false};
            return picker.ShowDialog(win)==true?picker.FileName:null;
        }
        internal void EnableOfflineImport(string path)
        {
            StopStartupCheck();
            EventHandler start=null;
            start=delegate{
                win.ContentRendered-=start;
                OpenOfflineBundle(path);
            };
            win.ContentRendered+=start;
        }
        internal void OpenOfflineBundle(string path)
        {
            if(busy || driverWorking || reviewOnly)return;
            StopStartupCheck();
            ReleaseFeed feed=null;
            if(StorageWork("核验离线更新包",token=>{feed=ReleaseFeed.FromBundle(path);},
                ()=>"正在验证发布签名、安装包、便携包和主程序…"))
                ShowUpdatePage(feed,null);
        }

        internal void UpdateToolsPage()
        {
            if(busy || driverWorking || reviewOnly)return;
            StopStartupCheck();
            var ui=new Sheet(this,"更新管理",672);
            ui.Note("备用更新地址    ·    可选",true);
            ui.Note("主站连接或校验失败后自动重试。请填入可信站点的 HTTPS signed.txt 直链，留空并保存可关闭。备用站须同时提供原版程序包，仍会核对发布签名。");
            var url=new TextBox{Text=SafeStore.Read(ReleaseFeed.MirrorFile).Trim(),MaxLength=1024,Padding=new Thickness(6),
                HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,Height=49};
            ui.Add(url);
            var status=ui.Note("");
            Action next=null;
            Action<string,string,Action> row=(title,summary,fn)=>ui.Row(title,summary,delegate{next=fn;ui.Dialog.DialogResult=true;});
            row("生成分享安装包","保存已通过发布签名验证的安装包，支持从离线包中提取。",ShareSetupPage);
            row("更新日志与版本历史","回顾各版新增功能和升级方式。",ReleaseHistoryPage);
            row("更新站连接诊断","检查固定站点和已保存的备用地址，可测试两个安装文件。",UpdateDiagnosticsPage);
            row("旧版更新源","使用其他 latest.txt 地址手动下载。",CustomUpdatePage);
            ui.Button("历史文件与恢复","Btn",delegate{next=UpdateHistoryPage;ui.Dialog.DialogResult=true;});
            ui.Button("保存备用地址","Main",delegate{
                try
                {
                    var endpoint=ReleaseFeed.Mirror(url.Text);
                    SafeStore.Write(ReleaseFeed.MirrorFile,endpoint==null?"":endpoint.AbsoluteUri);
                    status.Text=endpoint==null?"备用地址已关闭。":"已保存，下次检查时生效。";
                }
                catch(Exception ex){status.Text=ex.GetBaseException().Message;}
            });
            ui.Cancel();
            ui.Show();
            if(next!=null)next();
        }
        void UpdateHistoryPage()
        {
            var installed=ProgramUpdate.Installed;
            UpdateHistory[] items=null;
            if(!StorageWork("核验历史更新文件",token=>{
                items=UpdateHistory.Find(Path.Combine(SafeStore.Data,"Updates"),installed,token).ToArray();
            },()=>"只核验更新缓存和当前便携程序旁的备份。"))return;
            var ui=new Sheet(this,"历史文件与恢复",676);
            ui.Note(installed?"安装版迁移与恢复    ·    先关闭轻检，在安装目录外打开当前版本安装包，选择「迁移位置」或「恢复上版」。":
                "选择一个旧版 .bak 即可恢复。轻检会先备份当前主程序，恢复后请从原位置重新打开。");
            ui.Note(items.Length==0?"没有找到能核验归属的历史文件。":"仅列出已核验的文件。可多选，永久删除将同时清除对应的校验记录。",true);
            var list=new ListBox{ItemsSource=items,Height=176,SelectionMode=SelectionMode.Multiple};
            ui.Add(list);
            var path=ui.Readable("",90);
            bool quit=false;
            var restore=ui.Button("恢复所选版本","Btn",delegate{
                var item=(UpdateHistory)list.SelectedItem;
                if(item==null || !item.CanRestore || list.SelectedItems.Count!=1)return;
                if(MessageBox.Show(ui.Dialog,"请先保存报告。确认将轻检恢复到 "+item.Version.ToString(3)+" 并关闭当前窗口？\n"+item.FileName,
                    "恢复便携版",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                try
                {
                    var backup=item.Restore();quit=true;
                    MessageBox.Show(ui.Dialog,"恢复完成，请重新打开轻检。当前版本已备份到\n"+backup,"轻检");
                    ui.Dialog.DialogResult=true;
                }
                catch(Exception ex){path.Text=ex.Message;}
            });
            restore.Visibility=installed?Visibility.Collapsed:Visibility.Visible;
            var remove=ui.Button("永久删除所选","Btn",delegate{
                var chosen=list.SelectedItems.Cast<UpdateHistory>().ToArray();
                if(chosen.Length==0)return;
                var prompt="永久删除选中的 "+chosen.Length+" 个文件及对应校验记录？\n删除后将不能用它们恢复或重装。\n"+
                    String.Join("\n",chosen.Take(5).Select(i=>i.FileName))+(chosen.Length>5?"\n…":"");
                if(MessageBox.Show(ui.Dialog,prompt,"确认永久删除",MessageBoxButton.YesNo,MessageBoxImage.Warning,
                    MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                int done=0;
                foreach(var item in chosen)
                {
                    try{item.Remove();done++;}
                    catch(Exception){/* Keep changed/locked entries. */}
                }
                MessageBox.Show(ui.Dialog,"已清理 "+done+" 个，未完成 "+(chosen.Length-done)+" 个。","轻检");
                ui.Dialog.DialogResult=true;
            });
            restore.IsEnabled=remove.IsEnabled=false;
            list.SelectionChanged+=delegate{
                var selected=list.SelectedItems.Cast<UpdateHistory>().ToArray();
                path.Text=String.Join("\n",selected.Select(item=>item.FileName));
                restore.IsEnabled=selected.Length==1 && selected[0].CanRestore;
                remove.IsEnabled=selected.Length>0;
            };
            ui.Cancel();
            ui.Show();
            if(quit)win.Close();
        }
    }
}
