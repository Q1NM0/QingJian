using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Threading;
using System.Threading.Tasks;

namespace QingJian
{
    internal sealed partial class Desktop
    {
        static bool night;
        static readonly HashSet<string> themeKeys=new HashSet<string>();
        static Brush Tint(string input)
        {
            var c=(Color)ColorConverter.ConvertFromString(input);
            if(!night || c.A!=255)return new SolidColorBrush(c);
            int luminance=(int)(.299*c.R+.587*c.G+.114*c.B);
            string color;
            if(input=="#008364" || input=="#008268")color="#68DEBA";
            else if(input=="#3567BD" || input=="#476BC2")color="#9ABFFF";
            else if(input=="#7A54BA" || input=="#8A59BB")color="#D0ABFF";
            else if(input=="#AD610C")color="#FFBD68";
            else if(input=="#FFFFFF" || input=="White")color="#1C2B37";
            else if(input=="#F5F8FA")color="#101D27";
            else if(input=="#DDF4EE" || input=="#E3F4F0" || input=="#D5EFE7")color="#163D3B";
            else if(luminance>215) color=c.G>c.R+8 && c.G>=c.B?"#214540":"#233746";
            else if(luminance>174)color="#384D5A";
            else if(c.G>c.R+34 && c.G>c.B)color="#63DFC5";
            else if(c.R>c.G+35) color="#FFB485";
            else color=luminance<71?"#EDF6F9":"#B9CFD7";
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        }
        static Window LoadWindow(Stream stream)
        {
            string markup;
            using(var input=new StreamReader(stream))markup=input.ReadToEnd();
            var palette=new Dictionary<string,string>{{"Ink","#152F3B"},{"Muted","#586D79"},{"Teal","#007865"},{"Line","#DFE7EB"}};
            foreach(var pair in palette)markup=markup.Replace("{StaticResource "+pair.Key+"}",pair.Value);
            markup=Regex.Replace(markup,@"(?<prop>Foreground|Background|BorderBrush|TextElement.Foreground|Stroke|Value)=""(?<ink>White|#[0-9A-Fa-f]{6})""",delegate(Match m){
                string p=m.Groups["prop"].Value, x=m.Groups["ink"].Value;
                if(p=="Stroke" && !new[]{"#425B66","#41766D","#007865","#008364","#3567BD","#7A54BA","#AD610C","#008268","#476BC2","#8A59BB"}.Contains(x))return m.Value;
                if((p=="Value" && ((x=="#007865" && markup.Substring(m.Index-21,21).Contains("Background")) || x=="#00816C" || x=="#00806B")) || (p=="Background" && x=="#007865"))return p+"=\"{DynamicResource QJAccentBase}\"";
                if(p=="Value" && x=="#BD4140")return m.Value;
                if(p=="Background" && (x=="#007865" || x=="#15575D" || x=="#009C7E"))return m.Value;
                if(x=="White" && p!="Background" && (p!="Value" || !markup.Substring(Math.Max(0,m.Index-25),Math.Min(25,m.Index)).Contains("Background")))return m.Value;
                themeKeys.Add(x);
                return p+"=\"{DynamicResource QJ"+x.TrimStart('#')+"}\"";
            });
            foreach(string x in new[]{"#E9F8F4","#DFF5ED","#CFEEE8"})
                markup=markup.Replace("Color=\""+x+"\"","Color=\"{DynamicResource gradient"+x.Substring(1)+"}\"");
            return (Window)XamlReader.Parse(markup);
        }
        void ApplyPalette()
        {
            foreach(var key in themeKeys)win.Resources["QJ"+key.TrimStart('#')]=Tint(key);
            var list=new[]{"#E9F8F4","#DFF5ED","#CFEEE8"};
            for(int i=0;i<list.Length;i++)
                win.Resources["gradient"+list[i].Substring(1)]=(Color)ColorConverter.ConvertFromString(night?new[]{"#183438","#163935","#17423D"}[i]:list[i]);
            // Popup controls use these pairs too, independent of Windows' light/dark setting.
            var fields=new[]{
                new[]{"FieldFill","#FFFFFF","#263C4B"},
                new[]{"FieldText","#152F3B","#F1F7FA"},
                new[]{"FieldLine","#9EAFB8","#657F90"},
                new[]{"FieldHover","#E9F3F7","#324D60"},
                new[]{"FieldSelection","#CEEAE4","#175854"},
                new[]{"TextSelection","#126B76","#179883"},
                new[]{"FieldFocus","#007562","#70E2C1"},
                new[]{"FieldMuted","#455B66","#D0DEE5"},
                new[]{"FieldDisabled","#EEF2F4","#223341"}};
            foreach(var pair in fields)
                win.Resources[pair[0]]=new SolidColorBrush((Color)ColorConverter.ConvertFromString(pair[night?2:1]));
            ApplyAccent();
            Txt("ThemeLabel").Text=night?"浅色模式":"深色模式";
        }
        void InitOverview()
        {
            ApplyPalette();
            BuildShelf(); InitDashboard();
            ActionOf("ThemeBtn",delegate {
                night=!night; ApplyPalette(); RenderShelf(); FillDisks();
                try{SafeStore.Write("appearance.txt",night?"dark":"light");}catch(Exception e){Tell("主题本次有效，无法写入设置。\n"+e.Message);}
            });
            ActionOf("OverviewBack",delegate{Overview(true);});
            ActionOf("DashFull",delegate{Overview(false);ToHome();RunScan(null,true);});
            ActionOf("Health",StartHealthCheck);
            ActionOf("ScoreDetails",ShowScoreDetails);
            ActionOf("LastHealth",HealthLog);
            ActionOf("DriverToolsBtn",DriverTools);
            ActionOf("About",AboutPage);ActionOf("QuickUpdate",UpdatePage);
            ActionOf("DiskMore",SpacePage);
            Overview(true);
        }
        void Overview(bool visible)
        {
            if(busy || driverWorking)return;
            Show("Overview",visible);Show("OverviewNav",visible);
            Show("OverviewBack",!visible);Show("Toolbar",!visible);
            if(!visible)return;
            ReleaseScanView();
            Show("Home",false);Show("Results",false);Show("DriverPage",false);Show("DriverNav",false);
            FillDisks();
            RenderScore();
        }
        void RepairPage()
        {
            var ui=new Sheet(this,"系统修复工具",585);
            ui.Note("由 Windows 引导诊断和修复。请先保存工作，再核对系统提示。");
            ui.Row("疑难解答","检查网络、打印机、音频和 Windows 更新。",delegate{Open("ms-settings:troubleshoot");});
            ui.Row("可靠性监视器","按时间查看应用崩溃、系统故障与更新历史。",delegate{Open(Path.Combine(Environment.SystemDirectory,"perfmon.exe"),"/rel");});
            ui.Row("系统保护","查看还原点和保护设置。",delegate{Open(Path.Combine(Environment.SystemDirectory,"SystemPropertiesProtection.exe"));});
            ui.Row("系统恢复","查看 Windows 恢复选项和高级启动设置。",delegate{Open("ms-settings:recovery");});
            ui.Row("设备管理器","核对硬件状态、驱动和可用的回退选项。",delegate{Open(Path.Combine(Environment.SystemDirectory,"mmc.exe"),"\""+Path.Combine(Environment.SystemDirectory,"devmgmt.msc")+"\"");});
            ui.Cancel();ui.Show();
        }

