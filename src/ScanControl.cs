using System;
using System.Diagnostics;
using System.Threading;

namespace QingJian
{
    internal class ScanControl
    {
        const string ModePreference="scan-mode.txt";
        internal static int LoadMode()
        {
            string text=SafeStore.Read(ModePreference).Trim();
            return text=="0"?0:text=="2"?2:1;
        }
        internal static void SaveMode(int mode)
        {
            if(mode<0 || mode>2)throw new ArgumentOutOfRangeException("mode");
            SafeStore.Write(ModePreference,mode.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        // The chosen profile is a ceiling. Only a running scan samples load.
        internal readonly int PerformanceMode=LoadMode();
        internal int Workers
        {
            get
            {
                if(PerformanceMode==0)return 1;
                if(PerformanceMode==1)return Environment.ProcessorCount>=4?2:1;
                return Math.Min(Environment.ProcessorCount,4);
            }
        }
        readonly Func<UsageSample,UsageSample> sample;
        UsageSample previous;
        long nextSample;
        volatile bool busySystem;
        internal int ActiveWorkers {get{return busySystem?1:Workers;}}
        void Adjust()
        {
            long now=Stopwatch.GetTimestamp(),next=Interlocked.Read(ref nextSample);
            if(now<next || Interlocked.CompareExchange(ref nextSample,now+Stopwatch.Frequency*3/4,next)!=next)return;
            var reading=sample(previous);
            previous=reading;
            busySystem=reading.Cpu>=(busySystem?70:85) || reading.Memory>=(busySystem?80:90);
        }
        internal void AfterRead(int reads)
        {
            if((reads&7)==0)Adjust();
            if(busySystem && reads%4==0)Thread.Sleep(12);
            else if(PerformanceMode==0 && reads%8==0)Thread.Sleep(10);
            else if(PerformanceMode==1 && reads%32==0)Thread.Sleep(Environment.ProcessorCount<4?3:1);
        }
        internal readonly CancellationToken Token;
        internal Func<bool> BackgroundPaused=null;
        internal bool UseCache;
        internal int CacheHits, Filtered;
        internal long ReadBytes;
        internal int Compared;
        volatile int candidates;
        double comparisonStarted;
        internal void BeginDigests(int count)
        {
            Compared=0;
            comparisonStarted=Seconds;
            candidates=count;
        }
        readonly Stopwatch active=Stopwatch.StartNew();
        volatile bool paused;
        int checks;
        internal ScanControl(CancellationToken token,Func<UsageSample,UsageSample> read=null)
        { Token=token;sample=read??MachineHealth.ScanLoad; }
        internal double Seconds {get{return active.Elapsed.TotalSeconds;}}
        internal bool Paused
        {
            get{return paused;}
            set
            {
                if(value)active.Stop(); else active.Start();
                paused=value;
            }
        }
        internal void Checkpoint()
        {
            Token.ThrowIfCancellationRequested();
            while(paused || (BackgroundPaused!=null && BackgroundPaused()))
            {
                if(Token.WaitHandle.WaitOne(paused?100:500))Token.ThrowIfCancellationRequested();
            }
            // Yield during long enumerations, including when no files need hashing.
            int count=Interlocked.Increment(ref checks);
            if((count&127)==1)Adjust();
            if(busySystem && (count&63)==0)Thread.Sleep(9);
            else if(PerformanceMode==0 && (count&127)==0)Thread.Sleep(8);
            else if((count&(PerformanceMode==2?16383:8191))==0)Thread.Yield();
        }
        internal string Rate(int visited,int estimate)
        {
            var elapsed=Seconds;
            var remaining=estimate>elapsed ? "预计还需约 "+Math.Ceiling(estimate-elapsed)+" 秒" :
                estimate==0?"首次扫描计时中":"正在继续检查";
            string rate=(visited/Math.Max(1,elapsed)).ToString("N0")+" 处/秒";
            int total=candidates,checkedFiles=Interlocked.CompareExchange(ref Compared,0,0);
            if(total>0)
            {
                double seconds=Math.Max(0.2,elapsed-comparisonStarted);
                rate="比对 "+(checkedFiles/seconds).ToString("N1")+" 文件/秒";
                if(checkedFiles>0 && checkedFiles<total)
                    remaining="按当前速度还需约 "+Math.Ceiling(seconds*(total-checkedFiles)/checkedFiles)+" 秒";
                if(checkedFiles>=total)remaining="正在汇总";
            }
            return "已用 "+(int)elapsed+" 秒   ·   "+(paused?"已暂停":rate+"   ·   "+remaining)+
                (busySystem && !paused?"   ·   负载高，已降速":"")+
                (CacheHits>0?"   ·   复用 "+CacheHits.ToString("N0")+" 项":"");
        }
    }
    internal static partial class MachineHealth
    {
        internal static UsageSample ScanLoad(UsageSample previous)
        {
            var now=new UsageSample();
            if(GetSystemTimes(out now.Idle,out now.Kernel,out now.User))now.Cpu=Processor(previous,now);
            ReadMemory(out now.Memory);
            return now;
        }
    }
}
