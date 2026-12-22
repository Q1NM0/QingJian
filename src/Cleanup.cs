using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Threading.Tasks;

namespace QingJian
{
    internal sealed partial class Desktop
    {
        bool isolate=true;
        readonly List<RegistryGuard.Undo> recentKeys=new List<RegistryGuard.Undo>();
        void ShowCleanupAdvice()
        {
            if(ctx==null || busy)return;
            var rows=ctx.Results.Where(x=>x.Category!=Category.Personal).ToList();
            var sources=CleanupInsights.Sources(rows,DateTime.UtcNow);
            var ui=new Sheet(this,"清理建议",620);
            int locked=rows.Count(x=>x.InUse),suggested=rows.Count(x=>x.AutoPick);
            ui.Note(suggested==0?"没有推荐项。需要腾出空间时，请先核对文件用途。":
                "优先核对 "+suggested+" 个推荐项，其他项目默认保留。",true);
            if(locked>0)ui.Note(locked+" 个文件仍在使用。退出相关程序后，可点「复查占用文件」。");
            var ranking=CleanupPlan.Rank(rows);
            if(ranking.Length>0)
            {
                ui.Note("来源占用排行    ·    含暂时不能清理的文件",true);
                ui.Readable(String.Join("\r\n",ranking),110);
            }
            if(sources.Count>0)
            {
                ui.Note("缓存来源    ·    按本次扫描范围统计",true);
                foreach(var s in sources)
                {
                    string activity=s.Frequent?"    ·    多日写入且占用较大":"";
                    var title=ui.Note(s.Name+"    "+Format.Size(s.Bytes)+"    ·    近 90 天写入 "+s.Days+" 天"+activity,true);
                    if(s.Frequent || s.After>0)title.Foreground=Paint("#984411");
                    if(s.After>0)ui.Note("上次清理后有新写入的同类缓存共 "+Format.Size(s.After)+"。反复清理可能只会短暂腾出空间。");
                    else if(s.Frequent)ui.Note("常用时建议保留。空间紧张时，优先查看软件自身的缓存设置。");
                }
                ui.Note("近 90 天写入至少 3 天、合计满 100 MB 时提醒。写入天数无法反映启动次数。");
                ui.Note("成功清理后，本机另存缓存类别和时间。同类文件有更新的写入记录时才提示。");
            }
            ui.Note("可能的影响",true);
            foreach(var group in rows.GroupBy(CleanupInsights.Impact))
            {
                var labels=group.Select(f=>f.DisplayType).Distinct().Take(3).ToList();
                ui.Note(String.Join("、",labels.Take(2))+(labels.Count>2?"等":"")+"    ·    "+group.Key);
            }
            ui.Cancel("知道了");ui.Show();
        }
        internal bool Confirm(List<Finding> chosen)
        {
            int files = chosen.Count(f => f.Category == Category.Junk);
            int keys = chosen.Count(f => f.Category == Category.EmptyKey);
            int records = chosen.Count(f => f.Category == Category.Leftover);
            int hidden = detailRows==null?0:chosen.Count-shown.Count(f=>f.Selected);
            var ui = new Sheet(this, "确认删除 " + chosen.Count.ToString("N0") + " 项？", 620);
            if (hidden > 0) ui.Note("其中 " + hidden.ToString("N0") + " 项在当前筛选范围外，已全部列在下方。", true).Foreground = Paint("#A95208");
            ui.Note("影响预览    ·    "+String.Join("    ",new[]{"低","中","高"}.Select(
                risk=>risk+"风险 "+chosen.Count(item=>item.Risk==risk).ToString("N0")+" 项")),true);
            var affected=chosen.GroupBy(item=>item.Category==Category.Junk?item.DisplayType:item.Title)
                .OrderByDescending(group=>group.Count()).ToList();
            ui.Note(String.Join("、",affected.Take(5).Select(g=>g.Key+" × "+g.Count()))+
                (affected.Count>5?" 等 "+affected.Count+" 类。":"。"));
            foreach(var consequence in chosen.Select(CleanupInsights.Impact).Distinct())ui.Note(consequence);
            ui.Note("处理前保存并核验加密快照，核验失败会停止。快照仅含清单，不含文件内容。");
            CheckBox recycle = null;
            if (files > 0)
            {
                var fileSizes=chosen.Where(f=>f.Category==Category.Junk).GroupBy(f=>Path.GetPathRoot(f.Path)).Where(g=>!String.IsNullOrEmpty(g.Key))
                    .Select(g=>g.Key[0]+" 盘 "+Format.Size(g.Sum(f=>f.Bytes??0)));
                ui.Note("预计立即释放 0 B    ·    彻底清理后预计可释放约 "+Format.Size(chosen.Sum(f=>f.Bytes??0)),true);
                ui.Note(String.Join("    ",fileSizes)+"    ·    按逻辑大小估算。");
                var destination=ui.Note("默认先移入同盘隔离区，可按批还原。确认彻底清理后才会释放空间。");
                recycle=new CheckBox{Content="改用 Windows 回收站，由系统管理和还原文件",Style=(Style)win.FindResource("Check"),
                    Padding=new Thickness(9,0,0,0),Margin=new Thickness(0,6,0,9),FontSize=13};
                ui.Add(recycle);
                recycle.Click+=delegate{
                    destination.Text=recycle.IsChecked==true?"文件留在原盘的回收站，可在系统中还原。清空后才会释放空间。":
                        "默认先移入同盘隔离区，可按批还原。确认彻底清理后才会释放空间。";
                };
            }
            if (keys + records > 0)
            {
                ui.Note(String.Format("写入备份后删除    {0:N0} 个空项  ·  {1:N0} 条疑似卸载残留", keys, records), true).Foreground = Paint("#AC3936");
                int tracked=chosen.Count(f=>f.KeyEvidence!=null && f.AutoPick);
                int historical=chosen.Count(f=>f.HistoryEvidence!=null && f.AutoPick);
                if(historical>0)ui.Note(historical+" 个空项根据历史记录推荐，未跟踪卸载。仍可能有其他程序使用，请核对路径，不确定时请取消。",true);
                if(tracked>0)ui.Note(tracked+" 个空项有跟踪卸载证据。请核对下方路径。",true);
                ui.Note("注册表项可能仍在使用，删除可能影响软件运行或卸载。将逐项备份为 .reg 文件，仅保留项和值。备份或复核失败会跳过。");
            }
            ui.Note("本次选中的全部路径",true);
            var paths = new ListBox { Height = Math.Min(158, 22 + 25 * chosen.Count), FontSize = 12, Padding = new Thickness(4),
                BorderBrush = Paint("#D8E3E7"), Background = Paint("#F6FAFB"), ItemsSource = chosen.Select(f =>
                    f.Risk+"风险    "+(f.Category==Category.Junk?f.DisplayType:f.Title)+"    "+f.Path).ToList() };
            ScrollViewer.SetHorizontalScrollBarVisibility(paths,ScrollBarVisibility.Auto);
            ui.Add(paths);
            CheckBox accept = null;
            if (keys + records > 0)
            {
                accept = new CheckBox { Style = (Style)win.FindResource("Check"), Padding = new Thickness(8,0,0,0),
                   Content = "已核对所选注册表项，了解删除可能影响软件", Margin = new Thickness(0,14,0,1), FontSize = 13 };
                ui.Add(accept);
            }
            ui.Cancel("取消");
            var yes = ui.Button("确认删除", "Danger", delegate {
                if (accept == null || accept.IsChecked == true) ui.Dialog.DialogResult = true;
            });
            if (accept != null)
            {
                yes.IsEnabled = false;
                accept.Click += delegate { yes.IsEnabled = accept.IsChecked == true; };
            }
            if(!ui.Show())return false;
            isolate=recycle==null || recycle.IsChecked!=true;
            return true;
        }

