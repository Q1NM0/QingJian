using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace QingJian
{
    internal static class SelfCheckTests
    {
        static int count;
        static void Check(bool success,string reason){if(!success)throw new Exception(reason);count++;}
        static bool HasStats(DependencyObject element)
        {
            var text=element as TextBlock;
            if(text!=null && text.Text.Contains("工作集") && text.Text.Contains("首屏"))return true;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(element);i++)
                if(HasStats(VisualTreeHelper.GetChild(element,i)))return true;
            return false;
        }
        static void Refused(Action action,string reason)
        {
            try{action();throw new Exception(reason);}
            catch(IOException){count++;}
        }
        static void InspectPage()
        {
            StartupTiming.Start();
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            var desktop=new Desktop();
            desktop.win.ShowActivated=false;desktop.win.ShowInTaskbar=false;desktop.win.Opacity=0;
            desktop.win.WindowStartupLocation=WindowStartupLocation.Manual;
            desktop.win.Left=desktop.win.Top=-16000;
            desktop.win.Show();
            desktop.win.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate{}));
            Action<Button> click=button=>{
                Check(button!=null && button.IsVisible && button.IsEnabled,"visible tool action");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));desktop.win.UpdateLayout();
            };
            bool settings=false;
            desktop.win.Dispatcher.BeginInvoke(new Action(()=> {
                var w=desktop.win.OwnedWindows.OfType<Window>().Single(x=>x.IsVisible);
                w.UpdateLayout();
                settings=w.Title.Contains("设置与更新") && HasStats((FrameworkElement)w.Content);
                w.DialogResult=false;
            }),DispatcherPriority.ApplicationIdle);
            click(desktop.Get<Button>("About"));
            Check(settings && StartupTiming.Elapsed.HasValue,"settings performance snapshot after first render");
            click(desktop.Get<Button>("ModeSwitch"));
            click(desktop.Get<WrapPanel>("ToolGroups").Children.OfType<Button>().Single(b=>Object.Equals(b.Content,"系统")));
            bool opened=false;
            desktop.win.Dispatcher.BeginInvoke(new Action(()=>{
                var w=desktop.win.OwnedWindows.OfType<Window>().Single(x=>x.IsVisible);
                var root=(FrameworkElement)w.Content;
                root.UpdateLayout();
                opened=w.Title.Contains("轻检自检") && HasStats(root);
                var frame=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
                var v=new DrawingVisual();
                using(var dc=v.RenderOpen())dc.DrawRectangle(new VisualBrush(root),null,new Rect(0,0,root.ActualWidth,root.ActualHeight));
                frame.Render(v);
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(frame));
                using(var output=File.Create("selfcheck-page.png"))png.Save(output);
                w.DialogResult=false;
            }),DispatcherPriority.ApplicationIdle);
            click(desktop.Get<Button>("SelfCheck"));
            Check(opened,"self-check dialog");
            desktop.win.Close();app.Shutdown();
        }
        static void PortableRecovery()
        {
            var active=Path.Combine(SafeStore.TestRoot,"current.bin");
            var next=active+".new";var backup=active+".bak";
            File.WriteAllText(active,"old");File.WriteAllText(next,"new");
            try{ProgramUpdate.Swap(active,next,backup,()=>{throw new IOException("invalid image");});}
            catch(IOException e){Check(e.Message.Contains("已自动恢复") && e.Message.Contains("invalid image"),"confirmed recovery and failure cause");}
            Check(File.ReadAllText(active)=="old" && File.ReadAllText(next)=="new","restored verified original");
            Refused(()=>ProgramUpdate.Swap(active,next,backup,()=>{
                File.WriteAllText(backup,"changed");throw new IOException("changed backup");
            }),"tampering blocked");
            Check(File.ReadAllText(backup)=="changed" && File.ReadAllText(active)!="changed","never promote an altered backup");
        }
        static byte[] WithoutUi(Version version)
        {
            // Metadata-only fixture. Never launch the file.
            string name="fixture-"+version+".exe";
            var builder=AppDomain.CurrentDomain.DefineDynamicAssembly(new AssemblyName("QingJian"){Version=version},
                AssemblyBuilderAccess.Save,SafeStore.TestRoot);
            var module=builder.DefineDynamicModule("QingJian",name);
            var entry=module.DefineGlobalMethod("Main",MethodAttributes.Static|MethodAttributes.Public,typeof(void),Type.EmptyTypes);
            entry.GetILGenerator().Emit(OpCodes.Ret);
            module.CreateGlobalFunctions();builder.SetEntryPoint(entry,PEFileKinds.WindowApplication);builder.Save(name);
            return File.ReadAllBytes(Path.Combine(SafeStore.TestRoot,name));
        }
        [STAThread] public static int Main()
        {
            try
            {
                SafeStore.TestRoot=Directory.CreateDirectory(Path.GetFullPath("selfcheck-"+Guid.NewGuid().ToString("N"))).FullName;
                SafeStore.Write("accent-31.txt","not a color");
                SafeStore.Write("runtime-31.txt","0");
                var broken=PreferenceCheck.Inspect().Single();
                Check(broken.CanRepair && broken.Title=="主题色","identify damaged preference");
                Check(SafeStore.Read("accent-31.txt")=="not a color","inspection is read only");
                string backup=broken.Repair();
                Check(File.ReadAllText(backup)=="not a color" && SafeStore.Read("accent-31.txt")=="","backup before fallback");
                Check(SafeStore.Read("runtime-31.txt")=="0","manual mode kept");
                SafeStore.Write("startup-update.txt","off");
                SafeStore.Write("display-v3.txt","False|False|True|True|100|10|30");
                SafeStore.Write("appearance.txt","dark");
                SafeStore.Write("scan-mode.txt","1");
                Check(PreferenceCheck.Inspect().Count==0,"legacy and valid preferences accepted");
                SafeStore.Write("scan-mode.txt","9");
                var stale=PreferenceCheck.Inspect().Single();
                SafeStore.Write("scan-mode.txt","0");
                Refused(()=>stale.Repair(),"do not overwrite intervening changes");
                SafeStore.Write("runtime-31.txt","broken");
                SafeStore.Write("display-v3.txt","broken");
                var notices=PreferenceCheck.Inspect();
                Check(notices.Count==2 && notices.All(x=>!x.CanRepair),"background preferences are never reset");
                foreach(var item in notices)Refused(()=>item.Repair(),"cannot repair protected preference");
                File.WriteAllBytes(Path.Combine(SafeStore.Data,"appearance.txt"),new byte[]{255,255});
                Check(PreferenceCheck.Inspect().Single(x=>x.CanRepair).Title=="明暗主题","invalid encoding");
                Check(ProgramUpdate.InspectLocal().Contains("便携版"),"running program metadata");
                Check(ProgramUpdate.InspectLocal().Contains("便携版"),"repeat self-check");
                var legacy=new Version(2,1,0,0);
                ProgramUpdate.InspectImage(WithoutUi(legacy),legacy,false);
                var future=new Version(3,3,1,0);
                var missing=WithoutUi(future);
                Refused(()=>ProgramUpdate.InspectImage(missing,future,false),"new releases must have UI metadata");
                PortableRecovery();
                InspectPage();
                Check(SafeStore.Read("startup-update.txt")=="off" && SafeStore.Read("runtime-31.txt")=="broken" &&
                    SafeStore.Read("scan-mode.txt")=="0","cancel did not alter preferences");
                Console.WriteLine("Self-check and recovery passed: "+count);
                return 0;
            }
            catch(Exception e){Console.WriteLine(e);return 1;}
        }
    }
}
