// What git changes in the project's files is in local history: the edits a discard throws away, and both
// sides of a pull and a switch of branch.

using System.Text;
using Therion.Vcs;
using Therion.Workspace.Editing;
using Therion.Workspace.LocalHistory;

namespace ThIDE.Tests;

public sealed partial class GitSyncServiceTests
{
    /// <summary>The real recorder behind the one method git uses.</summary>
    private sealed class RecordingHistory(string folder, string root) : IAsyncDisposable
    {
        public LocalHistoryRecorder Recorder { get; } = new(new LocalHistoryArchive(folder), () => root,
            () => new LocalHistoryOptions(true, TimeSpan.FromDays(30), 500L << 20, 10L << 20));
        public int Watched;

        public ThIDE.Services.ILocalHistoryService Service()
        {
            Task<IAsyncDisposable>? watch = null;
            return WorkspaceEditServiceTests.Stub<ThIDE.Services.ILocalHistoryService>.Create(
                m => m.Name == "WatchGitAsync" ? watch : null,
                (m, args) =>
                {
                    if (m.Name != "WatchGitAsync") return;
                    Watched++;
                    watch = Recorder.WatchFolderAsync((IReadOnlyCollection<string>)args[0]!, FileChangeCause.Git);
                });
        }

        public async Task<string[]> OfAsync(string path)
        {
            await Recorder.FlushAsync();
            return [.. Recorder.Archive.HistoryOf(path).Select(i => (i.Entry.Before ? "<" : "") + (i.Read() is { } b ? Encoding.UTF8.GetString(b).ReplaceLineEndings("\n") : "-"))];
        }

        public ValueTask DisposeAsync() => Recorder.DisposeAsync();
    }

    [GitFactHere]
    public async Task Discarded_changes_and_deleted_new_files_stay_in_local_history()
    {
        var (_, _, b) = Team();
        Write(b, "index.th", "survey cave\n# not committed\nendsurvey\n");
        Write(b, "new.th", "survey new\nendsurvey\n");
        var runner = RealRunner();
        var git = new FakeGitService(runner) { Current = await SnapshotAsync(runner, b) };
        await using var history = new RecordingHistory(Path.Combine(_dir, "history"), b);
        var service = Service(git);
        service.LocalHistory = history.Service();

        await service.DiscardAsync([.. git.Current.Status.Changes]);

        Assert.Equal("survey cave\nendsurvey\n", File.ReadAllText(Path.Combine(b, "index.th")).ReplaceLineEndings("\n"));
        Assert.Equal(["survey cave\nendsurvey\n", "<survey cave\n# not committed\nendsurvey\n"], await history.OfAsync(Path.Combine(b, "index.th")));
        if (!File.Exists(Path.Combine(b, "new.th")))
            Assert.Equal(["-", "<survey new\nendsurvey\n"], await history.OfAsync(Path.Combine(b, "new.th")));
    }

    [GitFactHere]
    public async Task A_pull_records_both_sides_of_what_it_changed_and_a_fetch_nothing()
    {
        var (_, a, b) = Team();
        Write(a, "index.th", "survey cave\n# from a\nendsurvey\n");
        Git(a, "commit", "-q", "-am", "A");
        Git(a, "push", "-q");
        var runner = RealRunner();
        var git = new FakeGitService(runner) { Current = await SnapshotAsync(runner, b) };
        await using var history = new RecordingHistory(Path.Combine(_dir, "history"), b);
        var service = Service(git);
        service.LocalHistory = history.Service();

        await service.FetchAsync();
        Assert.Equal(0, history.Watched);
        await service.PullAsync();

        Assert.Equal(["survey cave\n# from a\nendsurvey\n", "<survey cave\nendsurvey\n"], await history.OfAsync(Path.Combine(b, "index.th")));
    }
}