        internal sealed class Outcome
        {
            public readonly HashSet<Finding> Done = new HashSet<Finding>();
            public readonly List<string> Notes = new List<string>();
            public readonly List<string> Failed = new List<string>();
            public string Backup,Delta;
            public VolumeDelta Comparison;
            public RemovalReview Review;
            public bool ReceiptFailed;
        }

        // The shell must run on an STA. The UI works on a frozen set of checked rows until this finishes.
        Task<Outcome> Execute(List<Finding> chosen, int age, CancellationToken token)
        {
            var completion = new TaskCompletionSource<Outcome>();
            var worker = new Thread(delegate() {
                var result = new Outcome();
                var guard = new RegistryGuard();
                try
                {
                    token.ThrowIfCancellationRequested();
                    var delta=new VolumeDelta(chosen.Select(f=>f.Path).Concat(new[]{SafeStore.Data}));
                    result.Comparison=delta;
                    SafeStore.ReloadExclusions(true);
                    var ignored=RegistryIgnore.Load(true);
                    using(var snapshot=CleanupBatch.Begin("清理前快照    ·    "+chosen.Count+" 项    ·    文件交给"+
                        (isolate?"隔离区":"回收站"),chosen.Select(f=>f.Risk+"风险    "+f.Type+"    "+f.Size+"    "+f.Time+"    "+f.Path)))
                    {
                        result.Notes.Add("清理前快照    "+snapshot.Display);
                        foreach (Finding item in chosen)
                        {
                            if (token.IsCancellationRequested) break;
                            try
                            {
                                if (!item.Selected || item.InspectOnly || item.Category == Category.Personal)
                                    throw new IOException("未勾选或仅供查看");
                                if(item.Category==Category.Junk && SafeStore.Important(item.Path,true))
                                    throw new IOException("可能是重要资料，已保留。");
                                if(item.Category==Category.Junk && SafeStore.InUse(item.Path))
                                    throw new IOException("文件可能正在使用，已跳过。");
                                if(item.Category!=Category.Junk && ignored.Contains(item.Path))
                                    throw new IOException("已在注册表忽略名单内，已跳过。");
                                SafeStore.History("准备处理",item.Path,item.Bytes??0);
                                if (item.Category == Category.Junk) Recycle.Move(item, age, isolate);
                                else { guard.Remove(item); recentKeys.Add(guard.LastUndo); SafeStore.Log("注册表备份",item.Path+"    "+guard.LastBackup); }
                                if(item.Category==Category.Junk && !isolate)SafeStore.Log("移入回收站",item.Path,item.Bytes??0);
                                result.Done.Add(item);
                                result.Notes.Add(item.Category == Category.Junk ? (isolate?"已隔离    ":"已移入回收站    ") + item.Path :
                                    "已备份并删除    " + item.Path + "    备份文件    " + guard.LastBackup);
                            }
                            catch (Exception ex)
                            {
                                string message = "未完成    " + item.Path + "    " + ex.GetBaseException().Message;
                                result.Failed.Add(message);
                                SafeStore.Log("处理未完成",message);
                                result.Notes.Add(message);
                            }
                            handled++;
                        }
                    }
                    // Cache history is advisory. It must never change a successful outcome.
                    try{CleanupInsights.Record(result.Done,DateTime.UtcNow);}
                    catch(Exception){result.ReceiptFailed=true;result.Notes.Add("未能记录本次缓存类别和时间。");}
                    result.Review=RemovalReview.Check(result.Done,new HistoryProbe());
                    if(result.Review.Checked>0)
                    {
                        result.Notes.Add(result.Review.Summary);
                        foreach(string key in result.Review.Returned)
                        {
                            result.Notes.Add("删除后再次出现，已保留    "+key);
                            SafeStore.Log("空项再次出现",key);
                        }
                        foreach(string key in result.Review.Unknown)result.Notes.Add("无法核实删除后的状态    "+key);
                    }
                    result.Delta=delta.Report();
                    result.Notes.Add(result.Delta);
                    SafeStore.Log("清理结果",result.Delta);
                }
                catch(Exception ex){completion.TrySetException(ex);return;}
                result.Backup = guard.Batch;
                completion.TrySetResult(result);
            }) { IsBackground = true };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            return completion.Task;
        }

