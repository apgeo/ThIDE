// Follows the open project for the performance profiles and suggests a lighter profile when the
// project is large or the interface is slow. It suggests; it never switches on its own. A suggestion
// is shown at most once per project per session, and never again for a project whose user chose
// "Don't suggest for this project".

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Avalonia.Threading;
using ThIDE.Resources;

namespace ThIDE.Services.Performance;

/// <summary>What to suggest, and why (for the toast).</summary>
public sealed record PerformanceSuggestion(string Profile, string Title, string Message);

/// <summary>The suggestion rules, as a pure function of the figures.</summary>
public static class PerformanceAdvice
{
    public const int FreezesToSuggest = 3;
    public const double KeystrokeP95Ms = 50;
    public const int KeysToJudge = 100;

    /// <summary>The next lighter profile, or null when the project already uses the lightest.</summary>
    public static string? Lighter(string active) => active switch
    {
        PerformanceProfile.Standard => PerformanceProfile.LargeProject,
        PerformanceProfile.LargeProject => PerformanceProfile.LowResources,
        _ => null,
    };

    /// <summary>At open: a large project still on Standard is offered the Large project profile.</summary>
    public static PerformanceSuggestion? AtOpen(string active, bool isLarge, ProjectSize? size) =>
        isLarge && active == PerformanceProfile.Standard && size is { } s
            ? new PerformanceSuggestion(PerformanceProfile.LargeProject, Tr.Get("Perf_SuggestLargeTitle"),
                string.Format(Tr.Culture, Tr.Get("Perf_SuggestLargeMsg"), s.Files, s.Stations))
            : null;

    /// <summary>While working: repeated freezes, or slow typing, offer the next lighter profile.</summary>
    public static PerformanceSuggestion? WhileWorking(string active, IReadOnlyList<UiStall> lastTwoMinutes, int keys, double keysP95)
    {
        if (Lighter(active) is not { } lighter) return null;
        var name = ProfileName(lighter);
        var freezes = lastTwoMinutes.Where(s => s.Kind != StallKind.Stutter).ToList();
        if (freezes.Count >= FreezesToSuggest)
        {
            var culprit = freezes.SelectMany(s => s.BusyIn)
                .GroupBy(c => c.Feature, StringComparer.Ordinal)
                .OrderByDescending(g => g.Sum(c => c.Milliseconds))
                .Select(g => g.Key).FirstOrDefault() ?? Tr.Get("Perf_BusyNone");
            return new PerformanceSuggestion(lighter, Tr.Get("Perf_SuggestSlowTitle"),
                string.Format(Tr.Culture, Tr.Get("Perf_SuggestSlowMsg"), freezes.Count, culprit, name));
        }
        if (keys >= KeysToJudge && keysP95 > KeystrokeP95Ms)
            return new PerformanceSuggestion(lighter, Tr.Get("Perf_SuggestSlowTitle"),
                string.Format(Tr.Culture, Tr.Get("Perf_SuggestTypingMsg"), Math.Round(keysP95), name));
        return null;
    }

    public static string ProfileName(string profile) => Tr.Get("Perf_Profile_" + profile);
}

public sealed class PerformanceAdvisor
{
    private readonly IAppSettingsService _settings;
    private readonly IWorkspaceSession _session;
    private readonly IDocumentService _documents;
    private readonly INotificationService? _notifications;
    private readonly HashSet<string> _suggested = new(StringComparer.Ordinal);
    private long _openStarted;
    private TimeSpan? _openTook;
    private DateTime _lastEvaluation = DateTime.MinValue;

    /// <summary>"Show details" on a suggestion: the window opens the Performance page.</summary>
    public event EventHandler? ShowDetailsRequested;

    public PerformanceAdvisor(IAppSettingsService settings, IWorkspaceSession session, IDocumentService documents,
        INotificationService? notifications = null)
    {
        _settings = settings;
        _session = session;
        _documents = documents;
        _notifications = notifications;
        _session.RootChanged += (_, _) => OnUi(() => { _openStarted = Stopwatch.GetTimestamp(); _openTook = null; });
        _session.Changed += (_, _) => OnUi(OnProjectChanged);
        UiResponsivenessMonitor.StallDetected += _ => OnStall();
    }

    /// <summary>The open project's size, as of the last model build.</summary>
    public ProjectSize? Size { get; private set; }

    private void OnProjectChanged()
    {
        var root = _session.RootPath;
        if (_openStarted != 0 && _openTook is null && _documents.Workspace is not null)
            _openTook = TimeSpan.FromMilliseconds(PerfMath.Ms(Stopwatch.GetTimestamp() - _openStarted));
        Size = PerfReport.SizeOf(_documents.Workspace);
        bool large = PerformanceProfiles.IsLarge(Size, _openTook);
        _settings.SetActiveProject(root, large);
        if (root is null || HasOwnChoice(root)) return;
        if (PerformanceAdvice.AtOpen(_settings.ActiveProfile, large, Size) is { } s) Suggest(root, s);
    }

    private void OnStall()
    {
        if (DateTime.UtcNow - _lastEvaluation < TimeSpan.FromMinutes(1)) return;
        _lastEvaluation = DateTime.UtcNow;
        if (_session.RootPath is not { } root) return;
        var s = PerformanceAdvice.WhileWorking(_settings.ActiveProfile, UiResponsivenessMonitor.Recent(TimeSpan.FromMinutes(2)),
            KeystrokeLatency.Count, KeystrokeLatency.Percentile(95));
        if (s is not null) Suggest(root, s);
    }

    private bool HasOwnChoice(string root) =>
        _settings.User.ProjectPerformance.TryGetValue(root, out var c) && c.Profile is not null;

    private void Suggest(string root, PerformanceSuggestion s)
    {
        if (_notifications is null || !_suggested.Add(root)) return;   // once per project per session
        if (_settings.User.PerformanceSuggestionsMuted.Contains(root, StringComparer.Ordinal)) return;
        _notifications.Post(new AppNotification(s.Title, s.Message, NotificationKind.Info,
            Tr.Get("Perf_Apply"), () => Apply(root, s.Profile),
            Tr.Get("Perf_ShowDetails"), () => ShowDetailsRequested?.Invoke(this, EventArgs.Empty))
        {
            SecondaryOnToast = true,
            MoreToastActions = new (string, Action)[]
            {
                (Tr.Get("Perf_NotNow"), () => { }),
                (Tr.Get("Perf_DontSuggest"), () => Mute(root)),
            },
        });
    }

    private void Apply(string root, string profile)
    {
        if (!string.Equals(_session.RootPath, root, StringComparison.Ordinal)) return;
        _settings.SetProjectProfile(profile);
        _notifications?.Info(Tr.Get("Perf_Title"),
            string.Format(Tr.Culture, Tr.Get("Perf_Applied"), PerformanceAdvice.ProfileName(profile)));
    }

    private void Mute(string root) =>
        _settings.Update(s => s.PerformanceSuggestionsMuted.Contains(root, StringComparer.Ordinal) ? s
            : s with { PerformanceSuggestionsMuted = s.PerformanceSuggestionsMuted.Append(root).ToList() });

    private static void OnUi(Action a)
    {
        if (Dispatcher.UIThread.CheckAccess()) a();
        else Dispatcher.UIThread.Post(a);
    }
}
