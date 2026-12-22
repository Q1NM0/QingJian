using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text.RegularExpressions;

namespace QingJian
{
    // Each rule has a fixed depth and enumerates only its explicitly named leaf folders.
    internal static class AppCacheScanner
    {
        const StringComparison IgnoreCase = StringComparison.OrdinalIgnoreCase;
        const RegexOptions MatchOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        const FileAttributes Avoid = FileAttributes.ReparsePoint | FileAttributes.Offline |
            FileAttributes.Encrypted | FileAttributes.Device | (FileAttributes)0x40000 | (FileAttributes)0x400000;
        const FileAttributes AvoidFiles = Avoid | FileAttributes.Hidden | FileAttributes.System |
            FileAttributes.ReadOnly | FileAttributes.Directory;

        enum Kind { Chromium, Mozilla, PipVersion, PipOrphan, NpmTemp, NuGet, VisualStudio }
        sealed class Rule
        {
            public readonly bool Roaming;
            public readonly string[] Parts;
            public readonly Kind Type;
            public readonly string Label;
            public Rule(bool roaming, string path, string label, Kind type)
            {
                Roaming = roaming;
                Parts = path.Split('\\');
                Label = label;
                Type = type;
            }
        }
        static readonly Dictionary<string, Regex> Tokens = new Dictionary<string, Regex> {
            { "{profile}", new Regex(@"\A(?:Default|Profile [0-9]{1,6})\z", MatchOptions) },
            { "{mozilla}", new Regex(@"\A[a-z0-9]{8}\.[\p{L}\p{N}_ .-]{1,128}\z", MatchOptions) },
            { "{hex}", new Regex(@"\A[0-9a-f]\z", MatchOptions) },
            { "{feed}", new Regex(@"\A[0-9a-f]{40}(?:\$[a-z0-9$_.-]{1,160})?\z", MatchOptions) },
            { "{instance}", new Regex(@"\A(?:15|16|17|18)\.0_[0-9a-f]{8}\z", MatchOptions) }
        };
        static readonly Regex Chromium = new Regex(@"\A(?:f_[0-9a-f]{6,16}|[0-9a-f]{16}_[012s])\z", MatchOptions);
        static readonly Regex Mozilla = new Regex(@"\A[0-9a-f]{40}\z", MatchOptions);
        static readonly Regex Pip = new Regex(@"\A[0-9a-f]{56}\z", MatchOptions);
        static readonly Regex Npm = new Regex(@"\A[0-9a-f]{8}(?:\.tmp)?\z", MatchOptions);
        static readonly Regex NuGet = new Regex(@"\Alist_[a-z0-9][a-z0-9_.-]{0,99}\.dat\z", MatchOptions);
        static readonly List<Rule> Rules = BuildRules();

