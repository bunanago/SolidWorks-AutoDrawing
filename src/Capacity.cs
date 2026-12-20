using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SwDesk
{
    internal static class Capacity
    {
        [StructLayout(LayoutKind.Sequential)]
        struct MemoryStatus
        {
            internal uint Length, Load;
            internal ulong Physical, FreePhysical, CommitLimit, CommitFree, Virtual, FreeVirtual, Extended;
        }
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GlobalMemoryStatusEx(ref MemoryStatus info);
        internal static bool Low(ulong commitFree,ulong physicallyFree){
            const ulong MiB=1024UL*1024UL;
            return commitFree<1024*MiB || (commitFree<2048*MiB && physicallyFree<512*MiB);
        }
        internal static string Reason(){
            var info=new MemoryStatus{Length=(uint)Marshal.SizeOf(typeof(MemoryStatus))};
            if(!GlobalMemoryStatusEx(ref info)||!Low(info.CommitFree,info.FreePhysical))return null;
            return "系统可用提交内存仅余 "+info.CommitFree/1048576UL+" MB。为保留当前工作，已暂停新建图纸。请先保存工作、释放内存后再试。";
        }
        // A batch can leave many short-lived COM wrappers awaiting collection. Never
        // force-release a shared RCW, or collect the host's plug-in heap from inside SW.
        internal static void CollectBatchWrappers(int hostPid){
            using(var p=Process.GetCurrentProcess()){
                if(hostPid!=p.Id)GC.Collect(GC.MaxGeneration,GCCollectionMode.Forced,false);
            }
        }
    }
}
