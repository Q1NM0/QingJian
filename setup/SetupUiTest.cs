using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Drawing;
using System.Diagnostics;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Forms;
namespace QingJianSetup
{
    internal static class SetupUiTest
    {
        static readonly string root=Path.GetFullPath("setup-ui-"+Guid.NewGuid().ToString("N").Substring(0,8));
        static int count;
        static void Check(bool pass,string label){if(!pass)throw new Exception(label);count++;}
        static Package Create(string sub)
        {
            string here=Directory.CreateDirectory(Path.Combine(root,sub)).FullName;
            return new Package(Path.Combine(here,"QingJian"),Path.Combine(here,"desktop.lnk"),Path.Combine(here,"menu.lnk"));
        }
        static void Show(Form window)
        {
            window.ShowInTaskbar=false;window.Opacity=0;window.StartPosition=FormStartPosition.Manual;
            window.Left=window.Top=-14000;window.Show();Application.DoEvents();
        }
        static void Defaults()
        {
            using(var win=new SetupWindow(Create("fresh"),false))
            {
                Show(win);
                Check(win.Controls.OfType<CheckBox>().Count(c=>c.Enabled && c.Checked)==2,"both shortcuts offered by default");
                win.Close();
            }
        }

        static void Shot(SetupWindow win,string name)
        {
            using(var bitmap=new Bitmap(win.ClientSize.Width,win.ClientSize.Height))
            {
                // Capture the actual status surface without the off-screen frame.
                win.Status.DrawToBitmap(bitmap,new Rectangle(Point.Empty,bitmap.Size));
                bitmap.Save("installer-"+name+".png",System.Drawing.Imaging.ImageFormat.Png);
            }
        }
        static void Finish(SetupWindow win,InstallState state)
        {
            var watch=Stopwatch.StartNew();
            while(win.State==InstallState.Running && watch.Elapsed.TotalSeconds<20)
            {Application.DoEvents();Thread.Sleep(5);}
            Application.DoEvents();
            Check(win.Visible && win.Status.Visible && win.State==state,"unexpected state "+win.State+" "+win.Status.Detail.Text);
            Check(win.Status.Next.Enabled && win.Status.Next.Visible,"next button "+win.Status.Next.Text);
            Check(win.Status.Track.State==state,"track state "+win.Status.Track.State+" / "+state+" "+win.Status.Title.Text);
        }
        static Button ButtonWith(SetupWindow win,string text)
        {
            return win.Controls.OfType<Button>().Single(b=>b.Visible && b.Text==text);
        }
        static SetupWindow Fixture(string name,Package p)
        {
            var win=new SetupWindow(p,false);
            win.Registration=remove=>{if(remove)throw new Exception("should not unregister");};
            win.Launch=path=>{throw new Exception("launch not expected");};
            win.Reload=()=>Create(name);
            win.ShortcutSource=()=>new byte[]{2,3,5};
            Show(win);return win;
        }
        static void Cancel()
        {
            var p=Create("cancel");
            using(var win=Fixture("cancel",p))
            {
                win.Controls.OfType<CheckBox>().First().Checked=false;
                ButtonWith(win,"取消").PerformClick();
                Finish(win,InstallState.Cancelled);
                Check(!File.Exists(p.Record),"pre-cancel");
                win.Status.Next.PerformClick();Application.DoEvents();
                Check(win.State==InstallState.Options && !win.Controls.OfType<CheckBox>().First().Checked,"preserve choices");
                var seen=new List<int>();
                win.Status.Percent.TextChanged+=delegate{
                    if(win.State!=InstallState.Running)return;
                    seen.Add(win.Status.Track.Percent);
                    if(win.Status.Track.Percent==55)
                    {
                        Shot(win,"progress");
                        win.Status.Next.PerformClick();
                    }
                };
                ButtonWith(win,"安装轻检").PerformClick();Finish(win,InstallState.Cancelled);
                Check(seen.Count>=4 && seen.Contains(55) && !seen.Any(x=>x>=70),"cancel at preparation");
                Check(!File.Exists(p.App) && !File.Exists(p.Record) && !p.Links.Any(File.Exists),"no cancelled files");
                Shot(win,"cancelled");win.Status.Back.PerformClick();Check(!win.Visible,"close after cancelling");
            }
            p=Create("close");
            using(var win=Fixture("close",p))
            {
                win.Status.Percent.TextChanged+=delegate{if(win.State==InstallState.Running && win.Status.Track.Percent==65)win.Close();};
                ButtonWith(win,"安装轻检").PerformClick();Finish(win,InstallState.Cancelled);
                Check(!File.Exists(p.App) && !File.Exists(p.Record),"X before commit");
                win.Close();
            }
        }
        static void Results()
        {
            var p=Create("ready");
            using(var win=Fixture("ready",p))
            {
                bool clicked=false,locked=false,registered=false,launch=false;
                int uiThread=Thread.CurrentThread.ManagedThreadId;
                win.Registration=remove=>{
                    registered=!remove && Thread.CurrentThread.ManagedThreadId!=uiThread
                        && Thread.CurrentThread.GetApartmentState()==ApartmentState.STA;
                };
                win.Launch=app=>{launch=app==p.App;};
                var seen=new List<int>();
                win.Status.Percent.TextChanged+=delegate{
                    int current=win.Status.Track.Percent;seen.Add(current);
                    if(current==70){win.Close();clicked=true;locked=win.Visible && !win.Status.Next.Enabled;}
                };
                ButtonWith(win,"安装轻检").PerformClick();
                Finish(win,InstallState.Done);
                Check(seen.SequenceEqual(seen.OrderBy(x=>x)) && seen.Contains(30) && seen.Contains(70) && seen.Contains(97) && seen.Last()==100,"real stage order");
                Check(registered && clicked && locked,"worker and protected commit");
                Check(!launch && File.Exists(p.App) && p.Links.All(File.Exists),"no automatic launch");
                Check(win.Status.Percent.Text=="100%" && win.Status.Title.Text=="安装完成" && win.Status.Next.Text=="打开轻检","success");
                Check(win.Status.Subtitle.Text.Contains("桌面或开始菜单"),"verified shortcut instructions");
                Shot(win,"complete");
                win.Status.Next.PerformClick();
                Check(launch && !win.Visible,"launch selected verified EXE");
            }
            File.Delete(p.Links[0]);
            using(var win=Fixture("ready",Create("ready")))
            {
                var choices=win.Controls.OfType<CheckBox>().ToArray();
                Check(!choices[0].Checked && choices[1].Checked,"preserve manually deleted desktop");
                ButtonWith(win,"更新或修复").PerformClick();Finish(win,InstallState.Done);
                Check(!File.Exists(p.Links[0]) && File.Exists(p.Links[1]),"no shortcut recreation");
                bool launched=false;
                win.Launch=app=>{launched=true;};
                File.AppendAllText(p.App,"changed");
                win.Status.Next.PerformClick();
                Check(win.Visible && !launched && win.State==InstallState.Done && win.Status.Detail.Text.Contains("校验"),"launch validation");
                win.Close();
            }
        }
        static void Failure()
        {
            var p=Create("error");
            using(var win=Fixture("error",p))
            {
                win.Registration=remove=>{throw new IOException("无法写入安装登记。请检查当前账户权限。");};
                ButtonWith(win,"安装轻检").PerformClick();Finish(win,InstallState.Failed);
                Check(win.Status.Copy.Visible && win.Status.Summary.Contains("无法写入安装登记") && win.Status.Detail.Text.Contains(p.Folder),"reason and location");
                Check(win.Status.Track.Percent<100 && !File.Exists(p.App) && !File.Exists(p.Record),"no false completion or leftover app");
                string copied=null;win.Status.CopyText=value=>copied=value;win.Status.Copy.PerformClick();
                Check(copied==win.Status.Summary && copied.Contains("无法写入安装登记") && win.Status.Feedback.Text=="已复制","copy details");
                Shot(win,"failure");win.Status.Next.PerformClick();Application.DoEvents();
                Check(win.State==InstallState.Options && !win.Status.Visible,"return");
                win.Registration=remove=>{};
                ButtonWith(win,"安装轻检").PerformClick();Finish(win,InstallState.Done);
                win.Launch=file=>{throw new IOException("未能创建进程");};
                win.Status.Next.PerformClick();
                Check(win.Visible && win.State==InstallState.Done && win.Status.Detail.Text.Contains("未能创建进程"),"launch failure distinct");
                win.Status.Back.PerformClick();Check(!win.Visible,"close after launch failure");
            }
            using(var win=new SetupWindow(null,false,null,new IOException("旧版安装记录不匹配"),true))
            {
                win.Reload=()=>Create("recover");
                Show(win);Finish(win,InstallState.Failed);
                Check(win.Status.Title.Text=="更新未完成" && win.Status.Summary.Contains("旧版安装记录不匹配"),"early update failure");
                win.Status.Next.PerformClick();Application.DoEvents();
                Check(win.State==InstallState.Options && ButtonWith(win,"安装轻检").Enabled,"manual fallback");win.Close();
            }
        }


