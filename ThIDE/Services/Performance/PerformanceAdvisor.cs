// Follows the open project for the performance profiles and suggests a lighter profile when the
// project is large or the interface is slow. It suggests; it never switches on its own. A suggestion
// is shown at most once per project per session, and never again for a project whose user chose
// "Don't suggest for this project".

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Avalonia.Threading;
using Therion.Workspace.Editing;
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

/// <summary>Where the advisor reads the stalls and typing figures (the live monitors; fixed ones in tests).</summary>
internal sealed record PerformanceFigures(
    Func<TimeSpan, IReadOnlyList<UiStall>> Recent, Func<int> Keys, Func<double> KeysP95, Action ResetKeys)
{
    public static PerformanceFigures Live { get; } = new(UiResponsivenessMonitor.Recent,
        () => KeystrokeLatency.Count, () => KeystrokeLatency.Percentile(95), KeystrokeLatency.Reset);
}

public sealed class PerformanceAdvisor
{
    private readonly IAppSettingsService _settings;
    private readonly Func<string?> _root;
    private readonly Func<ProjectSize?> _size;
    private readonly INotificationService? _notifications;
    private readonly PerformanceFigures _figures;
    private readonly HashSet<string> _suggested = new(FilePaths.Comparer);
    // Whether each project opened this session was large, so the profile is right from the root change
    // on when a project is opened again (its size is known only once its graph is built).
    private readonly Dictionary<string, bool> _wasLarge = new(FilePaths.Comparer);
    private string? _lastRoot;
    private long _openStarted;
    private TimeSpan? _openTook;
    // When the open project's graph was first published (Stopwatch ticks; 0 while it opens): stalls
    // before it belong to the open, or to the previous project, and say nothing about working in it.
    private long _readySince;
    private DateTime _lastEvaluation = DateTime.MinValue;

    /// <summary>"Show details" on a suggestion: the window opens the Performance page.</summary>
    public event EventHandler? ShowDetailsRequested;

    /// <summary>How long a suggestion stays on screen: it arrives while the user is busy elsewhere.</summary>
    internal static readonly TimeSpan SuggestionOnScreen = TimeSpan.FromSeconds(30);

    public PerformanceAdvisor(IAppSettingsService settings, IWorkspaceSession session, IDocumentService documents,
        INotificationService? notifications = null)
        : this(settings, () => session.RootPath, () => PerfReport.SizeOf(documents.Workspace), notifications, PerformanceFigures.Live)
    {
        // Not via the UI thread: whatever reacts to the new root next (Git's fetch on open, restored
        // tabs) must already read the new project's settings.
        session.RootChanged += (_, _) => OnRootChanged();
        session.Changed += (_, _) => OnUi(OnProjectChanged);
        UiResponsivenessMonitor.StallDetected += OnStall;   // the advisor lives as long as the app
    }

    internal PerformanceAdvisor(IAppSettingsService settings, Func<string?> root, Func<ProjectSize?> size,
        INotificationService? notifications, PerformanceFigures figures)
    {
        _settings = settings;
        _root = root;
        _size = size;
        _notifications = notifications;
        _figures = figures;
    }

    /// <summary>The open project's size, as of the last model build.</summary>
    public ProjectSize? Size { get; private set; }

    private bool WasLarge(string? root)
    {
        if (root is null) return false;
        lock (_wasLarge) return _wasLarge.TryGetValue(ProjectRoots.Normalize(root), out var large) && large;
    }

    // The profile follows the project from the moment its root is set, not when its graph is built:
    // the open itself (restored tabs, scans, Git's fetch on open) runs under the project's own profile.
    internal void OnRootChanged()
    {
        var root = _root();
        _settings.SetActiveProject(root, WasLarge(root));
        OnUi(() =>
        {
            _openStarted = Stopwatch.GetTimestamp();
            _openTook = null;
            if (ProjectRoots.Same(root, _lastRoot)) return;
            _lastRoot = root;
            _readySince = 0;
            Size = null;
            _figures.ResetKeys();   // the typing figures are the previous project's
        });
    }

