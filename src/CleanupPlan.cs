using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace QingJian
{
    // This score explains the existing decision. It never promotes a finding.
    internal static class CleanupPlan
    {
        internal static bool Verified(Finding f)
        {
            return f.Category==Category.Junk && f.AutoPick && f.Bytes>0 && f.ModifiedLocal.HasValue &&
                !String.IsNullOrWhiteSpace(f.ReviewNote) && !SafeStore.IsProtected(f.Path) && !SafeStore.Important(f.Path,true);
        }
        internal static string Safety(Finding f)
        {
            if(f.InUse)return "不评分    ·    文件占用中，先关闭相关应用。";
            if(f.Category==Category.Personal)return "不评分    ·    个人文件仅供分析。";
            if(!f.Selectable)return "不评分    ·    "+f.Badge+"，本次保留。";
            if(f.Category==Category.Junk && (SafeStore.IsProtected(f.Path) || SafeStore.Important(f.Path,true)))
                return "不评分    ·    文件受保护，请保留并重新扫描。";
            string detail;
            if(f.Category!=Category.Junk)
                detail=f.AutoPick?"40    ·    注册表有卸载证据，仍可能被其他软件引用。":
                    "20    ·    注册表缺少充分的闲置证据，请谨慎核对。";
            else if(Verified(f))detail="90    ·    低风险推荐文件，已核实时间、大小和占用。";
            else if(f.DriveJunk)detail="45    ·    目录可能由用户创建，请核对文件用途。";
            else if(String.IsNullOrEmpty(f.ReviewNote))return "不评分    ·    尚未完成复核。";
            else detail="60    ·    文件通过复核，用途或使用频率仍需确认。";
            return "清理安全参考分    "+detail+"（满分 100，按规则分档）";
        }
        internal static string Drive(Finding f)
        {
            return f.Path!=null && f.Path.Length>=3 && f.Path[1]==':' && f.Path[2]=='\\'?
                f.Path.Substring(0,2).ToUpperInvariant():"";
        }
        internal static List<Finding> Build(IEnumerable<Finding> rows,string drive,long target)
        {
            var plan=new List<Finding>();
            if(target<=0 || String.IsNullOrEmpty(drive))return plan;
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var f in rows.Where(x=>Drive(x)==drive && Verified(x)).OrderByDescending(x=>x.Bytes)
                .ThenBy(x=>x.ModifiedLocal).ThenBy(x=>x.Path,StringComparer.OrdinalIgnoreCase))
            {
                if(!seen.Add(f.Path))continue;
                plan.Add(f);
                target-=f.Bytes.Value;
                if(target<=0)break;
            }
            return plan;
        }
        internal static bool Parse(string text,int unit,out long target)
        {
            target=0;
            decimal n;
            if(unit<0 || unit>1 || !decimal.TryParse(text.Trim(),NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,out n) || n<=0 || n>100000000)return false;
            target=(long)Decimal.Ceiling(n*(unit==0?1048576L:1073741824L));
            return target>0;
        }
        internal static string[] Rank(IEnumerable<Finding> rows)
        {
            return rows.Where(x=>x.Category==Category.Junk && x.Bytes>0)
                .GroupBy(x=>CleanupInsights.Product(x.DisplayType)??x.DisplayType)
                .Select(g=>new{Label=g.Key,Count=g.Count(),Bytes=g.Sum(x=>x.Bytes.Value),
                    Low=g.Where(Verified).Sum(x=>x.Bytes.Value)})
                .OrderByDescending(x=>x.Bytes).ThenBy(x=>x.Label,StringComparer.OrdinalIgnoreCase)
                .Select((row,i)=>(i+1).ToString("D2")+"    "+row.Label+"    "+Format.Size(row.Bytes)+"    ·    "+row.Count+
                    " 项    ·    可纳入低风险方案 "+Format.Size(row.Low)).ToArray();
        }
    }

    internal sealed partial class Desktop
    {
        void PreviewCleanup()
        {
            if(busy || ctx==null || ctx.Options.Folder!=null)return;
            var data=ctx;
            var all=data.Results.Where(f=>f.Category!=Category.Personal).ToList();
            var current=all.Where(f=>f.Selected && f.Selectable).ToList();
            var drives=all.Where(f=>f.Category==Category.Junk).Select(CleanupPlan.Drive)
                .Where(d=>d.Length!=0).Distinct().OrderBy(d=>d).ToArray();
            var ui=new Sheet(this,"清理预演",670);
            var title=ui.Note("",true);
            var totals=ui.Note("");
            var impacts=ui.Note("");
            var listed=new ListBox{Height=113,FontSize=13,Margin=new Thickness(0,4,0,5)};
            ScrollViewer.SetHorizontalScrollBarVisibility(listed,ScrollBarVisibility.Auto);ui.Add(listed);
            Action<List<Finding>,string> show=(rows,prefix)=>{
                int files=rows.Count(x=>x.Category==Category.Junk);
                long bytes=rows.Sum(x=>x.Bytes??0);
                title.Text=prefix+"    ·    "+files+" 个文件    "+Format.Size(bytes)+"    ·    "+(rows.Count-files)+" 项注册表";
                totals.Text="预计立即释放 0 B。移入隔离区或回收站仍占空间，彻底清理后预计释放约 "+Format.Size(bytes)+"。";
                if(rows.Count>files)totals.Text+=" 注册表另做备份，恢复能力有限。";
                impacts.Text=rows.Count==0?"当前未勾选任何项目。":String.Join("\n",rows.Select(CleanupInsights.Impact).Distinct());
                listed.Visibility=rows.Count==0?Visibility.Collapsed:Visibility.Visible;
                listed.ItemsSource=rows.Select(f=>f.Risk+"风险    "+f.Size+"    "+f.Path).ToArray();
            };
            show(current,"当前勾选");
            if(drives.Length==0)
            {
                ui.Note("本次没有可按空间规划的文件。注册表不会纳入容量方案。");
                ui.Cancel();ui.Show();return;
            }
            ui.Note("按目标空间规划",true);
            var line=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,5,0,5)};
            ui.Add(line);
            var drive=new ComboBox{Width=84,Height=34,ItemsSource=drives,SelectedIndex=0};
            var input=new TextBox{Name="SpaceTarget",Width=114,MaxLength=12,Height=34,Padding=new Thickness(9,5,5,0),
                Margin=new Thickness(9,0,9,0),ToolTip="输入正数，例如 2.5"};
            var unit=new ComboBox{Width=78,Height=34,ItemsSource=new[]{"MB","GB"},SelectedIndex=0};
            var build=new Button{Content="生成方案",Height=34,Margin=new Thickness(12,0,0,0),Style=(Style)win.FindResource("Btn")};
            line.Children.Add(drive);line.Children.Add(input);line.Children.Add(unit);line.Children.Add(build);
            var status=ui.Note("");
            ui.Note("只考虑已核实的低风险推荐文件，按大小优先。应用方案会替换全部原勾选，不会删除。");
            ui.Cancel("取消");
            List<Finding> next=null;
            var apply=ui.Button("仅勾选方案","Main",delegate{if(next!=null && next.Count>0)ui.Dialog.DialogResult=true;});
            Action refresh=delegate{
                if(next!=null)show(current,"当前勾选");
                next=null;apply.IsEnabled=false;
                long bytes;
                build.IsEnabled=CleanupPlan.Parse(input.Text,unit.SelectedIndex,out bytes);
                status.Text=input.Text.Length==0?"输入期望腾出的空间，例如 500 MB。":
                    build.IsEnabled?"点「生成方案」查看预演。":"请输入大于零的有效数字。";
            };
            input.TextChanged+=delegate{refresh();};
            drive.SelectionChanged+=delegate{refresh();};unit.SelectionChanged+=delegate{refresh();};
            refresh();
            build.Click+=delegate{
                long target;
                if(!CleanupPlan.Parse(input.Text,unit.SelectedIndex,out target))return;
                next=CleanupPlan.Build(all,(string)drive.SelectedItem,target);
                long amount=next.Sum(f=>f.Bytes.Value);
                show(next,"方案预演");
                if(next.Count==0)impacts.Text="此盘暂无符合条件的文件。";
                status.Text=amount>=target?"达到目标    ·    预计 "+Format.Size(amount):
                    "低风险文件最多 "+Format.Size(amount)+"，还差 "+Format.Size(target-amount)+"。不加入其他风险项。";
                apply.IsEnabled=next.Count>0;
            };
            if(!ui.Show() || next==null || next.Count==0 || ctx!=data || busy)return;
            var selected=new HashSet<Finding>(next);
            Pick(data.Results,f=>selected.Contains(f));
            ShowResultOverview();
        }
    }
}