        static string HealthResult(ScanContext c)
        {
            var report=new CheckReport{Visited=c.Visited,Skipped=c.Skipped,Partial=c.Incomplete,
                Files=c.Results.Count(f=>f.Category==Category.Junk),Bytes=c.Results.Where(f=>f.Category==Category.Junk).Sum(f=>f.Bytes??0),
                Keys=c.Results.Count(f=>f.Category==Category.Leftover || f.Category==Category.EmptyKey)};
            string text="已检查 "+c.Visited.ToString("N0")+" 处，垃圾文件 "+c.Results.Count(f=>f.Category==Category.Junk)+
                " 个，共 "+Format.Size(c.Results.Where(f=>f.Category==Category.Junk).Sum(f=>f.Bytes??0))+"。空项与疑似残留 "+
                c.Results.Count(f=>f.Category==Category.EmptyKey || f.Category==Category.Leftover)+" 条。跳过 "+c.Skipped+" 处。";
            if(c.Incomplete)text+=" 扫描未完整完成。";
            c.Stage("读取设备驱动");
            try
            {
                var inventory=DriverInventory.Read(c.Token);
                report.Devices=inventory.Devices.Count;
                if(inventory.Complete && report.Devices>0)report.Missing=inventory.Devices.Count(x=>x.ProblemCode==28);
                text+="\n设备 "+inventory.Devices.Count+" 个，缺少驱动 "+inventory.Devices.Count(x=>x.ProblemCode==28)+" 个，已禁用 "+
                    inventory.Devices.Count(x=>x.ProblemCode==22)+" 个。"+(inventory.Complete?"":"设备清单不完整。")+"未联网查询更新。";
            }
            catch(OperationCanceledException){throw;}
            catch{text+="\n未能读取本机设备。";}
            c.Stage("读取内存与系统事件");
            try{text+="\n"+MachineHealth.CaptureStatus(report,c.Token);}catch(OperationCanceledException){throw;}catch{text+="\n系统状态数据不可用。";}
            foreach(string root in DiskCatalog.ReadyRoots())
            {
                c.Token.ThrowIfCancellationRequested();
                try{
                    var d=new DriveInfo(root);
                    int free=(int)Math.Floor(100.0*d.AvailableFreeSpace/Math.Max(1,d.TotalSize));
                    report.Free=report.Free<0?free:Math.Min(free,report.Free);
                    text+="\n"+root[0]+" 盘    "+DiskCatalog.Description(root);
                }catch{report.Partial=true;}
            }
            c.Token.ThrowIfCancellationRequested();
            string heading=report.Complete?"维护参考分    "+report.Score+" / 100":"本次未评分";
            string detail=heading+"\n"+report.Advice()+"\n\n"+text;
            try{SafeStore.Write(ScoreFile,report.SaveText());}
            catch{detail+="\n评分记录未写入数据目录。";}
            return detail;
        }
        static void StoreHealth(string text,string trigger)
        {
            string line=DateTime.Now.ToString("yyyy-MM-dd HH:mm")+"  ·  "+trigger+"\t"+text.Replace("\r","").Replace("\n","\t");
            SafeStore.Write("health.log",line+"\n"+String.Join("\n",SafeStore.Read("health.log").Split('\n').Where(v=>v.Length>0).Take(29)));
        }
        internal static void Scheduled()
        {
            try
            {
                using(var guard=new Mutex(false,@"Local\QingJian.ScheduledHealth"))
                {
                    try{if(!guard.WaitOne(0))return;}catch(AbandonedMutexException){}
                    try
                    {
                        var c=new ScanContext(new Options(),CancellationToken.None);
                        c.BackgroundPaused=ScheduledPause();
                        c.Run();
                        if(c.Cancelled){SafeStore.Log("跳过定时体检","全屏活动持续时间超过 20 分钟");return;}
                        StoreHealth(HealthResult(c),"定时体检");
                    }
                    finally{guard.ReleaseMutex();}
                }
            }
            catch(Exception e){SafeStore.Log("定时体检未完成",e.Message);Environment.ExitCode=1;}
        }
        void HealthLog()
        {
            var ui=new Sheet(this,"体检记录",640);
            ui.Note("保留最近 30 次一键体检和定时体检的摘要。记录仅保存在当前账户下。");
            var log=SafeStore.Read("health.log").Trim();
            if(log.Length==0)ui.Note("暂无记录。可在总览点击「一键体检」。",true);
            else ui.Readable(log.Replace("\n","\r\n\r\n").Replace("\t","\r\n"),355);
            ui.Cancel();ui.Show();
        }
        void HealthOverview(string summary)
        {
            var ui=new Sheet(this,"本机体检结果",600);
            var sections=summary.Split(new[]{"\n\n"},2,StringSplitOptions.None);
            var heading=sections[0].Split(new[]{'\n'},2);
            var score=ui.Note(heading[0],true);score.FontSize=18;score.LineHeight=26;
            score.Foreground=new SolidColorBrush(AccentColor(false));
            if(heading.Length>1)ui.Note(heading[1]);
            if(sections.Length>1){ui.Note("本次检查",true);ui.Note(sections[1]);}
            ui.Note("体检只做检查，清理前会再次确认。");
            var data=LastScore();if(data!=null && !summary.Contains("评分记录未写入"))ui.Button("导出摘要","Link",delegate{ExportScore(data);});
            ui.Button("驱动检测","Btn",delegate{ui.Dialog.DialogResult=true;});
            var done=ui.Button("查看清理结果","Main",delegate{ui.Dialog.DialogResult=false;});
            done.IsCancel=true;done.IsDefault=true;
            if(ui.Show())OpenDriverPage(false);
        }
    }
}
