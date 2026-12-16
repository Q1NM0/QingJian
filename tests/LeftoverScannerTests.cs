using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Branch = QingJian.LeftoverScanner.Branch;
using State = QingJian.LeftoverScanner.State;

namespace QingJian
{
    // All simulated records are held in memory. The live cross-check never writes keys.
    internal static class LeftoverScannerTests
    {
        static int checks;
        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            checks++;
        }

        static readonly Branch User = new Branch(false, false, false);
        static readonly Branch Machine32 = new Branch(true, true, false);
        static readonly Branch Paths = new Branch(true, false, true);
        const string Exe = @"C:\Example Apps\测试\unins000.exe";
        const string Parent = @"C:\Example Apps\测试";
        static readonly Dictionary<string, object> Values = new Dictionary<string, object>();
        static readonly Dictionary<string, State> Disk = new Dictionary<string, State>(StringComparer.OrdinalIgnoreCase);

        static Finding Get(Branch branch, bool children = false, bool dated = true)
        {
            return LeftoverScanner.Evaluate(branch, branch.AppPaths ? "unins000.exe" : "Example",
                dated ? (DateTime?)DateTime.Now : null, children,
                delegate(string field) { object value; Values.TryGetValue(field, out value); return value; },
                delegate(string path, bool directory) {
                    State state;
                    return Disk.TryGetValue(path, out state) ? state : State.Missing;
                });
        }

        static void TestCommands()
        {
            Check(LeftoverScanner.Parse("\"" + Exe + "\" /S", User, true, false) == Exe, "quoted");
            Check(LeftoverScanner.Parse(Exe + " --silent", User, true, false) == Exe, "spaces");
            Check(LeftoverScanner.Parse(Exe + " --silent", Paths, false, false) == null, "app args");
            Check(LeftoverScanner.Parse(Parent + "\\", User, false, true) == Parent, "install location");
            Check(LeftoverScanner.Parse(@"%LOCALAPPDATA%\App\a.exe", Machine32, true, false) == null, "machine scope");
            foreach (string command in new[] {
                null, "", "msiexec.exe /X {123}", @"C:\A\MsiexeC.EXE /x",
                @"C:\App\cmd.exe /c del", @"C:\App\x.exe:stream.exe", @"C:\App\x.exe_next",
                @"\A\B.exe", @"C:relative\exe.exe", @"..\app.exe", @"\\server\share\B.exe",
                @"\\?\C:\App\B.exe", @"\\.\pipe\A.exe", @"C:\Windows\Installer\e.exe",
                @"C:\Program Files\WindowsApps\App.exe", @"C:\Temp\uninst.exe", @"C:\NUL\x.exe",
                @"C:\App\..\Other\exe.exe", @"C:\app\file*.exe", "%UNDEFINED%\\unins.exe",
                "\"C:\\App\\a.exe", "\"C:\\App\\a.exe\"junk", "C:\\app\\a.exe\n/S",
                @"C:\ProgramData\Package Cache\foo\a.exe" })
                Check(LeftoverScanner.Parse(command, User, true, false) == null, "reject malformed or unsupported command");
        }

        static void TestRecords()
        {
            Values["DisplayName"] = "测试";
            Values["UninstallString"] = Exe;
            Finding candidate = Get(Machine32);
            Check(candidate != null && !candidate.InspectOnly && !candidate.Selected && !candidate.Recommended,
                "candidate requires manual selection");
            Check(candidate.Path == @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Example" &&
                candidate.Reason.Contains(Exe) && candidate.Category == Category.Leftover, "evidence");
            Check(Get(User, true).InspectOnly && Get(User, false, false).InspectOnly, "child keys and unknown timestamp");
            foreach (string field in new[] { "SystemComponent", "WindowsInstaller", "ParentKeyName", "ReleaseType" })
            {
                Values[field] = 1;
                Check(Get(User) == null, "ignore system, installer, or patch");
                Values.Remove(field);
            }
            Disk[Exe] = State.Present;
            Check(Get(User) == null, "installed");
            Disk[Exe] = State.Unknown;
            Check(Get(User) == null, "inaccessible");
            Disk.Remove(Exe);
            Values["QuietUninstallString"] = @"C:\Other\quiet.exe";
            Disk[@"C:\Other\quiet.exe"] = State.Present;
            Check(Get(User) == null, "working quiet uninstall");
            Values.Remove("QuietUninstallString");
            Values["InstallLocation"] = @"C:\Installation";
            Disk[@"C:\Installation"] = State.Present;
            Check(Get(User).InspectOnly && Get(User).Reason.Contains(@"C:\Installation"), "retained installation folder");
            Disk.Clear();
            Disk[Parent] = State.Present;
            Check(Get(User).InspectOnly, "retained uninstaller folder");
            Disk.Clear();
            if (Environment.Is64BitOperatingSystem)
            {
                Values.Remove("InstallLocation");
                Values["UninstallString"] = "\"%ProgramFiles%\\Example\\uninst.exe\" /q";
                string alt = LeftoverScanner.Parse(@"%ProgramFiles(x86)%\Example\uninst.exe", User, true, false);
                if (alt != null && Get(User) != null)
                {
                    Disk[alt] = State.Present;
                    Check(Get(User) == null, "existing alternate Program Files layout");
                    Disk[alt] = State.Unknown;
                    Check(Get(User) == null, "inaccessible alternate Program Files layout");
                    Disk.Clear();
                    Check(Get(User) != null && Get(Machine32) != null, "both Program Files layouts absent");
                }
            }
            Values.Clear();
            Values[""] = Exe;
            Check(Get(Paths) != null && !Get(Paths).InspectOnly, "missing App Paths target");
            Values["DropTarget"] = "{123}";
            Check(Get(Paths) == null, "alternative handler");
            Values.Remove("DropTarget");
            Values[""] = @"C:\Example Apps\other.exe";
            Check(Get(Paths).InspectOnly, "alias");
            Check(!LeftoverScanner.CanRemove(null) && !LeftoverScanner.CanRemove(Get(Paths)), "no removal for inspection only");
            foreach (string path in new[] { "HKLM", Machine32.Prefix + @"Nested\Subkey", Machine32.Prefix + "..",
                Machine32.Prefix + "invalid]", Machine32.Prefix + "bad\0key", @"HKCU\SOFTWARE\Unknown\Example" })
                Check(!LeftoverScanner.CanRemove(new Finding(Category.Leftover, "Example", path, "", null, DateTime.Now)),
                    "reject paths outside the allowed branches");
        }

