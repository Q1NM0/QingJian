using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Threading;
using System.Threading.Tasks;

namespace QingJian
{
    internal sealed partial class Desktop
    {
        enum ResultPart { Recommended, Occupied, OtherFile, Registry, Personal }
        const int GroupTab=-1;
        string resultHeading;
        ResultGroup resultGroup;
        bool resultProcessingIncomplete;
        static ResultPart ResultPartFor(Finding f)
        {
            if(f.Category==Category.Personal)return ResultPart.Personal;
            if(f.AutoPick)return ResultPart.Recommended;
            if(f.InUse)return ResultPart.Occupied;
            return f.Category==Category.Junk?ResultPart.OtherFile:ResultPart.Registry;
        }

        // Keep counters only. A large scan should not allocate another list of findings
        // for each category while the user is on the summary.
        sealed class ResultGroup
        {
            internal readonly ResultPart Part;
            internal int Count;
            int selected,keys,returned,locked,components;
            long bytes;
            public string Title {get;private set;}
            public string Note {get;private set;}
            public Geometry Icon {get;private set;}
            public Thickness Divider {get;private set;}
            internal ResultGroup(ResultPart part){Part=part;}
            internal void Add(Finding item)
            {
                Count++;
                bytes=checked(bytes+(item.Bytes??0));
                if(item.Selected)selected++;
                if(item.Category==Category.EmptyKey)keys++;
                if(Part!=ResultPart.Registry)return;
                if(!item.Selectable)locked++;
                if(item.KeyBadge=="再次出现")returned++;
                if(item.KeyBadge=="组件保护")components++;
            }
            internal void FormatRow(int index)
            {
                Divider=new Thickness(0,index==0?0:1,0,0);
                string drawing;
                string size=Format.Size(bytes);
                string count=Count.ToString("N0");
                Note=count+" 个文件    ·    "+size;
                switch(Part)
                {
                    case ResultPart.Recommended:
                        drawing="M11,2 A9,9 0 1 1 10.99,2 M6,11 L10,15 16,8";
                        Title="建议清理";
                        Note=count+" 项    ·    已选 "+selected.ToString("N0")+" 项"+
                            (keys<Count?"    ·    文件 "+size:"")+(keys>0?"    ·    含 "+keys+" 个空注册表项":"");
                        break;
                    case ResultPart.Registry:
                        drawing="M11,2 L19,5 V11 Q19,16 11,21 Q3,16 3,11 V5Z M7,11 L10,14 15,8";
                        Title=selected>0?"注册表项请仔细核对":"注册表项建议保留";
                        Note=count+(keys==Count?" 个空项":" 个注册表项")+
                            (returned>0?"    ·    "+returned+" 项再次出现":"")+(components>0?"    ·    "+components+" 项受组件保护":"")+
                            (locked>0 && returned+components==0?"    ·    "+locked+" 项仅供查看":"")+
                            (selected>0?"    ·    手动已选 "+selected+" 项":"    ·    不自动勾选");
                        break;
                    case ResultPart.Personal:
                        drawing="M2,11 L5,4 H17 L20,11 V18 H2Z M2,11 H20 M6,14 H8";
                        Title="大文件与重复文件";
                        Note+="    ·    仅供查看";
                        break;
                    default:
                        drawing="M2,5 H9 L11,8 H20 V19 H2Z M2,11 H20";
                        Title=Part==ResultPart.Occupied?"文件正在使用":selected>0?"其他文件请仔细核对":"其他文件建议保留";
                        if(Part==ResultPart.OtherFile)Note+=selected>0?"    ·    手动已选 "+selected+" 项":"    ·    不自动勾选";
                        break;
                }
                Icon=Geometry.Parse(drawing);
            }
        }

        void SizeResultGroups()
        {
            var groups=Get<ItemsControl>("ResultGroups");
            // Leave room for the conclusion and the fixed footer. Very short views
            // scroll inside the summary instead of shrinking the text or hiding actions.
            double height=(Get<Grid>("Results").ActualHeight-235)/Math.Max(1,groups.Items.Count);
            groups.Resources["ResultGroupHeight"]=Math.Max(57,Math.Min(74,Math.Floor(height)));
        }

