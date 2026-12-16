using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace QingJian
{
    // Read only. Strings from these keys are data, never commands to launch.
    internal static class LeftoverScanner
    {
        const StringComparison IgnoreCase = StringComparison.OrdinalIgnoreCase;

        internal sealed class Branch
        {
            internal readonly bool Machine, AppPaths, Wow;
            internal readonly string Key, Prefix;

            internal Branch(bool machine, bool wow, bool appPaths)
            {
                Machine = machine;
                Wow = wow;
                AppPaths = appPaths;
                Key = @"SOFTWARE\" + (wow ? @"WOW6432Node\" : "") +
                    @"Microsoft\Windows\CurrentVersion\" + (appPaths ? "App Paths" : "Uninstall");
                Prefix = (machine ? @"HKLM\" : @"HKCU\") + Key + @"\";
            }

            internal RegistryKey OpenFolder()
            {
                RegistryKey current = RegistryKey.OpenBaseKey(
                    Machine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, NativeView);
                try
                {
                    foreach (string part in Key.Split('\\'))
                    {
                        RegistryKey next = OpenChild(current, part);
                        current.Dispose();
                        current = next;
                        if (current == null) break;
                    }
                    return current;
                }
                catch
                {
                    if (current != null) current.Dispose();
                    throw;
                }
            }
        }

        static readonly RegistryView NativeView = Environment.Is64BitOperatingSystem
            ? RegistryView.Registry64 : RegistryView.Registry32;

        [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int RegOpenKeyExW(SafeRegistryHandle parent, string name, int options,
            int access, out SafeRegistryHandle key);

        // Open one component at a time, without following registry symbolic links.
        static RegistryKey OpenChild(RegistryKey parent, string name)
        {
            const int OpenLink = 0x8, Query = 0x1, Enumerate = 0x8;
            SafeRegistryHandle key;
            int status = RegOpenKeyExW(parent.Handle, name, OpenLink, Query | Enumerate |
                (Environment.Is64BitOperatingSystem ? 0x100 : 0), out key);
            if (status == 0) return RegistryKey.FromHandle(key, NativeView);
            if (key != null) key.Dispose();
            if (status == 2 || status == 3) return null;
            throw new IOException("无法读取注册表项");
        }

        static IEnumerable<Branch> Branches()
        {
            foreach (bool machine in new[] { false, true })
            {
                yield return new Branch(machine, false, false);
                if (Environment.Is64BitOperatingSystem) yield return new Branch(machine, true, false);
                // App Paths is shared across the two registry views on supported Windows.
                yield return new Branch(machine, false, true);
            }
        }

        static bool ReadFailure(Exception e)
        {
            return e is UnauthorizedAccessException || e is SecurityException || e is IOException ||
                e is ArgumentException || e is NotSupportedException || e is ObjectDisposedException;
        }

        public static void Scan(ScanContext context)
        {
            foreach (Branch branch in Branches())
            {
                context.Stage(branch.AppPaths ? "检查程序路径注册信息" : "检查软件卸载记录");
                string parent = branch.Prefix.TrimEnd('\\');
                context.Visit(parent);
                try
                {
                    using (RegistryKey folder = branch.OpenFolder())
                    {
                        if (folder == null) continue;
                        foreach (string name in folder.GetSubKeyNames())
                        {
                            string path = branch.Prefix + name;
                            context.Visit(path);
                            try
                            {
                                Finding result = Inspect(folder, branch, name, context);
                                if (result != null) context.Add(result);
                            }
                            catch (Exception e)
                            {
                                if (!ReadFailure(e)) throw;
                                context.Skip(path, "不能读取此项或核实程序路径");
                            }
                        }
                    }
                }
                catch (Exception e)
                {
                    if (!ReadFailure(e)) throw;
                    context.Skip(parent, "不能读取程序注册信息");
                }
            }
        }

        // Reopen only direct children of known registry locations. Recompute evidence
        // from current values and disk state rather than trusting a saved explanation.
        internal static bool CanRemove(Finding item)
        {
            if (item == null || item.Category != Category.Leftover || item.InspectOnly ||
                !item.ModifiedLocal.HasValue || String.IsNullOrEmpty(item.Path)) return false;
            foreach (Branch branch in Branches())
            {
                if (!item.Path.StartsWith(branch.Prefix, StringComparison.Ordinal)) continue;
                string name = item.Path.Substring(branch.Prefix.Length);
                if (!SafeName(name)) return false;
                try
                {
                    using (RegistryKey folder = branch.OpenFolder())
                    {
                        if (folder == null) return false;
                        Finding now = Inspect(folder, branch, name, null);
                        return now != null && !now.InspectOnly && now.Path == item.Path &&
                            now.Title == item.Title && now.Reason == item.Reason &&
                            now.ModifiedLocal == item.ModifiedLocal;
                    }
                }
                catch (Exception e)
                {
                    if (!ReadFailure(e)) throw;
                    return false;
                }
            }
            return false;
        }

        static bool SafeName(string name)
        {
            if (String.IsNullOrWhiteSpace(name) || name.Length > 255 || name.Length != name.Trim().Length ||
                name == "." || name == ".." || name.IndexOfAny(new[] { '\\', '/', '[', ']' }) >= 0) return false;
            foreach (char c in name)
                if (Char.IsControl(c) || (c >= '\u2028' && c <= '\u202e') ||
                    (c >= '\u2066' && c <= '\u2069')) return false;
            return true;
        }

        [DllImport("advapi32.dll", ExactSpelling = true)]
        static extern int RegQueryInfoKeyW(SafeRegistryHandle key, IntPtr cls, IntPtr clsLength,
            IntPtr reserved, IntPtr subKeys, IntPtr maxSubKey, IntPtr maxClass, IntPtr values,
            IntPtr maxName, IntPtr maxData, IntPtr security, out long fileTime);

        static DateTime? LastWrite(RegistryKey key)
        {
            long stamp;
            IntPtr z = IntPtr.Zero;
            int status = RegQueryInfoKeyW(key.Handle, z, z, z, z, z, z, z, z, z, z, out stamp);
            if (status != 0 || stamp <= 0) return null;
            return DateTime.FromFileTime(stamp);
        }

        static Finding Inspect(RegistryKey folder, Branch branch, string name, ScanContext context)
        {
            using (RegistryKey key = OpenChild(folder, name))
            {
                if (key == null) return null;
                DateTime? before = LastWrite(key);
                Finding item = Evaluate(branch, name, before, key.SubKeyCount != 0,
                    delegate(string field) {
                        return key.GetValue(field, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    },
                    delegate(string path, bool directory) { return Probe(path, directory, context); });
                if (item == null || before != LastWrite(key)) return null;
                if (branch.AppPaths)
                    foreach (string field in key.GetValueNames())
                        if (field != "" && !field.Equals("Path", IgnoreCase)) item.InspectOnly = true;
                return item;
            }
        }

        static bool Set(object value)
        {
            return value != null && value.ToString().Trim() != "0";
        }

        internal enum State { Unknown, Present, Missing }

        internal static Finding Evaluate(Branch branch, string name, DateTime? written, bool hasChildren,
            Func<string, object> read, Func<string, bool, State> probe)
        {
            string title, exe;
            bool inspectOnly = hasChildren || !written.HasValue || !SafeName(name);
            string directory = null;
            if (branch.AppPaths)
            {
                if (!name.EndsWith(".exe", IgnoreCase) || Set(read("UseUrl")) ||
                    read("DropTarget") != null || read("DelegateExecute") != null) return null;
                title = name;
                exe = Resolve(read("") as string, branch, false, false, probe);
                if (exe != null && !name.Equals(Path.GetFileName(exe), IgnoreCase)) inspectOnly = true;
            }
            else
            {
                title = (read("DisplayName") as string ?? "").Trim();
                if (title.Length == 0 || Set(read("SystemComponent")) || Set(read("WindowsInstaller")) ||
                    read("ParentKeyName") != null || read("ReleaseType") != null ||
                    (name.StartsWith("KB", IgnoreCase) && name.Length > 2 && Char.IsDigit(name[2]))) return null;
                object primary = read("UninstallString"), alternate = read("QuietUninstallString");
                if ((primary != null && !(primary is string)) || (alternate != null && !(alternate is string))) return null;
                string command = primary as string;
                string quiet = alternate as string;
                exe = Resolve(String.IsNullOrWhiteSpace(command) ? quiet : command, branch, true, false, probe);
                if (exe == null) return null;
                if (!String.IsNullOrWhiteSpace(quiet))
                {
                    string second = Resolve(quiet, branch, true, false, probe);
                    if (second == null || (!exe.Equals(second, IgnoreCase) &&
                        probe(second, false) != State.Missing)) return null;
                }
                object registeredFolder = read("InstallLocation");
                string location = registeredFolder as string;
                if (registeredFolder != null && location == null) inspectOnly = true;
                if (!String.IsNullOrWhiteSpace(location))
                {
                    directory = Resolve(location, branch, false, true, probe);
                    if (directory == null) inspectOnly = true;
                }
            }
            if (exe == null || probe(exe, false) != State.Missing) return null;

            string reason = (branch.AppPaths ? "程序路径指向已缺失的文件 " : "找不到卸载程序 ") + exe;
            string parent = Path.GetDirectoryName(exe);
            if (directory == null) directory = parent;
            State folder = probe(directory, true);
            if (folder == State.Missing && !directory.Equals(parent, IgnoreCase))
            {
                directory = parent;
                folder = probe(parent, true);
            }
            if (folder != State.Missing) inspectOnly = true;
            if (folder == State.Present)
                reason += "。目录仍在，请核对软件是否仍在使用（" + directory + "）";
            else if (folder == State.Unknown)
                reason += "。无法核实程序目录";
            if (!branch.AppPaths)
            {
                string evidence = RelatedProgram(branch, read, probe);
                if (evidence != null)
                {
                    inspectOnly = true;
                    reason += "。" + evidence;
                }
            }
            if (hasChildren) reason += "。注册表项含有子项";

            return new Finding(Category.Leftover, title, branch.Prefix + name, reason, null, written)
                { InspectOnly = inspectOnly };
        }

        // A broken uninstaller can coexist with a usable program or repair tool.
        // Only inspect paths here. Do not load icons, assemblies or shell handlers.
        static string RelatedProgram(Branch branch, Func<string, object> read, Func<string, bool, State> probe)
        {
            string uncertain = null;
            foreach (string field in new[] { "DisplayIcon", "ModifyPath" })
            {
                string raw = read(field) as string;
                if (String.IsNullOrWhiteSpace(raw)) continue;
                bool command = field == "ModifyPath";
                if (!command)
                {
                    // Keep commas in folder names. Only strip a trailing numeric resource index.
                    raw = raw.Trim();
                    if (raw.Length >= 2 && raw[0] == '"' && raw[raw.Length - 1] == '"')
                        raw = raw.Substring(1, raw.Length - 2);
                    int comma = raw.LastIndexOf(','), resource;
                    if (comma > 0 && Int32.TryParse(raw.Substring(comma + 1),
                        System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture,
                        out resource)) raw = raw.Substring(0, comma).TrimEnd();
                }
                string source = command ? "软件维护程序" : "图标关联的程序";
                foreach (string value in new[] { raw, AlternateProgramFiles(raw, branch) })
                {
                    if (value == null) continue;
                    string path = Parse(value, branch, command, false);
                    if (path == null)
                    {
                        if (command || value.IndexOf(".exe", IgnoreCase) >= 0) uncertain = "无法核实" + source;
                        continue;
                    }
                    State state = probe(path, false);
                    if (state == State.Present) return source + "仍在（" + path + "）";
                    if (state == State.Unknown) uncertain = "无法核实" + source + "（" + path + "）";
                }
            }
            return uncertain;
        }

        static string AlternateProgramFiles(string raw, Branch branch)
        {
            const string variable = "%ProgramFiles%";
            if (String.IsNullOrEmpty(raw) || !Environment.Is64BitOperatingSystem) return null;
            string value = raw.TrimStart();
            int offset = value.StartsWith("\"", StringComparison.Ordinal) ? 1 : 0;
            if (value.IndexOf(variable, IgnoreCase) != offset) return null;
            return value.Remove(offset, variable.Length)
                .Insert(offset, branch.Wow ? "%ProgramW6432%" : "%ProgramFiles(x86)%");
        }

        // A 32-bit caller may expand %ProgramFiles% differently. Both targets
        // must be confirmed missing before reporting a stale reference.
        static string Resolve(string raw, Branch branch, bool command, bool directory, Func<string, bool, State> probe)
        {
            string other = AlternateProgramFiles(raw, branch);
            if (other != null)
            {
                string alternate = Parse(other, branch, command, directory);
                if (alternate == null || probe(alternate, directory) != State.Missing) return null;
            }
            return Parse(raw, branch, command, directory);
        }

        // Expand only supported path prefixes. Never expand arbitrary environment
        // strings or try to interpret a command line with a shell.
        static string Expand(string value, Branch branch)
        {
            if (!value.StartsWith("%", StringComparison.Ordinal)) return value;
            int end = value.IndexOf('%', 1);
            if (end <= 1 || end + 1 >= value.Length || value[end + 1] != '\\') return null;
            string root;
            switch (value.Substring(1, end - 1).ToUpperInvariant())
            {
                case "PROGRAMFILES":
                    root = !Environment.Is64BitOperatingSystem
                        ? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
                        : branch.Wow ? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
                        : Environment.GetEnvironmentVariable("ProgramW6432");
                    break;
                case "PROGRAMW6432": root = Environment.GetEnvironmentVariable("ProgramW6432"); break;
                case "PROGRAMFILES(X86)": root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86); break;
                case "PROGRAMDATA": root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData); break;
                case "SYSTEMDRIVE": root = Environment.GetEnvironmentVariable("SystemDrive"); break;
                case "APPDATA": root = branch.Machine ? null : Environment.GetEnvironmentVariable("APPDATA"); break;
                case "LOCALAPPDATA": root = branch.Machine ? null : Environment.GetEnvironmentVariable("LOCALAPPDATA"); break;
                case "USERPROFILE": root = branch.Machine ? null : Environment.GetEnvironmentVariable("USERPROFILE"); break;
                default: return null;
            }
            return String.IsNullOrWhiteSpace(root) ? null : root + value.Substring(end + 1);
        }

        static readonly HashSet<string> Helpers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "msiexec.exe", "rundll32.exe", "regsvr32.exe", "cmd.exe", "powershell.exe",
            "pwsh.exe", "wscript.exe", "cscript.exe", "mshta.exe", "dism.exe", "wusa.exe"
        };

        internal static string Parse(string raw, Branch branch, bool command, bool directory)
        {
            if (String.IsNullOrWhiteSpace(raw) || raw.Length > 32767 || raw.IndexOfAny(new[] { '\0', '\r', '\n' }) >= 0)
                return null;
            string path = raw.Trim();
            if (path[0] == '"')
            {
                int end = path.IndexOf('"', 1);
                if (end < 2 || (end + 1 < path.Length && (!command || !Separator(path[end + 1])))) return null;
                path = path.Substring(1, end - 1);
            }
            else if (command)
            {
                int end = path.IndexOf(".exe", IgnoreCase);
                if (end < 0) return null;
                end += 4;
                if (end < path.Length)
                {
                    if (!Separator(path[end])) return null;
                    string args = path.Substring(end).TrimStart();
                    if (!args.StartsWith("-", StringComparison.Ordinal) && !args.StartsWith("/", StringComparison.Ordinal)) return null;
                }
                path = path.Substring(0, end);
            }

            path = Expand(path.Replace('/', '\\'), branch);
            if (path == null) return null;
            if (directory) path = path.TrimEnd('\\');
            if (path.Length < 4 || path.Length > 248 || path[1] != ':' || path[2] != '\\' ||
                !((path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z')) ||
                path.IndexOf('%') >= 0) return null;
            string[] parts = path.Substring(3).Split('\\');
            foreach (string part in parts)
            {
                if (part.Length == 0 || part.Trim() != part || part.EndsWith(".", StringComparison.Ordinal) || Device(part) ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    part.Equals("Windows", IgnoreCase) || part.Equals("WindowsApps", IgnoreCase) ||
                    part.Equals("Package Cache", IgnoreCase) || part.Equals("Temp", IgnoreCase) ||
                    part.Equals("Packages", IgnoreCase) || part.Equals("$Recycle.Bin", IgnoreCase)) return null;
            }
            if (!directory && (parts.Length < 2 || !path.EndsWith(".exe", IgnoreCase) ||
                Helpers.Contains(parts[parts.Length - 1]))) return null;
            return path;
        }

        static bool Separator(char c)
        {
            return c == ' ' || c == '\t';
        }

        static bool Device(string name)
        {
            string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
            return stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL" ||
                (stem.Length == 4 && (stem.StartsWith("LPT", StringComparison.Ordinal) ||
                 stem.StartsWith("COM", StringComparison.Ordinal)) && "0123456789¹²³".IndexOf(stem[3]) >= 0);
        }

        // File.Exists conflates missing files with access errors. Walk from a fixed
        // local volume and stop at reparse points, offline data or unreadable parents.
        internal static State Probe(string path, bool directory, ScanContext context)
        {
            try
            {
                if (context != null) context.Visit(path);
                string current = path.Substring(0, 3);
                if (new DriveInfo(current).DriveType != DriveType.Fixed) return State.Unknown;
                FileAttributes attrs = File.GetAttributes(current);
                const FileAttributes exclude = FileAttributes.ReparsePoint | FileAttributes.Offline |
                    FileAttributes.Device | (FileAttributes)0x40000 | (FileAttributes)0x400000;
                if ((attrs & exclude) != 0) return State.Unknown;
                foreach (string part in path.Substring(3).Split('\\'))
                {
                    if (part == "" || (attrs & FileAttributes.Directory) == 0) return State.Unknown;
                    current = Path.Combine(current, part);
                    try { attrs = File.GetAttributes(current); }
                    catch (FileNotFoundException) { return State.Missing; }
                    if ((attrs & exclude) != 0) return State.Unknown;
                }
                return ((attrs & FileAttributes.Directory) != 0) == directory ? State.Present : State.Unknown;
            }
            catch (Exception e)
            {
                if (!ReadFailure(e)) throw;
                if (context != null) context.Skip(path, "无法读取程序路径");
                return State.Unknown;
            }
        }
    }
}
