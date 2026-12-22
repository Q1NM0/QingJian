using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace QingJian
{
    // Installers and portable updates share a signing key. The site never supplies the trusted key.
    internal static class FeedSignature
    {
        internal const string PublicKey="BgIAAACkAABSU0ExAAwAAAEAAQDVQwuyUcsrOVs2y/PburNMf3U7vlw52lfPmC5P4REQwqQX8O7OrecHpcHyF4WM9ZhjM7J5/IsIeRk5RaoDyz5jUck70TzmmdSv8WFsbz11VbK3T0cwKYCvIbBOl9WMhjjBwIKRMVPEtgBityGbaG2R+/4noaglvo1jFZghycFdgfWIQxlMYxyjz1A3mBJdEHfOj68Yq5M7cwJAuEcqG9onvPp8Bt69qCPI/bc+Xn9jINOP1jquIdjqy/k2GxE5KhyhtFjnJu5TwnFUh9dZakTdH0FWBWU+9D+313nTy+V8m51y9y7YZZJLLemoTXFWWl91SYi+sQNvcUIa+Q6uLFdFjeRf2xptkaJzDaZ99N+nJgiDg9878oT+8BU+KwNBYvM3ss9YePzodddcaM2Mtmm3fhm9/fCe5+VOj7jJdECXKba66fmsM/djEblPmfCcEhwWvX9pN7vQ1WPOaRKD6C7WSxUur46/Dw+hhtlXP0KIU2sPyhlklufjA3lEfyh0PO4=";
        const string Domain="QingJian/Windows/feed/v1\n";
        internal static void Verify(string[] lines)
        {
            Version version;
            if(lines==null || lines.Length!=5 || String.IsNullOrEmpty(lines[0]) || lines[0].Length>43 ||
                !Version.TryParse(lines[0],out version) || version.Revision<0 || lines[0]!=version.ToString(4))
                throw new IOException("更新清单缺少有效的四段版本号或数字签名。");
            for(int i=1;i<=3;i++)
                if(lines[i]==null || lines[i].Length!=64 || !Regex.IsMatch(lines[i],@"\A[0-9A-F]{64}\z"))
                    throw new IOException("更新清单中的文件校验值无效。");
            if(lines[4]==null || lines[4].Length!=512 || !Regex.IsMatch(lines[4],@"\A[A-Za-z0-9+/]{512}\z"))
                throw new IOException("未取得有效的更新签名。请检查更新地址和网络连接。");
            try
            {
                byte[] data=Encoding.ASCII.GetBytes(Domain+String.Join("\n",lines,0,4));
                var settings=new CspParameters(24){Flags=CspProviderFlags.CreateEphemeralKey|CspProviderFlags.NoPrompt};
                using(var rsa=new RSACryptoServiceProvider(settings))
                {
                    rsa.PersistKeyInCsp=false;
                    rsa.ImportCspBlob(Convert.FromBase64String(PublicKey));
                    if(!rsa.PublicOnly || rsa.KeySize!=3072 || !rsa.VerifyData(data,"SHA256",Convert.FromBase64String(lines[4])))
                        throw new IOException("更新清单的发布者签名不匹配，已停止更新。");
                }
            }
            catch(CryptographicException ex){throw new IOException("无法验证更新清单的数字签名，已停止更新。",ex);}
            catch(FormatException ex){throw new IOException("无法读取更新清单的数字签名，已停止更新。",ex);}
        }
    }
}
