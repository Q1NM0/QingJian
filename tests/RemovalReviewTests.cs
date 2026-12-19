using System;
using System.Collections.Generic;
using System.IO;

namespace QingJian
{
    // Only observations returned by a simulated successful transaction, never delete a real key.
    internal static class RemovalReviewTests
    {
        const string User=@"HKCU\SOFTWARE\Google\Chrome\Extensions";
        const string Machine=@"HKLM\SOFTWARE\WOW6432Node\Google\Chrome\Extensions";
        sealed class Snapshot : HistoryProbe
        {
            internal readonly List<string> Observed=new List<string>();
            internal override bool Exists(bool machine,string key)
            {
                string path=(machine?@"HKLM\":@"HKCU\")+key;
                Observed.Add(path);
                if(path.EndsWith("Denied"))throw new IOException();
                return path==User;
            }
        }
        static Finding Key(string path)
        {
            return new Finding(Category.EmptyKey,"sample",path,"sample",null,DateTime.Now);
        }
        static int checks;
        static void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException(label);
            checks++;
        }
        static int Main()
        {
            try
            {
                var probe=new Snapshot();
                var result=RemovalReview.Check(new[]{Key(User),Key(Machine)},probe);
                Check(result.Returned.Count==1 && result.Returned[0]==User,"one key reappeared after the batch");
                Check(result.Unknown.Count==0 && probe.Observed.Contains(Machine),"machine key checked separately");
                Check(result.Checked==2 && result.Summary.Contains("再次出现") && probe.Observed.Count==2,"each path observed just once");
                var denied=Key(@"HKCU\SOFTWARE\Example\Denied");
                var blocked=RemovalReview.Check(new[]{denied,Key(Machine),new Finding(Category.Junk,"sample","unused","",null,null)},probe);
                Check(blocked.Unknown.Count==1 && blocked.Unknown[0]==denied.Path && blocked.Returned.Count==0 &&
                    blocked.Checked==2 && blocked.Summary.Contains("无法确认") && !blocked.Summary.Contains("暂未"),"permission failures kept separate");
                Check(RemovalReview.Check(new Finding[0],probe).Summary=="","no activity outside cleanup");
                Console.WriteLine("Removal review checks passed: "+checks);
                return 0;
            }
            catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
