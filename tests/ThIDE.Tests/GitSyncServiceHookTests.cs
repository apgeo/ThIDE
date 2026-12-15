// The SyncFinished hooks: a Sync, Pull or Push that ends tells the hooks how it ended and the commit
// range it moved HEAD over; a pull that changed the project's hooks, and that the user declined to
// trust again, leaves the project's hooks out without asking twice. Real git on throw-away
// repositories with invented content.

using Therion.Build.Automation;
using Therion.Vcs;
using ThIDE.Services;

namespace ThIDE.Tests;

public sealed partial class GitSyncServiceTests
{
    /// <summary>Records what would run, and runs nothing.</summary>
    private sealed class RecordingHooks : IScriptHookService
    {
        public readonly List<(HookContext Context, bool ProjectHooks)> Fired = [];
        public void Run(ScriptHookEvent ev, string? filePath = null) { }
        public void Fire(HookContext context, bool projectHooks = true) => Fired.Add((context, projectHooks));
        public Task RunAsync(HookContext context, bool projectHooks, CancellationToken ct = default) => Task.CompletedTask;
        public Func<string, HookContext, Task>? RunTask { get; set; }
    }

    [GitFactHere]
    public async Task A_pull_that_brings_commits_in_fires_SyncFinished_with_the_range()
    {
        var (_, a, b) = Team();
        var before = Git(b, "rev-parse", "HEAD").Trim();
        Write(a, "index.th", "survey cave\n# more\nendsurvey\n");
        Git(a, "commit", "-q", "-am", "More");
        Git(a, "push", "-q");
        var after = Git(a, "rev-parse", "HEAD").Trim();
        var runner = RealRunner();
        var git = new FakeGitService(runner) { Current = await SnapshotAsync(runner, b) };
        var hooks = new RecordingHooks();

        await Service(git, hooks: hooks).PullAsync();

        var (ctx, project) = Assert.Single(hooks.Fired);
        Assert.Equal(HookEvent.SyncFinished, ctx.Event);
        Assert.Equal(b, ctx.WorkspaceRoot);
        Assert.True(project);
        Assert.Equal(new GitSyncOutcome("pull", true, "done", before, after), ctx.Sync);
        Assert.True(ctx.Sync!.Changed);
    }

    [GitFactHere]
    public async Task A_push_with_nothing_to_push_succeeds_and_keeps_head()
    {
        var (_, _, b) = Team();
        var head = Git(b, "rev-parse", "HEAD").Trim();
        var runner = RealRunner();
        var git = new FakeGitService(runner) { Current = await SnapshotAsync(runner, b) };
        var hooks = new RecordingHooks();

        await Service(git, hooks: hooks).PushAsync();

        var sync = Assert.Single(hooks.Fired).Context.Sync;
        Assert.Equal(new GitSyncOutcome("push", true, "done", head, head), sync);
        Assert.False(sync!.Changed);
    }

    [GitFactHere]
    public async Task A_sync_left_in_conflict_fires_SyncFinished_as_failed()
    {
        var (_, a, b) = Team();
        Write(a, "index.th", "survey cave\n# from a\nendsurvey\n");
        Git(a, "commit", "-q", "-am", "A");
        Git(a, "push", "-q");
        Write(b, "index.th", "survey cave\n# from b\nendsurvey\n");
        Git(b, "commit", "-q", "-am", "B");
        _dialogs.AbortOnConflict = true;
        var runner = RealRunner();
        var git = new FakeGitService(runner) { Current = await SnapshotAsync(runner, b) };
        var hooks = new RecordingHooks();

        await Service(git, hooks: hooks).SyncAsync();

        var sync = Assert.Single(hooks.Fired).Context.Sync!;
        Assert.Equal("sync", sync.Operation);
        Assert.False(sync.Succeeded);
        Assert.Equal("conflicts", sync.Outcome);
    }

    [GitFactHere]
    public async Task A_pull_whose_new_hooks_were_not_trusted_again_leaves_the_project_hooks_out()
    {
        var (_, a, b) = Team();
        Write(a, ".thide/hooks.json", "{ \"hooks\": [ { \"event\": \"SyncFinished\", \"command\": \"echo hi\" } ] }\n");
        Git(a, "add", "-A");
        Git(a, "commit", "-q", "-m", "Hook");
        Git(a, "push", "-q");
        _trust.Trust(b);
        _dialogs.Retrust = false;
        var runner = RealRunner();
        var git = new FakeGitService(runner) { Current = await SnapshotAsync(runner, b) };
        var hooks = new RecordingHooks();

        await Service(git, hooks: hooks).PullAsync();

        var (ctx, project) = Assert.Single(hooks.Fired);
        Assert.True(ctx.Sync!.Succeeded);
        Assert.False(project);
        Assert.Equal(TrustState.Untrusted, _trust.Get(b));
    }

    [GitFactHere]
    public async Task Fetch_and_commit_fire_no_SyncFinished_and_hooks_turned_off_fire_nothing()
    {
        var (_, _, b) = Team();
        var runner = RealRunner();
        var git = new FakeGitService(runner) { Current = await SnapshotAsync(runner, b) };
        var hooks = new RecordingHooks();
        var service = Service(git, hooks: hooks);

        await service.FetchAsync();
        Assert.Empty(hooks.Fired);

        _settings.Save(_settings.Current with { EnableScriptHooks = false });
        await service.PullAsync();
        Assert.Empty(hooks.Fired);
    }

    [Fact]
    public void Outcomes_are_named_for_hooks_in_camel_case()
    {
        Assert.Equal("done", GitSyncService.HookOutcome(SyncOutcome.Done));
        Assert.Equal("pushRejected", GitSyncService.HookOutcome(SyncOutcome.PushRejected));
        Assert.Equal("signInCancelled", GitSyncService.HookOutcome(SyncOutcome.SignInCancelled));
    }
}
