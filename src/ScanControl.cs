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
        // A running scan keeps its original limits, including a paused scan.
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
        internal void AfterRead(int reads)
        {
            if(PerformanceMode==0 && reads%8==0)Thread.Sleep(10);
            if(PerformanceMode==1 && reads%32==0)Thread.Sleep(Environment.ProcessorCount<4?3:1);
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
        internal ScanControl(CancellationToken token){ Token=token; }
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
            int mask=PerformanceMode==0?127:PerformanceMode==2?4095:1023;
            if((Interlocked.Increment(ref checks)&mask)==0)Thread.Sleep(PerformanceMode==0?8:1);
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
                (CacheHits>0?"   ·   复用 "+CacheHits.ToString("N0")+" 项":"");
        }
    }
}
