using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

internal static class StartupMemoryPressureService
{
    /// <summary>起動時の診断用に現在のプロセスのプライベートバイト数とワーキングセット、マネージメモリ量と各世代のGC回数を採取します。</summary>
    public static StartupMemorySnapshot CaptureSnapshot()
    {
        (long privateBytes, long workingSet) = ReadCurrentProcessMemory();
        return new StartupMemorySnapshot(
            privateBytes,
            workingSet,
            GC.GetTotalMemory(forceFullCollection: false),
            GC.CollectionCount(0),
            GC.CollectionCount(1),
            GC.CollectionCount(2));
    }

    private static (long PrivateBytes, long WorkingSet) ReadCurrentProcessMemory()
    {
        if (!OperatingSystem.IsWindows())
        {
            using var process = Process.GetCurrentProcess();
            return (process.PrivateMemorySize64, process.WorkingSet64);
        }

        // WindowsのProcessはメモリ量の取得時に全プロセスの情報を照会する。現在のプロセスだけを指定して両方の値を一度に読む。
        if (K32GetProcessMemoryInfo(GetCurrentProcess(), out ProcessMemoryCountersEx counters, (uint)Marshal.SizeOf<ProcessMemoryCountersEx>()) == 0)
        {
            throw new InvalidOperationException("現在のプロセスのメモリ使用量を取得できません。", new Win32Exception(Marshal.GetLastPInvokeError()));
        }
        return ((long)counters.PrivateUsage, (long)counters.WorkingSetSize);
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int K32GetProcessMemoryInfo(nint process, out ProcessMemoryCountersEx counters, uint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCountersEx
    {
        public uint Size;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
        public nuint PrivateUsage;
    }

    public static void LogCheckpoint(Action<string> log, string phase, string point)
    {
        if (log == null)
        {
            return;
        }
        log(BuildCheckpointLog(phase, point, CaptureSnapshot()));
    }

    internal static string BuildCheckpointLog(string phase, string point, StartupMemorySnapshot snapshot)
    {
        StartupMemorySnapshot safeSnapshot = snapshot ?? new StartupMemorySnapshot(0L, 0L, 0L, 0, 0, 0);
        return "startup_memory_checkpoint"
            + " phase=" + (string.IsNullOrWhiteSpace(phase) ? "unknown" : phase)
            + " point=" + (string.IsNullOrWhiteSpace(point) ? "unknown" : point)
            + " privateBytes=" + safeSnapshot.PrivateBytes
            + " workingSet=" + safeSnapshot.WorkingSet
            + " managedBytes=" + safeSnapshot.ManagedBytes
            + " gen0=" + safeSnapshot.Gen0Count
            + " gen1=" + safeSnapshot.Gen1Count
            + " gen2=" + safeSnapshot.Gen2Count;
    }
}

internal sealed class StartupMemorySnapshot(long privateBytes, long workingSet, long managedBytes, int gen0Count, int gen1Count, int gen2Count)
{
    public long PrivateBytes { get; } = Math.Max(0L, privateBytes);

    public long WorkingSet { get; } = Math.Max(0L, workingSet);

    public long ManagedBytes { get; } = Math.Max(0L, managedBytes);

    public int Gen0Count { get; } = Math.Max(0, gen0Count);

    public int Gen1Count { get; } = Math.Max(0, gen1Count);

    public int Gen2Count { get; } = Math.Max(0, gen2Count);
}
