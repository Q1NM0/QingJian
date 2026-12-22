using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace QingJian
{
    internal sealed class FolderHistory
    {
        internal string PathName;
        internal DateTime Time;
        internal int Skipped;
        internal readonly Dictionary<string,long> Sizes=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        const string file="growth-v3.tsv";
        internal static List<FolderHistory> Load()
        {
            var all=new List<FolderHistory>();
            FolderHistory current=null;
            foreach(var row in SafeStore.Read(file).Split('\n').Take(20000))
            {
                string[] parts=row.Split('\t');long n;int skips;
                if(parts.Length==4 && parts[0]=="@")
                {
                    current=null;
                    if(long.TryParse(parts[1],out n) && n>0 && n<=DateTime.MaxValue.Ticks &&
                        int.TryParse(parts[2],out skips) && parts[3].Length>=3)
                    {
                        current=new FolderHistory{PathName=parts[3],Time=new DateTime(n,DateTimeKind.Utc),Skipped=skips};
                        all.Add(current);
                    }
                }
                if(current!=null && parts.Length==2 && long.TryParse(parts[0],out n) && n>=0)
                    current.Sizes[parts[1]]=n;
            }
            return all;
        }
        internal static bool Store(string path,StorageScan scan)
        {
            if(scan.Limited || scan.Roots.Count==0 || scan.Sizes.Count>4000)return false;
            var all=Load();var sample=new FolderHistory{PathName=path,Time=DateTime.UtcNow,Skipped=scan.Skipped};
            foreach(var e in scan.Sizes)sample.Sizes.Add(e.Key,e.Value);
            all.Insert(0,sample);
            var lines=new List<string>();
            foreach(var group in all.GroupBy(x=>x.PathName,StringComparer.OrdinalIgnoreCase).Take(20))
            {
                var recent=group.Take(2).ToList();
                if(recent.Sum(x=>x.Sizes.Count+1)+lines.Count>20000)continue;
                foreach(var x in recent)
                {
                    lines.Add(String.Join("\t","@",x.Time.Ticks,x.Skipped,x.PathName));
                    lines.AddRange(x.Sizes.Select(e=>e.Value+"\t"+e.Key));
                }
            }
            SafeStore.Write(file,String.Join("\n",lines));return true;
        }
        internal sealed class Change
        {
            internal string Root,Key;
            internal DateTime From,To;
            internal long Current,Delta;
            internal bool Partial;
            internal string DisplayName {get{return Key.Length>0?Key:Root+"    本层文件";}}
            public override string ToString()
            {
                return "+ "+Format.Size(Delta)+"       "+From.ToLocalTime().ToString("MM-dd HH:mm")+" → "+
                    To.ToLocalTime().ToString("MM-dd HH:mm")+"     "+DisplayName+(Partial?"    ·  有跳过项":"");
            }
        }
        internal IEnumerable<Change> Changes(FolderHistory before)
        {
            if(!String.Equals(PathName,before.PathName,StringComparison.OrdinalIgnoreCase))yield break;
            foreach(string key in Sizes.Keys.Union(before.Sizes.Keys,StringComparer.OrdinalIgnoreCase))
            {
                long n,m;Sizes.TryGetValue(key,out n);before.Sizes.TryGetValue(key,out m);
                if(n!=m)yield return new Change{Root=PathName,Key=key,From=before.Time,To=Time,Delta=n-m,Current=n,
                    Partial=Skipped!=0 || before.Skipped!=0};
            }
        }
        internal static List<Change> Growth(IEnumerable<FolderHistory> history,DateTime now,int days)
        {
            var results=new List<Change>();
            foreach(var group in history.Where(x=>x.Time<=now && (days<=0 || x.Time>=now.AddDays(-days)))
                .GroupBy(x=>x.PathName,StringComparer.OrdinalIgnoreCase))
            {
                var pair=group.OrderByDescending(x=>x.Time).Take(2).ToArray();
                if(pair.Length==2)results.AddRange(pair[0].Changes(pair[1]).Where(x=>x.Delta>0));
            }
            return results.OrderByDescending(x=>x.Delta).ThenByDescending(x=>x.To).Take(30).ToList();
        }
        internal string Compare(FolderHistory before)
        {
            var rows=Changes(before).OrderByDescending(x=>Math.Abs(x.Delta)).ToList();
            if(rows.Count==0)return "已统计的一级目录占用没有变化。";
            return String.Join("\r\n",rows.Take(150).Select(x=>Capacity.Delta(x.Delta)+"     现有 "+Format.Size(x.Current)+"     "+
                (x.Key==""?"本层文件":x.Key)))+(rows.Count>150?"\r\n仅列变化最大的前 150 项。":"");
        }
    }

    internal sealed partial class Desktop
    {
        bool RecordSpace(string path,StorageScan scan)
        {
            try{return FolderHistory.Store(path,scan);}
            catch{return false;}
        }
        void GrowthPage()
        {
            var ui=new Sheet(this,"目录空间变化",735);
            ui.Note("每个位置保留最后两次分析，最多记录 20 个位置。不在后台扫描。");
            var list=FolderHistory.Load();
            if(list.GroupBy(x=>x.PathName,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()>1))
            {
                var header=new DockPanel{Margin=new Thickness(0,10,0,7)};
                var range=new ComboBox{ItemsSource=new[]{"近 7 天","近 30 天","全部记录"},SelectedIndex=0,
                    Width=118,Height=30,VerticalContentAlignment=VerticalAlignment.Center};
                DockPanel.SetDock(range,Dock.Right);header.Children.Add(range);
                header.Children.Add(new TextBlock{Text="增长排行",FontWeight=FontWeights.DemiBold,VerticalAlignment=VerticalAlignment.Center});
                ui.Add(header);
                var ranking=new ListBox{Height=142,FontSize=13,BorderBrush=Paint("#D9E4E5")};
                ui.Add(ranking);
                var hint=ui.Note("");
                Action refresh=delegate{
                    int days=new[]{7,30,0}[Math.Max(0,range.SelectedIndex)];
                    var rows=FolderHistory.Growth(list,DateTime.UtcNow,days);
                    ranking.ItemsSource=rows;
                    ranking.Visibility=rows.Count>0?Visibility.Visible:Visibility.Collapsed;
                    hint.Text=rows.Count>0?"双击查看对比。最多列出 30 项，跳过文件或权限变化会影响结果。":
                        "此范围内没有可对比的增长记录。可切换时间范围，或重新分析同一位置。";
                };
                range.SelectionChanged+=delegate{refresh();};refresh();
                ranking.MouseDoubleClick+=delegate{
                    var row=ranking.SelectedItem as FolderHistory.Change;
                    if(row!=null)FolderReport(row.Root);
                };
            }
            if(list.Count>0)ui.Note("最近分析",true);
            foreach(var group in list.GroupBy(x=>x.PathName,StringComparer.OrdinalIgnoreCase))
            {
                string path=group.Key;
                var sample=group.First();
                ui.Row(path,sample.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm")+
                    (group.Count()>1?"    查看变化或重新分析":"    已有一次记录，点此再次分析"),delegate{
                        if(group.Count()>1)FolderReport(path);else CompareSpace(path);
                    });
            }
            if(list.Count==0)ui.Note("选择一个位置开始分析。第二次分析后可查看增长排行。",true);
            bool map=false;
            ui.Cancel();ui.Button("面积图","Btn",delegate{map=true;ui.Dialog.DialogResult=true;});
            ui.Button("选择位置分析","Main",delegate{ui.Dialog.DialogResult=true;});
            if(ui.Show())SpaceBrowser(map);
        }
        void CompareSpace(string path)
        {
            try{path=SafeStore.Normal(path);}catch{Tell("该路径不可用，请重新选择。");return;}
            var scan=StorageQuery(StorageMode.Space,new[]{path});
            if(scan==null)return;
            if(!RecordSpace(path,scan)){Tell("未保存这次分析。可能无法访问、已达到扫描限制、一级目录超过 4000 个或记录无法写入。\n"+scan.Summary);return;}
            FolderReport(path);
        }
        void FolderReport(string path)
        {
            while(true)
            {
                var samples=FolderHistory.Load().Where(x=>x.PathName.Equals(path,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                if(samples.Length==0)return;
                var last=samples[0];var ui=new Sheet(this,"目录大小与变化",740);
                ui.Note(path,true);
                ui.Note("最近分析 "+last.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm")+"    跳过 "+last.Skipped+" 处。按可读取的逻辑大小统计，权限和保护设置变化会影响结果。");
                if(samples.Length==2)
                {
                    var before=samples[1];
                    string total;
                    try{total=Capacity.Delta(last.Sizes.Values.Sum()-before.Sizes.Values.Sum());}
                    catch(OverflowException){total="无法核对";}
                    ui.Note("与 "+before.Time.ToLocalTime().ToString("MM-dd HH:mm")+" 相比    净占用"+total+"    上次跳过 "+before.Skipped+" 处",true);
                    ui.Readable(last.Compare(samples[1]),190);
                }
                else ui.Note("首次分析已完成。下次分析时可比较变化。");
                ui.Note("当前占用排行    前 30 项",true);
                ui.Readable(String.Join("\r\n",last.Sizes.OrderByDescending(e=>e.Value).Take(30).Select(e=>Format.Size(e.Value)+"    "+(e.Key==""?"本层文件":e.Key))),185);
                ui.Cancel();ui.Button("重新分析","Main",delegate{ui.Dialog.DialogResult=true;});
                if(!ui.Show())return;
                try{path=SafeStore.Normal(path);}catch{Tell("原位置不可用，请重新选择。");return;}
                var scan=StorageQuery(StorageMode.Space,new[]{path});
                if(scan==null)return;
                if(!RecordSpace(path,scan)){Tell("未保存新的记录，请检查磁盘、权限或分析范围。\n"+scan.Summary);return;}
            }
        }

        internal static void CountData(string root,Action<string,long> add,CancellationToken token,ref int ignored)
        {
            var pending=new Stack<string>();pending.Push(root);
            int remaining=100000;
            while(pending.Count>0)
            {
                token.ThrowIfCancellationRequested();
                string dir=pending.Pop();
                try
                {
                    SafeStore.CheckDir(dir,false);
                    foreach(var item in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                    {
                        token.ThrowIfCancellationRequested();
                        if(--remaining<0){ignored++;return;}
                        if((item.Attributes&FileAttributes.ReparsePoint)!=0){ignored++;continue;}
                        if(item is DirectoryInfo){pending.Push(item.FullName);continue;}
                        string part=item.FullName.Substring(root.Length).TrimStart('\\').Split('\\')[0].ToLowerInvariant();
                        string category=part=="updates"?"更新缓存":part=="snapshots" || part=="driverhistory" || part=="backups"?"快照与备份":
                            part=="digest-v3.dat" || part==ScanMemo.FileName?"扫描缓存":"设置与记录";
                        add(category,((FileInfo)item).Length);
                    }
                }
                catch(IOException){ignored++;}catch(UnauthorizedAccessException){ignored++;}
            }
        }
        void UsagePage()
        {
            var sizes=new SortedDictionary<string,long>();
            Action<string,string,long> add=delegate(string path,string name,long n){
                string label=Path.GetPathRoot(path)[0]+" 盘     "+name;
                long previous;sizes.TryGetValue(label,out previous);sizes[label]=previous+n;
            };
            int errors=0;
            string data=SafeStore.Data,exe=Assembly.GetExecutingAssembly().Location;
            if(!StorageWork("核算轻检自身占用",delegate(CancellationToken t){
                add(exe,"主程序",new FileInfo(exe).Length);
                if(ProgramUpdate.Installed)
                {
                    foreach(string name in new[]{"qj-previous-app.bak","qj-previous-helper.bak","qj-previous-guide.bak","qj-previous.install","QingJian.install","使用说明.txt","卸载轻检.exe"})
                    {
                        var file=new FileInfo(Path.Combine(Path.GetDirectoryName(exe),name));
                        if(file.Exists && (file.Attributes&FileAttributes.ReparsePoint)==0)add(exe,name.StartsWith("qj-")?"旧版备份":"安装文件",file.Length);
                    }
                }
                else
                {
                    foreach(var item in UpdateHistory.Find(Path.Combine(data,"Updates"),false,t))
                        if(!item.Setup)add(exe,"旧版备份",item.Length);
                }
                if(Directory.Exists(data))CountData(data,(label,bytes)=>add(data,label,bytes),t,ref errors);
                int failed;
                foreach(var e in SafeStore.List(out failed))add(e.Original,"隔离副本",e.Size);
                errors+=failed;
            },delegate{return "仅统计当前程序、当前数据目录和本账户可读取的隔离文件";}))return;
            var ui=new Sheet(this,"轻检自身占用",610);
            long sum=sizes.Values.Sum();
            ui.Note("已统计 "+Format.Size(sum)+"    ·    文件逻辑大小",true);
            ui.Readable("程序    "+exe+"\r\n数据    "+data);
            foreach(var e in sizes)
            {
                ui.Note(e.Key+"      "+Format.Size(e.Value));ui.Add(StorageBar(e.Value,Math.Max(1,sum)));
            }
            if(errors!=0)ui.Note("部分文件未计入，跳过 "+errors+" 处或已达统计上限。");
            ui.Note("不含其他版本目录、外部备份或导出的驱动。隔离区按原文件大小统计。");
            ui.Row("轻检缓存管理","清除扫描索引或设置过期更新文件的自动整理。",ManageIndexes);
            ui.Row("更新管理与回滚","核对并清理可验证的旧版备份或更新缓存。",UpdateToolsPage);
            ui.Row("文件隔离区","还原文件或确认清理。",VaultPage);
            ui.Cancel();ui.Show();
        }
    }
}
