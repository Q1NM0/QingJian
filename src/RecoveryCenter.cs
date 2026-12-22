using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Controls;

namespace QingJian
{
    // .reg files are text previews only. Never shell-open or interpret a file
    // selected from history as registry instructions.
    internal static class RegistryHistory
    {
        internal static string[] Directories()
        {
            DataLocation.CheckCurrent();
            if(!Directory.Exists(RegistryGuard.Backups))return new string[0];
            SafeStore.CheckDir(RegistryGuard.Backups,false);
            return Directory.EnumerateDirectories(RegistryGuard.Backups)
                .Where(d=>System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(d),
                    @"\A[0-9]{8}-[0-9]{6}-(?:[a-f0-9]{8}|[a-f0-9]{32})\z") &&
                    (File.GetAttributes(d)&FileAttributes.ReparsePoint)==0)
                .OrderByDescending(d=>d,StringComparer.Ordinal).ToArray();
        }
        internal static void Check(string folder)
        {
            DataLocation.CheckCurrent();
            if(!String.Equals(Path.GetDirectoryName(folder),RegistryGuard.Backups,StringComparison.OrdinalIgnoreCase))
                throw new IOException("备份路径不匹配。");
            SafeStore.CheckDir(folder,false);
        }
        internal static string Preview(string file)
        {
            Check(Path.GetDirectoryName(file));
            if(!Path.GetExtension(file).Equals(".reg",StringComparison.OrdinalIgnoreCase) ||
                (File.GetAttributes(file)&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                throw new IOException("无法核实备份文件。");
            using(var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(!SafeStore.SingleLink(input) || input.ReadByte()!=255 || input.ReadByte()!=254)
                    throw new IOException("备份格式或属性异常。");
                using(var reader=new StreamReader(input,new UnicodeEncoding(false,false,true),false))
                {
                    const int limit=65536;
                    var buffer=new char[limit];
                    var text=new string(buffer,0,reader.ReadBlock(buffer,0,limit));
                    if(!text.StartsWith("Windows Registry Editor Version 5.00\r\n\r\n[HKEY_",StringComparison.Ordinal))
                        throw new IOException("无法识别备份头。");
                    return text+(reader.Peek()<0?"":"\r\n仅预览开头部分。");
                }
            }
        }
    }

    internal sealed partial class Desktop
    {
        void RecoveryCenter()
        {
            while(true)
            {
                List<CleanupBatch> batches;
                try{batches=CleanupBatch.History();}
                catch(Exception ex){Tell("无法读取快照。"+ex.Message);return;}
                var ui=new Sheet(this,"快照与恢复",725);
                ui.Note("处理前清单    ·    "+batches.Count+" 批",true);
                ui.Note("快照记录处理前的清单。可恢复已核验的隔离文件，以及 3.1 起有还原凭据的本人空注册表项。");
                var list=new ListBox{Height=155,ItemsSource=batches.Select(x=>x.Display).ToArray()};
                if(batches.Count!=0){ui.Add(list);list.SelectedIndex=0;}
                else ui.Note("清理、隔离或搬迁文件后，这里会显示操作前快照。");
                Action next=null;
                ui.Row("注册表备份历史","按批次查看备份内容，定位文件夹。",delegate{next=RegistryBackupsPage;ui.Dialog.DialogResult=true;});
                if(recentKeys.Count!=0)
                    ui.Row("本次可单独还原    "+recentKeys.Count+" 个注册表项","含值项和计算机级别项仅本次可直接撤销。同名项会跳过。",
                        delegate{next=RestoreKeys;ui.Dialog.DialogResult=true;});
                ui.Row("文件隔离区","单独还原文件或管理早期版本的隔离记录。",delegate{next=VaultPage;ui.Dialog.DialogResult=true;});
                ui.Row("Windows 回收站","改用回收站处理的文件，请在回收站中还原。",OpenBin);
                ui.Cancel();
                if(batches.Count!=0)ui.Button("检查恢复能力","Btn",delegate{
                    if(list.SelectedIndex<0)return;
                    var selected=batches[list.SelectedIndex];
                    next=()=>CheckRecovery(selected);ui.Dialog.DialogResult=true;
                });
                if(batches.Count!=0)ui.Button("查看并还原此批","Main",delegate{
                    if(list.SelectedIndex<0)return;
                    var selected=batches[list.SelectedIndex];
                    next=()=>ReviewBatch(selected);ui.Dialog.DialogResult=true;
                });
                if(!ui.Show() || next==null)return;
                try{next();}catch(Exception ex){Tell(ex.GetBaseException().Message);}
            }
        }

        void CheckRecovery(CleanupBatch selected)
        {
            bool elevated=EmptyKeyRecovery.IsElevated();
            var keys=recentKeys.ToArray();
            RecoveryAudit audit=null;
            if(!StorageWork("正在检查恢复能力",token=>audit=RecoveryAudit.Read(selected,keys,elevated,token),
                ()=>"只读检查快照、隔离文件内容与注册表凭据"))return;
            ShowRecoveryAudit(selected,audit,elevated);
        }

        internal void ShowRecoveryAudit(CleanupBatch selected,RecoveryAudit audit,bool elevated)
        {
            var ui=new Sheet(this,"恢复能力检查",650);
            ui.Note("快照清单完整    ·    "+selected.Display,true);
            ui.Note(audit.Files+audit.Keys==0?"未找到通过检查的恢复项。":"通过检查    "+audit.Files+" 个文件    "+
                Format.Size(audit.Bytes)+"    ·    "+audit.Keys+" 项注册表",true);
            if(audit.SessionKeys>0)ui.Note("其中 "+audit.SessionKeys+" 项注册表只核实了本次运行的撤销记录。");
            if(audit.Failed.Count>0)
            {
                ui.Note("未通过    "+audit.Failed.Count+" 项    ·    最多显示前 20 项",true);
                ui.Readable(String.Join("\r\n\r\n",audit.Failed.Take(20)),143);
            }
            if(audit.IndexErrors>0)ui.Note("另有 "+audit.IndexErrors+" 条隔离记录或磁盘无法读取，可能包含其他批次。");
            if(audit.ReceiptErrors>0)ui.Note("有 "+audit.ReceiptErrors+" 条注册表凭据或备份位置无法核验。");
            if(elevated)ui.Note("管理员模式下未检查以前批次的本人空项凭据。");
            ui.Note("快照仅记录清单。这里核对隔离文件的内容、注册表恢复记录和原位置，不写入也不还原。");
            ui.Note("仅检查当前可访问的磁盘。回收站和已彻底清理的文件不在范围内。实际还原时仍需核对写入权限和同名冲突。");
            ui.Cancel("返回");
            ui.Show();
        }

        void ReviewBatch(CleanupBatch selected)
        {
            string preview=null;
            List<SafeStore.Entry> items=null;
            int errors=0;
            int receiptErrors=0;
            var keys=recentKeys.Where(k=>k.BatchId==selected.Id).ToList();
            var remembered=new HashSet<string>(keys.Select(k=>k.Original),StringComparer.OrdinalIgnoreCase);
            bool elevated=EmptyKeyRecovery.IsElevated();
            if(!StorageWork("正在核对快照和隔离记录",token=>{
                preview=selected.Preview(token);
                token.ThrowIfCancellationRequested();
                items=SafeStore.List(out errors,token).Where(e=>e.BatchId==selected.Id).ToList();
                if(!elevated)try
                {
                    var recovered=EmptyKeyRecovery.InBatch(selected.Id,token,out receiptErrors);
                    foreach(var key in recovered)
                        if(remembered.Add(key.Original))keys.Add(key);
                }
                catch(OperationCanceledException){throw;}
                catch(Exception){receiptErrors++;}
            },()=>"检查已就绪磁盘上的隔离文件"))return;
            var ui=new Sheet(this,"处理前快照    "+selected.Display,746);
            ui.Readable(preview,153);
            if(errors>0)ui.Note("有 "+errors+" 条记录或磁盘无法读取，已跳过。");
            ui.Note("本批仍在隔离区的文件    ·    "+items.Count+" 项",true);
            if(items.Count>0)
            {
                ui.Add(new ListBox{Height=141,ItemsSource=items});
                ui.Note("还原将逐个校验内容。原目录缺失、已受保护或已存在同名文件时跳过。搬迁目标中的副本会保留。");
            }
            if(receiptErrors>0)ui.Note("有 "+receiptErrors+" 个空项或备份位置未通过核验，已跳过。");
            if(elevated)ui.Note("要恢复以前批次中的本人空项，请用普通权限重新打开轻检。");
            if(keys.Count!=0)
            {
                ui.Note("本批可撤销的注册表项    ·    "+keys.Count+" 项",true);
                ui.Add(new ListBox{Height=86,ItemsSource=keys});
                ui.Note("重启后仅还原本账户有凭据的空项。本次运行删除的项可从内存还原名称和值。同名项不会覆盖。");
            }
            else ui.Note("如涉及注册表，可在备份历史中按批次日期与编号查找。");
            bool restoreRegistry=false;
            ui.Cancel();
            if(keys.Count>0)ui.Button("还原本批注册表项","Btn",delegate{restoreRegistry=true;ui.Dialog.DialogResult=true;});
            if(items.Count>0)ui.Button("还原本批文件","Main",delegate{ui.Dialog.DialogResult=true;});
            if(!ui.Show())return;
            int done=0,total=restoreRegistry?keys.Count:items.Count;
            var failed=new List<string>();
            StorageWork(restoreRegistry?"正在还原注册表项":"正在还原文件",token=>{
                if(restoreRegistry)
                {
                    foreach(var key in keys)
                    {
                        token.ThrowIfCancellationRequested();
                        try{key.Restore();recentKeys.Remove(key);done++;SafeStore.Log("还原注册表",key.Original);}
                        catch(Exception ex){failed.Add(key.Original+"    "+ex.Message);}
                    }
                }
                else foreach(var item in items)
                {
                    token.ThrowIfCancellationRequested();
                    try{SafeStore.Finish(item,false);done++;}
                    catch(Exception ex){failed.Add(item.Original+"    "+ex.Message);}
                }
            },()=>"已还原 "+done+" / "+total+" 项");
            Tell("已还原 "+done+" / "+total+" 项。请重新扫描以更新结果。"+
                (failed.Count==0?"":"\n"+String.Join("\n",failed.Take(5))));
            FillDisks();
        }

        void RegistryBackupsPage()
        {
            var dirs=RegistryHistory.Directories();
            if(dirs.Length==0){Tell("暂无可读取的注册表备份。");return;}
            var ui=new Sheet(this,"注册表备份历史",750);
            ui.Note("按生成时间查看备份。未成功删除的项也可能留有备份。这里不会执行 .reg 文件。");
            var batches=new ComboBox{ItemsSource=dirs.Select(d=>Path.GetFileName(d)).ToArray(),Height=33};
            var files=new ListBox{Height=130};
            ui.Add(batches);ui.Add(files);
            var preview=ui.Readable("选择备份查看内容。",210);
            string[] paths=null;
            batches.SelectionChanged+=delegate{
                files.ItemsSource=null;preview.Text="";
                if(batches.SelectedIndex<0)return;
                try
                {
                    var directory=dirs[batches.SelectedIndex];
                    RegistryHistory.Check(directory);
                    paths=Directory.GetFiles(directory,"*.reg").OrderBy(s=>s).ToArray();
                    files.ItemsSource=paths.Select(f=>Path.GetFileName(f)).ToArray();
                    if(paths.Length>0)files.SelectedIndex=0;else preview.Text="此批次没有备份。";
                }
                catch(Exception ex){preview.Text=ex.Message;}
            };
            files.SelectionChanged+=delegate{
                if(files.SelectedIndex<0)return;
                try{preview.Text=RegistryHistory.Preview(paths[files.SelectedIndex]);}
                catch(Exception ex){preview.Text=ex.GetBaseException().Message;}
            };
            batches.SelectedIndex=0;
            ui.Note("重启后可在「快照与恢复」按批次还原已核验的本人空项。含值项与计算机级别项仅当次运行可直接撤销。备份不含原权限和时间。");
            ui.Cancel();
            ui.Button("打开该批次文件夹","Btn",delegate{
                if(batches.SelectedIndex<0)return;
                try{var dir=dirs[batches.SelectedIndex];RegistryHistory.Check(dir);Open(dir);}
                catch(Exception ex){Tell(ex.Message);}
            });
            ui.Show();
        }
    }
}
