// Panels that rebuild from the project model (Object Browser, Outline, analytics, leads…) used to
// rebuild synchronously on the UI thread on every typing pause, tab switch and project rebuild —
// visible or not. A RefreshGate sits between the events and the rebuild:
//   * an event only marks the panel stale;
//   * a stale panel rebuilds once it is shown, and while shown, once per burst of events;
//   * the rebuild is posted at Background priority, so input and painting go first;
//   * a gate made with Computed builds on a pool thread and only applies the result on the UI
//     thread; a newer request cancels an older build;
//   * a build that fails is logged (once per distinct error) and leaves the panel stale: the next
//     request or show tries again, but a failure never re-queues by itself.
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
    private bool _requestedWhileBuilding;
    private string? _lastFailure;

    /// <summary>
    /// Raised (UI thread) with a log line when a panel's rebuild fails; the app writes it to the
    /// activity log. Raised once per gate until a build succeeds or the error changes.
    /// </summary>
    public static event Action<string>? FailureReported;

    /// <summary>The panel's name in the performance figures ("ObjectBrowser"); unnamed gates are not timed.</summary>
    public string? Name { get; set; }

    /// <summary>Sets <see cref="Name"/> and returns the gate.</summary>
    public RefreshGate Named(string name) { Name = name; return this; }

    private ThIDE.Services.Performance.PerfProbe.Scope Probe(string? suffix = null) =>
        Name is { } n ? ThIDE.Services.Performance.PerfProbe.Measure(suffix is null ? n : n + suffix) : default;

    /// <summary>
    /// No rebuild is queued or running on a pool thread: what the panel shows is the latest build
    /// (tests wait for this; commands that read the rows while a rebuild is under way build at once).
    /// </summary>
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
            current = null;
            gate._building = false;
            gate._requestedWhileBuilding = false;
            Func<CancellationToken, T> job;
            try { job = prepare(); }
            catch (Exception ex) { gate.Failed(ex); return; }
            var mine = current = new CancellationTokenSource();
            var token = mine.Token;
            gate._building = true;
            start(() =>
            {
                // A superseded build stops by throwing; swallow it here, in our own frame, so the
                // debugger does not report it as unhandled once the task runtime catches it. The
                // continuation drops the result because the token is cancelled.
                try { using (gate.Probe(".build")) return job(token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return default!; }
            }).ContinueWith(t => post(() =>
            {
                if (!ReferenceEquals(current, mine) || token.IsCancellationRequested) return;
                current = null;
                gate._building = false;
                bool again = gate._requestedWhileBuilding;
                gate._requestedWhileBuilding = false;
                try
                {
                    if (t.Status == TaskStatus.RanToCompletion)
                    {
                        gate._lastFailure = null;
                        using (gate.Probe()) apply(t.Result);
                    }
                    else gate.Failed(t.Exception?.GetBaseException());
                }
                finally
                {
                    // Something asked for a newer state while this build ran (see RequestAfterCurrent):
                    // build once more, after a success and after a failure alike.
                    if (again) gate.Request();
                }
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
    /// Like <see cref="Request"/>, but a pool build already running is left to finish (its result is
    /// shown) and the panel then builds once more — for a stream of small changes, such as a slider
    /// drag, where cancelling on every step would never let a build finish. UI thread.
    /// </summary>
    public void RequestAfterCurrent()
    {
        if (!_building) { Request(); return; }
        _stale = true;
        _requestedWhileBuilding = true;
    }

    // A build (or its prepare step) failed: the panel keeps its last rows and stays stale, so the
    // next request or show tries again; nothing re-queues here, so a build that always fails does
    // not loop. Reported once until a build succeeds or the error changes.
    private void Failed(Exception? ex)
    {
        _stale = true;
        string message = ex is null ? "cancelled" : ex.GetType().Name + ": " + ex.Message;
        if (message == _lastFailure) return;
        _lastFailure = message;
        FailureReported?.Invoke($"{Name ?? "A panel"} could not be refreshed ({message}); it shows its previous state.");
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
        _requestedWhileBuilding = false;
        try
        {
            using (Probe()) _refresh();
        }
        catch
        {
            _stale = true;   // the next request or show tries again
            throw;
        }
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
