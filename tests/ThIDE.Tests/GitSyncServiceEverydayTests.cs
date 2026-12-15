// GitSyncService's everyday commands with real git on throw-away repositories (a local bare remote,
// two clones): put work aside and bring it back, Sync putting work aside when it is in the way, undo
// refused once the commit is pushed, Add to .gitignore with stop-tracking, and the periodic fetch's
// notice. Invented content only. Skipped without git.

using System.Collections.ObjectModel;
using Therion.Vcs;
using ThIDE.Resources;
using ThIDE.Services;

namespace ThIDE.Tests;

public sealed partial class GitSyncServiceTests
{
    private sealed class Notices : INotificationService
    {
        public readonly List<(string Message, string? Action)> Infos = [];
#pragma warning disable CS0067
        public event EventHandler<AppNotification>? Posted;
        public event EventHandler? UnreadChanged;
#pragma warning restore CS0067
        public ObservableCollection<AppNotification> History { get; } = [];
        public int UnreadCount => 0;
        public void Post(AppNotification notification) { }
        public void Info(string title, string message, string? actionLabel = null, Action? action = null) => Infos.Add((message, actionLabel));
        public void Success(string title, string message, string? actionLabel = null, Action? action = null) { }
        public readonly List<string> Warnings = [];
        public void Warning(string title, string message, string? actionLabel = null, Action? action = null) => Warnings.Add(message);
        public void Error(string title, string message, string? actionLabel = null, Action? action = null) { }
        public void MarkAllRead() { }
        public void Clear() { }
    }

    private GitSyncService Service(IGitService git, INotificationService notices) =>
        new(git, _trust, _trust, _settings, _dialogs, _remotes, session: null, documents: null, log: null,
            probe: new NoProbe(), ops: null, onUi: work => work(), notices);

    private async Task<(FakeGitService Git, GitRunner Runner)> GitFor(string root)
    {
        var runner = RealRunner();
        var git = new FakeGitService(runner) { Current = await SnapshotAsync(runner, root) };
        git.OnRefresh = async () => git.Current = await SnapshotAsync(runner, root);
        return (git, runner);
    }

    [GitFactHere]
    public async Task Work_put_aside_leaves_the_last_commit_and_comes_back_on_restore()
    {
        var (_, a, _) = Team();
        Write(a, "index.th", "survey cave\n# half done\nendsurvey\n");
        Write(a, "new.th", "survey new\nendsurvey\n");
        var (git, _) = await GitFor(a);
        var service = Service(git);

        await service.PutWorkAsideAsync();

        Assert.Equal(Tr.Get("Git_Done_Stashed"), service.LastMessage);
        Assert.Equal("survey cave\nendsurvey\n", File.ReadAllText(Path.Combine(a, "index.th")));
        Assert.False(File.Exists(Path.Combine(a, "new.th")));

        _dialogs.Stash = entries => new StashChoice(entries[0], StashAction.Restore);
        await service.ShowWorkAsideAsync();

        Assert.Contains("stash-list:1", _dialogs.Shown);
        Assert.Equal(Tr.Get("Git_Done_StashRestored"), service.LastMessage);
        Assert.Equal("survey cave\n# half done\nendsurvey\n", File.ReadAllText(Path.Combine(a, "index.th")));
        Assert.True(File.Exists(Path.Combine(a, "new.th")));
        Assert.Equal("", Git(a, "stash", "list").Trim());
    }

    [GitFactHere]
    public async Task Deleting_work_put_aside_asks_first()
    {
        var (_, a, _) = Team();
        Write(a, "index.th", "survey cave\n# half done\nendsurvey\n");
        var (git, _) = await GitFor(a);
        var service = Service(git);
        await service.PutWorkAsideAsync();

        _dialogs.Stash = entries => new StashChoice(entries[0], StashAction.Drop);
        _dialogs.Confirm = false;
        await service.ShowWorkAsideAsync();
        Assert.Single(Git(a, "stash", "list").Trim().Split('\n'));

        _dialogs.Confirm = true;
        await service.ShowWorkAsideAsync();
        Assert.Equal("", Git(a, "stash", "list").Trim());
        Assert.Equal(Tr.Get("Git_Done_StashDropped"), service.LastMessage);
    }

