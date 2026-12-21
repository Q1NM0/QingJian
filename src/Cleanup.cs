using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Threading.Tasks;

namespace QingJian
{
    internal sealed partial class Desktop
    {
        bool isolate=true;
        readonly List<RegistryGuard.Undo> recentKeys=new List<RegistryGuard.Undo>();
        internal bool Confirm(List<Finding> chosen)
        {
            int files = chosen.Count(f => f.Category == Category.Junk);
            int keys = chosen.Count(f => f.Category == Category.EmptyKey);
            int records = chosen.Count(f => f.Category == Category.Leftover);
            int hidden = chosen.Count - shown.Count(f => f.Selected);
            var ui = new Sheet(this, "确认删除 " + chosen.Count.ToString("N0") + " 项？", 620);
            if (hidden > 0) ui.Note("其中 " + hidden.ToString("N0") + " 项在当前筛选范围外，已全部列在下方。", true).Foreground = Paint("#A95208");
            ui.Note("影响预览    ·    "+String.Join("    ",new[]{"低","中","高"}.Select(
                risk=>risk+"风险 "+chosen.Count(item=>item.Risk==risk).ToString("N0")+" 项")),true);
            var affected=chosen.GroupBy(item=>item.Category==Category.Junk?item.DisplayType:item.Title)
                .OrderByDescending(group=>group.Count()).ToList();
            ui.Note(String.Join("、",affected.Take(5).Select(g=>g.Key+" × "+g.Count()))+
                (affected.Count>5?" 等 "+affected.Count+" 类。":"。")+
                (files>0?"缓存可能需重新下载或生成，日志和转储移走后可能影响故障排查。":""));
            ui.Note("处理前保存加密清单，保存失败会停止。清单不含文件内容。");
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

        sealed class Outcome
        {
            public readonly HashSet<Finding> Done = new HashSet<Finding>();
            public readonly List<string> Notes = new List<string>();
            public readonly List<string> Failed = new List<string>();
            public string Backup,Delta;
            public VolumeDelta Comparison;
            public RemovalReview Review;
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
            Get<ProgressBar>("Meter").IsIndeterminate = false; Tick(); timer.Start();
            Outcome result;
            try { result = await Execute(chosen, ctx.Options.MinAgeDays, cancel.Token); }
            catch(OperationCanceledException){Tell("已停止处理。");return;}
            catch (Exception ex) { Tell("处理失败\n" + ex.Message); return; }
            finally { Idle(); }
            ctx.Results.RemoveAll(f => result.Done.Contains(f));
            batch = true;
            foreach (var item in ctx.Results)
            {
                if(item.Category==Category.EmptyKey && item.Selected)
                    item.Protect("需重扫","本次未处理，需重新扫描后核实。");
                item.Selected=false;
            }
            batch = false;
            if (result.Backup != null) ctx.Operations.Add("本次备份目录    " + result.Backup);
            ctx.Operations.AddRange(result.Notes);
            int stopped = chosen.Count - handled;
            if (stopped > 0) ctx.Operations.Add("已停止，另有 " + stopped + " 项未处理。");
            processing = 0;
            Present();
            ShowResultOverview(stopped>0 || result.Failed.Count>0);
            var ui = new Sheet(this, stopped > 0 ? "已停止处理" : "处理结果", 560);
            int recycled = result.Done.Count(f => f.Category == Category.Junk);
            ui.Note(String.Format((isolate?"移入隔离区":"移入回收站")+" {0:N0} 个文件    ·    备份并删除 {1:N0} 个注册表项", recycled, result.Done.Count - recycled), true);
            if(result.Review.Checked>0)ui.Note(result.Review.Summary,result.Review.Returned.Count>0);
            if(result.Review.Returned.Count>0)ui.Readable(String.Join("\r\n",result.Review.Returned.Take(10)),100);
            AddSpaceResult(ui,result.Comparison);
            if (recycled > 0) ui.Note(isolate?"在「隔离区」中可以批量还原或彻底清理文件。":"请在回收站中核对文件。需要恢复时，右键选择「还原」。");
            if (result.Backup != null) { ui.Note("注册表备份目录", true); ui.Readable(result.Backup); }
            if (result.Failed.Count > 0)
            {
                ui.Note("未完成 " + result.Failed.Count + " 项，详情见「操作与检查记录」。",true);
                ui.Readable(String.Join("\r\n\r\n", result.Failed.Take(10)),145);
            }
            if (stopped > 0) ui.Note("另有 " + stopped + " 项未处理。");
            ui.Note("当前列表已移除处理成功的项目。建议重新扫描以更新结果。");
            if(result.Review.Checked>0)
                ui.Button("追踪来源","Btn",delegate {TraceRemoved(ui.Dialog,result.Done);});
            if(recycled>0 && isolate)ui.Button("打开隔离区","Main",delegate{ui.Dialog.DialogResult=true;});
            ui.Cancel("完成"); if(ui.Show())VaultPage();
        }
    }
}
