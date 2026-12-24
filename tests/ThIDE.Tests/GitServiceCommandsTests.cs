// The Mapiah link's git questions go through the git service: git runs only where the user allowed it,
// in the repository's folder, and never for a file outside the repository.

using System.Text;
using Therion.Build.Automation;
using Therion.Vcs;
using ThIDE.Services;

namespace ThIDE.Tests;

public sealed class GitServiceCommandsTests
{
    private static readonly string Top = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "thide-gsc", "area"));
    private static readonly string Root = Path.Combine(Top, "cave");

    private sealed class Spy : IGitProcessStarter
    {
        // Runs start on the service's own threads, also while a test reads the list.
        public readonly System.Collections.Concurrent.ConcurrentQueue<ProcessSpec> Started = new();
        public Task<GitResult> StartAsync(ProcessSpec spec, CancellationToken ct)
        {
            Started.Enqueue(spec);
            return Task.FromResult(new GitResult(0, Encoding.UTF8.GetBytes("@@ -1 +1 @@\n"), ""));
        }
    }

    private sealed class Git(GitRunner? runner) : IGitService
    {
        public GitSnapshot Current { get; set; } = GitSnapshot.Nothing;
        public event EventHandler? Changed { add { } remove { } }
        public void RequestRefresh(bool refreshIndex = false) { }
        public Task<GitSnapshot> RefreshAsync(bool refreshIndex = false) => Task.FromResult(Current);
        public Task AllowGitHereAsync() => Task.CompletedTask;
        public Task<HeadVersion> ReadHeadVersionAsync(string fullPath, CancellationToken ct = default) => Task.FromResult(new HeadVersion(false, ""));
        public Task<GitRunner?> GetRunnerAsync() => Task.FromResult(runner);
    }

    private static GitSnapshot Ready(GitRepoState state = GitRepoState.Ready)
    {
        var g = Path.Combine(Top, ".git");
        var repo = new GitRepository(Root, Top, g, g, "MH", "RM", "RA", "CP", "RV");
        var status = new RepoStatus(GitBranchInfo.Unknown, []);
        return new GitSnapshot(state, Root, repo, status, new GitStatusIndex(Top, status));
    }

    private static readonly string[] Diff = ["diff", "-U0", "HEAD", "--", "plan.th2"];

    [Fact]
    public async Task Runs_in_the_repository_folder_when_git_is_allowed()
    {
        var spy = new Spy();
        var git = new Git(new GitRunner("git", _ => true, spy) { LongPaths = false }) { Current = Ready() };

        var answer = await GitServiceCommands.Runner(git)(Path.Combine(Top, "sketches"), Diff, CancellationToken.None);

        Assert.Equal((0, "@@ -1 +1 @@\n"), answer);
        var spec = Assert.Single(spy.Started);
        var args = string.Join(' ', spec.Args);
        Assert.Contains(Root, args);
        Assert.EndsWith("diff -U0 HEAD -- plan.th2", args);
    }

    [Fact]
    public async Task Starts_no_git_where_git_is_not_allowed()
    {
        var spy = new Spy();
        var git = new Git(new GitRunner("git", _ => false, spy)) { Current = Ready() };
        Assert.Null(await GitServiceCommands.Runner(git)(Root, Diff, CancellationToken.None));

        git.Current = Ready(GitRepoState.NotAllowed);
        Assert.Null(await GitServiceCommands.Runner(git)(Root, Diff, CancellationToken.None));
        Assert.Empty(spy.Started);
    }

    [Fact]
    public async Task Starts_no_git_for_a_file_outside_the_repository()
    {
        var spy = new Spy();
        var git = new Git(new GitRunner("git", _ => true, spy)) { Current = Ready() };
        var outside = Path.Combine(Path.GetDirectoryName(Top)!, "elsewhere");

        Assert.Null(await GitServiceCommands.Runner(git)(outside, Diff, CancellationToken.None));
        Assert.Null(await GitServiceCommands.Runner(git)(Top + "-sibling", Diff, CancellationToken.None));
        Assert.Empty(spy.Started);
    }

    [Fact]
    public async Task Without_a_git_service_there_is_no_answer() =>
        Assert.Null(await GitServiceCommands.None(Root, Diff, CancellationToken.None));
}
