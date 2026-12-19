using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace QingJian
{
    internal static class EmptyKeyReceiptTests
    {
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern bool CreateHardLinkW(string link,string existing,IntPtr reserved);
        static int checks;
        static void Check(bool ok,string label)
        {
            if(!ok)throw new Exception(label);
            checks++;
        }
        static EmptyKeyReceipt Sample(string name="示例编辑器")
        {
            var when=DateTime.UtcNow.AddMinutes(-5);
            return new EmptyKeyReceipt {
                Name=name, Publisher="ExampleVendor", Path=@"HKCU\SOFTWARE\ExampleVendor\"+name,
                Location=@"C:\ExampleVendor\"+name,
                Registration=@"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\"+name,
                Written=when.AddSeconds(-1).ToFileTimeUtc(), RecordedUtc=when
            };
        }
        static void Reject(EmptyKeyReceipt row,string label)
        {
            try{EmptyKeyReceipt.Remember(row);}
            catch(IOException){checks++;return;}
            throw new Exception("Invalid evidence accepted: "+label);
        }
        static void Run()
        {
            SafeStore.TestRoot=Directory.CreateDirectory(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "receipt-"+Guid.NewGuid().ToString("N"))).FullName;
            Check(EmptyKeyReceipt.Load().Count==0,"no evidence before recording");
            var input=Sample();
            EmptyKeyReceipt.Remember(input);
            var row=EmptyKeyReceipt.Load().Single();
            Check(input.Path==row.Path && input.Name==row.Name && input.Publisher==row.Publisher &&
                input.Location==row.Location && input.Registration==row.Registration && input.Written==row.Written &&
                row.RecordedUtc.Kind==DateTimeKind.Utc && input.RecordedUtc==row.RecordedUtc,"receipt round trip");
            var file=Directory.GetFiles(SafeStore.TestRoot).Single();
            var text=File.ReadAllText(file);
            Check(!text.Contains(input.Publisher) && !text.Contains(input.Name),"no plain metadata");
            Check(Directory.GetFiles(SafeStore.TestRoot).Length==1,"one store");
            foreach(string key in new[]{null,@"HKLM\SOFTWARE\ExampleVendor\示例编辑器",
                @"HKCU\SOFTWARE\ExampleVendor\示例编辑器\Other",@"HKCU\SOFTWARE\Other\示例编辑器",
                @"HKCU\SOFTWARE\ExampleVendor\Other"})
            {
                var bad=Sample();bad.Path=key;Reject(bad,"target path");
            }
            foreach(string publisher in new[]{"Microsoft","WOW6432Node","Policies",@"Other\Company","Example\tCorp"})
            {
                var bad=Sample();bad.Publisher=publisher;bad.Path=@"HKCU\SOFTWARE\"+publisher+@"\"+bad.Name;
                Reject(bad,"invalid publisher");
            }
            foreach(string key in new[]{null,input.Registration+@"\subkey",input.Registration.Replace("Uninstall","App Paths"),
                input.Registration.Replace(input.Name,""),input.Registration.Replace(input.Name,"..")})
            {
                var bad=Sample();bad.Registration=key;Reject(bad,"uninstall branch");
            }
            foreach(string path in new[]{null,@"C:\",@"\\server\share\app",@"C:\vendor\..\app"})
            {
                var bad=Sample();bad.Location=path;Reject(bad,"location");
            }
            var invalid=Sample();invalid.Written=0;Reject(invalid,"missing stamp");
            invalid=Sample();invalid.Written=invalid.RecordedUtc.AddMinutes(1).ToFileTimeUtc();Reject(invalid,"future stamp");
            invalid=Sample();invalid.RecordedUtc=DateTime.UtcNow.AddHours(1);Reject(invalid,"future recording");
            invalid=Sample();invalid.RecordedUtc=invalid.RecordedUtc.ToLocalTime();Reject(invalid,"local timestamp");
            invalid=Sample();invalid.RecordedUtc=DateTime.UtcNow.AddDays(-91);
            invalid.Written=invalid.RecordedUtc.AddSeconds(-1).ToFileTimeUtc();Reject(invalid,"expired recording");
            Check(File.ReadAllText(file)==text,"invalid input leaves existing evidence intact");
            row.Path=row.Path.ToLowerInvariant();row.Written--;
            row.Registration=@"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Sample";
            EmptyKeyReceipt.Remember(row);
            Check(EmptyKeyReceipt.Load().Single().Written==row.Written,"case-insensitive replacement");
            EmptyKeyReceipt.Forget(input.Path);
            Check(EmptyKeyReceipt.Load().Count==0,"remove stale evidence");
            for(int n=0;n<=100;n++)EmptyKeyReceipt.Remember(Sample("App"+n));
            var saved=EmptyKeyReceipt.Load();
            Check(saved.Count==100 && saved[0].Name=="App100" && !saved.Any(r=>r.Name=="App0"),"retention");
            var payload=File.ReadAllText(file);
            var broken=Convert.FromBase64String(payload);broken[broken.Length/2]^=1;
            foreach(string content in new[]{Convert.ToBase64String(broken),payload.TrimEnd('=')+"!",payload+" ",
                Convert.ToBase64String(Convert.FromBase64String(payload).Concat(new byte[]{0}).ToArray()),
                payload.Substring(0,payload.Length/2),new string('A',1048577),""})
            {
                File.WriteAllText(file,content);
                Check(EmptyKeyReceipt.Load().Count==0,"corrupt evidence rejected in full");
                Reject(input,"update must not overwrite damaged storage");
            }
            File.WriteAllText(file,payload);
            using(File.Open(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                Check(EmptyKeyReceipt.Load().Count==0,"exclusive writer");
            if(CreateHardLinkW(file+".link",file,IntPtr.Zero))
            {
                Check(EmptyKeyReceipt.Load().Count==0,"multiple links");
                Reject(input,"multiple links");
            }
            else Console.WriteLine("Hard-link check unavailable on this volume.");
        }
        static int Main()
        {
            try{Run();Console.WriteLine("Empty key receipt checks passed: "+checks);return 0;}
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}
