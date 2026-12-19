// How long the UI could not react to input. A background thread posts a time-stamped no-op to the
// dispatcher at Input priority every 100 ms and notes how late it runs; that delay is what the
// user feels. A late run is a stall: over 100 ms a stutter, over 500 ms a freeze, over 2 s a hang.
// The probes that ran on the UI thread during a stall name what kept it busy. Hangs go to the log.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Avalonia.Threading;

namespace ThIDE.Services.Performance;

public enum StallKind { Stutter, Freeze, Hang }

/// <summary>A cost per feature over a window.</summary>
public sealed record FeatureCost(string Feature, double Milliseconds, int Count, bool OnUiThread);

/// <summary>One stall: when it ended, how long the UI was unresponsive, and what ran on the UI thread meanwhile.</summary>
public sealed record UiStall(DateTime EndedUtc, long EndTimestamp, double Milliseconds, IReadOnlyList<FeatureCost> BusyIn)
{
    public StallKind Kind => UiResponsivenessMonitor.Classify(Milliseconds);
}

public static class UiResponsivenessMonitor
{
    public const double StutterMs = 100, FreezeMs = 500, HangMs = 2000;
    private const int Capacity = 512;
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(100);

    private static readonly UiStall[] Ring = new UiStall[Capacity];
    private static readonly object Gate = new();
    private static long _written;
    private static Thread? _thread;
    private static long _pendingSince;   // timestamp of the beat in flight, 0 when none
    private static ILogService? _log;
    private static volatile bool _settled;

    /// <summary>Raised on the UI thread after each stall.</summary>
    public static event Action<UiStall>? StallDetected;

    public static bool IsRunning => _thread is not null;

    /// <summary>
    /// Called once the main window has opened and settled. Before that the UI thread is busy with the
    /// first layout and with code running for the first time, which says nothing about the project:
    /// those stalls are neither kept nor reported (a hang still goes to the log).
    /// </summary>
    public static void Settled() => _settled = true;

    public static StallKind Classify(double ms) => ms >= HangMs ? StallKind.Hang : ms >= FreezeMs ? StallKind.Freeze : StallKind.Stutter;

    /// <summary>Starts watching (once per process).</summary>
    public static void Start(ILogService? log)
    {
        if (_thread is not null) return;
        _log = log;
        _thread = new Thread(Loop) { IsBackground = true, Name = "UI responsiveness monitor", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    private static void Loop()
    {
        while (true)
        {
            Thread.Sleep(Interval);
            if (Interlocked.Read(ref _pendingSince) != 0) continue;   // the last beat has not run yet
            long posted = Stopwatch.GetTimestamp();
            Interlocked.Exchange(ref _pendingSince, posted);
            try { Dispatcher.UIThread.Post(() => OnBeat(posted), DispatcherPriority.Input); }
            catch { Interlocked.Exchange(ref _pendingSince, 0); }
        }
    }

    private static void OnBeat(long posted)
    {
        long now = Stopwatch.GetTimestamp();
        Interlocked.Exchange(ref _pendingSince, 0);
        double ms = PerfMath.Ms(now - posted);
        if (ms < StutterMs) return;
        var stall = new UiStall(DateTime.UtcNow, now, ms, BusyIn(PerfProbe.Since(posted), posted, now));
        if (!_settled)
        {
            if (stall.Kind == StallKind.Hang) _log?.Info("While starting: " + HangMessage(stall));
            return;
        }
        Add(stall);
        if (stall.Kind == StallKind.Hang) _log?.Warning(HangMessage(stall));
        StallDetected?.Invoke(stall);
    }

    /// <summary>The UI-thread work that overlapped [<paramref name="from"/>, <paramref name="to"/>], costliest first.</summary>
    public static IReadOnlyList<FeatureCost> BusyIn(IEnumerable<PerfSample> samples, long from, long to) =>
        samples.Where(s => s.OnUiThread && s.Start < to && s.End > from)
            .GroupBy(s => s.Feature, StringComparer.Ordinal)
            .Select(g => new FeatureCost(g.Key, g.Sum(s => s.Milliseconds), g.Count(), true))
            .OrderByDescending(c => c.Milliseconds)
            .Take(5)
            .ToList();

    internal static string HangMessage(UiStall stall)
    {
        var busy = stall.BusyIn.Count == 0
            ? "no timed feature"
            : string.Join(", ", stall.BusyIn.Select(c => $"{c.Feature} {c.Milliseconds:0} ms"));
        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"The UI did not respond for {stall.Milliseconds / 1000:0.0} s; busy in: {busy}.");
    }

    /// <summary>Records a stall (also the test seam).</summary>
    internal static void Add(UiStall stall)
    {
        lock (Gate)
        {
            Ring[_written % Capacity] = stall;
            _written++;
        }
    }

    /// <summary>The stalls that ended within the last <paramref name="window"/>, oldest first.</summary>
    public static IReadOnlyList<UiStall> Recent(TimeSpan window)
    {
        long since = Stopwatch.GetTimestamp() - (long)(window.TotalSeconds * Stopwatch.Frequency);
        lock (Gate)
        {
            long count = Math.Min(_written, Capacity);
            var list = new List<UiStall>();
            for (long i = _written - count; i < _written; i++)
                if (Ring[i % Capacity] is { } s && s.EndTimestamp >= since) list.Add(s);
            return list;
        }
    }

    internal static void Reset()
    {
        lock (Gate) { _written = 0; Array.Clear(Ring); }
    }
}