        static List<Rule> BuildRules()
        {
            var rules = new List<Rule>();
            foreach (var app in new Dictionary<string, string> {
                { "Brave", @"BraveSoftware\Brave-Browser" },
                { "Brave Beta", @"BraveSoftware\Brave-Browser-Beta" },
                { "Brave Nightly", @"BraveSoftware\Brave-Browser-Nightly" },
                { "Vivaldi", "Vivaldi" }, { "Chromium", "Chromium" },
                { "Yandex Browser", @"Yandex\YandexBrowser" },
                { "QQ 浏览器", @"Tencent\QQBrowser" }, { "360 极速浏览器", @"360Chrome\Chrome" },
                { "Chrome Beta", @"Google\Chrome Beta" }, { "Chrome Dev", @"Google\Chrome Dev" },
                { "Chrome Canary", @"Google\Chrome SxS" }, { "Edge Beta", @"Microsoft\Edge Beta" },
                { "Edge Dev", @"Microsoft\Edge Dev" }, { "Edge Canary", @"Microsoft\Edge SxS" }
            }) AddWeb(rules, false, app.Value + @"\User Data\{profile}", app.Key, true);

            foreach (var app in new Dictionary<string, string> {
                { "Opera", "Opera Stable" }, { "Opera GX", "Opera GX Stable" }
            })
            {
                foreach (bool roaming in new[] { false, true })
                {
                    string dir = @"Opera Software\" + app.Value;
                    AddWeb(rules, roaming, dir, app.Key, true);
                    AddWeb(rules, roaming, dir + @"\{profile}", app.Key, true);
                }
            }
            foreach (string product in new[] { "LibreWolf", "Waterfox" })
                rules.Add(new Rule(false, product + @"\Profiles\{mozilla}\cache2\entries",
                    product + " 网页缓存", Kind.Mozilla));

            foreach (var app in new Dictionary<string, string> {
                { "VS Code", "Code" }, { "VS Code Insiders", "Code - Insiders" },
                { "VSCodium", "VSCodium" }, { "Cursor", "Cursor" }, { "Windsurf", "Windsurf" },
                { "GitHub Desktop", "GitHub Desktop" }
            }) AddWeb(rules, true, app.Value, app.Key, true);

            // Do not include HTTP response bodies from chat, note-taking or design applications.
            foreach (var app in new Dictionary<string, string> {
                { "Discord", "discord" }, { "Discord Canary", "discordcanary" }, { "Discord PTB", "discordptb" },
                { "Slack", "Slack" }, { "Teams", @"Microsoft\Teams" }, { "微信", @"Tencent\WeChat" },
                { "微信新版", @"Tencent\Weixin" }, { "QQ", @"Tencent\QQ" }, { "Signal", "Signal" },
                { "Notion", "Notion" }, { "Obsidian", "obsidian" }, { "Figma", "Figma" },
                { "Postman", "Postman" }, { "Element", "Element" }
            }) AddWeb(rules, true, app.Value, app.Key, false);
            AddWeb(rules, false, @"Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\Default",
                "Teams 新版", false);

            rules.Add(new Rule(false, @"pip\Cache\selfcheck", "pip 版本查询缓存", Kind.PipVersion));
            rules.Add(new Rule(false, @"pip\Cache\http-v2\{hex}\{hex}\{hex}\{hex}\{hex}",
                "pip 缺少正文的 HTTP 缓存元数据", Kind.PipOrphan));
            rules.Add(new Rule(false, @"npm-cache\_cacache\tmp", "npm 临时缓存", Kind.NpmTemp));
            rules.Add(new Rule(true, @"npm-cache\_cacache\tmp", "npm 临时缓存", Kind.NpmTemp));
            rules.Add(new Rule(false, @"NuGet\v3-cache\{feed}", "NuGet 包版本查询缓存", Kind.NuGet));
            rules.Add(new Rule(false, @"Microsoft\VisualStudio\{instance}\ComponentModelCache",
                "Visual Studio 组件模型缓存", Kind.VisualStudio));
            return rules;
        }

        static void AddWeb(List<Rule> rules, bool roaming, string root, string name, bool http)
        {
            if (http) rules.Add(new Rule(roaming, root + @"\Cache\Cache_Data", name + " 网页缓存", Kind.Chromium));
            rules.Add(new Rule(roaming, root + @"\Code Cache\js", name + " JavaScript 代码缓存", Kind.Chromium));
            rules.Add(new Rule(roaming, root + @"\Code Cache\wasm", name + " WebAssembly 代码缓存", Kind.Chromium));
            rules.Add(new Rule(roaming, root + @"\GPUCache", name + " 图形缓存", Kind.Chromium));
        }

        static string Folder(Environment.SpecialFolder name)
        {
            return Environment.GetFolderPath(name, Environment.SpecialFolderOption.DoNotVerify);
        }

        public static void Scan(ScanContext context)
        {
            string local = Folder(Environment.SpecialFolder.LocalApplicationData);
            string roaming = Folder(Environment.SpecialFolder.ApplicationData);
            ScanAt(context, context.Options.OnSelectedDrive(local) ? local : null,
                context.Options.OnSelectedDrive(roaming) ? roaming : null, DateTime.UtcNow);
            if(context.Options.OnSelectedDrive(roaming))
            {
                var policy=CachePolicy.Current();
                if(policy.Products.Any(id=>Directory.Exists(Path.Combine(roaming,policy.Folder(id)))))
                    ScanMatched(context,null,roaming,DateTime.UtcNow,policy,AppSnapshot.Load(context.Token).Entries.Select(a=>a.Name).ToArray());
            }
        }

