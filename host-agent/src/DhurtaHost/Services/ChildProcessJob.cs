using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DhurtaHost.Services;

/// <summary>
/// Windows ends every process in this job when Dhurta Host goes away, even if it is
/// force-closed, so no tunnel is left running behind it.
/// </summary>
internal static class ChildProcessJob
{
    private static readonly IntPtr Job = Create();

    public static void Add(Process process) => AssignProcessToJobObject(Job, process.Handle);

    private static IntPtr Create()
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        var info = new ExtendedLimits { Basic = new BasicLimits { LimitFlags = 0x2000 } }; // kill on close
        SetInformationJobObject(job, 9, ref info, Marshal.SizeOf<ExtendedLimits>());
        return job;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObject(IntPtr security, string? name);
    [DllImport("kernel32.dll")] private static extern bool SetInformationJobObject(IntPtr job, int type, ref ExtendedLimits info, int length);
    [DllImport("kernel32.dll")] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
}
