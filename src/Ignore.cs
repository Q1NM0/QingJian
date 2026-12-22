using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace QingJian
{
    // Registry exclusions only influence candidate selection. They never authorize a registry operation.
    internal static class RegistryIgnore
    {
        const string file="registry-ignore.txt";
        internal static HashSet<string> Load(bool strict=false)
        {
            var rows=SafeStore.ReadProtection(file,strict);
            if(strict)foreach(string row in rows)RegistryGuard.FullName(row);
            return new HashSet<string>(rows
                .Where(p=>p.StartsWith(@"HKCU\SOFTWARE\",StringComparison.OrdinalIgnoreCase) ||
                    p.StartsWith(@"HKLM\SOFTWARE\",StringComparison.OrdinalIgnoreCase)),StringComparer.OrdinalIgnoreCase);
        }
        internal static void Save(IEnumerable<string> entries)
        {
            var paths=new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(string entry in entries)
            {
                RegistryGuard.FullName(entry);
                paths.Add(entry);
            }
            SafeStore.Write(file,String.Join("\r\n",paths));
        }
    }

    internal sealed partial class Desktop
    {
        void RegistryIgnorePage()
        {
            var ui=new Sheet(this,"注册表忽略名单",714);
            var set=RegistryIgnore.Load();
            ui.Note("仅忽略列出的完整路径，不包含子项。可在扫描结果中勾选项目后点「永久忽略」。");
            if(set.Count==0){ui.Note("目前没有忽略的注册表项。",true);ui.Cancel();ui.Show();return;}
            ui.Note("已忽略 "+set.Count.ToString("N0")+" 项",true);
            var list=new ListBox{SelectionMode=SelectionMode.Extended,Height=232,
                ItemsSource=set.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray()};
            ui.Add(list);
            ui.Note("移出后下次扫描将重新检查。此操作只更改当前账户的忽略名单。");
            ui.Cancel();
            var accept=ui.Button("移出所选","Main",delegate{
                try
                {
                    var current=RegistryIgnore.Load(true);
                    current.ExceptWith(list.SelectedItems.Cast<string>());
                    RegistryIgnore.Save(current);
                    ui.Dialog.DialogResult=true;
                }
                catch(Exception ex){Tell("保存失败。\n"+ex.Message);}
            });
            accept.IsEnabled=false;
            list.SelectionChanged+=delegate{accept.IsEnabled=list.SelectedItems.Count>0;};
            ui.Show();
        }

        void IgnoreSelection()
        {
            if(busy || ctx==null)return;
            var chosen=ctx.Results.Where(f=>f.Selected && f.Selectable).ToArray();
            if(chosen.Length==0){Tell("请先勾选要忽略的项目。");return;}
            var files=chosen.Where(x=>x.Category==Category.Junk).Select(x=>x.Path).ToArray();
            var keys=chosen.Where(x=>x.Category==Category.Leftover || x.Category==Category.EmptyKey).Select(x=>x.Path).ToArray();
            var ui=new Sheet(this,"永久忽略所选路径",710);
            ui.Note("文件 "+files.Length+" 个    ·    注册表项 "+keys.Length+" 个",true);
            int hidden=chosen.Length-shown.Count(x=>x.Selected);
            if(hidden>0)ui.Note("含 "+hidden+" 个当前筛选未显示的项目，请一并核对。",true);
            ui.Note("文件会加入保护名单，注册表项按完整路径忽略。以后新出现的同名路径也会跳过，直至移出名单。不会删除任何内容。");
            ui.Add(new ListBox{ItemsSource=chosen.Select(x=>x.Path).ToList(),Height=205});
            ui.Cancel("取消");
            ui.Button("确认忽略","Main",delegate{ui.Dialog.DialogResult=true;});
            if(!ui.Show())return;
            try
            {
                if(keys.Length!=0)RegistryIgnore.Save(RegistryIgnore.Load(true).Concat(keys));
                if(files.Length!=0)SafeStore.SaveExclusions(SafeStore.ReadExclusions(true).Concat(files));
            }
            catch(Exception ex){Tell("部分路径未能加入名单。请核对保护名单和注册表忽略名单。\n"+ex.Message);}
            var ignored=RegistryIgnore.Load();
            // The unfiltered list can be bound directly to ctx.Results.
            DetachResultRows();
            int count=ctx.Results.RemoveAll(f=>f.Category==Category.EmptyKey || f.Category==Category.Leftover?
                ignored.Contains(f.Path):SafeStore.IsProtected(f.Path));
            if(count!=0)
                ctx.Operations.Add("按保护或忽略名单移出 "+count+" 项，未执行清理。");
            Present();
        }
    }
}
