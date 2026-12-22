using System;
using System.Diagnostics;
using System.Threading;

namespace QingJian
{
    // Sample from UI refreshes, using the scan's active clock. The previous
    // visited count is only a hint. A changed scope or stall must not report zero.
    internal sealed class ScanPace
    {
        double lastTime,lastAdvance;
        int lastCount;
        internal double Speed{get;private set;}
        internal double Update(double elapsed,int count,int total)
        {
            double dt=elapsed-lastTime;
            if(dt>=0.5 && count>=lastCount)
            {
                int delta=count-lastCount;
                double instant=delta/dt;
                if(delta>0)lastAdvance=elapsed;
                Speed=Speed<=0?instant:0.65*Speed+0.35*instant;
                lastTime=elapsed;lastCount=count;
            }
            if(total<=count || Speed<=0 || elapsed-lastAdvance>=2.5)return -1;
            return (total-count)/Speed;
        }
    }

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
        internal static int LimitWorkers(int requested,bool lowSpec,bool busy)
        {return lowSpec || busy?1:requested;}
        readonly bool lowSpec=Economy.LowSpec;
        internal int ActiveWorkers {get{return LimitWorkers(Workers,lowSpec,busySystem);}}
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
            else if((PerformanceMode==0 || lowSpec) && reads%8==0)Thread.Sleep(10);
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
            else if((PerformanceMode==0 || lowSpec) && (count&127)==0)Thread.Sleep(8);
            else if((count&(PerformanceMode==2?16383:8191))==0)Thread.Yield();
        }
        readonly ScanPace walkPace=new ScanPace(),hashPace=new ScanPace();
        internal double ProgressPercent=-1;
        double digestStart=-1;
        bool previouslyCompared;
        internal int PriorCount{get;private set;}
        internal int LoadEstimate(string key)
        {
            PriorCount=0;previouslyCompared=false;
            if(String.IsNullOrEmpty(key))return 0;
            string[] values=SafeStore.Read("duration-"+key+".txt").Split('|');
            int prior,count;
            // 3.4.0 stored seconds alone. Rebuild the count on the next completed scan.
            if(values.Length>3 || !Int32.TryParse(values[0],out prior) || prior<1 || prior>604800)return 0;
            if(values.Length==3)
            {
                if(values[2]!="0" && values[2]!="1")return 0;
                previouslyCompared=values[2]=="1";
            }
            if(values.Length>=2)
            {
                if(!Int32.TryParse(values[1],out count) || count<0)return 0;
                PriorCount=count;
            }
            return prior;
        }
        internal void SaveEstimate(string key,int visited)
        {
            if(String.IsNullOrEmpty(key) || Token.IsCancellationRequested || visited<0)return;
            try{SafeStore.Write("duration-"+key+".txt",Math.Max(1,(int)Math.Ceiling(Seconds))+"|"+visited+"|"+(candidates>0?1:0));}catch{}
        }
        static string Approximate(double seconds)
        {
            if(seconds>86400)return "正在继续检查";
            return "还需约 "+Math.Max(1,Math.Ceiling(seconds))+" 秒";
        }
        internal string Rate(int visited,int estimate)
        {
            double elapsed=Seconds;
            if(paused)return "已用 "+(int)elapsed+" 秒   ·   已暂停";
            double left=walkPace.Update(elapsed,visited,PriorCount);
            var remaining=left>0?Approximate(left):
                estimate>elapsed && (PriorCount==0 || elapsed<0.5)?Approximate(estimate-elapsed):
                estimate==0?"首次扫描计时中":"正在继续检查";
            string rate=elapsed<0.5?"正在计时":walkPace.Speed.ToString("N0")+" 处/秒";
            double fraction=PriorCount>0?visited/(double)PriorCount:estimate>0?elapsed/estimate:-1;
            // Leave room for the hash phase when the preceding scan needed it.
            if(previouslyCompared && fraction>=0)fraction=Math.Min(1,fraction)*0.8;
            int total=candidates,checkedFiles=Interlocked.CompareExchange(ref Compared,0,0);
            if(total>0)
            {
                double seconds=Math.Max(0,elapsed-comparisonStarted);
                double pending=hashPace.Update(seconds,checkedFiles,total);
                rate="比对 "+checkedFiles.ToString("N0")+" / "+total.ToString("N0")+" 文件";
                remaining=checkedFiles>=total?"正在汇总":pending>0?Approximate(pending):"正在比对";
                if(digestStart<0)digestStart=Math.Max(0,ProgressPercent);
                fraction=(digestStart+(97-digestStart)*checkedFiles/total)/100;
            }
            if(fraction>=0)ProgressPercent=Math.Max(ProgressPercent,Math.Min(97,fraction*100));
            return "已用 "+(int)elapsed+" 秒   ·   "+rate+"   ·   "+remaining+
                (busySystem?"   ·   负载高，已降速":lowSpec?"   ·   节能":"")+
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
