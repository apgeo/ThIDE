// GitService with a spy in place of git: what it shows in each situation, and that no git process
// starts in a folder where git is not allowed (only a file check for .git runs there).

using System.Text;
using Therion.Build.Automation;
using Therion.Processing.Abstractions;
using Therion.Vcs;
using ThIDE.Services;

namespace ThIDE.Tests;

public sealed class GitServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thide-gitsvc-" + Guid.NewGuid().ToString("N"));
    private readonly string _root;
    private readonly WorkspaceTrustService _permission;

    public GitServiceTests()
    {
        _root = Path.Combine(_dir, "cave");
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        _permission = new WorkspaceTrustService(Path.Combine(_dir, "trust.json"));
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private sealed class Locator(ToolInfo? tool) : IExternalToolLocator
    {
        public int Calls;
        public ValueTask<ToolInfo?> FindAsync(string toolId, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            return ValueTask.FromResult(toolId == "git" ? tool : null);
        }
    }

    /// <summary>Answers rev-parse, status and show the way git would for <c>_root</c>.</summary>
    private sealed class Spy(string root) : IGitProcessStarter
    {
        // Runs start on the service's own threads, also while a test reads the list.
        public readonly System.Collections.Concurrent.ConcurrentQueue<ProcessSpec> Started = new();
        public string Status = "# branch.oid 0123456789abcdef0123456789abcdef01234567\0# branch.head main\0";
        public byte[] Show = [];

        public Task<GitResult> StartAsync(ProcessSpec spec, CancellationToken ct)
        {
            Started.Enqueue(spec);
            var args = spec.Args;
            byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);
            if (args.Contains("rev-parse"))
            {
                var g = Path.Combine(root, ".git");
                return Ok(Utf8(string.Join('\n', root, g, g, Path.Combine(g, "MERGE_HEAD"), Path.Combine(g, "rebase-merge"),
                    Path.Combine(g, "rebase-apply"), Path.Combine(g, "CHERRY_PICK_HEAD"), Path.Combine(g, "REVERT_HEAD")) + "\n"));
            }
            if (args.Contains("status")) return Ok(Utf8(Status));
            if (args.Contains("show")) return Ok(Show);
            return Task.FromResult(new GitResult(1, [], "unexpected"));
        }

        private static Task<GitResult> Ok(byte[] output) => Task.FromResult(new GitResult(0, output, ""));
    }

    private static readonly ToolInfo Git = new("git", "/opt/test/git", "2.53.0", "test");

    private GitService Service(Spy spy, ToolInfo? tool = null) =>
        new(_permission, new Locator(tool ?? Git), session: null, log: null, overrides: null, starter: spy);

    private async Task<GitSnapshot> Open(GitService service, string? root = null)
    {
        service.SetRoot(root ?? _root);
        return await service.RefreshAsync();
    }

    [Fact]
    public async Task A_repository_where_git_is_not_allowed_offers_to_allow_it_and_starts_no_git()
    {
        var spy = new Spy(_root);
        using var service = Service(spy);

        var snap = await Open(service);

        Assert.Equal(GitRepoState.NotAllowed, snap.State);
        Assert.Empty(spy.Started);
    }

    [Fact]
    public async Task A_folder_with_no_repository_shows_nothing_and_starts_no_git()
    {
        var plain = Path.Combine(_dir, "plain");
        Directory.CreateDirectory(plain);
        _permission.AllowGit(plain);
        var spy = new Spy(plain);
        using var service = Service(spy);

        // The temp folder may itself sit inside a repository on a developer machine; only a
        // folder with no .git at or above it is "no repository".
        var snap = await Open(service, plain);

        if (GitRepository.FindMarker(plain) is null)
        {
            Assert.Equal(GitRepoState.None, snap.State);
            Assert.Empty(spy.Started);
        }
    }

    [Fact]
    public async Task Once_allowed_the_status_is_read()
    {
        var spy = new Spy(_root);
        spy.Status += "1 .M N... 100644 100644 100644 1111111111111111111111111111111111111111 1111111111111111111111111111111111111111 survey.th\0";
        using var service = Service(spy);
        await Open(service);

        await service.AllowGitHereAsync();
        var snap = service.Current;

        Assert.True(_permission.IsGitAllowed(_root));
        Assert.Equal(GitRepoState.Ready, snap.State);
        Assert.Equal("main", snap.Status.Branch.Head);
        Assert.Equal(GitFileState.Modified, snap.Index.StateOf(Path.Combine(_root, "survey.th")));
        Assert.All(spy.Started, s => Assert.Equal(["-C", Path.GetFullPath(_root)], s.Args.Take(2)));
    }

    [Fact]
    public async Task Withdrawing_the_answer_stops_git_again()
    {
        _permission.AllowGit(_root);
        var spy = new Spy(_root);
        using var service = Service(spy);
        Assert.Equal(GitRepoState.Ready, (await Open(service)).State);

        _permission.DisallowGit(_root);
        int before = spy.Started.Count;   // read now: a refresh of the opening may still have run until here
        var snap = await service.RefreshAsync();

        Assert.Equal(GitRepoState.NotAllowed, snap.State);
        Assert.Equal(before, spy.Started.Count);
    }

    [Fact]
    public async Task Missing_git_is_reported()
    {
        _permission.AllowGit(_root);
        var spy = new Spy(_root);
        using var service = new GitService(_permission, new Locator(null), session: null, log: null, overrides: null, starter: spy);

        Assert.Equal(GitRepoState.GitMissing, (await Open(service)).State);
        Assert.Empty(spy.Started);
    }

    [Fact]
    public async Task A_git_older_than_the_minimum_is_reported_and_not_run()
    {
        _permission.AllowGit(_root);
        var spy = new Spy(_root);
        using var service = Service(spy, new ToolInfo("git", "/opt/test/git", "2.17.1", "test"));

        var snap = await Open(service);

        Assert.Equal(GitRepoState.GitTooOld, snap.State);
        Assert.Equal("2.17.1", snap.GitVersionText);
        Assert.Empty(spy.Started);
    }

    [Fact]
    public async Task The_last_commit_version_is_decoded_like_the_editor_decodes_files()
    {
        _permission.AllowGit(_root);
        var spy = new Spy(_root)
        {
            // An ISO-8859-2 file: 0xBA is "ş" there, and not valid UTF-8.
            Show = [.. Encoding.ASCII.GetBytes("encoding iso8859-2\nsurvey pe"), 0xBA, .. Encoding.ASCII.GetBytes("tera\n")],
        };
        spy.Status += "1 .M N... 100644 100644 100644 1111111111111111111111111111111111111111 1111111111111111111111111111111111111111 cave.th\0";
        using var service = Service(spy);
        await Open(service);

        var head = await service.ReadHeadVersionAsync(Path.Combine(_root, "cave.th"));

        Assert.True(head.Found);
        Assert.Contains("peştera", head.Text);
        Assert.Contains(spy.Started, s => s.Args.Contains("HEAD:cave.th"));
    }

    [Fact]
    public async Task A_renamed_file_is_compared_with_its_old_path()
    {
        _permission.AllowGit(_root);
        var spy = new Spy(_root) { Show = Encoding.UTF8.GetBytes("old\n") };
        spy.Status += "2 R. N... 100644 100644 100644 1111111111111111111111111111111111111111 1111111111111111111111111111111111111111 R100 new.th\0old.th\0";
        using var service = Service(spy);
        await Open(service);

        await service.ReadHeadVersionAsync(Path.Combine(_root, "new.th"));

        Assert.Contains(spy.Started, s => s.Args.Contains("HEAD:old.th"));
    }

    [Fact]
    public void Git_dir_files_that_matter_are_recognised()
    {
        var g = Path.Combine("x", ".git");
        Assert.True(GitService.IsInterestingGitFile(Path.Combine(g, "HEAD")));
        Assert.True(GitService.IsInterestingGitFile(Path.Combine(g, "index")));
        Assert.True(GitService.IsInterestingGitFile(Path.Combine(g, "refs", "heads", "main")));
        Assert.True(GitService.IsInterestingGitFile(Path.Combine(g, "MERGE_HEAD")));
        Assert.False(GitService.IsInterestingGitFile(Path.Combine(g, "objects", "ab", "cdef")));
        Assert.False(GitService.IsInterestingGitFile(Path.Combine(g, "index.lock")));
    }
}