    [GitFactHere]
    public async Task Sync_puts_work_in_the_way_aside_merges_and_brings_it_back()
    {
        var (_, a, b) = Team();
        Write(a, "index.th", "survey cave\nendsurvey\n# from a\n");
        Git(a, "commit", "-q", "-am", "A");
        Git(a, "push", "-q");
        Write(b, "index.th", "# from b\nsurvey cave\nendsurvey\n");   // not committed, and in the way
        var (git, _) = await GitFor(b);
        _dialogs.Overwrite = OverwriteChoice.PutAside;
        _dialogs.Confirm = true;   // bring it back now
        var service = Service(git);

        await service.PullAsync();

        Assert.Contains("overwrite", _dialogs.Shown);
        Assert.Equal("# from b\nsurvey cave\nendsurvey\n# from a\n", File.ReadAllText(Path.Combine(b, "index.th")));
        Assert.Equal(Tr.Get("Git_Done_StashRestored"), service.LastMessage);
        Assert.Equal("", Git(b, "stash", "list").Trim());
    }

    [GitFactHere]
    public async Task Undo_last_commit_keeps_the_changes_and_is_refused_once_pushed()
    {
        var (_, a, _) = Team();
        Write(a, "index.th", "survey cave\n# one\nendsurvey\n");
        Git(a, "commit", "-q", "-am", "One");
        var (git, _) = await GitFor(a);
        var service = Service(git);
        _dialogs.Confirm = true;

        await service.UndoLastCommitAsync();

        Assert.Equal(string.Format(Tr.Get("Git_Done_UndoneFmt"), "One"), service.LastMessage);
        Assert.Equal("Start", Git(a, "log", "-1", "--format=%s").Trim());
        Assert.Equal("survey cave\n# one\nendsurvey\n", File.ReadAllText(Path.Combine(a, "index.th")));

        Git(a, "commit", "-q", "-am", "One again");
        Git(a, "push", "-q");
        await git.RefreshAsync();
        await service.UndoLastCommitAsync();

        Assert.Contains("message:" + Tr.Get("Git_LastCommit_Pushed"), _dialogs.Shown);
        Assert.Equal("One again", Git(a, "log", "-1", "--format=%s").Trim());

        await service.AmendLastCommitAsync();
        Assert.Equal(2, _dialogs.Shown.Count(s => s == "message:" + Tr.Get("Git_LastCommit_Pushed")));
    }

    [GitFactHere]
    public async Task Add_to_gitignore_writes_the_pattern_and_stops_tracking_after_asking()
    {
        var (_, a, _) = Team();
        Write(a, "out/cave.pdf", "%PDF invented\n");
        Git(a, "add", "-A");
        Git(a, "commit", "-q", "-m", "Output");
        var (git, _) = await GitFor(a);
        var service = Service(git);
        _dialogs.Confirm = true;

        await service.AddToGitIgnoreAsync(Path.Combine(a, "out", "cave.pdf"), IgnoreKind.Extension);

        Assert.Contains("*.pdf", File.ReadAllText(Path.Combine(a, ".gitignore")));
        Assert.Contains(_dialogs.Shown, s => s.StartsWith("confirm:", StringComparison.Ordinal) && s.Contains("out/cave.pdf"));
        Assert.Equal(Tr.Plural("Git_Done_Untracked", 1, "*.pdf"), service.LastMessage);
        Assert.Equal("", Git(a, "ls-files", "--", "out").Trim());
        Assert.True(File.Exists(Path.Combine(a, "out", "cave.pdf")));   // still on disk

        await service.AddToGitIgnoreAsync(Path.Combine(a, "out", "other.pdf"), IgnoreKind.Extension);
        Assert.Equal(string.Format(Tr.Get("Git_Ignore_AlreadyFmt"), "*.pdf"), service.LastMessage);
    }

    [GitFactHere]
    public async Task Periodic_fetch_announces_new_commits_once()
    {
        var (_, a, b) = Team();
        Write(a, "index.th", "survey cave\n# 1\nendsurvey\n");
        Git(a, "commit", "-q", "-am", "One");
        Write(a, "index.th", "survey cave\n# 2\nendsurvey\n");
        Git(a, "commit", "-q", "-am", "Two");
        Git(a, "push", "-q");
        var (git, _) = await GitFor(b);
        var notices = new Notices();
        var service = Service(git, notices);

        Assert.Equal(0, await service.PeriodicFetchOnceAsync());   // the setting is off
        _settings.Save(_settings.Current with { GitPeriodicFetch = true });

        Assert.Equal(2, await service.PeriodicFetchOnceAsync());
        Assert.Equal((Tr.Plural("Git_Fetch_NewCommits", 2), Tr.Get("Git_Sync")), Assert.Single(notices.Infos));
        Assert.Equal(0, await service.PeriodicFetchOnceAsync());
        Assert.Single(notices.Infos);
        Assert.Equal("survey cave\nendsurvey\n", File.ReadAllText(Path.Combine(b, "index.th")));   // nothing merged
    }
}
