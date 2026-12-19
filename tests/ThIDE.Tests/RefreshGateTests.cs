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
        public readonly RefreshGate Gate;

        public ComputedHarness() =>
            Gate = RefreshGate.Computed<int>(
                () => { int v = Source; return _ => v * 10; },
                Applied.Add,
                postBackground: Background.Enqueue, onUiThread: () => true, postUi: Ui.Enqueue,
                run: f =>
                {
                    var tcs = new System.Threading.Tasks.TaskCompletionSource<int>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
                    Jobs.Add(tcs); JobBodies.Add(f);
                    return tcs.Task;
                });

        public void Finish(int i) => Jobs[i].SetResult(JobBodies[i]());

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