        void InitResultOverview()
        {
            Get<Grid>("Results").SizeChanged+=delegate{SizeResultGroups();};
            ActionOf("RepeatScan",delegate{RunScan(ctx.Options.Folder,ctx.Options.MultiDrive,false,ctx.Options.SystemOnly);});
            ActionOf("RetryOccupied",RetryBusyFiles);
            ActionOf("CleanupAdvice",ShowCleanupAdvice);
            ActionOf("PreviewCleanup",PreviewCleanup);
            ActionOf("ReturnSummary",ShowResultOverview);
            ActionOf("ResultDone",delegate{Overview(true);});
            ActionOf("AllDetails",ViewResultDetails);
            ActionOf("ReviewCleanup",RemoveSelected);
            ActionOf("ResultLog",ShowLog);
            Get<ItemsControl>("ResultGroups").AddHandler(Button.ClickEvent,new RoutedEventHandler(delegate(object s,RoutedEventArgs e){
                var b=e.OriginalSource as Button;
                if(b!=null && b.DataContext is ResultGroup)OpenResultGroup((ResultGroup)b.DataContext);
            }));
        }

        async void RetryBusyFiles()
        {
            if(ctx==null || busy || driverWorking || !ctx.Results.Any(f=>f.InUse))return;
            cancel=new CancellationTokenSource();
            var token=cancel.Token;
            checkingFiles=true;
            Btn("Stop").Content="停止复查";
            Working("正在复查占用文件","仅重新核对上次被占用的文件，不会自动勾选。",true);
            string notice;
            try
            {
                var changes=await Task.Run(()=>ScanReview.RetryOccupied(ctx,token,Recycle.Eligible));
                token.ThrowIfCancellationRequested();
                int available=changes.Values.Count(x=>x.Selectable),held=changes.Values.Count(x=>x.InUse);
                for(int i=0;i<ctx.Results.Count;i++)
                {
                    Finding next;
                    if(!changes.TryGetValue(ctx.Results[i],out next))continue;
                    ctx.Results[i]=next;
                }
                notice="已复查 "+changes.Count+" 个    ·    可供勾选 "+available+" 个    ·    仍占用 "+held+
                    " 个    ·    其他已保留 "+(changes.Count-held-available)+" 个";
            }
            catch(OperationCanceledException){notice="已停止复查，原列表未变。";}
            catch(Exception){notice="未能完成复查，原列表未变。请核对保护名单和数据目录后重试。";}
            finally{checkingFiles=false;Idle();}
            if(closeAfterCheck){closeAfterCheck=false;win.Close();return;}
            PresentResults();
            Txt("ResultScope").Text+="    ·    "+notice;
        }

        internal void ViewResultDetails()
        {
            OpenResultGroup(null);
        }

        void OpenResultGroup(ResultGroup group)
        {
            if(ctx==null || busy)return;
            PresentDetails(group);
        }

        internal void ShowResultOverview(bool incomplete)
        {
            resultProcessingIncomplete=incomplete;
            ShowResultOverview();
        }

