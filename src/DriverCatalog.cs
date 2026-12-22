using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace QingJian
{
    // Only public catalog requests. Never send hardware, instance IDs, names,
    // local versions or a machine-specific URL. This path cannot install anything.
    internal sealed class DriverCatalog
    {
        internal string Message,Page;
        const string Lookup="https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php?func=DriverManualLookup";
        const string GameReady="&osID=135&languageCode=1033&isWHQL=1&isDC=1&is64bit=1&dch=1&theSystemIsDc=1&sort1=0&numberOfResults=1";
        const string GeForce=Lookup+"&psid=120&pfid=930"+GameReady;
        const string Notebook=Lookup+"&psid=129&pfid=1004"+GameReady;
        const string Arc="https://www.intel.cn/content/www/cn/zh/download/785597/intel-arc-iris-xe-graphics-windows.html";
        const string Radeon="https://www.amd.com/en/support/downloads/drivers.html/graphics/radeon-rx/radeon-rx-7000-series/amd-radeon-rx-7900-xtx.html";
        const string Release="https://www.amd.com/en/resources/support-articles/release-notes/RN-RAD-WIN-";
        const int Limit=1300000;
        static Regex Rx(string pattern){return new Regex(pattern,RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(350));}
        static string Field(string text,string pattern){return Rx(pattern).Match(text??"").Groups[1].Value;}
        internal static string Maker(DeviceDriver device)
        {
            string id=Field(device.InstanceId,@"^PCI\\VEN_([A-F0-9]{4})&");
            switch(id.ToUpperInvariant()){
                case "1002":case "1022":return "AMD";
                case "10DE":return "NVIDIA";
                case "8086":return "Intel";
            }
            var maker=UpgradeInfo.Sources.Take(3).FirstOrDefault(m=>m.Match(device.Vendor+" "+device.Name));
            return maker==null?"":maker.Name;
        }
        internal static string Url(DeviceDriver d)
        {
            var vendor=UpgradeInfo.Sources.FirstOrDefault(v=>v.Name==Maker(d));
            return vendor==null?null:vendor.Url;
        }
        static string Family(DeviceDriver d)
        {
            if(String.IsNullOrWhiteSpace(d.Name) || !String.Equals(d.ClassName,"Display",StringComparison.OrdinalIgnoreCase))return null;
            switch(Maker(d)){
                case "NVIDIA":
                    if(Rx(@"\bGeForce\s+(RTX|GTX)\s+\d").IsMatch(d.Name))
                        return Rx(@"\bLaptop GPU$").IsMatch(d.Name.Trim())?Notebook:GeForce;
                    break;
                case "Intel":if(ArcModel(d)!="")return Arc;break;
                case "AMD":if(RxModel(d)!="")return Radeon;break;
            }
            return null;
        }
        internal static bool PublicListing(DeviceDriver d){return Family(d)!=null;}
        static string ArcModel(DeviceDriver d)
        {return Field(d.Name,@"\bArc(?:(?:\(TM\)|™))?\s+([AB]\d{3}M?)\b");}
        static string RxModel(DeviceDriver d)
        {return Field(d.Name,@"\bRadeon(?:\(TM\)|™)?\s+RX\s*([0-9]{4})(?:\s*(?:XTX|XT|GRE))?\s*$");}
        internal static string Channel(string value)
        {
            value=value??"";
            if(Rx(@"\b(beta|preview|insider)\b|测试版|预览版").IsMatch(value))return "测试 / 预览";
            if(Rx(@"\boptional\b|可选").IsMatch(value))return "可选";
            if(Rx(@"\b(non|not)[\s-]*WHQL\b").IsMatch(value))return "渠道未标明";
            if(Rx(@"\bWHQL\b").IsMatch(value))return "正式 · WHQL";
            if(Rx(@"\b(stable|recommended)\b|正式版").IsMatch(value))return "正式 / 推荐";
            return "渠道未标明";
        }
        internal static string Compare(string current,string target)
        {
            Version a,b;
            if(!Version.TryParse(current,out a) || !Version.TryParse(target,out b) ||
                (a.Revision<0)!=(b.Revision<0) || (a.Build<0)!=(b.Build<0))
                return "本机 "+DriverPolicy.Val(current)+"    ·    候选 "+DriverPolicy.Val(target)+"    ·    无法直接比较";
            return current+"  →  "+target+"    ·    "+(a<b?"候选较新":a==b?"版本相同":"候选较早");
        }
        internal static string Advice(DeviceDriver device,string channel)
        {
            if(channel.Contains("测试"))return "测试版可能不稳定，建议等正式发布。";
            if(device.ProblemCode==28)return "优先补齐缺失驱动，先核对硬件及系统版本。";
            if(device.ProblemCode==22)return "设备已禁用。更新驱动不会自动启用该设备。";
            if(device.ProblemCode==14)return "请保存工作并重启后再核对。";
            if(device.ProblemCode.GetValueOrDefault()!=0)return "先查设备状态。若更新后才出现故障，优先核对能否回退。";
            if(channel=="可选")return "设备正常时可暂缓，确认修复了遇到的问题再安装。";
            return "优先核对安全修复和兼容性。使用稳定时无需只为版本号更新。";
        }
        static string NvField(string text,string key)
        {return Field(text,"\"(?-i:"+key+")\"\\s*:\\s*\"([^\"\\\\]{1,120})\"");}
        static string AmdLabel(string body)
        {return Field(body,@"<p>\s*(Adrenalin\s+[0-9]{1,2}\.[0-9]{1,2}\.[0-9]{1,2}\b[^<]{0,76})</p>");}
        static string AmdNumber(string label)
        {return Field(label,@"Adrenalin\s+(\d{1,2}\.\d{1,2}\.\d{1,2})\b");}
        static string AmdNotes(string label)
        {return Release+AmdNumber(label).Replace('.','-')+".html";}
        static string NvNumber(string windows)
        {
            Version v;
            if(!Version.TryParse(windows,out v) || v.Revision<0 || v.Revision>9999 || v.Build<10 || v.Build>19)return null;
            string last=(v.Build%10).ToString(CultureInfo.InvariantCulture)+v.Revision.ToString("D4",CultureInfo.InvariantCulture);
            return last.Insert(3,".");
        }
        static string NvName(string name)
        {return Rx(@"^NVIDIA\s+").Replace(name.Trim(),"").ToUpperInvariant();}
        internal static DriverCatalog Parse(DeviceDriver d,string body,string release)
        {
            if(String.IsNullOrWhiteSpace(body) || body.Length>Limit || (release!=null && release.Length>Limit))return null;
            string family=Family(d);
            string page=family,channel,compare,description;
            if(family==GeForce || family==Notebook)
            {
                string number=NvField(body,"Version"),id=NvField(body,"ID");
                string os=Uri.UnescapeDataString(NvField(body,"OSName"));
                if(NvField(body,"Success")!="1" || NvField(body,"IsDC")!="1" ||
                   NvField(body,"IsArchive")=="1" || NvField(body,"IsActive")=="0" ||
                   NvField(body,"Is64Bit")=="0" || (os!="" && os!="Windows 11") ||
                   Uri.UnescapeDataString(NvField(body,"Name"))!="GeForce Game Ready Driver" ||
                   !Rx(@"^\d{3}\.\d{2}$").IsMatch(number) || !Rx(@"^\d{4,9}$").IsMatch(id) ||
                   Rx(@"""(?-i:Version)""\s*:").Matches(body).Count!=1)return null;
                var models=Rx(@"""productName""\s*:\s*""([^""]{1,192})""").Matches(body);
                if(!models.Cast<Match>().Any(m=>NvName(Uri.UnescapeDataString(m.Groups[1].Value))==NvName(d.Name)))return null;
                channel=Channel(NvField(body,"IsBeta")=="1" || NvField(body,"IsFeaturePreview")=="1"?"Beta":
                    NvField(body,"IsWHQL")=="1"?"WHQL":"");
                page="https://www.nvidia.com/download/driverResults.aspx/"+id+"/en-us/";
                compare=Compare(NvNumber(d.Version),number);
                description="GeForce Game Ready  ·  Windows 11 DCH  ·  对应型号";
            }
            else if(family==Arc)
            {
                var label=Field(body,@"\bVersion\s+(\d{2}\.\d+\.\d{2,4}\.\d{3,6}\b[^<\r\n]{0,65})");
                if(label=="" || !Rx(@"\bArc(?:™|\(TM\))?\s+"+Regex.Escape(ArcModel(d))+@"\b").IsMatch(body))return null;
                channel=Channel(label);
                compare=Compare(d.Version,Field(label,@"^([0-9.]+)"));
                description="Intel Arc  ·  对应型号";
            }
            else if(family==Radeon)
            {
                string label=AmdLabel(body),number=AmdNumber(label);
                if(number=="" || release==null || !Rx(@"<title>\s*AMD Software:\s*Adrenalin Edition\s+"+Regex.Escape(number)+@"\s+Driver Release Notes").IsMatch(release))return null;
                var listings=Rx(@"<td>[^<]{0,40}Radeon[^<]{0,10}\bRX\s+([^<]{1,190})\bSeries Graphics").Matches(release);
                if(!listings.Cast<Match>().Any(m=>Rx(@"\b"+RxModel(d)+@"\b").IsMatch(m.Groups[1].Value)))return null;
                var versions=Rx(@"Windows Driver Store Version\s+(\d{2}\.\d+\.\d{3,6}\.\d{1,6})\b").Matches(release)
                    .Cast<Match>().Select(m=>m.Groups[1].Value).Distinct().Take(5).ToList();
                if(versions.Count==0 || versions.Count>4)return null;
                page=AmdNotes(label);channel=Channel(label);
                description="Adrenalin "+number+"  ·  仅匹配系列";
                compare=versions.Count==1?Compare(d.Version,versions[0]):"多个驱动分支，需核对 INF。"+String.Join(" / ",versions);
            }
            else return null;
            return new DriverCatalog{Page=page,Message=description+"    ·    "+channel+"\n"+compare+"\n"+Advice(d,channel)};
        }
        static async Task<string> Read(HttpClient http,string address,CancellationToken token)
        {
            using(var response=await http.GetAsync(address,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                if(response.Content.Headers.ContentLength>Limit)throw new InvalidDataException();
                using(var source=await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using(var cancel=token.Register(source.Dispose))
                using(var output=new MemoryStream())
                {
                    var buffer=new byte[16384];
                    for(;;){
                        int n=await source.ReadAsync(buffer,0,buffer.Length,token).ConfigureAwait(false);
                        if(n==0)break;
                        if(output.Length+n>Limit)throw new InvalidDataException();
                        output.Write(buffer,0,n);
                    }
                    return new UTF8Encoding(false,true).GetString(output.ToArray());
                }
            }
        }
        internal static async Task<DriverCatalog> Check(DeviceDriver device,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string family=Family(device);
            if(family==null)return null;
            using(var cts=CancellationTokenSource.CreateLinkedTokenSource(token))
            using(var http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,UseDefaultCredentials=false,
                SslProtocols=System.Security.Authentication.SslProtocols.Tls12,
                AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate}))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(22));
                http.DefaultRequestHeaders.UserAgent.ParseAdd("QingJian/3.4 (Windows driver metadata)");
                var body=await Read(http,family,cts.Token).ConfigureAwait(false);
                string notes=null;
                if(family==Radeon && AmdNumber(AmdLabel(body))!="")
                    notes=await Read(http,AmdNotes(AmdLabel(body)),cts.Token).ConfigureAwait(false);
                cts.Token.ThrowIfCancellationRequested();
                return Parse(device,body,notes);
            }
        }
    }
}
