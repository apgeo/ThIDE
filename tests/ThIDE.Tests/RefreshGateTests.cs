using System;
using System.Collections.Generic;
using System.Text;
using Therion.Vcs;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

[Collection(nameof(PanelPresenceCollection))]   // sets PanelPresence
public sealed class RefreshGateTests
{
    // A gate whose Background queue the test drains by hand, on a thread that counts as the UI thread.
    private sealed class Harness
    {
        public readonly Queue<Action> Queued = new();
        public int Builds;
        public readonly RefreshGate Gate;

        public Harness(string? presenceKey = null) =>
            Gate = new RefreshGate(() => Builds++, presenceKey, postBackground: Queued.Enqueue, onUiThread: () => true, postUi: a => a());

        public void Drain() { while (Queued.Count > 0) Queued.Dequeue()(); }
    }

    [Fact]
    public void A_hidden_panel_does_not_rebuild_and_catches_up_once_when_shown()
    {
        var h = new Harness();
        for (int i = 0; i < 5; i++) h.Gate.Request();
        h.Drain();
        Assert.Equal(0, h.Builds);
        Assert.True(h.Gate.IsStale);

        h.Gate.SetShown(true);
        h.Drain();
        Assert.Equal(1, h.Builds);
        Assert.False(h.Gate.IsStale);
    }

    [Fact]
    public void A_burst_of_requests_while_shown_rebuilds_once()
    {
        var h = new Harness();
        h.Gate.SetShown(true);
        h.Drain();
        h.Builds = 0;

        for (int i = 0; i < 10; i++) h.Gate.Request();
        Assert.Single(h.Queued);
        h.Drain();
        Assert.Equal(1, h.Builds);
    }

    [Fact]
    public void Showing_a_panel_that_is_up_to_date_does_not_rebuild()
    {
        var h = new Harness();
        h.Gate.RefreshNow();
        h.Gate.SetShown(true);
        h.Drain();
        Assert.Equal(1, h.Builds);
    }

    [Fact]
    public void A_panel_hidden_before_its_queued_rebuild_runs_skips_it()
    {
        var h = new Harness();
        h.Gate.SetShown(true);
        h.Gate.SetShown(false);
        h.Drain();
        Assert.Equal(0, h.Builds);
        Assert.True(h.Gate.IsStale);
    }

    [Fact]
    public void A_panel_shown_in_two_places_stays_shown_until_both_go()
    {
        var h = new Harness();
        h.Gate.SetShown(true);    // docked panel
        h.Gate.SetShown(true);    // detached window
        h.Gate.SetShown(false);
        Assert.True(h.Gate.IsShown);
        h.Gate.SetShown(false);
        Assert.False(h.Gate.IsShown);
        h.Gate.SetShown(false);   // an unmatched hide does not go below zero
        h.Gate.SetShown(true);
        Assert.True(h.Gate.IsShown);
    }

    [Fact]
    public void Presence_follows_the_gate_and_reports_changes()
    {
        PanelPresence.Reset();
        var seen = new List<(string, bool)>();
        void OnChanged(string k, bool s) => seen.Add((k, s));
        PanelPresence.Changed += OnChanged;
        try
        {
            var h = new Harness("TestPanel");
            Assert.False(PanelPresence.IsShown("TestPanel"));
            h.Gate.SetShown(true);
            Assert.True(PanelPresence.IsShown("TestPanel"));
            h.Gate.SetShown(false);
            Assert.False(PanelPresence.IsShown("TestPanel"));
            Assert.Equal(new[] { ("TestPanel", true), ("TestPanel", false) }, seen);
        }
        finally { PanelPresence.Changed -= OnChanged; PanelPresence.Reset(); }
    }

    [Fact]
    public void A_request_from_another_thread_hops_to_the_ui_thread()
    {
        var hopped = new List<Action>();
        int builds = 0;
        var queued = new Queue<Action>();
        var gate = new RefreshGate(() => builds++, postBackground: queued.Enqueue, onUiThread: () => false, postUi: hopped.Add);
        gate.Request();
        Assert.Single(hopped);
        Assert.Empty(queued);
    }

    // A computed gate whose pool jobs and UI posts the test runs by hand.
    private sealed class ComputedHarness
    {
        public readonly Queue<Action> Background = new();
        public readonly Queue<Action> Ui = new();
        public readonly List<System.Threading.Tasks.TaskCompletionSource<int>> Jobs = new();
        public readonly List<Func<int>> JobBodies = new();
        public readonly List<int> Applied = new();
        public int Source;
        public bool PrepareThrows;
        public readonly RefreshGate Gate;

        public ComputedHarness() =>
            Gate = RefreshGate.Computed<int>(
                () =>
                {
                    if (PrepareThrows) throw new InvalidOperationException("invented prepare failure");
                    int v = Source;
                    return _ => v * 10;
                },
                Applied.Add,
                postBackground: Background.Enqueue, onUiThread: () => true, postUi: Ui.Enqueue,
                run: f =>
                {
                    var tcs = new System.Threading.Tasks.TaskCompletionSource<int>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
                    Jobs.Add(tcs); JobBodies.Add(f);
                    return tcs.Task;
                }).Named("TestPanel-" + Guid.NewGuid().ToString("N"));

