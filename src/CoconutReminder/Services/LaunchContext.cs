using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CoconutReminder.Services;

internal sealed record LaunchContext(int? ParentPid, string? ParentName, bool? InJob, bool? KillOnJobClose)
{
    internal static LaunchContext Capture()
    {
        nint current = -1; // GetCurrentProcess pseudo-handle
        int? parentPid = null;
        string? parentName = null;
        bool? inJob = null, killOnJobClose = null;

        try
        {
            const int processBasicInformation = 0;
            if (NtQueryInformationProcess(current, processBasicInformation, out var info,
                    Marshal.SizeOf<ProcessInfo>(), out _) == 0 && info.ParentPid > 0)
            {
                parentPid = checked((int)info.ParentPid);
                using var child = Process.GetCurrentProcess();
                using var parent = Process.GetProcessById(parentPid.Value);
                var name = parent.ProcessName;
                // The launcher may already have exited and its PID may have been reused.
                if (parent.Id != child.Id && parent.StartTime.ToUniversalTime() <= child.StartTime.ToUniversalTime())
                    parentName = name;
            }
        }
        catch { /* The original PID can still be useful when the parent is unavailable. */ }

        try
        {
            const int jobObjectExtendedLimitInformation = 9;
            const uint killOnClose = 0x2000;
            if (IsProcessInJob(current, 0, out var member))
            {
                inJob = member;
                // A null job handle queries the immediate job, not any enclosing jobs.
                if (member && QueryInformationJobObject(0, jobObjectExtendedLimitInformation,
                        out var limits, Marshal.SizeOf<JobLimits>(), out _))
                    killOnJobClose = (limits.Flags & killOnClose) != 0;
            }
        }
        catch { /* Diagnostic queries must never block startup. */ }

        return new(parentPid, parentName, inJob, killOnJobClose);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public nint ExitStatus, Peb, Affinity, BasePriority, Pid, ParentPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinWorkingSet, MaxWorkingSet;
        public uint ActiveProcesses;
        public nuint Affinity;
        public uint Priority, Scheduling;
        public ulong ReadCount, WriteCount, OtherCount, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(nint process, int kind, out ProcessInfo info, int size, out int length);

    [DllImport("kernel32.dll")]
    private static extern bool IsProcessInJob(nint process, nint job, out bool member);

    [DllImport("kernel32.dll")]
    private static extern bool QueryInformationJobObject(nint job, int kind, out JobLimits info, int size, out int length);
}
