using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace QingJian
{
    internal static class HealthTrend
    {
        const string File="scores-34.txt";
        // Keep the latest complete score per local calendar day, independent of the 30-summary log.
        static readonly Regex scoreLine=new Regex(@"^(\d{4}-\d\d-\d\d \d\d:\d\d)  ·  (?:手动|定时)体检\t维护参考分 +([0-9]{1,3}) / 100(?:[ \t\r]|$)",RegexOptions.CultureInvariant);
        static Dictionary<DateTime,int> Read(DateTime date,string legacy)
        {
            var scores=new Dictionary<DateTime,int>();
            DateTime since=date.Date.AddDays(-29);
            foreach(string line in legacy.Split('\n').Take(30).Reverse())
            {
                var match=scoreLine.Match(line);
                DateTime when;int score;
                if(match.Success && DateTime.TryParseExact(match.Groups[1].Value,"yyyy-MM-dd HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out when) &&
                    when>=since && when<=date && int.TryParse(match.Groups[2].Value,out score) && score<=100)scores[when.Date]=score;
            }
            foreach(string entry in SafeStore.Read(File).Split('\n').Take(30))
            {
                var values=entry.TrimEnd('\r').Split('|');
                DateTime day;int score;
                if(values.Length==2 && DateTime.TryParseExact(values[0],"yyyyMMdd",CultureInfo.InvariantCulture,DateTimeStyles.None,out day) &&
                    day>=since && day<=date.Date && int.TryParse(values[1],NumberStyles.None,CultureInfo.InvariantCulture,out score) && score<=100)
                    scores[day]=score;
            }
            return scores;
        }
        internal static void Save(CheckReport report)
        {
            if(!report.Complete)return;
            lock(SafeStore.gate)
            {
                var scores=Read(report.Date,SafeStore.Read("health.log"));
                scores[report.Date.Date]=report.Score;
                SafeStore.Write(File,String.Join("\n",scores.OrderByDescending(x=>x.Key).Select(x=>
                    x.Key.ToString("yyyyMMdd",CultureInfo.InvariantCulture)+"|"+x.Value.ToString(CultureInfo.InvariantCulture))));
            }
        }
        internal static int?[] Load(DateTime date,int days,string legacy)
        {
            if(days!=7 && days!=30)throw new ArgumentOutOfRangeException("days");
            var scores=Read(date,legacy);
            return Enumerable.Range(1-days,days).Select(offset=>{
                int n;return scores.TryGetValue(date.Date.AddDays(offset),out n)?(int?)n:null;
            }).ToArray();
        }
    }
    internal sealed partial class Desktop
    {
        void AddHealthTrend(Sheet ui,string log)
        {
            var today=DateTime.Now;
            var panel=new DockPanel{Margin=new Thickness(0,0,0,4)};
            var summary=MachineText("",14,"#143945",true);
            Func<string,Button> pick=label=>new Button{Content=label,Style=(Style)win.FindResource("Quiet"),Padding=new Thickness(12,0,12,0),Height=32};
            var week=pick("7 天");var month=pick("30 天");
            foreach(var button in new[]{month,week}){DockPanel.SetDock(button,Dock.Right);panel.Children.Add(button);}
            panel.Children.Add(summary);ui.Add(panel);
            var chart=new UniformGrid{Rows=1,Margin=new Thickness(3,0,3,0)};
            var legend=MachineText("",12,"#526974");legend.TextAlignment=TextAlignment.Center;
            var body=new StackPanel();body.Children.Add(chart);body.Children.Add(legend);
            ui.Add(MachinePanel(body));
            Action<int> render=days=>{
                chart.Children.Clear();
                var points=HealthTrend.Load(today,days,log);
                var known=points.Where(p=>p.HasValue).Select(p=>p.Value).ToArray();
                foreach(var button in new[]{week,month})
                {
                    bool active=(button==week)==(days==7);
                    button.Background=active?new SolidColorBrush(AccentColor(true)):Brushes.Transparent;
                    button.Foreground=active?Brushes.White:Paint("#485F6D");
                }
                int change=known.Length>1?known.Last()-known.First():0;
                summary.Text="近 "+days+" 天    ·    "+(known.Length==0?"暂无完整评分":
                    "最近 "+known.Last()+" 分"+(known.Length<2?"":"    ·    "+(change==0?"首尾持平":(change>0?"提高 ":"下降 ")+Math.Abs(change)+" 分")));
                chart.Columns=days;
                for(int i=0;i<days;i++)
                {
                    var day=today.AddDays(i-days+1);
                    int? p=points[i];
                    var label=day.ToString("MM-dd")+"    "+(p.HasValue?p+" 分":"无完整评分");
                    var cell=new StackPanel{ToolTip=label,Background=Brushes.Transparent};
                    AutomationProperties.SetName(cell,label);
                    var plot=new Grid{Height=76,Margin=new Thickness(1,5,1,0)};
                    var bar=new Border{MaxWidth=28,CornerRadius=new CornerRadius(3,3,1,1),VerticalAlignment=VerticalAlignment.Bottom,
                        Height=p.HasValue?Math.Max(2,76.0*p.Value/100):1,Background=p.HasValue?(Brush)win.FindResource("FocusAccent"):Paint("#A8BBC3")};
                    plot.Children.Add(bar);
                    if(days==7)
                    {
                        var value=MachineText(p.HasValue?p.Value.ToString():"—",14,"#143945",true);
                        value.TextAlignment=TextAlignment.Center;cell.Children.Add(value);
                    }
                    cell.Children.Add(plot);
                    var date=MachineText(days==7?day.ToString("MM/dd"):i==0 || i==29 || (i+1)%5==0?day.ToString("dd"):"",12,"#526974");
                    date.TextAlignment=TextAlignment.Center;date.Margin=new Thickness(0,4,0,6);cell.Children.Add(date);
                    chart.Children.Add(cell);
                }
                legend.Text=today.AddDays(1-days).ToString("MM/dd")+" – "+today.ToString("MM/dd")+"    ·    "+known.Length+" 天有评分    ·    每天取最后一次完整体检，缺测留空";
            };
            week.Click+=delegate{render(7);};month.Click+=delegate{render(30);};render(7);
        }
    }
}
