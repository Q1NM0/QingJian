using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace QingJian
{
    // An in-memory observation only. Never create a tracked-uninstall receipt from history.
    internal sealed class PastInstall
    {
        internal string Key,Program,Second;
        internal bool AdjacentHosts;
        internal long Written;
        internal bool SameAs(PastInstall other)
        {
            return other!=null && Key==other.Key && Program==other.Program &&
                Second==other.Second && Written==other.Written && AdjacentHosts==other.AdjacentHosts;
        }
        const string ChromeKey=@"HKCU\SOFTWARE\Google\Chrome\Extensions";
        const string ChromeId="{8A69D345-D564-463C-AFF1-A69D9E530F96}";
        const string ChromeState=@"Google\Update\ClientState\"+ChromeId;
        const string Store=@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store";
        const string Windows=@"Microsoft\Windows\CurrentVersion\";

        internal sealed class Result
        {
            internal readonly string Badge,Note;
            internal readonly PastInstall Proof;
            internal Result(string badge,string note,PastInstall proof=null)
            {Badge=badge;Note=note;Proof=proof;}
        }
        static Result Unclear()
        {
            return new Result("待核实","无法完整核实软件历史或安装位置，已保留。");
        }
        static Result Conflict()
        {
            return new Result("有关联","发现相关进程、软件登记、策略或程序目录。为避免影响现有软件，已保留。");
        }
        static string[] Roots()
        {
            var roots=new List<string>();
            if(Environment.Is64BitOperatingSystem)
            {
                if(!Environment.Is64BitProcess)throw new IOException();
                roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            }
            roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            roots.Add(local);
            roots.Add(Path.Combine(local,"Programs"));
            foreach(string root in roots)
                if(!UpgradeBackup.LocalSyntax(root) || root.Length<=3)throw new IOException();
            return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        static bool Registrations(HistoryProbe probe,string vendor,string name,bool chrome)
        {
            foreach(bool machine in new[]{false,true})
            foreach(bool wow in new[]{false,true})
            {
                if(wow && !Environment.Is64BitOperatingSystem)continue;
                string root=wow?@"SOFTWARE\WOW6432Node\":@"SOFTWARE\";
                foreach(string key in new[]{Windows+@"App Paths\"+name+".exe",Windows+@"Uninstall\"+name,
                    @"Classes\Applications\"+name+".exe",@"Policies\"+vendor+@"\"+name})
                    if(probe.Exists(machine,root+key))return true;
                foreach(string key in new[]{Windows+"Run",Windows+"RunOnce","RegisteredApplications"})
                    if(probe.Value(machine,root+key,name) || probe.Value(machine,root+key,vendor+" "+name))return true;
                if(!chrome)
                {
                    if((machine || wow) && probe.Exists(machine,root+vendor+@"\"+name))return true;
                    continue;
                }
                foreach(string key in new[]{@"Clients\StartMenuInternet\Google Chrome",@"Classes\ChromeHTML",
                    Windows+@"Uninstall\Google Chrome",@"Google\Update\Clients\"+ChromeId,
                    @"Google\Updater\Clients\"+ChromeId,@"Google\Chrome\BLBeacon",
                    @"Google\Chrome\PreferenceMACs",@"Google\Chrome\External Extensions"})
                    if(probe.Exists(machine,root+key))return true;
                if(probe.Value(machine,root+ChromeState,"pv") || probe.Value(machine,root+ChromeState,"UninstallString"))
                    return true;
                if((machine || wow) && probe.Exists(machine,root+@"Google\Chrome\Extensions"))return true;
            }
            return false;
        }
        static Result Finish(PastInstall proof,DateTime now,string reason)
        {
            var ready=DateTime.FromFileTimeUtc(proof.Written).AddHours(24);
            if(now<ready)
                return new Result("近期变动",reason+"该空项写入未满 24 小时，暂不勾选。可在 "+
                    ready.ToLocalTime().AddTicks(TimeSpan.TicksPerMinute-1).ToString("MM-dd HH:mm")+" 重新扫描，届时仍须复查。");
            return new Result("历史遗留",reason+"空项至少 24 小时未写入。依据历史记录推荐，未跟踪卸载，仍可能有其他组件使用。删除前请核对。",proof);
        }
        static Result Chrome(PastInstall proof,KeyUsageInventory inventory,HistoryProbe probe,DateTime now)
        {
            // Only the exact, empty per-user extension container. Never its parent, children,
            // policies, native messaging registrations or the machine-wide equivalent.
            if(inventory.ProductConflict("Chrome") || Registrations(probe,"Google","Chrome",true))return Conflict();
            string value=probe.ReadString(false,@"SOFTWARE\"+ChromeState,"lastrun");
            if(value==null)return new Result("未见关联","未找到 Chrome 的历史运行标记，不能只凭当前没有软件登记就推荐清理。");
            long raw;
            if(!Int64.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out raw) || raw<=0)return Unclear();
            DateTime last=DateTime.FromFileTimeUtc(checked(raw*10));
            if(last.Year<2008 || last>now)return Unclear();
            if(last>now.AddDays(-7))return new Result("近期使用","Chrome 的运行记录距今不足 7 天，暂不推荐清理。");
            proof.Second=value;
            foreach(string root in Roots())
            {
                string app=Path.Combine(root,@"Google\Chrome\Application\chrome.exe");
                if(probe.Value(false,Store,app))
                {
                    if(proof.Program!=null)return new Result("待核实","存在多个 Chrome 安装位置的历史记录，暂不推荐。");
                    proof.Program=app;
                }
                foreach(string channel in new[]{"Chrome","Chrome Beta","Chrome Dev","Chrome SxS","Chrome for Testing"})
                {
                    string path=Path.Combine(root,"Google",channel,"Application");
                    var state=probe.DirectoryState(path);
                    if(state==LeftoverScanner.State.Unknown)return Unclear();
                    if(state!=LeftoverScanner.State.Missing)return Conflict();
                }
            }
            if(proof.Program==null)return new Result("未见关联","查到 Chrome 运行标记，但缺少对应的 Windows 程序路径记录，暂不推荐。");
            // NativeMessagingHosts is used by other applications, even without Chrome.
            // It is a sibling of Extensions; never inspect its contents or select it.
            proof.AdjacentHosts=probe.Exists(false,@"SOFTWARE\Google\Chrome\NativeMessagingHosts");
            return Finish(proof,now,"Windows 留有 Chrome 主程序路径，运行记录为 "+last.ToLocalTime().ToString("yyyy-MM-dd")+
                "。未发现程序目录、安装登记或相关进程。"+(proof.AdjacentHosts?
                "同级另有应用通信配置，本次仅评估空的 Extensions 项。":""));
        }
        // A product name on its own is ambiguous. Require a pair of exact, co-located
        // executable records. Paths are constructed locally; no stored command is run.
        static Result Desktop(PastInstall proof,KeyUsageInventory inventory,HistoryProbe probe,DateTime now)
        {
            string[] parts=proof.Key.Split('\\');
            if(parts.Length!=4)return null;
            string vendor=parts[2],name=parts[3];
            if(!UpgradeBackup.Component(vendor) || !UpgradeBackup.Component(name) ||
                !KeyUsageInventory.DistinctName(vendor) || !KeyUsageInventory.DistinctName(name) ||
                String.Equals(name,vendor,StringComparison.OrdinalIgnoreCase) ||
                String.Equals(vendor,"Google",StringComparison.OrdinalIgnoreCase) ||
                name.IndexOf("Chrome",StringComparison.OrdinalIgnoreCase)>=0 ||
                name.StartsWith("unins",StringComparison.OrdinalIgnoreCase))return null;
            string[] roots=Roots();
            foreach(string root in roots)
            {
                string folder=Path.Combine(root,vendor,name);
                string app=Path.Combine(folder,name+".exe");
                if(!UpgradeBackup.LocalSyntax(app))return Unclear();
                if(!probe.Value(false,Store,app))continue;
                if(proof.Program!=null)return new Result("待核实","检测到多处历史安装记录，暂不推荐。");
                proof.Program=app;
                foreach(string tool in new[]{"unins000.exe","uninstall.exe"})
                {
                    string uninstall=Path.Combine(folder,tool);
                    if(!probe.Value(false,Store,uninstall))continue;
                    if(proof.Second!=null)return Unclear();
                    proof.Second=uninstall;
                }
            }
            if(proof.Program==null || proof.Second==null)return null;
            if(inventory.ProductConflict(name) || Registrations(probe,vendor,name,false))return Conflict();
            foreach(string root in roots)
            foreach(string folder in new[]{Path.Combine(root,vendor,name),Path.Combine(root,name)})
            {
                var state=probe.DirectoryState(folder);
                if(state==LeftoverScanner.State.Unknown)return Unclear();
                if(state!=LeftoverScanner.State.Missing)return Conflict();
            }
            return Finish(proof,now,"Windows 留有同一目录下的主程序和卸载程序路径，厂商和软件名均与本项匹配。未发现程序目录、安装登记或相关进程。");
        }
        internal static Result Inspect(Finding item,KeyUsageInventory inventory,HistoryProbe probe,DateTime now)
        {
            if(probe==null || !inventory.Complete || !item.Selectable || item.Category!=Category.EmptyKey ||
                !item.ModifiedLocal.HasValue || !EmptyKeyScanner.IsApplicationPath(item.Path) ||
                !item.Path.StartsWith(@"HKCU\SOFTWARE\",StringComparison.Ordinal))return null;
            try
            {
                var proof=new PastInstall{Key=item.Path,Written=item.ModifiedLocal.Value.ToFileTime()};
                if(proof.Written<=0 || proof.Written>now.ToFileTimeUtc())return Unclear();
                if(String.Equals(item.Path,ChromeKey,StringComparison.OrdinalIgnoreCase))return Chrome(proof,inventory,probe,now);
                return Desktop(proof,inventory,probe,now);
            }
            catch(OperationCanceledException){throw;}
            catch(Exception){return Unclear();}
        }
    }
}
