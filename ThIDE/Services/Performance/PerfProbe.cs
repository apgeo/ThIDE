// Per-feature timings, kept in memory only: a fixed-size ring of (feature, start, duration, thread)
// samples. Feature names are code names ("ObjectBrowser", "Git.Status"), never file names or
// contents, so a report built from them can be shared as is.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using Avalonia.Threading;

namespace ThIDE.Services.Performance;

/// <summary>One timed piece of work. Times are <see cref="Stopwatch"/> timestamps and ticks.</summary>
public readonly record struct PerfSample(string Feature, long Start, long Elapsed, bool OnUiThread)
{
    public long End => Start + Elapsed;
    public double Milliseconds => Elapsed * 1000.0 / Stopwatch.Frequency;
}

/// <summary>Times named pieces of work: <c>using (PerfProbe.Measure("ObjectBrowser")) …</c>.</summary>
public static class PerfProbe
{
    private const int Capacity = 4096;
    private static readonly PerfSample[] Ring = new PerfSample[Capacity];
    private static readonly object Gate = new();
    private static long _written;

    /// <summary>Starts timing <paramref name="feature"/>; the sample is recorded when the scope is disposed.</summary>
    public static Scope Measure(string feature) => new(feature, Stopwatch.GetTimestamp(), OnUiThread());

    /// <summary>Records a sample measured elsewhere.</summary>
    public static void Record(PerfSample sample)
    {
        lock (Gate)
        {
            Ring[_written % Capacity] = sample;
            _written++;
        }
    }

    /// <summary>The samples that ended at or after <paramref name="sinceTimestamp"/>, oldest first.</summary>
    public static IReadOnlyList<PerfSample> Since(long sinceTimestamp)
    {
        lock (Gate)
        {
            long count = Math.Min(_written, Capacity);
            var list = new List<PerfSample>((int)count);
            for (long i = _written - count; i < _written; i++)
            {
                var s = Ring[i % Capacity];
                if (s.End >= sinceTimestamp) list.Add(s);
            }
            return list;
        }
    }

    /// <summary>Test seam.</summary>
    internal static void Reset()
    {
        lock (Gate) { _written = 0; Array.Clear(Ring); }
    }

    private static bool OnUiThread()
    {
        try { return Dispatcher.UIThread.CheckAccess(); }
        catch { return false; }
    }

    public readonly struct Scope : IDisposable
    {
        private readonly string _feature;
        private readonly long _start;
        private readonly bool _ui;

        internal Scope(string feature, long start, bool ui) { _feature = feature; _start = start; _ui = ui; }

        public void Dispose()
        {
            if (_feature is null) return;
            Record(new PerfSample(_feature, _start, Stopwatch.GetTimestamp() - _start, _ui));
        }
    }
}

/// <summary>Time from a key press to the next painted frame in the editor, over the last keys.</summary>
public static class KeystrokeLatency
{
    private const int Capacity = 512;
    private static readonly double[] Ring = new double[Capacity];
    private static readonly object Gate = new();
    private static long _written;

    public static void Record(double milliseconds)
    {
        lock (Gate)
        {
            Ring[_written % Capacity] = milliseconds;
            _written++;
        }
    }

    /// <summary>How many keys the figures cover (at most the last 512).</summary>
    public static int Count { get { lock (Gate) return (int)Math.Min(_written, Capacity); } }

    /// <summary>The <paramref name="percent"/>-th percentile in ms over the recorded keys; 0 when none.</summary>
    public static double Percentile(double percent)
    {
        double[] copy;
        lock (Gate)
        {
            int n = (int)Math.Min(_written, Capacity);
            copy = new double[n];
            Array.Copy(Ring, copy, n);
        }
        return PerfMath.Percentile(copy, percent);
    }

    internal static void Reset()
    {
        lock (Gate) { _written = 0; Array.Clear(Ring); }
    }
}

public static class PerfMath
{
    /// <summary>Nearest-rank percentile of <paramref name="values"/> (sorted in place); 0 when empty.</summary>
    public static double Percentile(double[] values, double percent)
    {
        if (values.Length == 0) return 0;
        Array.Sort(values);
        int rank = (int)Math.Ceiling(percent / 100.0 * values.Length);
        return values[Math.Clamp(rank - 1, 0, values.Length - 1)];
    }

    public static double Ms(long stopwatchTicks) => stopwatchTicks * 1000.0 / Stopwatch.Frequency;
}
