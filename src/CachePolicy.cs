using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace QingJian
{
    // Only fixed Electron code cache templates are selectable. No paths, scripts,
    // globs, exclusions, age thresholds or eligibility flags come from the network.
    internal sealed class CachePolicy
    {
        internal const string FileName="cache-rules-34.txt";
        static readonly Dictionary<string,string> Slots=new Dictionary<string,string>{
            {"Zettlr","Zettlr"},{"Todoist","Todoist"},{"Logseq","Logseq"},{"Typora","Typora"},
            {"Joplin","Joplin"},{"MarkText","marktext"},{"Insomnia","Insomnia"},{"Mattermost","Mattermost"},
            {"RocketChat","Rocket.Chat"},{"StandardNotes","Standard Notes"},{"SignalBeta","Signal Beta"}
        };
        internal readonly int Revision;
        internal readonly string[] Products;
        internal readonly string Text;
        internal string Folder(string id){return Slots[id];}
        static readonly CachePolicy Builtin=new CachePolicy(1,new[]{"Zettlr"},"");
        CachePolicy(int n,string[] products,string text){Revision=n;Products=products;Text=text;}
        static CachePolicy verified;
        internal static CachePolicy Parse(string text)
        {
            if(String.IsNullOrEmpty(text) || text.Length>1800)throw new IOException("规则包不完整。");
            var p=text.Split('|');int n;
            if(p.Length!=3 || !Regex.IsMatch(p[0],@"\A[1-9][0-9]{0,8}\z") ||
                !Int32.TryParse(p[0],out n) || n<2 || !Regex.IsMatch(p[2],@"\A[A-Za-z0-9+/]{512}\z"))
                throw new IOException("规则格式无效。");
            string[] ids=p[1].Split(',');
            if(ids.Length>32 || ids.Any(x=>!Slots.ContainsKey(x)) || ids.Distinct().Count()!=ids.Length)
                throw new IOException("规则需要其他版本的轻检，未应用。");
            var message=Encoding.ASCII.GetBytes("QingJian/Windows/cache-rules/v1\n"+p[0]+"|"+p[1]);
            using(var rsa=new RSACryptoServiceProvider(new CspParameters(24){Flags=CspProviderFlags.CreateEphemeralKey|CspProviderFlags.NoPrompt}))
            {
                rsa.PersistKeyInCsp=false;
                rsa.ImportCspBlob(Convert.FromBase64String(FeedSignature.PublicKey));
                if(!rsa.PublicOnly || rsa.KeySize!=3072 || !rsa.VerifyData(message,"SHA256",Convert.FromBase64String(p[2])))
                    throw new IOException("规则签名未通过，已保留原规则。");
            }
            return new CachePolicy(n,ids,text);
        }
        internal static CachePolicy FromHtml(string html)
        {
            const string marker="<meta name=\"qingjian-rules\" content=\"";
            int start=html.IndexOf(marker,StringComparison.Ordinal);
            if(start<0 || start!=html.LastIndexOf(marker,StringComparison.Ordinal))throw new IOException("没有找到唯一的规则包。");
            start+=marker.Length;
            int end=html.IndexOf("\">",start,StringComparison.Ordinal);
            if(end<start || end-start>1800)throw new IOException("规则长度异常。");
            return Parse(html.Substring(start,end-start));
        }
        internal static async Task<CachePolicy> Check(CancellationToken token)
        {
            return FromHtml(await Fetch(token).ConfigureAwait(false));
        }
        internal static async Task<string> Fetch(CancellationToken token)
        {
            using(var client=ReleaseFeed.Client(131072))
            {
                client.Timeout=TimeSpan.FromSeconds(18);
                using(var result=await client.GetAsync(new Uri(ReleaseFeed.Site+"/"),token).ConfigureAwait(false))
                {
                    result.EnsureSuccessStatusCode();
                    token.ThrowIfCancellationRequested();
                    return await result.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
            }
        }
        internal static CachePolicy Current()
        {
            try{
                var info=new FileInfo(Path.Combine(SafeStore.Data,FileName));
                if(!info.Exists || info.Length>1800 || (info.Attributes&FileAttributes.ReparsePoint)!=0)return Builtin;
                string text=SafeStore.Read(FileName);
                var old=verified;
                if(old!=null && old.Text==text)return old;
                return verified=Parse(text);
            }catch{return Builtin;}
        }
        internal void Install()
        {
            lock(SafeStore.gate)
            {
                if(Revision<=Current().Revision)throw new IOException("当前规则已是相同或更高版本。");
                SafeStore.Write(FileName,Text);
                if(Current().Text!=Text)throw new IOException("未能复核保存的规则。");
            }
        }
        internal static bool Installed(string product,IEnumerable<string> names)
        {
            return names.Any(name=>name!=null && (name.Equals(product,StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith(product+" ",StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(name.Substring(product.Length+1),@"\A[vV]?[0-9]")));
        }
    }
    internal sealed partial class Desktop
    {
        void RulesUpdatePage()
        {
            var ui=new Sheet(this,"清理规则更新",584);
            var local=CachePolicy.Current();
            var version=ui.Note("应用缓存规则    第 "+local.Revision+" 版",true);
            var products=ui.Note("已启用扩展匹配    "+String.Join("、",local.Products));
            ui.Note("从原更新站单独获取规则，仅对本机匹配到的软件检查预设的代码和图形缓存。不会上传软件列表、执行脚本或自动勾选。");
            var status=ui.Note("检查时验证发布签名，应用后下次扫描生效。");
            var token=new CancellationTokenSource();
            CachePolicy next=null;
            ui.Cancel();
            System.Windows.Controls.Button apply=null;
            apply=ui.Button("应用规则","Main",delegate{
                try{
                    next.Install();
                    version.Text="应用缓存规则    第 "+next.Revision+" 版";
                    products.Text="已启用扩展匹配    "+String.Join("、",next.Products);
                    status.Text="已保存规则，下次扫描生效。";
                    apply.Visibility=System.Windows.Visibility.Collapsed;
                }
                catch(Exception ex){status.Text=ex.Message;}
            });
            apply.Visibility=System.Windows.Visibility.Collapsed;
            System.Windows.Controls.Button check=null;
            check=ui.Button("检查规则更新","Btn",async delegate{
                check.IsEnabled=false;status.Text="正在核对签名…";
                try{
                    next=await CachePolicy.Check(token.Token);
                    if(next.Revision<=local.Revision)status.Text="当前没有更高版本。";
                    else{
                        status.Text="签名已验证    第 "+next.Revision+" 版\n"+String.Join("、",next.Products);
                        check.Visibility=System.Windows.Visibility.Collapsed;
                        apply.Visibility=System.Windows.Visibility.Visible;
                    }
                }catch(Exception ex){status.Text="未应用更新。"+ex.GetBaseException().Message;}
                finally{check.IsEnabled=true;}
            });
            ui.Dialog.Closed+=delegate{token.Cancel();};ui.Show();
        }
    }
}
