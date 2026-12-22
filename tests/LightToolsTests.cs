using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using System.Windows.Threading;
using Wpf=System.Windows;

namespace QingJian
{
    internal sealed partial class LightHome
    {
        internal void TestMove(string from,string to){library.MoveCard(from,to);}
    }

    internal static class LightToolsTests
    {
        static int checks;
        static readonly Queue<Action<Form>> dialogs=new Queue<Action<Form>>();
        static Exception dialogError;
        static void Check(bool ok,string message)
        {
            if(!ok)throw new InvalidOperationException(message);
            checks++;
        }
        static void Pump()
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate{}));
        }
        static Button Visible(Control parent,string id)
        {
            return parent.Controls.Find(id,true).OfType<Button>().SingleOrDefault(b=>b.Visible);
        }
        static Button Find(Control parent,string id)
        {
            var b=Visible(parent,id);
            Check(b!=null && b.Enabled && b.Width>0 && b.Height>0,"button unavailable: "+id);
            return b;
        }
        static void Click(LightHome home,string id,params Action<Form>[] expected)
        {
            foreach(var action in expected)dialogs.Enqueue(action);
            Find(home,id).PerformClick();
            Pump();
            if(dialogError!=null)throw new InvalidOperationException(id+" dialog failed",dialogError);
            Check(dialogs.Count==0,id+" did not open all requested dialogs");
        }
        static void Position(Form form)
        {
            form.ShowInTaskbar=false;form.Opacity=0;
            form.WindowState=FormWindowState.Normal;
            form.StartPosition=FormStartPosition.Manual;
            form.Location=new Point(-17500,-17500);
        }
        static void Prepare(Form form)
        {
            Position(form);
            form.Shown+=delegate{
                // Never let a failed assertion strand a modal message loop.
                try{
                    Check(form.Modal && form.Visible && form.Right<0 && form.Bottom<0,"expected off-screen dialog");
                    Check(dialogs.Count!=0,"unexpected dialog: "+form.Text);
                    dialogs.Dequeue()(form);
                }
                catch(Exception ex){dialogError=ex;}
                finally{if(!form.IsDisposed && form.DialogResult==DialogResult.None)form.DialogResult=DialogResult.Cancel;}
            };
        }
        static void Disks(Form dialog)
        {
            Check(dialog.Name=="Disks","disk overview");
            Find(dialog,"MapView");Find(dialog,"Space");
            Find(dialog,"DiskTrend").PerformClick();
        }
        static void Trend(Form dialog)
        {
            Check(dialog.Name=="DiskTrend","space trend");
            Find(dialog,"Growth");Find(dialog,"Close").PerformClick();
        }
        static string Records()
        {
            var data=new StringBuilder("malformed\trow\n");
            for(int i=1;i<=275;i++)
            {
                string type=i==2?"还原文件":i==1 || i==275?"彻底清理":"隔离文件";
                data.AppendFormat("2026-01-01 12:00\t{0}\t{1}\tfixture-{2:D3}.tmp\r\n",type,i==275?2048:1024,i);
            }
            return data.ToString();
        }
        static void History(Form dialog)
        {
            Check(dialog.Name=="History","cleanup history");
            var list=dialog.Controls.Find("HistoryRows",true).OfType<TextBox>().Single();
            Check(list.Visible && list.ReadOnly,"read-only list");
            string text=list.Text;
            Check(text.Split(new[]{"fixture-"},StringSplitOptions.None).Length==251,"most recent 250 rows");
            Check(!text.Contains("fixture-025.tmp") && text.Contains("fixture-026.tmp") &&
                text.IndexOf("fixture-275.tmp",StringComparison.Ordinal)>=0 &&
                text.IndexOf("fixture-275.tmp",StringComparison.Ordinal)<text.IndexOf("fixture-026.tmp",StringComparison.Ordinal),
                "newest first and cutoff");
            Check(list.Parent.Controls.OfType<Label>().Any(l=>l.Text.Contains(Format.Size(3072)) &&
                l.Text.Contains("已还原 1 个文件")),"totals include records outside the displayed range");
            Find(dialog,"Recovery");Find(dialog,"Vault");Find(dialog,"Close").PerformClick();
        }
        static void Search(Form dialog)
        {
            var query=dialog.Controls.OfType<TextBox>().Single();
            var results=dialog.Controls.OfType<ListBox>().Single();
            var open=(Button)dialog.AcceptButton;
            Check(query.Visible && results.Visible && open.Visible,"visible search controls");
            query.Text="__no_qingjian_match__";
            Check(!open.Enabled && results.Items.Count==0,"empty search disables opening");
            query.Text="体检记录";
            Check(results.SelectedItem!=null && ((Desktop.ToolEntry)results.SelectedItem).Title=="体检记录",
                "home command searchable");
            query.Text="清理 记录";
            Check(results.Items.Cast<Desktop.ToolEntry>().Any(t=>t.Id=="History") &&
                results.Items.Cast<Desktop.ToolEntry>().All(t=>t.Match(query.Text)),"multi-word search");
            query.Text="清理记录";
            Check(open.Enabled && results.SelectedIndex==0 && ((Desktop.ToolEntry)results.SelectedItem).Id=="History",
                "matching title first");
            open.PerformClick();
        }
        static void Catalog(LightHome home)
        {
            var tools=Desktop.ToolCatalog();
            Click(home,"ModeSwitch");
            Check(!home.Controls["Health"].Visible && home.Full==null,"native library");
            home.TestMove("CleanHome","Disks");
            Check(SafeStore.Read("tool-order-34.txt")=="","cannot reorder across groups");
            home.TestMove("Slim","CleanHome");
            Check(SafeStore.Read("tool-order-34.txt").StartsWith("Slim|CleanHome|") &&
                Find(home,"Slim").Left<Find(home,"CleanHome").Left,"reordered buttons");
            home.TestMove("CleanHome","Slim");
            for(int i=0;i<6;i++){
                Click(home,"group."+i);
                foreach(var item in tools.Where(t=>t.Group==Desktop.groups[i]))
                    Check(Find(home,item.Id).AccessibleName==item.Title,"tool title: "+item.Id);
            }
            Click(home,"ToolView");
            Check(Visible(home,"group.0")==null && SafeStore.Read("catalog-mode-34.txt")=="starter","starter mode");
            foreach(var id in Desktop.guided)Find(home,id);
            Click(home,"ToolView");
            Check(SafeStore.Read("catalog-mode-34.txt")=="pro","professional mode");
            var pins=tools.Where(t=>t.Group==Desktop.groups[0] || t.Group==Desktop.groups[1]).Take(13).ToArray();
            Check(pins.Length==13,"paging fixture");
            for(int i=0;i<2;i++){
                Click(home,"group."+i);
                foreach(var item in pins.Where(t=>t.Group==Desktop.groups[i]))Click(home,"star."+item.Id);
            }
            Check(SafeStore.Read(Desktop.StarsFile)==string.Join("|",pins.Select(t=>t.Id)),"favorite order");
            Click(home,"group.6");
            home.TestMove(pins[1].Id,pins[0].Id);
            Check(SafeStore.Read(Desktop.StarsFile).StartsWith(pins[1].Id+"|"),"reorder favorites");
            home.TestMove(pins[0].Id,pins[1].Id);
            Check(Visible(home,pins[12].Id)==null,"favorite on following page");
            Click(home,"Next");Find(home,pins[12].Id);
            Click(home,"Previous");Find(home,pins[0].Id);
            Click(home,"Next");Click(home,"star."+pins[12].Id);
            Check(Visible(home,"Next")==null && Visible(home,pins[0].Id)!=null,"last-page removal clamps page");
            Click(home,"group.0");
            Click(home,"History",History);
            Click(home,"GlobalSearch",Search,History);
            Click(home,"group.7");
            Check(SafeStore.Read(Desktop.RecentFile)=="History|Disks","search and recent deduplication");
            Click(home,"Disks",Disks,Trend);
            Check(SafeStore.Read(Desktop.RecentFile)=="Disks|History","recent order after opening");
            Click(home,"ClearRecent");
            Check(SafeStore.Read(Desktop.RecentFile)=="" && Visible(home,"ClearRecent")==null &&
                Visible(home,"Disks")==null,"clear history without exposing hidden shortcuts");
            Click(home,"ModeSwitch");
            Check(home.Controls["Health"].Visible && home.Controls["Disks"].Visible,"native return");
        }
        [STAThread] static int Main()
        {
            SafeStore.TestRoot=Directory.CreateDirectory(Path.GetFullPath("light-tools-"+Guid.NewGuid().ToString("N"))).FullName;
            SafeStore.Write("runtime-31.txt","0");
            SafeStore.Write("startup-update.txt","off");
            SafeStore.Write("appearance.txt","dark");
            string records=Records();SafeStore.Write("operations.tsv",records);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            var app=new Wpf.Application{ShutdownMode=Wpf.ShutdownMode.OnExplicitShutdown};
            using(var timeout=new System.Threading.Timer(delegate{
                Console.Error.WriteLine("Light tool UI timed out");Environment.Exit(124);
            },null,30000,System.Threading.Timeout.Infinite))
            try{
                StartupTiming.Start();
                LightHome.PrepareTool=Prepare;
                using(var home=new LightHome(app)){
                    Position(home);home.Show();home.Update();Pump();
                    Check(home.Right<0 && home.Bottom<0 && home.Feed==null,"off-screen manual startup");
                    Click(home,"Disks",Disks,Trend);
                    Check(SafeStore.Read(Desktop.RecentFile)=="Disks","report drill-down does not record a second tool");
                    Catalog(home);
                    Check(home.Full==null && app.Windows.Count==0,"no WPF window loaded while browsing");
                    Check(SafeStore.Read("operations.tsv")==records && SafeStore.Read("disks-v3.tsv")=="","read-only reports");
                    Click(home,"ModeSwitch");Click(home,"group.0");
                    Click(home,"CleanHome");
                    var full=home.Full;
                    Check(full!=null && !home.Visible && full.win.Left<0 && full.win.Top<0 &&
                        full.Get<Wpf.FrameworkElement>("Home").IsVisible,"full scan options without running a scan");
                    Check(full.ctx==null && SafeStore.Read(Desktop.RecentFile)=="CleanHome","single handoff and history");
                    full.win.Close();Pump();
                }
                Console.WriteLine("Light tools passed "+checks);return 0;
            }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
            finally{
                LightHome.PrepareTool=null;
                if(!app.Dispatcher.HasShutdownStarted)app.Shutdown();
            }
        }
    }
}