        static Package Older(string name)
        {
            var p=Create(name);
            p.Apply(false,false,true,_=>{},()=>new byte[]{1,2,3});
            var v=new Version(3,1,0,0);
            var builder=AppDomain.CurrentDomain.DefineDynamicAssembly(new AssemblyName("QingJian"){Version=v},
                System.Reflection.Emit.AssemblyBuilderAccess.Save,root);
            string file="prior-"+name+".exe";
            builder.DefineDynamicModule("QingJian",file);
            builder.DefineVersionInfoResource("轻检",v.ToString(),"轻检","","");
            builder.Save(file);
            File.Copy(Path.Combine(root,file),p.App,true);
            byte[] purpose=Encoding.UTF8.GetBytes(Package.Id);
            var fields=Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(p.Record),purpose,DataProtectionScope.CurrentUser)).Split('\n');
            using(var sha=SHA256.Create())fields[2]=BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(p.App))).Replace("-","");
            File.WriteAllBytes(p.Record,ProtectedData.Protect(Encoding.UTF8.GetBytes(String.Join("\n",fields)),purpose,DataProtectionScope.CurrentUser));
            return Create(name);
        }
        static void Handoff(InstallState expected)
        {
            string name="automatic-"+expected;
            var p=Older(name);
            var previous=new Version(3,1,0,0);
            bool started=false;
            using(var handoff=UpdateRequest.Open(p,new[]{"--update-from","4321",previous.ToString()},id=>{throw new ArgumentException("already closed");}))
            using(var win=new SetupWindow(p,false,handoff))
            {
                win.Registration=remove=>{if(expected==InstallState.Failed)throw new IOException("更新登记失败");};
                win.ShortcutSource=()=>{throw new Exception("unexpected new shortcut");};
                win.Launch=path=>{started=true;};
                win.Status.Percent.TextChanged+=delegate{
                    if(win.State!=InstallState.Running || win.Status.Track.Percent!=55)return;
                    if(expected==InstallState.Cancelled)win.Status.Next.PerformClick();
                };
                Show(win);Finish(win,expected);
                Check(!File.Exists(p.Links[0]) && File.Exists(p.Links[1]) && !started,"existing shortcut choices");
                bool updated=expected==InstallState.Done;
                Check(AssemblyName.GetAssemblyName(p.App).Version==(updated?Package.Version:previous),"update or rollback");
                if(updated)
                {
                    Check(win.Status.Title.Text=="更新完成" && win.Status.Subtitle.Text.Contains("开始菜单") && !win.Status.Subtitle.Text.Contains("桌面"),"accurate update completion");
                    win.Status.Next.PerformClick();Check(started && !win.Visible,"launch updated release");
                }
                else
                {
                    Check(win.Status.Title.Text.Contains("更新") && win.Status.Track.Percent<100,"update result");
                    win.Close();
                }
            }
        }

        [STAThread]static int Main()
        {
            try{
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                Control.CheckForIllegalCrossThreadCalls=true;
                Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
                Exception error=null;
                var app=new ApplicationContext();
                EventHandler start=null;
                start=delegate{
                    Application.Idle-=start;
                    try{Defaults();Cancel();Results();Failure();Handoff(InstallState.Done);Handoff(InstallState.Failed);Handoff(InstallState.Cancelled);}
                    catch(Exception ex){error=ex;}
                    finally{app.ExitThread();}
                };
                Application.Idle+=start;Application.Run(app);
                if(error!=null){Console.WriteLine(error.Message+" "+error.StackTrace);return 1;}
                Console.WriteLine("Setup UI checks passed: "+count);return 0;
            }catch(Exception ex){Console.WriteLine(ex);return 1;}
        }
    }
}
