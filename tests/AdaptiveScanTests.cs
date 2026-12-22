using System;
using System.IO;
using System.Threading;

namespace QingJian
{
    internal static class AdaptiveScanTests
    {
        static int n;
        static void Check(bool ok,string label){if(!ok)throw new Exception(label);n++;}
        static int Main()
        {
            SafeStore.TestRoot=Directory.CreateDirectory(Path.GetFullPath("adaptive-"+Guid.NewGuid().ToString("N"))).FullName;
            try{
                int calls=0;var stop=new CancellationTokenSource();
                ScanControl.SaveMode(2);
                var load=new UsageSample{Cpu=96,Memory=42};
                var run=new ScanControl(stop.Token,previous=>{calls++;return load;});
                Check(calls==0,"no work before scan");
                run.Checkpoint();
                Check(run.ActiveWorkers==1 && run.Rate(1,0).Contains("已降速"),"busy CPU");
                for(int i=0;i<130;i++)run.Checkpoint();
                Check(calls==1,"bounded sample rate");
                load=new UsageSample{Cpu=3,Memory=26};
                Thread.Sleep(910);
                Check(calls==1,"no polling between scan steps");
                for(int i=0;i<128;i++)run.Checkpoint();
                Check(run.ActiveWorkers==run.Workers && !run.Rate(500,0).Contains("已降速"),"recovered");
                var memory=new ScanControl(stop.Token,prev=>new UsageSample{Memory=92});
                memory.Checkpoint();Check(memory.ActiveWorkers==1 && memory.Rate(5,0).Contains("已降速"),"busy memory");
                var unknown=new ScanControl(stop.Token,prev=>new UsageSample());
                unknown.Checkpoint();Check(unknown.ActiveWorkers==unknown.Workers,"missing readings");
                ScanControl.SaveMode(0);var eco=new ScanControl(stop.Token);
                eco.Checkpoint();Check(eco.ActiveWorkers==1,"eco ceiling");
                stop.Cancel();
                try{run.Checkpoint();throw new Exception("did not cancel");}catch(OperationCanceledException){}
                Check(calls==2,"no sampling on cancellation");
                Console.WriteLine("Adaptive checks passed: "+n);return 0;
            }catch(Exception e){Console.WriteLine(e);return 1;}
        }
    }
}
