using System;
using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading;

namespace WirelessGearHub.Services;

/// <summary>
/// Gentle, debounced memory compaction and working-set trimmer.
/// Invoke ONLY after startup settles or after closing/disposing UI windows — NEVER on hot polling timers.
/// </summary>
public static class MemoryOptimizer
{
    private static readonly object TimerLock = new();
    private static Timer? _trimTimer;
    private static int _trimRunning;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool K32EmptyWorkingSet(IntPtr hProcess);

    public static void ScheduleTrim(int delayMs = 1200)
    {
        int clamped = Math.Clamp(delayMs, 200, 30_000);
        lock (TimerLock)
        {
            if (_trimTimer == null)
            {
                _trimTimer = new Timer(_ => ExecuteTrim(), null, clamped, Timeout.Infinite);
            }
            else
            {
                try { _trimTimer.Change(clamped, Timeout.Infinite); } catch { }
            }
        }
    }

    private static void ExecuteTrim()
    {
        if (Interlocked.CompareExchange(ref _trimRunning, 1, 0) != 0)
            return;

        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);

            using var proc = Process.GetCurrentProcess();
            K32EmptyWorkingSet(proc.Handle);
        }
        catch
        {
        }
        finally
        {
            Interlocked.Exchange(ref _trimRunning, 0);
        }
    }

    public static void Dispose()
    {
        lock (TimerLock)
        {
            _trimTimer?.Dispose();
            _trimTimer = null;
        }
    }
}
