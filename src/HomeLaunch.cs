using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace QingJian
{
    internal sealed partial class Desktop
    {
        [DllImport("user32.dll")] static extern short GetKeyState(int key);
        internal static bool LightAllowed(int argumentCount,bool accessible)
        {
            if(argumentCount!=0 || accessible || SafeLaunch.Enabled || !DisplaySettings.LightEnabled ||
                !DisplaySettings.SaveMemory || RuntimeMode()==2 || DisplaySettings.Load().Tray)return false;
            var saved=SafeStore.Read("home-31.txt");
            return String.IsNullOrWhiteSpace(saved) || saved==String.Join("|",usual);
        }

        // Keep the original command handlers and ownership of any in-flight startup work.
        internal void FromHome(string command,Task<List<Capacity>> disks,Task<ReleaseFeed> check,
            CancellationTokenSource cancelCheck,bool library=false)
        {
            initialSample=disks;
            EnableHomeReturn();
            EnableDashboardMonitoring();
            if(check!=null)
            {
                startupCancel=cancelCheck;
                startupRequest=check;
                EnableStartupUpdateCheck();
            }
            if(library)SetToolsPage(true);
            if(command=="ModeSwitch"){SetToolsPage(true);return;}
            if(command=="Update")return;
            EventHandler open=null;
            open=delegate{
                win.ContentRendered-=open;
                if(!win.IsLoaded || !win.IsVisible || win.Dispatcher.HasShutdownStarted)return;
                var entry=catalog.FirstOrDefault(t=>t.Id==command);
                var extra=HomeCommands().FirstOrDefault(t=>t.Command==command);
                if(command=="Search")SearchTools();
                else if(command=="Recovery")Recovery();
                else if(command=="OpenVault")VaultPage();
                else if(command=="OpenSpace")SpacePage();
                else if(command=="OpenMap")MapPage();
                else if(command=="OpenGrowth")GrowthPage();
                else if(entry!=null)OpenEntry(entry);
                else if(extra!=null)extra.Run(this);
                else Btn(command).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            win.ContentRendered+=open;
        }
    }
}
