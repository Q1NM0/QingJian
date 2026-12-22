using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
namespace QingJian {
 internal static class LeanTests {
  static int n;
  static void Check(bool ok,string key){if(!ok)throw new Exception(key);n++;}
  static Desktop d;
  static void Click(string key){
   var b=d.Get<Button>(key);
   Check(b.IsVisible && b.IsEnabled,"button "+key);
   b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
   d.win.UpdateLayout();
  }
  [STAThread] static int Main(){
   try{
    SafeStore.TestRoot=Directory.CreateDirectory(Path.GetFullPath("lean-"+Guid.NewGuid().ToString("N"))).FullName;
    var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
    d=new Desktop();var w=d.win;
    w.Opacity=0;w.ShowInTaskbar=false;w.ShowActivated=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=w.Top=-15000;
    w.Show();w.UpdateLayout();
    Check(d.Get<Button>("Health").IsVisible,"home");
    Check(Economy.Constrained(2,16UL*1024*1024) && Economy.Constrained(8,4UL*1024*1024)
       && !Economy.Constrained(8,8UL*1024*1024),"low resource thresholds");
    var tools=d.Get<System.Windows.Controls.Primitives.UniformGrid>("SimpleTools").Children.OfType<Button>().ToArray();
    var icon=((StackPanel)tools.First().Content).Children[0] as System.Windows.Shapes.Path;
    Check(icon.Data.IsFrozen,"immutable icon");
    foreach(string key in new[]{"Home","DriverPage","HealthPage","Results","Progress","ProTools"})
        Check(w.FindName(key)==null,"unexpected eager view "+key);
    Click("ModeSwitch");Click("ModeSwitch");Click("CleanHome");
    Check(d.Get<Grid>("Home").IsVisible && d.Get<Button>("Start").IsEnabled,"ready");
    Check(w.FindName("DriverPage")==null && w.FindName("Results")==null,"cleanup only");
    var page=w.FindName("Home");
    Click("OverviewBack");Click("CleanHome");
    Check(Object.ReferenceEquals(w.FindName("Home"),page),"duplicate creation");
    Click("OverviewBack");
    Check(!d.Get<Grid>("DriverPage").IsVisible && w.FindName("DriverSource")!=null,"deferred driver controls");
    Check(!d.Get<Grid>("HealthPage").IsVisible && w.FindName("HealthDriver")!=null,"deferred health controls");
    Check(!d.Get<Grid>("Results").IsVisible && w.FindName("Rows")!=null,"deferred results");
    var rows=d.Get<ListBox>("DriverRows");
    rows.ItemsSource=new string[]{"sample"};
    d.Get<Grid>("DriverPage").Visibility=Visibility.Visible;
    d.Get<Button>("DriverBack").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(rows.ItemsSource==null,"release driver rows when leaving");
    w.Close();app.Shutdown();Console.WriteLine("Lazy UI checks passed "+n);return 0;
   }catch(Exception ex){Console.WriteLine(ex);return 1;}
  }
 }
}
