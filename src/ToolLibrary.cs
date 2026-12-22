using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace QingJian
{
    internal sealed partial class Desktop
    {
        internal const string StarsFile="favorites-33.txt",RecentFile="recent-tools-33.txt";
        readonly List<string> stars=new List<string>(),recent=new List<string>();

        void LoadLibrary()
        {
            stars.Clear();recent.Clear();
            var known=new HashSet<string>(catalog.Select(t=>t.Id));
            stars.AddRange(SafeStore.Read(StarsFile).Split('|').Where(known.Contains).Distinct());
            recent.AddRange(ReadRecent(catalog));
        }
        internal static List<string> ReadRecent(IEnumerable<ToolEntry> entries)
        {
            var known=new HashSet<string>(entries.Select(t=>t.Id));
            return SafeStore.Read(RecentFile).Split('|').Where(known.Contains).Distinct().Take(9).ToList();
        }
        void InitLibraryActions()
        {
            ActionOf("ClearRecent",delegate{
                try{SafeStore.Write(RecentFile,"");recent.Clear();RenderShelf();}
                catch(Exception e){Tell("没有清除最近使用记录。\n"+e.Message);}
            });
        }
        internal static void RememberTool(List<string> recent,string id)
        {
            if(id!=null && recent.FirstOrDefault()!=id)
            {
                recent.Remove(id);recent.Insert(0,id);
                if(recent.Count>9)recent.RemoveAt(9);
                // Convenience history must never block a tool or record user input.
                try{SafeStore.Write(RecentFile,String.Join("|",recent));}catch{}
            }
        }
        void OpenEntry(ToolEntry entry)
        {
            RememberTool(recent,entry.Id);
            entry.Run(this);
            if(toolsOpen && groups[toolGroup]=="最近使用")RenderShelf();
        }
        IEnumerable<ToolEntry> LibraryItems()
        {
            if(!toolsOpen)return shelf.Select(id=>catalog.First(t=>t.Id==id));
            if(starter)return guided.Select(id=>catalog.First(t=>t.Id==id));
            string group=groups[toolGroup];
            if(group=="收藏" || group=="最近使用")
                return (group=="收藏"?stars:recent).Select(id=>catalog.First(t=>t.Id==id));
            return catalog.Where(t=>t.Group==group).OrderBy(t=>order.IndexOf(t.Id));
        }
        Grid WithStar(ToolEntry t)
        {
            var tile=new Grid();
            tile.Children.Add(t.Button);
            bool on=stars.Contains(t.Id);
            string label=(on?"取消收藏":"收藏")+t.Title;
            var ink=on?(Brush)win.FindResource("FocusAccent"):Paint("#586D79");
            var star=new Button{Tag="star."+t.Id,Width=31,Height=31,Margin=new Thickness(0,5,12,0),
                HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,
                Style=(Style)win.FindResource("Quiet"),Padding=new Thickness(0),ToolTip=label,
                Content=new Path{Width=16,Height=16,Stretch=Stretch.Uniform,StrokeLineJoin=PenLineJoin.Round,
                    Data=Geometry.Parse("M10,1 L12.8,6.9 L19.3,7.7 L14.6,12.3 L15.8,18.8 L10,15.7 L4.2,18.8 L5.4,12.3 L0.7,7.7 L7.2,6.9 Z"),
                    StrokeThickness=1.5,Stroke=ink,Fill=on?ink:Brushes.Transparent}};
            AutomationProperties.SetName(star,label);
            star.Click+=delegate{
                var next=stars.ToList();
                if(on)next.Remove(t.Id);else next.Add(t.Id);
                try{SafeStore.Write(StarsFile,String.Join("|",next));}
                catch(Exception ex){Tell("没有保存收藏。\n"+ex.Message);return;}
                stars.Clear();stars.AddRange(next);RenderShelf();
            };
            tile.Children.Add(star);
            return tile;
        }
    }
}
