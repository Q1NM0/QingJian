using System;
using System.Windows;
using System.Windows.Controls;

namespace QingJian
{
    internal sealed partial class Desktop
    {
        static FrameworkElement CapacityComparisonLine(string title,long free,long total,string color)
        {
            var line=new DockPanel{Margin=new Thickness(0,5,0,2)};
            var label=new TextBlock{Text=title,Width=56,FontSize=13,Foreground=Paint("#526974")};
            var size=new TextBlock{Text=Format.Size(free),Width=105,TextAlignment=TextAlignment.Right,FontSize=13,
                ToolTip=free.ToString("N0")+" 字节"};
            DockPanel.SetDock(size,Dock.Right);
            line.Children.Add(label);line.Children.Add(size);
            double ratio=Math.Min(1.0,Math.Max(0,free/(double)Math.Max(1,total)));
            var track=new Grid{Background=Paint("#E0EBEE"),Height=9,VerticalAlignment=VerticalAlignment.Center,
                ToolTip="可用 "+ratio.ToString("P2")};
            track.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(ratio,GridUnitType.Star)});
            track.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1-ratio,GridUnitType.Star)});
            track.Children.Add(new Border{Background=Paint(color),CornerRadius=new CornerRadius(3)});
            line.Children.Add(track);
            return line;
        }

        void AddSpaceResult(Sheet ui,VolumeDelta delta)
        {
            var data=delta.Measure();
            if(data.Count==0){ui.Note("未测得可用空间变化。");return;}
            foreach(var m in data)
            {
                ui.Note(m.Drive[0]+" 盘可用空间    "+m.Change,true);
                if(!m.Valid)continue;
                ui.Add(CapacityComparisonLine("处理前",m.Before,m.Capacity,"#7B96A6"));
                ui.Add(CapacityComparisonLine("处理后",m.After,m.Capacity,"#008364"));
            }
            ui.Note("按磁盘总容量绘制。其他程序和备份写入也会影响可用空间。");
        }

        void SpaceResult(string title,string message,VolumeDelta delta)
        {
            var ui=new Sheet(this,title,576);
            ui.Note(message,true);
            AddSpaceResult(ui,delta);
            ui.Cancel("完成");ui.Show();
        }
    }
}
