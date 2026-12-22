using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace QingJian
{
    internal static class Housekeeping
    {
        internal const string Setting="housekeeping-34.txt";
        const string Last="housekeeping-last-34.txt";
        internal static bool Enabled{get{return !SafeLaunch.Enabled && SafeStore.Read(Setting)=="on";}}
        internal sealed class Index
        {
            internal readonly string Name,Hash;
            internal readonly long Length;
            internal Index(string name,byte[] data)
            {
                Name=name;Length=data.Length;
                using(var sha=SHA256.Create())Hash=BitConverter.ToString(sha.ComputeHash(data)).Replace("-","");
            }
        }
        static readonly string[] Allowed={ScanMemo.FileName,"digest-v3.dat"};
        internal static List<Index> Indexes()
        {
            var list=new List<Index>();
            DataLocation.CheckCurrent();
            foreach(string name in Allowed)
                try{list.Add(new Index(name,UpdateHistory.Read(Path.Combine(SafeStore.Data,name),8*1024*1024)));}catch{}
            return list;
        }
        static DateTime Freshness(string path)
        {
            var info=new FileInfo(path);
            if(!info.Exists || (info.Attributes&(FileAttributes.ReparsePoint | FileAttributes.ReadOnly))!=0)return DateTime.MaxValue;
            return info.LastWriteTimeUtc>info.CreationTimeUtc?info.LastWriteTimeUtc:info.CreationTimeUtc;
        }
        internal static int Clear(IEnumerable<Index> files,bool staleOnly,DateTime now)
        {
            int done=0;
            lock(SafeStore.gate)
            {
                DataLocation.CheckCurrent();
                foreach(var item in files)
                {
                    if(!Allowed.Contains(item.Name))continue;
                    string file=Path.Combine(SafeStore.Data,item.Name);
                    try{
                        if(staleOnly && Freshness(file)>now.AddDays(-30))continue;
                        UpdateHistory.DeleteChecked(file,item.Hash);done++;
                    }catch{}
                }
            }
            return done;
        }
        internal static IEnumerable<UpdateHistory> Outdated(IEnumerable<UpdateHistory> items,Version current,
            Func<string,DateTime> modified,DateTime now)
        {
            // Keep the two latest distinct earlier versions of each package type, including duplicates.
            foreach(var kind in items.Where(i=>i.Version!=null && i.Version<current).GroupBy(i=>i.Setup))
            {
                var keep=kind.Select(i=>i.Version).Distinct().OrderByDescending(v=>v).Take(2).ToArray();
                foreach(var item in kind.Where(i=>!keep.Contains(i.Version)))
                    if(modified(item.FileName)<=now.AddDays(-90))yield return item;
            }
        }
        internal static void AfterCheck(ScanContext c)
        {
            if(c.Cancelled || c.Incomplete || c.Token.IsCancellationRequested || !Enabled)return;
            var now=DateTime.UtcNow;
            long prior;
            if(Int64.TryParse(SafeStore.Read(Last),out prior) && prior>=now.AddDays(-1).Ticks && prior<=now.Ticks)return;
            try{
                c.Stage("按已启用的设置整理轻检缓存");
                var previous=UpdateHistory.Find(Path.Combine(SafeStore.Data,"Updates"),ProgramUpdate.Installed,c.Token);
                var targets=Outdated(previous,ReleaseFeed.Current,Freshness,now).ToList();
                c.Token.ThrowIfCancellationRequested();
                int done=Clear(Indexes(),true,now);
                foreach(var item in targets)
                {
                    c.Token.ThrowIfCancellationRequested();
                    if(!Enabled)break;
                    try{item.Remove();done++;}catch{c.DriveLog.Add("有旧版更新文件未能核实或清理，已跳过。");}
                }
                SafeStore.Write(Last,now.Ticks.ToString(CultureInfo.InvariantCulture));
                if(done!=0)c.DriveLog.Add("自动整理了 "+done+" 个过期的轻检缓存或历史更新文件。");
            }catch(OperationCanceledException){throw;}
            catch{c.DriveLog.Add("轻检缓存整理未完成。");}
        }
    }
    internal sealed partial class Desktop
    {
        void ManageIndexes()
        {
            var ui=new Sheet(this,"轻检缓存管理",600);
            var list=Housekeeping.Indexes();
            var total=ui.Note("扫描索引    "+Format.Size(list.Sum(f=>f.Length)),true);
            ui.Note("清除后，下次扫描会重建索引。体检记录、保护名单、注册表备份、隔离文件和自定义目录不会被清理。");
            var automatic=new CheckBox{Content="完整体检后自动整理轻检缓存与过期更新备份",Style=(Style)win.FindResource("Check"),
                IsChecked=Housekeeping.Enabled,IsEnabled=!SafeLaunch.Enabled,Padding=new Thickness(7,0,0,0),Margin=new Thickness(0,16,0,6)};
            ui.Add(automatic);
            ui.Note("仅在手动完成体检后运行，每天最多一次。会永久删除 30 天未更新的扫描索引和超过 90 天的可验证旧更新包、便携备份。安装包和便携备份分别保留最近两个旧版本。");
            ui.Note("安装目录的上版恢复文件由安装助手维护。不会删除手动复制的文件。");
            ui.Button("清除扫描索引","Link",delegate{
                if(list.Count==0){total.Text="没有可清除的扫描索引。";return;}
                if(MessageBox.Show(ui.Dialog,"确认清除 "+list.Count+" 个可重建的扫描索引？","轻检缓存管理",MessageBoxButton.YesNo,
                    MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                try{int n=Housekeeping.Clear(list,false,DateTime.UtcNow);total.Text="已清除 "+n+" 个，跳过 "+(list.Count-n)+" 个。";list=Housekeeping.Indexes();}
                catch{total.Text="未完成。请核对数据目录后再试。";}
            });
            ui.Cancel();
            ui.Button("保存设置","Main",delegate{
                if(automatic.IsChecked==true && !Housekeeping.Enabled &&
                    MessageBox.Show(ui.Dialog,"启用后将按上述期限永久删除符合条件的轻检缓存和旧版更新文件，确认启用？",
                        "启用自动整理",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                try{SafeStore.Write(Housekeeping.Setting,automatic.IsChecked==true?"on":"off");ui.Dialog.DialogResult=true;}
                catch(Exception e){Tell("未保存。"+e.Message);}
            });
            ui.Show();
        }
    }
}
