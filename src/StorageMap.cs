using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace QingJian
{
    internal sealed class StorageTile
    {
        internal string Key,Name;
        internal long Bytes;
        internal Rect Bounds;

        // Pack similarly sized groups together along each rectangle's longer side.
        // Every positive byte contributes area, including items collected in the tail.
        internal static List<StorageTile> Layout(IDictionary<string,long> sizes,double width,double height)
        {
            var cells=new List<StorageTile>();
            if(width<=0 || height<=0)return cells;
            double total=sizes.Values.Where(n=>n>0).Sum(n=>(double)n);
            int overflow=0;long rest=0;
            foreach(var pair in sizes.Where(x=>x.Value>0).OrderByDescending(x=>x.Value)
                .ThenBy(x=>x.Key,StringComparer.OrdinalIgnoreCase))
            {
                if(cells.Count>=18 || pair.Value<total*.006)
                {
                    overflow++;
                    rest+=pair.Value;
                    continue;
                }
                cells.Add(new StorageTile{Key=pair.Key,Bytes=pair.Value,
                    Name=pair.Key.Length==0?"本层文件":Path.GetFileName(pair.Key)});
            }
            if(overflow>0)cells.Add(new StorageTile{Name="其他 "+overflow+" 项",Bytes=rest});
            if(cells.Count>0)Split(cells,0,cells.Count,new Rect(0,0,width,height));
            return cells;
        }
        static void Split(List<StorageTile> list,int first,int end,Rect rect)
        {
            if(end-first==1){list[first].Bounds=rect;return;}
            double sum=0;
            for(int i=first;i<end;i++)sum+=list[i].Bytes;
            int split=first+1;
            double taken=list[first].Bytes;
            while(split<end-1 && Math.Abs(sum*.5-taken-list[split].Bytes)<Math.Abs(sum*.5-taken))
                taken+=list[split++].Bytes;
            var a=rect;var b=rect;
            if(rect.Width>=rect.Height)
            {
                a.Width=rect.Width*taken/sum;
                b.X+=a.Width;b.Width=Math.Max(0,rect.Width-a.Width);
            }
            else
            {
                a.Height=rect.Height*taken/sum;
                b.Y+=a.Height;b.Height=Math.Max(0,rect.Height-a.Height);
            }
            Split(list,first,split,a);Split(list,split,end,b);
        }
    }

    internal sealed partial class Desktop
    {
        void AddMap(Sheet ui,IDictionary<string,long> sizes,Action<string> visit)
        {
            var canvas=new Canvas{Height=300,ClipToBounds=true,Margin=new Thickness(0,8,0,4)};
            ui.Add(canvas);
            var info=ui.Note("单击矩形查看子目录。小项已合并，可切换列表查看。");
            info.TextWrapping=TextWrapping.NoWrap;
            info.TextTrimming=TextTrimming.CharacterEllipsis;
            canvas.SizeChanged+=delegate{
                canvas.Children.Clear();
                var cells=StorageTile.Layout(sizes,canvas.ActualWidth,canvas.ActualHeight);
                double sum=cells.Sum(x=>(double)x.Bytes);
                string[] colors=night?new[]{"#245952","#2B4964","#463D61","#56482C","#35485C","#2F515E"}:
                    new[]{"#C0EEE1","#D1E7FA","#E5DDF7","#F8EACD","#DEE8F0","#CFE9EF"};
                int index=0;
                foreach(var tile in cells)
                {
                    var r=tile.Bounds;
                    double width=Math.Max(0,r.Width-4),height=Math.Max(0,r.Height-4);
                    string size=Format.Size(tile.Bytes),share=(tile.Bytes/sum).ToString("P1");
                    bool link=!String.IsNullOrEmpty(tile.Key);
                    var label=new StackPanel{Width=Math.Max(0,width-16)};
                    var title=new TextBlock{Text=tile.Name,FontWeight=FontWeights.DemiBold,TextTrimming=TextTrimming.CharacterEllipsis,
                        FontSize=width>=180 && height>=88?17:13,TextAlignment=TextAlignment.Center};
                    if(width>50 && height>25)label.Children.Add(title);
                    if(width>62 && height>52)label.Children.Add(new TextBlock{
                        Text=width>150?size+"   ·   "+share:share,FontSize=12,TextAlignment=TextAlignment.Center,
                        Margin=new Thickness(0,4,0,0),TextTrimming=TextTrimming.CharacterEllipsis});
                    string text=(link?tile.Key:tile.Name)+"    ·    "+size+"    ·    "+share;
                    string color=link?colors[index++%colors.Length]:night?"#374653":"#E9EFF2";
                    var hit=new Button{Width=width,Height=height,Content=label,Padding=new Thickness(0),
                        Style=(Style)win.FindResource("Quiet"),ToolTip=text,ClipToBounds=true,
                        Background=new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)),Foreground=Paint("#152F3B")};
                    System.Windows.Automation.AutomationProperties.SetName(hit,text);
                    Canvas.SetLeft(hit,r.X+2);Canvas.SetTop(hit,r.Y+2);
                    hit.MouseEnter+=delegate{info.Text=text;};
                    hit.GotKeyboardFocus+=delegate{info.Text=text;};
                    hit.Click+=delegate{if(link)visit(tile.Key);else info.Text=text+"    ·    可在列表中查看分组";};
                    canvas.Children.Add(hit);
                }
            };
        }
    }
}