        static IEnumerable<Rule> Extra(CachePolicy policy,IEnumerable<string> installed)
        {
            var rules=new List<Rule>();
            foreach(string id in policy.Products)
                if(installed==null || CachePolicy.Installed(id,installed))
                    AddWeb(rules,true,policy.Folder(id),id,false);
            return rules;
        }
        internal static void ScanMatched(ScanContext context,string local,string roaming,DateTime now,CachePolicy policy,string[] installed)
        {
            if(context.Options.MinAgeDays<7 || context.Options.MinAgeDays>90 || installed==null)return;
            var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var rule in Extra(policy,installed)){
                context.Checkpoint();
                ScanFolder(context,rule,0,roaming,now.AddDays(-context.Options.MinAgeDays),visited);
            }
        }

        internal static void ScanAt(ScanContext context, string local, string roaming, DateTime now)
        {
            context.Token.ThrowIfCancellationRequested();
            int days = context.Options.MinAgeDays;
            if (days < 7 || days > 90) return;
            DateTime limit = now.AddDays(-days);
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Rule rule in Rules)
            {
                context.Token.ThrowIfCancellationRequested();
                ScanFolder(context, rule, 0, rule.Roaming ? roaming : local, limit, visited);
            }
        }

        static void ScanFolder(ScanContext context, Rule rule, int depth, string dir, DateTime limit,
            HashSet<string> visited)
        {
            if (String.IsNullOrEmpty(dir)) return;
            Regex wildcard = null;
            while (depth < rule.Parts.Length && !Tokens.TryGetValue(rule.Parts[depth], out wildcard))
                dir += "\\" + rule.Parts[depth++];
            try
            {
                if (SafeStore.IsProtected(dir) || !SafeDirectory(dir)) return;
                bool first = visited.Add(dir);
                if (first) context.Visit(dir);
                if (wildcard != null)
                {
                    foreach (DirectoryInfo folder in new DirectoryInfo(dir).EnumerateDirectories())
                    {
                        context.Token.ThrowIfCancellationRequested();
                        if (wildcard.IsMatch(folder.Name) && (folder.Attributes & Avoid) == 0)
                            ScanFolder(context, rule, depth + 1, folder.FullName, limit, visited);
                    }
                    return;
                }
                if (!first) return;
                context.Stage(rule.Label);
                foreach (FileInfo file in new DirectoryInfo(dir).EnumerateFiles())
                {
                    if(SafeStore.IsProtected(file.FullName)) continue;
                    context.Visit(file.FullName);
                    try
                    {
                        ScanMemo.Key key=default(ScanMemo.Key);
                        if(rule.Type!=Kind.PipOrphan && context.SkipKnown(file,rule.Label,limit,out key))continue;
                        if (!Eligible(rule, file, limit)){context.StoreMiss(key);continue;}
                        string reason = rule.Label + "，至少 " + context.Options.MinAgeDays +
                            " 天未修改。请先退出相应程序";
                        context.Add(new Finding(Category.Junk, file.Name, file.FullName, reason,
                            file.Length, file.LastWriteTime) { Recommended = false, InspectOnly = file.FullName.Length >= 260 });
                    }
                    catch (Exception ex) { if (!FileError(ex)) throw; Report(context, file.FullName, ex); }
                }
            }
            catch (Exception ex) { if (!FileError(ex)) throw; Report(context, dir, ex); }
        }

        internal static bool CanRecycle(Finding item, int minAgeDays, out bool recommended)
        {
            recommended = false;
            return Recheck(item, minAgeDays, Folder(Environment.SpecialFolder.LocalApplicationData),
                Folder(Environment.SpecialFolder.ApplicationData), DateTime.UtcNow);
        }

        internal static bool Recheck(Finding item, int days, string local, string roaming, DateTime now)
        {
            if (item == null || item.Category != Category.Junk || item.InspectOnly || item.Recommended ||
                days < 7 || days > 90 || !item.Bytes.HasValue || !item.ModifiedLocal.HasValue ||
                String.IsNullOrEmpty(item.Path) || item.Path.Length >= 260) return false;
            try
            {
                if (!LocalPath(item.Path)) return false;
                string[] localParts = Relative(item.Path, local);
                string[] roamingParts = Relative(item.Path, roaming);
                foreach (Rule rule in Rules.Concat(ExtensionsFor(item)))
                {
                    string[] segments = rule.Roaming ? roamingParts : localParts;
                    if (segments == null || segments.Length != rule.Parts.Length + 1) continue;
                    int i;
                    for (i = 0; i < rule.Parts.Length; i++)
                    {
                        Regex token;
                        if (Tokens.TryGetValue(rule.Parts[i], out token) ? !token.IsMatch(segments[i]) :
                            !rule.Parts[i].Equals(segments[i], IgnoreCase)) break;
                    }
                    if (i != rule.Parts.Length) continue;
                    if (!SafeDirectory(Path.GetDirectoryName(item.Path))) return false;
                    FileInfo file = new FileInfo(item.Path);
                    return Eligible(rule, file, now.AddDays(-days)) && file.Length == item.Bytes.Value &&
                        file.LastWriteTime == item.ModifiedLocal.Value;
                }
                return false;
            }
            catch (Exception ex)
            {
                if (!FileError(ex)) throw;
                return false;
            }
        }

        static IEnumerable<Rule> ExtensionsFor(Finding item)
        {
            foreach(var rule in Extra(CachePolicy.Current(),null))
                if(rule.Label==item.DisplayType)yield return rule;
        }

        static string[] Relative(string path, string root)
        {
            if (String.IsNullOrEmpty(root) || !path.StartsWith(root + "\\", IgnoreCase)) return null;
            return path.Substring(root.Length + 1).Split('\\');
        }

        static bool Eligible(Rule rule, FileInfo file, DateTime limit)
        {
            if ((file.Attributes & AvoidFiles) != 0 || file.LastWriteTimeUtc > limit ||
                file.CreationTimeUtc > limit || file.LastWriteTimeUtc.ToFileTimeUtc() <= 0 ||
                file.CreationTimeUtc.ToFileTimeUtc() <= 0) return false;
            string name = file.Name;
            switch (rule.Type)
            {
                case Kind.Chromium: return Chromium.IsMatch(name);
                case Kind.Mozilla: return Mozilla.IsMatch(name);
                case Kind.PipVersion: return Pip.IsMatch(name);
                case Kind.NpmTemp: return Npm.IsMatch(name);
                case Kind.NuGet: return NuGet.IsMatch(name);
                case Kind.VisualStudio: return name.Equals("Microsoft.VisualStudio.Default.cache", IgnoreCase);
                case Kind.PipOrphan:
                    if (!Pip.IsMatch(name)) return false;
                    DirectoryInfo shard = file.Directory;
                    for (int i = 4; i >= 0; i--, shard = shard.Parent)
                        if (!name.Substring(i, 1).Equals(shard.Name, IgnoreCase)) return false;
                    // Never remove response bodies or paired metadata. Access errors do not imply absence.
                    try { File.GetAttributes(file.FullName + ".body"); return false; }
                    catch (FileNotFoundException) { return true; }
                default: return false;
            }
        }

        static bool LocalPath(string path)
        {
            return !String.IsNullOrEmpty(path) && path.Length > 3 && path[1] == ':' && path[2] == '\\' &&
                ((path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z')) &&
                path.IndexOf(':', 2) < 0 && path.IndexOfAny(new[] { '*', '?', '/' }) < 0 &&
                path == Path.GetFullPath(path) && new DriveInfo(path.Substring(0, 3)).DriveType == DriveType.Fixed;
        }

        static bool SafeDirectory(string path)
        {
            if (!LocalPath(path)) return false;
            for (int i = 3; i <= path.Length; i++)
            {
                if (i < path.Length && path[i] != '\\') continue;
                if (path[i - 1] == ' ' || path[i - 1] == '.') return false;
                FileAttributes attrs = File.GetAttributes(path.Substring(0, i));
                if ((attrs & (FileAttributes.Directory | Avoid)) != FileAttributes.Directory) return false;
            }
            return true;
        }

        static bool FileError(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException ||
                ex is ArgumentException || ex is NotSupportedException;
        }

        static void Report(ScanContext context, string path, Exception ex)
        {
            if (ex is FileNotFoundException || ex is DirectoryNotFoundException) return;
            context.Skip(path, ex is PathTooLongException ? "缓存路径过长" :
                ex is UnauthorizedAccessException || ex is SecurityException ? "没有读取权限" : "无法读取缓存信息");
        }
    }
}