        static void TestRelatedPrograms()
        {
            Values.Clear();
            Disk.Clear();
            Values["DisplayName"] = "测试";
            Values["UninstallString"] = Exe;
            const string app = @"C:\Other, Location\应用程序.exe";
            const string modify = @"D:\Example App\repair.exe";
            Disk[app] = State.Present;
            foreach (string icon in new[] { app, app + ",0", "\"" + app + "\", -101", "\"" + app + ",1\"" })
            {
                Values["DisplayIcon"] = icon;
                Finding item = Get(User);
                Check(item.InspectOnly && item.Reason.Contains(app) && !LeftoverScanner.CanRemove(item),
                    "existing icon executable prevents removing the registration");
            }
            Disk[app] = State.Unknown;
            Check(Get(User).InspectOnly && Get(User).Reason.Contains("无法核实"), "inaccessible icon executable");
            Disk[modify] = State.Present;
            Values["ModifyPath"] = "\"" + modify + "\" /repair";
            Check(Get(User).InspectOnly && Get(User).Reason.Contains(modify), "repair tool outweighs uncertain icon");
            Disk.Clear();
            Check(!Get(User).InspectOnly, "missing icon and repair tool");
            Values.Remove("DisplayIcon");
            Disk[modify] = State.Present;
            Values["ModifyPath"] = modify + " --repair";
            Check(Get(Machine32).InspectOnly && Get(Machine32).Reason.Contains(modify), "retained repair tool");
            Disk[modify] = State.Unknown;
            Check(Get(User).InspectOnly && Get(User).Reason.Contains("无法核实"), "unreadable repair tool");
            Disk.Clear();
            Values["ModifyPath"] = @"\\server\share\repair.exe";
            Check(Get(User).InspectOnly && !Get(User).Reason.Contains("server"), "unresolved command protected");
            Values.Remove("ModifyPath");
            if (Environment.Is64BitOperatingSystem)
            {
                string alt = LeftoverScanner.Parse(@"%ProgramFiles(x86)%\Example\app.exe", User, false, false);
                if (alt != null)
                {
                    Disk[alt] = State.Present;
                    Values["DisplayIcon"] = "\"%ProgramFiles%\\Example\\app.exe\",0";
                    Check(Get(User).InspectOnly && Get(User).Reason.Contains(alt), "other icon architecture");
                    Values.Remove("DisplayIcon");
                    Values["ModifyPath"] = "\"%ProgramFiles%\\Example\\app.exe\" /repair";
                    Check(Get(User).InspectOnly && Get(User).Reason.Contains(alt), "other repair tool architecture");
                }
            }
            Values.Clear();
            Disk.Clear();
        }

        static void TestLive()
        {
            string self = typeof(LeftoverScannerTests).Assembly.Location;
            if (LeftoverScanner.Probe(self, false, null) == State.Present)
            {
                string missing = Path.Combine(Path.GetDirectoryName(self), Guid.NewGuid().ToString("N"), "missing.exe");
                Check(LeftoverScanner.Probe(missing, false, null) == State.Missing, "confirmed absent");
                Check(LeftoverScanner.Probe(self, true, null) == State.Unknown, "wrong type");
            }
            ScanContext cancelled = new ScanContext(new Options(), new CancellationToken(true));
            try { LeftoverScanner.Scan(cancelled); throw new Exception("ignored cancellation"); }
            catch (OperationCanceledException) { Check(cancelled.Visited == 0, "cancellation"); }
            ScanContext context = new ScanContext(new Options(), CancellationToken.None);
            LeftoverScanner.Scan(context);
            Check(context.Visited >= 4, "all hives");
            foreach (Finding result in context.Results)
            {
                Check(result.Category == Category.Leftover && !result.Selected && !result.Recommended, "classification");
                if (result.InspectOnly) Check(!LeftoverScanner.CanRemove(result), "protected result");
                else if (LeftoverScanner.CanRemove(result))
                {
                    Check(!LeftoverScanner.CanRemove(new Finding(Category.Leftover, result.Title, result.Path,
                        result.Reason, null, result.ModifiedLocal.Value.AddTicks(1))), "stale timestamp");
                    Check(!LeftoverScanner.CanRemove(new Finding(Category.Leftover, result.Title, result.Path,
                        "", null, result.ModifiedLocal)), "stale evidence");
                }
            }
            Console.WriteLine("Leftovers: checks={0}, visited={1}, findings={2}, skipped={3}",
                checks, context.Visited, context.Results.Count, context.Skipped);
        }

        public static void Main()
        {
            TestCommands();
            TestRecords();
            TestRelatedPrograms();
            TestLive();
        }
    }
}
