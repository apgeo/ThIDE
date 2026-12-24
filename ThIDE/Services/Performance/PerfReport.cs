// The Performance page's text: stalls, the costliest features on and off the UI thread, typing
// latency and the open project's size, over the last minutes. Numbers and feature names only.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using ThIDE.Resources;

namespace ThIDE.Services.Performance;

/// <summary>The open project's size, for the report and for the profile suggestion.</summary>
public sealed record ProjectSize(int Files, int Stations, int Legs, int Diagnostics);

public static class PerfReport
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    /// <summary>Total time per feature on one side (UI thread or background), costliest first.</summary>
    public static IReadOnlyList<(FeatureCost Cost, double LongestMs)> TopCosts(IEnumerable<PerfSample> samples, bool onUiThread, int take = 5) =>
        samples.Where(s => s.OnUiThread == onUiThread)
            .GroupBy(s => s.Feature, StringComparer.Ordinal)
            .Select(g => (new FeatureCost(g.Key, g.Sum(s => s.Milliseconds), g.Count(), onUiThread), g.Max(s => s.Milliseconds)))
            .OrderByDescending(x => x.Item1.Milliseconds)
            .Take(take)
            .ToList();

    /// <summary>Builds the report from what the probes and the monitor hold now.</summary>
    public static string Build(ProjectSize? project)
    {
        long since = Stopwatch.GetTimestamp() - (long)(Window.TotalSeconds * Stopwatch.Frequency);
        return Build(UiResponsivenessMonitor.Recent(Window), PerfProbe.Since(since),
            KeystrokeLatency.Count, KeystrokeLatency.Percentile(50), KeystrokeLatency.Percentile(95), project);
    }

    public static string Build(IReadOnlyList<UiStall> stalls, IReadOnlyList<PerfSample> samples,
        int keys, double keysP50, double keysP95, ProjectSize? project)
    {
        var c = Tr.Culture;
        string N(double v) => v.ToString("0", c);
        string N1(double v) => v.ToString("0.0", c);
        var sb = new StringBuilder();
        sb.AppendLine(Tr.Get("Perf_Title"));
        sb.AppendLine(string.Format(c, Tr.Get("Perf_Window"), (int)Window.TotalMinutes));
        sb.AppendLine();

        sb.AppendLine(Tr.Get("Perf_Stalls"));
        sb.AppendLine("  " + string.Format(c, Tr.Get("Perf_StallCounts"),
            stalls.Count(s => s.Kind == StallKind.Stutter), stalls.Count(s => s.Kind == StallKind.Freeze),
            stalls.Count(s => s.Kind == StallKind.Hang)));
        foreach (var s in stalls.Where(s => s.Kind != StallKind.Stutter).TakeLast(10))
        {
            var busy = s.BusyIn.Count == 0 ? Tr.Get("Perf_BusyNone")
                : string.Join(", ", s.BusyIn.Select(b => $"{b.Feature} {N(b.Milliseconds)} ms"));
            sb.AppendLine("  " + string.Format(c, Tr.Get("Perf_StallLine"),
                s.EndedUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture), N(s.Milliseconds), busy));
        }
        sb.AppendLine();

        AppendCosts(sb, Tr.Get("Perf_TopUi"), TopCosts(samples, onUiThread: true), N);
        AppendCosts(sb, Tr.Get("Perf_TopBackground"), TopCosts(samples, onUiThread: false), N);

        sb.AppendLine(Tr.Get("Perf_Keys"));
        sb.AppendLine("  " + (keys == 0 ? Tr.Get("Perf_KeysNone")
            : string.Format(c, Tr.Get("Perf_KeysLine"), N1(keysP50), N1(keysP95), keys)));
        sb.AppendLine();

        sb.AppendLine(Tr.Get("Perf_Project"));
        sb.AppendLine("  " + (project is null ? Tr.Get("Perf_NoProject")
            : string.Format(c, Tr.Get("Perf_ProjectLine"), project.Files, project.Stations, project.Legs, project.Diagnostics)));
        return sb.ToString();
    }

    private static void AppendCosts(StringBuilder sb, string heading, IReadOnlyList<(FeatureCost Cost, double LongestMs)> costs, Func<double, string> n)
    {
        sb.AppendLine(heading);
        if (costs.Count == 0) sb.AppendLine("  " + Tr.Get("Perf_None"));
        foreach (var (cost, longest) in costs)
            sb.AppendLine("  " + string.Format(Tr.Culture, Tr.Get("Perf_CostLine"), cost.Feature, n(cost.Milliseconds), cost.Count, n(longest)));
        sb.AppendLine();
    }

    /// <summary>The profile in force and what it changes, as the first lines of the page.</summary>
    public static string ProfileSection(string active, IReadOnlyDictionary<string, string>? own, AppSettings effective)
    {
        var c = Tr.Culture;
        var name = Tr.Get("Perf_Profile_" + active);
        if (own is { Count: > 0 }) name += " · " + Tr.Get("Perf_Profile_Custom");
        var sb = new StringBuilder();
        sb.AppendLine(string.Format(c, Tr.Get("Perf_ProfileInForce"), name));
        var sources = PerformanceProfiles.Sources(active, own);
        if (sources.Count == 0) sb.AppendLine("  " + Tr.Get("Perf_ProfileNoChanges"));
        else
        {
            sb.AppendLine("  " + Tr.Get("Perf_ProfileChanges"));
            foreach (var knob in PerformanceProfiles.Knobs.Where(k => sources.ContainsKey(k.Key)))
            {
                var v = knob.Get(effective);
                var text = v is bool b ? Tr.Get(b ? "Perf_On" : "Perf_Off") : Convert.ToString(v, c);
                sb.AppendLine($"    {Tr.Get("Perf_Knob_" + knob.Key)}: {text}");
            }
        }
        sb.AppendLine();
        return sb.ToString();
    }

    /// <summary>The size of a workspace snapshot.</summary>
    public static ProjectSize? SizeOf(Therion.Semantics.WorkspaceSemanticModel? ws) =>
        ws is null ? null
            : new ProjectSize(ws.PerFile.Count, ws.StationsByQn.Count, ws.PerFile.Values.Sum(m => m.Shots.Length), ws.Diagnostics.Length);
}