    internal void OnProjectChanged()
    {
        var root = _root();
        var size = _size();
        if (_openStarted != 0 && _openTook is null && size is not null)
            _openTook = TimeSpan.FromMilliseconds(PerfMath.Ms(Stopwatch.GetTimestamp() - _openStarted));
        Size = size;
        // With no graph (yet) the size says nothing: keep what was known.
        bool large = PerformanceProfiles.IsLarge(size, _openTook) || (size is null && WasLarge(root));
        if (root is not null) lock (_wasLarge) _wasLarge[ProjectRoots.Normalize(root)] = large;
        _settings.SetActiveProject(root, large);
        if (root is null || size is null) return;
        if (_readySince == 0) _readySince = Stopwatch.GetTimestamp();
        if (HasOwnChoice(root)) return;
        if (PerformanceAdvice.AtOpen(_settings.ActiveProfile, large, size) is { } s) Suggest(root, s);
    }

    internal void OnStall(UiStall stall)
    {
        if (_root() is not { } root || _readySince == 0) return;
        // Judged against this project's profile only (never another project's still in force).
        if (!ProjectRoots.Same(_settings.ActiveProjectRoot, root)) return;
        // Every freeze is judged (three in two minutes must not pass unseen); a stutter matters only
        // to the typing figures, which are judged at most once a minute.
        var now = DateTime.UtcNow;
        if (stall.Kind == StallKind.Stutter && now - _lastEvaluation < TimeSpan.FromMinutes(1)) return;
        _lastEvaluation = now;
        var since = _readySince;
        var stalls = _figures.Recent(TimeSpan.FromMinutes(2)).Where(x => x.EndTimestamp >= since).ToList();
        var s = PerformanceAdvice.WhileWorking(_settings.ActiveProfile, stalls, _figures.Keys(), _figures.KeysP95());
        if (s is not null) Suggest(root, s);
    }

    private bool HasOwnChoice(string root) => ProjectRoots.ChoiceFor(_settings.User, root)?.Profile is not null;

    private void Suggest(string root, PerformanceSuggestion s)
    {
        if (_notifications is null || !_suggested.Add(ProjectRoots.Normalize(root))) return;   // once per project per session
        if (ProjectRoots.IsMuted(_settings.User, root)) return;
        var chosenBefore = ProjectRoots.ChoiceFor(_settings.User, root)?.Profile;
        _notifications.Post(new AppNotification(s.Title, s.Message, NotificationKind.Info,
            Tr.Get("Perf_Apply"), () => Apply(root, s.Profile, chosenBefore),
            Tr.Get("Perf_ShowDetails"), () => ShowDetailsRequested?.Invoke(this, EventArgs.Empty))
        {
            SecondaryOnToast = true,
            ToastDuration = SuggestionOnScreen,
            MoreToastActions = new (string, Action)[]
            {
                (Tr.Get("Perf_NotNow"), () => { }),
                (Tr.Get("Perf_DontSuggest"), () => Mute(root)),
            },
        });
    }

    // "Apply" stays in the notification history: it does nothing once another project is open, or once
    // the user chose a profile for this one some other way since the suggestion.
    internal void Apply(string root, string profile, string? chosenBefore)
    {
        if (!ProjectRoots.Same(_root(), root) || !ProjectRoots.Same(_settings.ActiveProjectRoot, root)) return;
        var own = ProjectRoots.ChoiceFor(_settings.User, root);
        if (!string.Equals(own?.Profile, chosenBefore, StringComparison.Ordinal)) return;
        bool replacesOwnChanges = own?.Overrides.Count > 0;
        _settings.SetProjectProfile(profile);
        _notifications?.Info(Tr.Get("Perf_Title"), string.Format(Tr.Culture,
            Tr.Get(replacesOwnChanges ? "Perf_AppliedReplaced" : "Perf_Applied"), PerformanceAdvice.ProfileName(profile)));
    }

    internal void Mute(string root) => _settings.Update(s => ProjectRoots.WithMuted(s, root, muted: true));

    private static void OnUi(Action a)
    {
        if (Dispatcher.UIThread.CheckAccess()) a();
        else Dispatcher.UIThread.Post(a);
    }
}
