using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace QingJian
{
    // Group only the recorded reason. Never treat a path in diagnostic text as input to a scanner.
    internal static class SkipReview
    {
        static string Advice(string line)
        {
            int at=line.IndexOf("    ",StringComparison.Ordinal);
            string detail=at<0?line:line.Substring(0,at);
            Func<string[],bool> any=words=>words.Any(w=>detail.IndexOf(w,StringComparison.OrdinalIgnoreCase)>=0);
            if(any(new[]{"上限","层级","预算","已达","超过","过深"}))return "范围上限    缩小范围后再查，保留系统限制。";
            if(any(new[]{"保护","忽略","链接","云端","隐藏","系统目录","私有"}))return "安全规则    保留原有保护，重复检查通常仍会跳过。";
            if(any(new[]{"磁盘","盘符","脱机","离线","固定盘","未就绪"}))return "磁盘不可用    接回原磁盘，检查盘符及选择范围。";
            if(any(new[]{"权限","拒绝访问","访问被拒","access is denied","access denied","unauthorized"}))return "权限受限    核对账户的读取权限，无需关闭系统防护。";
            if(any(new[]{"占用","正在使用","sharing violation","另一个进程","being used"}))return "可能占用或受限    保存工作，关闭相关程序后可重试。";
            if(any(new[]{"已变化","已更改","找不到","不存在","not found","cannot find"}))return "位置或内容变化    核对原位置后可重试。";
            return "其他原因    参照明细，确认可访问后再查。";
        }
        internal static string Summary(ScanContext context)
        {
            var lines=context.Skips.GroupBy(Advice).OrderByDescending(g=>g.Count())
                .Select(g=>g.Count().ToString("N0")+" 处    ·    "+g.Key).ToList();
            int rest=context.Skipped-context.Skips.Count;
            if(rest>0)lines.Add("另有 "+rest.ToString("N0")+" 处未保留明细，无法分类。");
            return String.Join("\n",lines);
        }
        internal static string Compare(ScanContext before,ScanContext after)
        {
            if(after.Cancelled)return "已取消复核。原列表和勾选未变。";
            if(after.Incomplete || after.Visited==0)return "复核未完成，暂不比较。请确认磁盘可用或缩小范围。";
            string diff="";
            if(!before.Cancelled && !before.Incomplete && before.Skipped==before.Skips.Count && after.Skipped==after.Skips.Count)
            {
                Func<string,string> position=line=>{
                    int at=line.IndexOf("    ",StringComparison.Ordinal);
                    return at<0?"":line.Substring(at+4);
                };
                var comparer=StringComparer.OrdinalIgnoreCase;
                var old=before.Skips.Select(position).Where(x=>x!="").Distinct(comparer).ToArray();
                var current=after.Skips.Select(position).Where(x=>x!="").Distinct(comparer).ToArray();
                int same=old.Intersect(current,comparer).Count();
                diff="\n按位置去重，仍跳过 "+same.ToString("N0")+" 处，新增 "+(current.Length-same).ToString("N0")+
                    " 处。原位置未再出现也可能是文件已移动。";
            }
            return "复核检查 "+after.Visited.ToString("N0")+" 处。跳过 "+before.Skipped.ToString("N0")+" → "+
                after.Skipped.ToString("N0")+" 处。"+diff+
                (after.Skipped==0?"":"\n"+Summary(after))+"\n以下仍是原记录。如需更新清单，请重新扫描。";
        }
    }

    internal sealed partial class Desktop
    {
        void AddSkipReview(Sheet ui,ScanContext original)
        {
            if(original.Skipped==0)return;
            ui.Note(SkipReview.Summary(original));
            ui.Note("按原规则重查本次范围，只比较跳过情况，保留原勾选。若磁盘已断开，请接回后再查。");
            var note=ui.Note("",true);
            note.Visibility=Visibility.Collapsed;
            CancellationTokenSource retry=null;
            Button button=null;
            bool closeAfterStop=false;
            button=ui.Button("复核扫描范围","Btn",async delegate{
                if(retry!=null){button.IsEnabled=false;retry.Cancel();return;}
                using(retry=new CancellationTokenSource())
                {
                    button.Content="取消复核";
                    note.Visibility=Visibility.Visible;
                    note.Text="正在按原规则只读复核…";
                    note.BringIntoView();
                    var c=new ScanContext(original.Options,retry.Token);
                    try
                    {
                        await Task.Run((Action)c.Run);
                        note.Text=retry.IsCancellationRequested?"已取消。原列表和勾选未变。":SkipReview.Compare(original,c);
                    }
                    catch(OperationCanceledException){note.Text="已取消复核。";}
                    catch(Exception){note.Text="未能完成复核。原列表和勾选未变。";}
                    finally
                    {
                        retry=null;
                        button.Content="复核扫描范围";button.IsEnabled=true;
                        if(closeAfterStop && ui.Dialog.IsVisible)ui.Dialog.Close();
                    }
                }
            });
            ui.Dialog.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){
                if(retry==null)return;
                e.Cancel=true;
                closeAfterStop=true;
                button.IsEnabled=false;
                note.Text="正在停止复核…";
                retry.Cancel();
            };
        }
    }
}