        internal async void RemoveSelected()
        {
            if (busy || ctx == null || ctx.Options.Folder != null) return;
            var chosen = ctx.Results.Where(f => f.Selected && !f.InspectOnly).ToList();
            if (chosen.Count == 0 || !Confirm(chosen)) return;
            cancel = new CancellationTokenSource();
            processing = chosen.Count; handled = 0;
            Btn("Stop").Content = "停止后续处理";
            Working("正在逐项复核并处理", "", true);
            Get<ProgressBar>("Meter").IsIndeterminate = false; Tick(); StartRefresh();
            Outcome result;
            try { result = await Execute(chosen, ctx.Options.MinAgeDays, cancel.Token); }
            catch(OperationCanceledException){processing=0;Tell("已停止处理。");return;}
            catch (Exception ex) { processing=0;Tell("处理失败\n" + ex.Message); return; }
            finally { Idle(); }
            ApplyCleanupResult(result,chosen.Count-handled);
        }

        static void CompletionMark(Sheet ui)
        {
            var row=new StackPanel{Orientation=Orientation.Horizontal};
            var ink=Paint("#008364");
            var mark=new System.Windows.Shapes.Path{
                Data=Geometry.Parse("M 2 11 L 8 17 L 21 3"),Stroke=ink,Width=24,Height=21,StrokeThickness=2.4,
                StrokeDashArray=new DoubleCollection{15,15},StrokeStartLineCap=PenLineCap.Round,
                StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round,Margin=new Thickness(0,0,7,0)};
            row.Children.Add(mark);
            row.Children.Add(new TextBlock{Text="处理完成",FontWeight=FontWeights.DemiBold,Foreground=ink});
            ui.Add(row);
            if(!Economy.LowSpec && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
                ui.Dialog.Loaded+=delegate{
                    mark.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty,
                        new DoubleAnimation(15,0,TimeSpan.FromMilliseconds(260)){FillBehavior=FillBehavior.Stop});
                };
        }
        internal void ApplyCleanupResult(Outcome result,int stopped)
        {
            DetachResultRows();
            ctx.Results.RemoveAll(f => result.Done.Contains(f));
            batch = true;
            foreach (var item in ctx.Results)
            {
                if(item.Category==Category.EmptyKey && item.Selected)
                    item.Protect("需重扫","本次未处理，需重新扫描后核实。");
                item.Selected=false;
            }
            batch = false;
            string report=CleanupInsights.Report(result.Done,result.Failed.Count,stopped,isolate);
            string space=CleanupInsights.NetSpace(result.Comparison.Measure());
            string entry="清理效果    "+report+"\n"+space;
            ctx.Operations.Insert(0,entry);
            SafeStore.Log("清理效果",entry.Replace('\n',' '));
            if (result.Backup != null) ctx.Operations.Add("本次备份目录    " + result.Backup);
            ctx.Operations.AddRange(result.Notes);
            if (stopped > 0) ctx.Operations.Add("已停止，另有 " + stopped + " 项未处理。");
            processing = 0;
            resultProcessingIncomplete=stopped>0 || result.Failed.Count>0;
            PresentResults();
            var ui = new Sheet(this, stopped > 0 ? "清理效果报告    ·    已停止" : "清理效果报告", 580);
            int recycled = result.Done.Count(f => f.Category == Category.Junk);
            if(stopped==0 && result.Done.Count>0 && result.Failed.Count==0)CompletionMark(ui);
            ui.Note(report,true);
            if (result.Failed.Count > 0)
            {
                ui.Note("未完成原因    ·    详细记录可在「操作与检查记录」中查看",true);
                ui.Readable(String.Join("\r\n\r\n",result.Failed.Take(10)),136);
            }
            if(result.ReceiptFailed)ui.Note("未能记录本次缓存类别和时间。清理结果不受影响。");
            if(result.Review.Checked>0)ui.Note(result.Review.Summary,result.Review.Returned.Count>0);
            if(result.Review.Returned.Count>0)ui.Readable(String.Join("\r\n",result.Review.Returned.Take(10)),100);
            ui.Note(space,true);
            if(result.Comparison.Measure().Count>0)AddSpaceResult(ui,result.Comparison);
            if (recycled > 0) ui.Note(isolate?"在「隔离区」中可以批量还原或彻底清理文件。":"请在回收站中核对文件。需要恢复时，右键选择「还原」。");
            if (result.Backup != null) { ui.Note("注册表备份目录", true); ui.Readable(result.Backup); }
            ui.Note("当前列表已移除处理成功的项目。建议重新扫描以更新结果。");
            if(result.Review.Checked>0)
                ui.Button("追踪来源","Btn",delegate {TraceRemoved(ui.Dialog,result.Done);});
            if(recycled>0 && isolate)ui.Button("打开隔离区","Main",delegate{ui.Dialog.DialogResult=true;});
            ui.Cancel("完成"); if(ui.Show())VaultPage();
        }
    }
}
