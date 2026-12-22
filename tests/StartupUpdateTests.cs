using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace QingJian
{
    internal static class StartupUpdateTests
    {
        static int checks;
        static void Check(bool ok,string name)
        {
            if(!ok)throw new Exception(name);
            checks++;
        }
        static IEnumerable<T> Find<T>(DependencyObject top) where T:DependencyObject
        {
            if(top is T)yield return (T)top;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(top);i++)
                foreach(var child in Find<T>(VisualTreeHelper.GetChild(top,i)))yield return child;
        }
        static void Click(Button button)
        {
            Check(button.IsEnabled,"disabled "+button.Content);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
        }
        static void Pump(int ms)
        {
            var end=DateTime.UtcNow.AddMilliseconds(ms);
            do{Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate{}));Thread.Sleep(8);}
            while(DateTime.UtcNow<end);
        }
        static Desktop Open(Func<CancellationToken,Task<ReleaseFeed>> service)
        {
            var d=new Desktop();
            d.CheckChannel=service;
            d.win.ShowInTaskbar=false;d.win.Opacity=0;
            d.win.WindowStartupLocation=WindowStartupLocation.Manual;d.win.Left=-16000;d.win.Top=-16000;
            d.EnableStartupUpdateCheck();
            d.win.Show();d.win.UpdateLayout();return d;
        }
        static void ChangeSetting(Desktop d,bool enable)
        {
            bool changed=false;
            d.win.Dispatcher.BeginInvoke(new Action(delegate{
                var sheet=d.win.OwnedWindows.Cast<Window>().Single();
                try
                {
                    var box=Find<CheckBox>(sheet).Single(b=>Object.Equals(b.Content,"启动时检查更新"));
                    Check(box.IsChecked!=enable,"saved preference");
                    box.IsChecked=enable;
                    box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent,box));
                    changed=true;
                }
                finally{sheet.DialogResult=false;}
            }),DispatcherPriority.ApplicationIdle);
            Click((Button)d.win.FindName("About"));
            Check(changed && SafeStore.Read("startup-update.txt")== (enable?"on":"off"),"save startup setting");
        }
        static void Shot(Window sheet)
        {
            sheet.UpdateLayout();
            var body=(FrameworkElement)sheet.Content;
            var bmp=new RenderTargetBitmap((int)Math.Ceiling(body.ActualWidth),(int)Math.Ceiling(body.ActualHeight),96,96,PixelFormats.Pbgra32);
            bmp.Render(body);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
            using(var file=File.Create(Path.Combine(SafeStore.TestRoot,"offer.png")))png.Save(file);
        }
        static void CheckFeed(ReleaseFeed feed,bool manual)
        {
            int calls=0,prompts=0;bool enabled=false,later=false;
            var source=new TaskCompletionSource<ReleaseFeed>();
            var d=Open(delegate{Interlocked.Increment(ref calls);return source.Task;});
            Pump(230);
            Check(calls==1 && d.win.OwnedWindows.Count==0 && d.win.IsEnabled,"nonblocking startup");
            var watcher=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(60)};
            var deadline=DateTime.UtcNow.AddSeconds(4);
            watcher.Tick+=delegate{
                foreach(var w in d.win.OwnedWindows.Cast<Window>().ToArray())
                {
                    if(!w.Title.Contains("轻检"))continue;
                    var buttons=Find<Button>(w).ToArray();
                    if(buttons.Any(b=>Object.Equals(b.Content,"重新检查")&&!b.IsEnabled) && DateTime.UtcNow<deadline)continue;
                    prompts++;
                    try
                    {
                        enabled=buttons.Any(b=>Object.Equals(b.Content,"一键更新") && b.IsEnabled);
                        var defer=buttons.SingleOrDefault(b=>Object.Equals(b.Content,"稍后再说"));
                        later=defer!=null;
                        if(later){Shot(w);Click(defer);}
                    }
                    finally{if(w.IsVisible)w.DialogResult=false;}
                }
            };
            watcher.Start();
            if(manual)
            {
                Click((Button)d.win.FindName("ModeSwitch"));
                Check(((Button)d.win.FindName("QuickUpdate")).IsVisible,"manual update visible in tools");
                d.win.Dispatcher.BeginInvoke(new Action(()=>source.SetResult(feed)),DispatcherPriority.ApplicationIdle);
                Click((Button)d.win.FindName("QuickUpdate"));
            }
            else
            {
                var other=new Window{Owner=d.win,ShowInTaskbar=false,Opacity=0,Width=120,Height=60,Left=-14000,Top=-14000};
                other.Show();source.SetResult(feed);Pump(200);
                Check(prompts==0,"defer while another window is open");
                other.Close();d.win.Activate();
            }
            Pump(1250);watcher.Stop();
            Check(calls==1,"no duplicate request");
            Check(prompts==((manual||feed.CanUpgrade)?1:0),"unexpected prompt count "+prompts+" / "+feed.Version+" / active="+d.win.IsActive);
            Check(enabled==feed.CanUpgrade && later==(!manual&&feed.CanUpgrade),"signed offer actions");
            d.win.Close();
        }
        static void ReadyDuringSearch(ReleaseFeed completed)
        {
            int repeats=0,prompts=0;
            var d=new Desktop();
            d.win.WindowStartupLocation=WindowStartupLocation.Manual;
            d.win.ShowActivated=false;d.win.ShowInTaskbar=false;d.win.Opacity=0;d.win.Left=d.win.Top=-17500;
            d.CheckChannel=delegate{repeats++;return Task.FromResult(completed);};
            d.FromHome("QuickUpdate",Task.FromResult(new List<Capacity>()),
                Task.FromResult(completed),new CancellationTokenSource(),true);
            var watcher=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(75)};
            watcher.Tick+=delegate{
                foreach(var dialog in d.win.OwnedWindows.OfType<Window>().Where(w=>w.IsVisible).ToArray()){
                    prompts++;dialog.DialogResult=false;
                }
            };
            watcher.Start();
            try{
                d.win.Show();Pump(600);
                Check(prompts==1 && repeats==0,"search hands completed startup response to one manual update");
            }finally{watcher.Stop();d.win.Close();}
        }
        [STAThread] public static int Main(string[] args)
        {
            try
            {
                SafeStore.TestRoot=Directory.CreateDirectory(Path.GetFullPath("startup-"+Guid.NewGuid().ToString("N").Substring(0,10))).FullName;
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                int calls=0;
                var d=Open(delegate{Interlocked.Increment(ref calls);throw new IOException("offline");});
                Pump(350);Check(calls==1 && d.win.OwnedWindows.Count==0,"offline silent");
                ChangeSetting(d,false);d.win.Close();
                d=Open(delegate{Interlocked.Increment(ref calls);throw new IOException("disabled");});
                Pump(250);Check(calls==1,"opt-out persisted");
                ChangeSetting(d,true);d.win.Close();
                ReadyDuringSearch(null);
                var pending=new TaskCompletionSource<ReleaseFeed>();
                var cancelled=new ManualResetEventSlim();
                d=Open(t=>{Interlocked.Increment(ref calls);t.Register(()=>cancelled.Set());return pending.Task;});
                Pump(250);d.win.Close();pending.TrySetCanceled();Pump(100);
                Check(cancelled.IsSet && calls==2,"shutdown cancelled");
                CheckFeed(ReleaseFeed.Parse(new Uri(ReleaseFeed.Site+"/latest.txt"),"99.0.0.0"),false);
                if(args.Length==1)
                {
                    var signed=ReleaseFeed.Parse(new Uri(ReleaseFeed.DefaultUrl),File.ReadAllText(args[0]));
                    ReadyDuringSearch(signed);
                    CheckFeed(signed,false);
                    CheckFeed(signed,true);
                    Console.WriteLine("Tested signed feed {0}, client {1}, newer={2}, in {3}",signed.Version,ReleaseFeed.Current,signed.CanUpgrade,SafeStore.TestRoot);
                }
                app.Shutdown();Console.WriteLine("Startup checks passed: "+checks);return 0;
            }
            catch(Exception e){Console.WriteLine(e);return 1;}
        }
    }
}