        public void Finish(int i) => Jobs[i].SetResult(JobBodies[i]());

        public void Fail(int i) => Jobs[i].SetException(new InvalidOperationException("invented build failure"));

        public void RunBackground() { while (Background.Count > 0) Background.Dequeue()(); }

        /// <summary>The failure lines this gate reported while <paramref name="body"/> ran.</summary>
        public List<string> Reported(Action body)
        {
            var lines = new List<string>();
            void OnReported(string line) { if (line.StartsWith(Gate.Name!, StringComparison.Ordinal)) lock (lines) lines.Add(line); }
            RefreshGate.FailureReported += OnReported;
            try { body(); }
            finally { RefreshGate.FailureReported -= OnReported; }
            return lines;
        }

        public void DrainUi(int expected)
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (Ui.Count < expected && DateTime.UtcNow < deadline) System.Threading.Thread.Sleep(5);
            while (Ui.Count > 0) Ui.Dequeue()();
        }
    }

    [Fact]
    public void A_computed_gate_builds_off_the_ui_thread_and_applies_the_result()
    {
        var h = new ComputedHarness { Source = 1 };
        h.Gate.SetShown(true);
        while (h.Background.Count > 0) h.Background.Dequeue()();
        Assert.Single(h.Jobs);
        Assert.Empty(h.Applied);
        h.Finish(0);
        h.DrainUi(1);
        Assert.Equal(new[] { 10 }, h.Applied);
    }

    [Fact]
    public void A_newer_request_drops_the_older_build()
    {
        var h = new ComputedHarness { Source = 1 };
        h.Gate.SetShown(true);
        while (h.Background.Count > 0) h.Background.Dequeue()();
        h.Source = 2;
        h.Gate.Request();
        while (h.Background.Count > 0) h.Background.Dequeue()();
        Assert.Equal(2, h.Jobs.Count);
        h.Finish(1);
        h.Finish(0);   // the old one finishes last
        h.DrainUi(2);
        Assert.Equal(new[] { 20 }, h.Applied);
    }

    [Fact]
    public void Refresh_now_on_a_computed_gate_applies_at_once()
    {
        var h = new ComputedHarness { Source = 3 };
        h.Gate.RefreshNow();
        Assert.Equal(new[] { 30 }, h.Applied);
        Assert.Empty(h.Jobs);
    }

    [Fact]
    public void A_failed_build_is_reported_once_and_retried_only_on_the_next_request()
    {
        var h = new ComputedHarness { Source = 1 };
        var reported = h.Reported(() =>
        {
            h.Gate.SetShown(true);
            h.RunBackground();
            h.Fail(0);
            h.DrainUi(1);
            Assert.Empty(h.Applied);
            Assert.True(h.Gate.IsStale);           // the next request or show tries again…
            Assert.True(h.Gate.IsIdle);
            Assert.Empty(h.Background);             // …but nothing re-queues by itself

            h.Gate.Request();                        // fails the same way: not reported again
            h.RunBackground();
            h.Fail(1);
            h.DrainUi(1);

            h.Gate.Request();                        // a success clears the failure
            h.RunBackground();
            h.Finish(2);
            h.DrainUi(1);
            Assert.Equal(new[] { 10 }, h.Applied);
            Assert.False(h.Gate.IsStale);

            h.Gate.Request();                        // so a new failure is reported again
            h.RunBackground();
            h.Fail(3);
            h.DrainUi(1);
        });
        Assert.Equal(4, h.Jobs.Count);
        Assert.Equal(2, reported.Count);
        Assert.Contains("invented build failure", reported[0]);
    }

    [Fact]
    public void A_throwing_prepare_is_reported_and_does_not_leave_the_gate_busy()
    {
        var h = new ComputedHarness { Source = 1 };
        var reported = h.Reported(() =>
        {
            h.Gate.SetShown(true);
            h.RunBackground();                       // job 0 runs
            h.PrepareThrows = true;
            h.Gate.Request();
            h.RunBackground();                       // its replacement cannot even be prepared
            Assert.Single(h.Jobs);
            Assert.True(h.Gate.IsIdle);
            Assert.True(h.Gate.IsStale);

            h.Finish(0);                             // the superseded job's result is dropped
            h.DrainUi(1);
            Assert.Empty(h.Applied);

            h.PrepareThrows = false;
            h.Gate.Request();
            h.RunBackground();
            h.Finish(1);
            h.DrainUi(1);
        });
        Assert.Equal(new[] { 10 }, h.Applied);
        Assert.Contains("invented prepare failure", Assert.Single(reported));
    }

    [Fact]
    public void A_request_after_the_current_build_lets_it_finish_then_builds_once_more()
    {
        var h = new ComputedHarness { Source = 1 };
        h.Gate.SetShown(true);
        h.RunBackground();
        h.Source = 2;
        for (int i = 0; i < 3; i++) h.Gate.RequestAfterCurrent();
        Assert.Empty(h.Background);                  // the running build is not cancelled
        h.Finish(0);
        h.DrainUi(1);
        Assert.Equal(new[] { 10 }, h.Applied);       // its result is shown…
        h.RunBackground();
        Assert.Equal(2, h.Jobs.Count);               // …and one more build follows for the newer state
        h.Finish(1);
        h.DrainUi(1);
        Assert.Equal(new[] { 10, 20 }, h.Applied);
        Assert.Empty(h.Background);
    }

    [Fact]
    public void A_request_after_a_build_that_fails_still_builds_once_more_but_does_not_loop()
    {
        var h = new ComputedHarness { Source = 1 };
        h.Reported(() =>
        {
            h.Gate.SetShown(true);
            h.RunBackground();
            h.Source = 2;
            h.Gate.RequestAfterCurrent();
            h.Fail(0);
            h.DrainUi(1);
            h.RunBackground();
            Assert.Equal(2, h.Jobs.Count);           // the newer state is still built
            h.Fail(1);
            h.DrainUi(1);
            h.RunBackground();
            Assert.Equal(2, h.Jobs.Count);           // a failure alone does not build again
        });
        Assert.True(h.Gate.IsStale);
    }

    [Fact]
    public void A_request_after_the_current_one_while_a_rebuild_is_only_queued_is_not_lost()
    {
        var h = new ComputedHarness { Source = 1 };
        h.Gate.SetShown(true);
        h.RunBackground();
        h.Finish(0);
        h.DrainUi(1);
        h.Gate.Request();                            // queued…
        h.Gate.RefreshNow();                         // …then an explicit refresh builds at once
        Assert.Equal(new[] { 10, 10 }, h.Applied);
        h.Source = 3;
        h.Gate.RequestAfterCurrent();                // a change before the queued run
        h.RunBackground();
        Assert.Equal(2, h.Jobs.Count);
        h.Finish(1);
        h.DrainUi(1);
        Assert.Equal(30, h.Applied[^1]);
    }

    [Fact]
    public void Refresh_now_while_a_build_runs_drops_the_late_result()
    {
        var h = new ComputedHarness { Source = 1 };
        h.Gate.SetShown(true);
        h.RunBackground();
        h.Source = 2;
        h.Gate.RefreshNow();
        Assert.Equal(new[] { 20 }, h.Applied);
        Assert.True(h.Gate.IsIdle);
        h.Jobs[0].SetResult(10);
        h.DrainUi(1);
        Assert.Equal(new[] { 20 }, h.Applied);
    }

    [Fact]
    public void Refresh_now_that_throws_leaves_the_panel_stale()
    {
        var h = new ComputedHarness { PrepareThrows = true };
        Assert.Throws<InvalidOperationException>(() => h.Gate.RefreshNow());
        Assert.True(h.Gate.IsStale);
    }

    [Fact]
    public void The_log_keeps_whole_newest_lines_when_trimmed()
    {
        var sb = new StringBuilder();
        for (int i = 0; i < 100; i++) sb.Append("line ").Append(i.ToString("D3")).Append('\n');   // 9 chars a line
        LogViewModel.TrimToNewest(sb, 50);
        var text = sb.ToString();
        Assert.True(text.Length <= 50);
        Assert.StartsWith("line ", text);
        Assert.EndsWith("line 099\n", text);
    }

    [Fact]
    public void Git_snapshots_with_the_same_content_are_the_same_state()
    {
        static GitSnapshot Snap(params GitFileEntry[] entries)
        {
            var status = new RepoStatus(new GitBranchInfo("main", "abc", null, 0, 0), entries);
            return new GitSnapshot(GitRepoState.Ready, "/w", null, status, GitStatusIndex.Empty);
        }
        var a = Snap(new GitFileEntry("a.th", GitFileState.Modified, '.', 'M'));
        var b = Snap(new GitFileEntry("a.th", GitFileState.Modified, '.', 'M'));
        var c = Snap(new GitFileEntry("a.th", GitFileState.Added, 'A', '.'));
        Assert.True(GitService.SameState(a, b));
        Assert.False(GitService.SameState(a, c));
        Assert.False(GitService.SameState(a, a with { Status = a.Status with { Branch = new GitBranchInfo("main", "abd", null, 0, 0) } }));
    }

    [Theory]
    [InlineData("/w/.git/objects/ab/cdef", true)]
    [InlineData("/w/.git/index.lock", true)]
    [InlineData("/w/sub/.git/HEAD", true)]
    [InlineData("/w/cave/main.th", false)]
    [InlineData("/w/.gitignore", false)]
    [InlineData("/w/x.git/a.th", false)]
    public void The_project_watcher_ignores_files_inside_git_folders(string path, bool ignored) =>
        Assert.Equal(ignored, WorkspaceSessionService.IsInsideGitDir(path));
}
