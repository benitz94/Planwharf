using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Planwharf.Engine;

/// <summary>
/// What a systemd scope is on Linux: a Windows job that holds a program and all that it starts under a memory and a number
/// of processes. Over them Windows refuses more memory or a new process; it ends nothing.
/// </summary>
public static class CrewJob
{
    [StructLayout(LayoutKind.Sequential)]
    struct BasicLimits
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern nint CreateJobObjectW(nint attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetInformationJobObject(nint job, int kind, ref ExtendedLimits limits, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AssignProcessToJobObject(nint job, nint process);

    const uint ActiveProcess = 0x8, JobMemory = 0x200;

    /// <summary>False when Windows would not: the watch still stops a command that goes over.</summary>
    public static bool Hold(Process process, CrewLimits limits, long? total = null)
    {
        try
        {
            var job = CreateJobObjectW(0, null);
            if (job == 0) return false;
            var set = new ExtendedLimits();
            if (limits.Processes > 0) { set.Basic.LimitFlags |= ActiveProcess; set.Basic.ActiveProcessLimit = (uint)(limits.Processes + limits.Processes / 10 + 10); }
            if (limits.MemoryPercent > 0) { set.Basic.LimitFlags |= JobMemory; set.JobMemoryLimit = (nuint)((total ?? CrewProcesses.Computer().Total) / 100 * Math.Min(95, limits.MemoryPercent + 5)); }
            // The handle stays open on purpose: the limits hold as long as the programs run.
            return SetInformationJobObject(job, 9, ref set, (uint)Marshal.SizeOf<ExtendedLimits>()) && AssignProcessToJobObject(job, process.Handle);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }
}
