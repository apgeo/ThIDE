// Panels that rebuild from the project model (Object Browser, Outline, analytics, leads…) used to
// rebuild synchronously on the UI thread on every typing pause, tab switch and project rebuild —
// visible or not. A RefreshGate sits between the events and the rebuild:
//   * an event only marks the panel stale;
//   * a stale panel rebuilds once it is shown, and while shown, once per burst of events;
//   * the rebuild is posted at Background priority, so input and painting go first;
//   * a gate made with Computed builds on a pool thread and only applies the result on the UI
//     thread; a newer request cancels an older build.
// The view tells the gate when the panel is shown (see PanelShownTracker).

using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;

namespace ThIDE.Services;

/// <summary>Coalesces refresh requests for one panel and holds them while the panel is not shown.</summary>
public sealed class RefreshGate
{
    private readonly Action _refresh;
    private Action? _refreshInBackground;
    private readonly Action<Action> _postBackground;
    private readonly Func<bool> _onUiThread;
    private readonly Action<Action> _postUi;
    private readonly string? _presenceKey;
    private int _viewers;
    private bool _stale = true;
    private bool _queued;
    private bool _building;

    /// <summary>The panel's name in the performance figures ("ObjectBrowser"); unnamed gates are not timed.</summary>
    public string? Name { get; set; }

    /// <summary>Sets <see cref="Name"/> and returns the gate.</summary>
    public RefreshGate Named(string name) { Name = name; return this; }

    private ThIDE.Services.Performance.PerfProbe.Scope Probe(string? suffix = null) =>
        Name is { } n ? ThIDE.Services.Performance.PerfProbe.Measure(suffix is null ? n : n + suffix) : default;

    /// <summary>No rebuild is queued or running on a pool thread (tests wait for this).</summary>
    internal bool IsIdle => !_queued && !_building;

    /// <param name="refresh">The rebuild; always runs on the UI thread.</param>
    /// <param name="presenceKey">When set, the shown state is published in <see cref="PanelPresence"/>.</param>
    /// <param name="postBackground">Test seam: queues work after input and rendering (default: dispatcher, Background).</param>
    /// <param name="onUiThread">Test seam: whether the caller is on the UI thread.</param>
    /// <param name="postUi">Test seam: hops a call onto the UI thread.</param>
    public RefreshGate(Action refresh, string? presenceKey = null,
        Action<Action>? postBackground = null, Func<bool>? onUiThread = null, Action<Action>? postUi = null)
    {
        _refresh = refresh ?? throw new ArgumentNullException(nameof(refresh));
        _presenceKey = presenceKey;
        _postBackground = postBackground ?? (a => Dispatcher.UIThread.Post(a, DispatcherPriority.Background));
        _onUiThread = onUiThread ?? (() => Dispatcher.UIThread.CheckAccess());
        _postUi = postUi ?? (a => Dispatcher.UIThread.Post(a));
    }

    /// <summary>
    /// A gate whose rebuild has a pure part and a UI part. <paramref name="prepare"/> runs on the UI thread
    /// and captures what the build needs (the snapshot, the filters) into a job; the job runs on a pool
    /// thread; <paramref name="apply"/> swaps the result in on the UI thread. A newer request cancels an
    /// older job (its result is dropped). <see cref="RefreshNow"/> still runs all three at once.
    /// </summary>
    public static RefreshGate Computed<T>(Func<Func<CancellationToken, T>> prepare, Action<T> apply,
        string? presenceKey = null, Action<Action>? postBackground = null, Func<bool>? onUiThread = null,
        Action<Action>? postUi = null, Func<Func<T>, Task<T>>? run = null)
    {
        CancellationTokenSource? current = null;
        var post = postUi ?? (a => Dispatcher.UIThread.Post(a));
        var start = run ?? (f => Task.Run(f));
        RefreshGate gate = null!;
        gate = new RefreshGate(() =>
        {
            current?.Cancel();
            current = null;
            gate._building = false;
            apply(prepare()(CancellationToken.None));
        }, presenceKey, postBackground, onUiThread, postUi);
        gate._refreshInBackground = () =>
        {
            current?.Cancel();
            var mine = current = new CancellationTokenSource();
            var token = mine.Token;
            var job = prepare();
            gate._building = true;
            start(() => { using (gate.Probe(".build")) return job(token); }).ContinueWith(t => post(() =>
            {
                if (!ReferenceEquals(current, mine) || token.IsCancellationRequested) return;
                current = null;
                gate._building = false;
                if (t.Status == TaskStatus.RanToCompletion) { using (gate.Probe()) apply(t.Result); }
                else gate._stale = true;   // failed: try again on the next request or show
            }), TaskScheduler.Default);
        };
        return gate;
    }

    /// <summary>True while the panel is on screen (in at least one place).</summary>
    public bool IsShown => _viewers > 0;

    /// <summary>True when the panel has not been rebuilt since the last request.</summary>
    public bool IsStale => _stale;

    /// <summary>Raised (on the UI thread) when <see cref="IsShown"/> changes.</summary>
    public event EventHandler? ShownChanged;

    /// <summary>The data behind the panel changed: rebuild it now if shown, else when it is shown. Any thread.</summary>
    public void Request()
    {
        if (!_onUiThread()) { _postUi(Request); return; }
        _stale = true;
        if (IsShown) Queue();
    }

    /// <summary>
    /// A view showing this panel came on screen (<c>true</c>) or went off it (<c>false</c>); calls
    /// pair up per view. The same panel may be shown in several places (a docked panel and a
    /// detached window): it counts as shown while any of them is. UI thread.
    /// </summary>
    public void SetShown(bool shown)
    {
        bool was = IsShown;
        _viewers = Math.Max(0, _viewers + (shown ? 1 : -1));
        if (was == IsShown) return;
        if (_presenceKey is not null) PanelPresence.Set(_presenceKey, IsShown);
        ShownChanged?.Invoke(this, EventArgs.Empty);
        if (IsShown && _stale) Queue();
    }

    /// <summary>Rebuilds at once, shown or not (explicit user commands such as Refresh). UI thread.</summary>
    public void RefreshNow()
    {
        _stale = false;
        using (Probe()) _refresh();
    }

    private void Queue()
    {
        if (_queued) return;
        _queued = true;
        _postBackground(Run);
    }

    private void Run()
    {
        _queued = false;
        if (!IsShown || !_stale) return;
        _stale = false;
        using (Probe())
        {
            if (_refreshInBackground is { } background) background();
            else _refresh();
        }
    }
}

/// <summary>
/// Which gated panels are on screen, by name, for services that decide whether to compute
/// something only a visible panel needs (e.g. live leads while typing).
/// </summary>
public static class PanelPresence
{
    public const string Leads = "Leads";

    private static readonly ConcurrentDictionary<string, bool> Shown = new(StringComparer.Ordinal);

    public static bool IsShown(string key) => Shown.TryGetValue(key, out var v) && v;

    /// <summary>Raised when a panel comes on screen or leaves it: (key, shown). UI thread.</summary>
    public static event Action<string, bool>? Changed;

    public static void Set(string key, bool shown)
    {
        if (Shown.TryGetValue(key, out var was) && was == shown) return;
        Shown[key] = shown;
        Changed?.Invoke(key, shown);
    }

    /// <summary>Test seam.</summary>
    internal static void Reset() => Shown.Clear();
}
