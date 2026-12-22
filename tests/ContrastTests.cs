using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
namespace QingJian
{
    internal static class ContrastTests
    {
        static Desktop d;
        static int count;
        static void Check(bool ok,string message){if(!ok)throw new Exception(message);count++;}
        static IEnumerable<T> Tree<T>(DependencyObject node) where T:DependencyObject
        {
            if(node is T)yield return (T)node;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                foreach(var t in Tree<T>(VisualTreeHelper.GetChild(node,i)))yield return t;
        }
        static void Pump(){Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate{}));}
        static void Click(string name)
        {
            var button=d.Get<Button>(name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));Pump();
        }
        static void OnDialog(string name,Action<Window> act)
        {
            Exception problem=null;bool seen=false;
            d.win.Dispatcher.BeginInvoke(new Action(delegate{
                var w=d.win.OwnedWindows.OfType<Window>().Single(x=>x.IsVisible);seen=true;
                try{w.UpdateLayout();act(w);}catch(Exception e){Console.WriteLine(e);problem=e;}
                finally{if(w.IsVisible)w.DialogResult=false;}
            }),DispatcherPriority.ApplicationIdle);
            Click(name);if(problem!=null)throw problem;Check(seen,"dialog "+name);
        }
        static RenderTargetBitmap Render(FrameworkElement surface,string file=null)
        {
            surface.UpdateLayout();
            var b=new RenderTargetBitmap((int)Math.Ceiling(surface.ActualWidth),(int)Math.Ceiling(surface.ActualHeight),96,96,PixelFormats.Pbgra32);
            b.Render(surface);
            if(file!=null)
            {
                var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(b));
                using(var f=File.Create(file+".png"))enc.Save(f);
            }
            return b;
        }
        static double Channel(byte value)
        {
            double x=value/255.0;return x<.04045?x/12.92:Math.Pow((x+.055)/1.055,2.4);
        }
        static double Luma(Color c){return .2126*Channel(c.R)+.7152*Channel(c.G)+.0722*Channel(c.B);}
        static double Ratio(Color a,Color b){double x=Luma(a),y=Luma(b);return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);}
        static Color Solid(Brush brush){return ((SolidColorBrush)brush).Color;}
        static Color Background(FrameworkElement field)
        {
            // Sample the visible setting, including rows below the initial scroll viewport.
            field.BringIntoView();Pump();
            var parent=(FrameworkElement)Window.GetWindow(field).Content;
            parent.UpdateLayout();
            var bounds=field.TransformToAncestor(parent).TransformBounds(new Rect(field.RenderSize));
            var image=Render(parent);int w=image.PixelWidth,h=image.PixelHeight;
            Check(bounds.Left>=0 && bounds.Top>=0 && bounds.Right<=w && bounds.Bottom<=h,"field within rendered settings");
            var data=new byte[w*h*4];image.CopyPixels(data,w*4,0);
            var colors=new List<Color>();
            for(int y=(int)(bounds.Top+bounds.Height/3);y<(int)(bounds.Top+bounds.Height*2/3);y++)for(int x=(int)bounds.Left+6;x<(int)bounds.Right-22;x++)
            {
                int i=4*(y*w+x);
                if(data[i+3]==255)colors.Add(Color.FromRgb(data[i+2],data[i+1],data[i]));
            }
            return colors.GroupBy(c=>c).OrderByDescending(g=>g.Count()).First().Key;
        }
        // WPF can draw an opaque selection OVER the glyphs, even with a valid Foreground.
        static void SelectionPixels(TextBox input,string mode)
        {
            var root=(FrameworkElement)Window.GetWindow(input).Content;
            var b=Render(root,"readability-search-"+mode);
            var area=input.GetRectFromCharacterIndex(0);
            var end=input.GetRectFromCharacterIndex(input.Text.Length-1,true);
            area.Union(end);
            var region=input.TransformToAncestor(root).TransformBounds(area);
            var pixels=new byte[b.PixelWidth*b.PixelHeight*4];
            b.CopyPixels(pixels,b.PixelWidth*4,0);
            var levels=new List<double>();
            for(int y=(int)region.Top+1;y<(int)region.Bottom-1;y++)
            for(int x=(int)region.Left+1;x<(int)region.Right-1;x++)
            {
                int i=(y*b.PixelWidth+x)*4;
                levels.Add(Luma(Color.FromRgb(pixels[i+2],pixels[i+1],pixels[i])));
            }
            levels.Sort();
            Check(levels.Count>60 && (levels[levels.Count-8]+.05)/(levels[7]+.05)>4.5,"selected text hidden "+mode);
        }
        static void VisibleValue(ComboBox combo,string test)
        {
            var text=Tree<TextBlock>(combo).First(x=>!String.IsNullOrWhiteSpace(x.Text));
            var ink=Solid(text.Foreground);var fill=Background(combo);
            double ratio=Ratio(ink,fill);
            Check(ratio>=4.5,test+" "+text.Text+"  "+ink+" on "+fill+" contrast "+ratio.ToString("F2"));
        }

        static void Exercise(ComboBox box,string mode)
        {
            var toggle=(ToggleButton)box.Template.FindName("FieldToggle",box);
            var pop=(Popup)box.Template.FindName("PART_Popup",box);
            var arrow=(System.Windows.Shapes.Path)box.Template.FindName("FieldArrow",box);
            Check(toggle!=null && pop!=null && arrow!=null,"selection template");
            Check(Ratio(Solid(arrow.Stroke),Solid(box.Background))>4.5,"arrow");
            box.Focus();toggle.IsChecked=true;Pump();
            Check(box.IsDropDownOpen && pop.IsOpen && pop.Child.IsVisible,"popup opened");
            var surface=(Border)pop.Child;
            surface.UpdateLayout();
            var entries=Tree<ComboBoxItem>(surface).ToArray();
            Check(entries.Length==box.Items.Count,"item count");
            foreach(var row in entries)
            {
                Check(Ratio(Solid(row.Foreground),Solid(row.Background))>=4.5,"popup text");
                Check(row.ActualHeight>15 && row.ActualWidth>30,"row layout");
            }
            var index=(box.SelectedIndex+1)%box.Items.Count;
            entries[index].Focus();Pump();
            var current=entries[index];
            Check(Ratio(Solid(current.Foreground),Solid(current.Background))>=4.5,"highlight contrast");
            if(box.Items.Count==3 && box.SelectedIndex==1 && box.Items[0].ToString().Contains("极简"))
                Render(surface,"readability-popup-"+mode);
            var selected=box.Items[index];
            current.IsSelected=true;
            box.IsDropDownOpen=false;Pump();
            Check(!pop.IsOpen && Object.Equals(box.SelectedItem,selected),"select item "+selected+" / "+box.SelectedItem+" open="+pop.IsOpen);
            VisibleValue(box,mode+" selected");
            box.IsEnabled=false;Pump();VisibleValue(box,mode+" disabled");box.IsEnabled=true;
        }
        static void ListDialog(string mode)
        {
            OnDialog("GlobalSearch",w=>{
                var list=Tree<ListBox>(w).Single();
                var text=Tree<TextBox>(w).Single();
                Check(Ratio(Solid(text.Foreground),Solid(text.Background))>=4.5,"entry");
                Check(text.SelectionOpacity>0 && text.SelectionOpacity<1,"selection overlay");
                text.Text="清理";text.SelectAll();list.SelectedIndex=1;list.Focus();Pump();
                var row=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);
                var other=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
                Check(row.IsSelected && !other.IsSelected && Solid(row.Background)!=Solid(other.Background),"different selection");
                foreach(var item in new[]{row,other})Check(Ratio(Solid(item.Foreground),Solid(item.Background))>=4.5,"list ink");
                text.Focus();Pump();Check(Ratio(Solid(row.Foreground),Solid(row.Background))>=4.5,"inactive selection");
                SelectionPixels(text,mode);
            });
        }
        static void More(string mode)
        {
            ListDialog(mode);
            Click("CleanHome");
            OnDialog("Prefs",w=>{
                var box=Tree<ComboBox>(w).Single();VisibleValue(box,"prefs");Exercise(box,mode);
            });
            Click("OverviewBack");
        }

        static void Display(string mode)
        {
            OnDialog("Appearance",w=>{
                var boxes=Tree<ComboBox>(w).ToArray();
                Check(boxes.Length==6,"six settings");
                Render((FrameworkElement)w.Content,"readability-"+mode);
                foreach(var box in boxes)VisibleValue(box,mode);
                var fg=Solid(boxes[0].Foreground);
                Console.WriteLine(mode+" selected value contrast "+Ratio(fg,Background(boxes[0])).ToString("F2"));
                Check(Ratio(fg,Solid((Brush)w.FindResource("FieldHover")))>=4.5,"hover palette");
                Check(Ratio(fg,Solid((Brush)w.FindResource("FieldSelection")))>=4.5,"selection palette");
                foreach(var box in boxes)Exercise(box,mode);
            });
        }
        [STAThread] static int Main()
        {
            SafeStore.TestRoot=Directory.CreateDirectory(Path.GetFullPath("contrast-"+Guid.NewGuid().ToString("N"))).FullName;
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            try
            {
                SafeStore.Write("appearance.txt","dark");
                d=new Desktop();d.win.Opacity=0;d.win.ShowActivated=false;d.win.ShowInTaskbar=false;
                d.win.WindowStartupLocation=WindowStartupLocation.Manual;d.win.Left=d.win.Top=-18000;
                d.win.Show();Pump();Click("ModeSwitch");Display("dark");More("dark");
                Click("ModeSwitch");Click("ThemeBtn");Display("light");More("light");
                d.win.Close();Console.WriteLine("Readability checks passed: "+count);return 0;
            }
            catch(Exception ex){Console.WriteLine(ex);return 1;}
            finally{app.Shutdown();}
        }
    }
}
