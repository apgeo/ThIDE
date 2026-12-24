using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Therion.Tests.Shared;

/// <summary>
/// How much processor time the calling thread used. A time budget measured by the wall clock fails on a
/// machine busy with something else, though the code under test is as fast as ever; the time the thread
/// itself ran hardly depends on what else runs. Only for code that does its work on the calling thread.
/// </summary>
internal static class ThreadCpuClock
{
    /// <summary>Runs <paramref name="work"/> and returns its result and the processor time it took.</summary>
    public static (T Result, TimeSpan Cpu) Measure<T>(Func<T> work)
    {
        var before = Now();
        var result = work();
        return (result, Now() - before);
    }

    private static TimeSpan Now()
    {
        if (OperatingSystem.IsWindows())
        {
            if (!GetThreadTimes(GetCurrentThread(), out _, out _, out long kernel, out long user)) throw new Win32Exception();
            return TimeSpan.FromTicks(kernel + user);   // both in 100 ns, as ticks are
        }
        int clock = OperatingSystem.IsMacOS() ? 16 : 3;   // CLOCK_THREAD_CPUTIME_ID
        if (clock_gettime(clock, out var t) != 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        return TimeSpan.FromSeconds((long)t.Seconds) + TimeSpan.FromTicks((long)t.Nanoseconds / 100);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Timespec
    {
        public nint Seconds;
        public nint Nanoseconds;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int clock_gettime(int clock, out Timespec time);

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentThread();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetThreadTimes(nint thread, out long created, out long exited, out long kernel, out long user);
}