        internal void ShowResultOverview()
        {
            if(ctx==null || busy || IsFileAnalysis())return;
            DetachResultRows();
            Show("ResultDetails",false);Show("ResultOverview",true);
            int rec=0,selected=0,manual=0,keys=0;
            long bytes=0;
            var groups=new ResultGroup[(int)ResultPart.Personal+1];
            foreach(var item in ctx.Results)
            {
                var part=ResultPartFor(item);
                int index=(int)part;
                if(groups[index]==null)groups[index]=new ResultGroup(part);
                groups[index].Add(item);
                if(part==ResultPart.Recommended)rec++;
                if(!item.Selected)continue;
                selected++;
                if(part!=ResultPart.Recommended)manual++;
                if(item.Category==Category.EmptyKey || item.Category==Category.Leftover)keys++;
                bytes=checked(bytes+(item.Bytes??0));
            }
            var items=groups.Where(g=>g!=null).ToArray();
            for(int i=0;i<items.Length;i++)items[i].FormatRow(i);
            Get<ItemsControl>("ResultGroups").ItemsSource=items;
            SizeResultGroups();
            Show("GroupCard",items.Length>0);
            Get<ScrollViewer>("ResultScroll").ScrollToTop();
            string picked="已选 "+selected.ToString("N0")+" 项"+(bytes>0?"    ·    文件 "+Format.Size(bytes):"");
            bool processed=ctx.Operations.Count!=0;
            string warning=ctx.Cancelled?"扫描已停止":ctx.Incomplete?"部分扫描未完成":
                ctx.Visited==0 && ctx.Skipped>0?"未能检查所选范围":
                processed && resultProcessingIncomplete?
                "部分项目未完成处理":"";
            var heading=Txt("ResultHeading");
            var reason=Txt("ResultReason");
            var stage=Txt("ResultStage");
            var marker=Get<System.Windows.Shapes.Path>("ResultMark");
            if(warning!="")
            {
                stage.Text="请查看检查记录";
                heading.Text=warning;
                reason.Text=(selected>0?picked+"。":"")+"结果仅涵盖已核实的部分，请查看记录或重新扫描。";
                marker.Data=Geometry.Parse("M10,1 L19,18 H1Z M10,7 V12 M10,15 V15.5");
                marker.Stroke=stage.Foreground=Paint("#984411");
            }
            else
            {
                stage.Text=processed?"已更新列表":"已完成检查";
                marker.Data=Geometry.Parse("M10,1 L18,4 V10 Q18,15 10,19 Q2,15 2,10 V4Z M6,10 L9,13 14,7");
                marker.Stroke=stage.Foreground=new SolidColorBrush(AccentColor(false));
                if(selected>0)
                {
                    heading.Text=picked;
                    reason.Text=(manual==0?"已选的都是推荐项。":"含 "+manual+" 项手动勾选。")+
                        (keys>0?"涉及 "+keys+" 个注册表项，请仔细核对。":"清理前会再次确认。");
                }
                else if(processed)
                {
                    heading.Text="处理结束";
                    reason.Text="当前未勾选任何项目。建议重新扫描，核对最新状态。";
                }
                else if(rec!=0)
                {
                    heading.Text=rec.ToString("N0")+" 项可按推荐清理";
                    reason.Text="当前未勾选任何项目。打开明细即可按需勾选。";
                }
                else
                {
                    heading.Text="这次不用清理";
                    reason.Text=items.Length==0?"已检查的范围内没有发现待处理项目。":
                        "没有推荐删除的项目。以下 "+ctx.Results.Count.ToString("N0")+" 项均已保留。";
                }
            }
            if(processed && selected==0 && ctx.Operations[0].StartsWith("清理效果    ",StringComparison.Ordinal) &&
                !ctx.Cancelled && !ctx.Incomplete)
                reason.Text=ctx.Operations[0].Split('\n')[0];
            string scope=ctx.Options.MultiDrive?DriveNames(ctx.Options.DriveRoots)+"    ·    ":"";
            Txt("ResultScope").Text=scope+String.Format("已检查 {0:N0} 处    ·    跳过 {1:N0} 处",ctx.Visited,ctx.Skipped);
            Btn("ResultLog").Content=processed?"操作与检查记录":"检查记录";
            Btn("ResultDone").Content=selected>0?"返回首页":"完成";
            Show("ReviewCleanup",selected>0);
            Show("RetryOccupied",items.Any(x=>x.Part==ResultPart.Occupied));
            Show("CleanupAdvice",items.Any(x=>x.Part!=ResultPart.Personal));
            Show("PreviewCleanup",items.Any(x=>x.Part!=ResultPart.Personal));
        }
    }
}
