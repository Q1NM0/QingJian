using System;
using System.Runtime.InteropServices;
namespace QingJian
{
    internal static class Economy
    {
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool GetPhysicallyInstalledSystemMemory(out ulong kilobytes);
        internal static bool Constrained(int logicalProcessors,ulong ramKiB)
        {
            return logicalProcessors<=2 || (ramKiB!=0 && ramKiB<=4UL*1024*1024);
        }
        static bool Detect()
        {
            ulong kb;
            if(!GetPhysicallyInstalledSystemMemory(out kb))kb=0;
            return Constrained(Environment.ProcessorCount,kb);
        }
        internal static readonly bool LowSpec=Detect();
    }
}
