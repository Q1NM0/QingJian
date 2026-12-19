using System;
using System.Collections.Generic;

namespace QingJian
{
    internal sealed class RemovalReview
    {
        internal readonly List<string> Returned=new List<string>();
        internal readonly List<string> Unknown=new List<string>();
        internal int Checked;
        // A reappearing path can already contain data. Never turn it into a new
        // candidate or attempt a second deletion. Check each completed path just once.
        internal static RemovalReview Check(IEnumerable<Finding> completed,HistoryProbe probe)
        {
            var review=new RemovalReview();
            foreach(var row in completed)
            {
                if(row.Category!=Category.EmptyKey)continue;
                review.Checked++;
                try
                {
                    if(!EmptyKeyScanner.IsApplicationPath(row.Path))review.Unknown.Add(row.Path);
                    else if(probe.Exists(row.Path.StartsWith(@"HKLM\",StringComparison.Ordinal),row.Path.Substring(5)))
                        review.Returned.Add(row.Path);
                }
                catch(Exception){review.Unknown.Add(row.Path);}
            }
            return review;
        }
        internal string Summary
        {
            get
            {
                if(Checked==0)return "";
                return "删除后复查 "+Checked+" 个空项。"+(Returned.Count>0?Returned.Count+" 个路径再次出现，已保留，不重复删除。":
                    Unknown.Count==0?"暂未发现重建。":"")+(Unknown.Count==0?"":Unknown.Count+" 个路径无法确认状态。")+
                    "下次扫描会再次比对清理记录。";
            }
        }
    }
}
