// Fakes for SyncEngine: a git that keeps a status and lets each test say how each command ends,
// and a user who answers from a script. Every call is logged, so a test can say what never ran.

namespace Therion.Vcs.Tests;

internal sealed class FakeGit : IGitOperations
{
    public readonly List<string> Calls = [];
    public RepoStatus Status = Ready();
    public GitIdentity Identity = new("Ana", "ana@example.invalid");
    public (GitIdentity Identity, bool Local)? WrittenIdentity;
    public IReadOnlyList<GitFileEntry>? Committed;
    public string? CommitMessage;

    public Func<GitOpResult> Commit = () => GitOpResult.Ok;
    public Func<int, GitOpResult> Fetch = _ => GitOpResult.Ok;
    public Func<int, GitOpResult> Merge = _ => GitOpResult.Ok;
    public Func<int, PushResult> Push = _ => new PushResult(PushKind.Pushed, GitOpResult.Ok);
    public Func<GitOpResult> WriteIdentity = () => GitOpResult.Ok;
    public Func<GitOpResult> Abort = () => GitOpResult.Ok;
    public Func<GitOpResult> Discard = () => GitOpResult.Ok;
    public IReadOnlyList<string> Incoming = [];
    public IReadOnlyList<string> MergeChanged = [];
    public IReadOnlyList<string> WorktreeChanged = [];
    public IReadOnlyList<string> Remotes = ["origin"];
    public GitUpstream? Upstream = new("origin", "refs/heads/main", "https://example.invalid/club/cave.git");
    public string Diff = "diff --git a/.thide/hooks.json b/.thide/hooks.json\n";
    public Action<string>? OnCall;

    private int _fetches, _merges, _pushes;

    public static RepoStatus Ready(int ahead = 0, int behind = 0, params GitFileEntry[] entries) =>
        new(new GitBranchInfo("main", "abc1234def", "origin/main", ahead, behind), entries);

    public static GitFileEntry Modified(string path) => new(path, GitFileState.Modified, '.', 'M');
    public static GitFileEntry Untracked(string path) => new(path, GitFileState.Untracked, '?', '?');
    public static GitFileEntry Deleted(string path) => new(path, GitFileState.Deleted, '.', 'D');
    public static GitFileEntry Conflicted(string path) => new(path, GitFileState.Conflicted, 'U', 'U');

    private void Log(string call) { Calls.Add(call); OnCall?.Invoke(call); }

    public int Count(string call) => Calls.Count(c => c == call);

    public Task<RepoStatus> StatusAsync(CancellationToken ct) { Log("status"); return Task.FromResult(Status); }
    public Task<GitIdentity> ReadIdentityAsync(CancellationToken ct) { Log("identity"); return Task.FromResult(Identity); }

    public Task<GitOpResult> WriteIdentityAsync(GitIdentity identity, bool onlyThisRepository, CancellationToken ct)
    {
        Log("write-identity");
        WrittenIdentity = (identity, onlyThisRepository);
        return Task.FromResult(WriteIdentity());
    }

    public Task<GitOpResult> CommitAsync(IReadOnlyList<GitFileEntry> files, string message, CancellationToken ct)
    {
        Log("commit");
        Committed = files;
        CommitMessage = message;
        var r = Commit();
        if (r.Succeeded)
        {
            var left = Status.Entries.Where(e => !files.Any(f => f.Path == e.Path)).ToArray();
            Status = Status with { Entries = left, Branch = Status.Branch with { Ahead = Status.Branch.Ahead + 1 } };
        }
        return Task.FromResult(r);
    }

    public Task<GitOpResult> FetchAsync(IProgress<GitProgress>? progress, bool interactive, CancellationToken ct)
    {
        Log("fetch");
        return Task.FromResult(Fetch(_fetches++));
    }

    public Task<IReadOnlyList<string>> UpstreamChangedPathsAsync(CancellationToken ct) { Log("incoming"); return Task.FromResult(Incoming); }
    public Task<string?> HeadAsync(CancellationToken ct) { Log("head"); return Task.FromResult<string?>("abc1234def"); }

    public Task<GitOpResult> MergeUpstreamAsync(CancellationToken ct)
    {
        Log("merge");
        var r = Merge(_merges++);
        if (r.Succeeded) Status = Status with { Branch = Status.Branch with { Behind = 0, Ahead = Status.Branch.Ahead + 1 } };
        return Task.FromResult(r);
    }

    public Task<IReadOnlyList<string>> IncomingChangedPathsAsync(string revision, CancellationToken ct) { Log("incoming:" + revision); return Task.FromResult(Incoming); }

    public Task<GitOpResult> MergeAsync(string revision, CancellationToken ct)
    {
        Log("merge:" + revision);
        return Task.FromResult(Merge(_merges++));
    }

    public Task<GitOpResult> AbortMergeAsync(CancellationToken ct) { Log("abort"); return Task.FromResult(Abort()); }

    public Func<GitOpResult> CommitMerge = () => GitOpResult.Ok;
    public Task<GitOpResult> CommitMergeAsync(CancellationToken ct)
    {
        Log("commit-merge");
        var r = CommitMerge();
        if (r.Succeeded) Status = new RepoStatus(Status.Branch with { Behind = 0, Ahead = Status.Branch.Ahead + 1 }, []);
        return Task.FromResult(r);
    }
    public Task<GitOpResult> AbortRevertAsync(CancellationToken ct) { Log("abort-revert"); return Task.FromResult(Abort()); }

    public Task<IReadOnlyList<string>> ChangedPathsAsync(string from, string? to, CancellationToken ct)
    {
        Log(to is null ? "changed-worktree" : "changed");
        return Task.FromResult(to is null ? WorktreeChanged : MergeChanged);
    }

    public Task<string> DiffAsync(string from, string to, IReadOnlyList<string> paths, CancellationToken ct) { Log("diff"); return Task.FromResult(Diff); }
    public Task<GitUpstream?> UpstreamAsync(CancellationToken ct) { Log("upstream"); return Task.FromResult(Upstream); }
    public Task<IReadOnlyList<string>> RemotesAsync(CancellationToken ct) { Log("remotes"); return Task.FromResult(Remotes); }
    public Task<string?> RemoteUrlAsync(string remote, CancellationToken ct) { Log("remote-url"); return Task.FromResult<string?>("https://example.invalid/" + remote); }

    public Task<PushResult> PushAsync(GitUpstream upstream, IProgress<GitProgress>? progress, CancellationToken ct)
    {
        Log("push");
        var r = Push(_pushes++);
        if (r.Kind == PushKind.Pushed) Status = Status with { Branch = Status.Branch with { Ahead = 0 } };
        return Task.FromResult(r);
    }

    public Task<PushResult> PublishAsync(string remote, string branch, IProgress<GitProgress>? progress, CancellationToken ct)
    {
        Log("publish:" + remote + ":" + branch);
        return Task.FromResult(Push(_pushes++));
    }

    public Task<GitOpResult> DiscardAsync(IReadOnlyList<string> paths, CancellationToken ct) { Log("discard:" + string.Join(",", paths)); return Task.FromResult(Discard()); }
    public Task<GitOpResult> AddRemoteAsync(string name, string url, CancellationToken ct) { Log("add-remote"); return Task.FromResult(GitOpResult.Ok); }
}

internal sealed class FakeUser : ISyncInteraction
{
    public readonly List<string> Asked = [];
    public bool Save = true;
    public IdentityAnswer? Identity = new(new GitIdentity("Ana", "ana@example.invalid"), false);
    /// <summary>The sheet's answer: by default every ticked file with the suggested message.</summary>
    public Func<CommitSheet, CommitAnswer?> Sheet = s => new CommitAnswer(s.Files.Where(s.IsTicked).Select(f => f.Entry).ToList(), s.SuggestedMessage);
    public CommitSheet? LastSheet;
    public bool PushToPublic = true;
    public bool CheckPublicRemotes { get; set; } = true;
    public readonly HashSet<string> Checked = [];
    public readonly List<SyncStage> Stages = [];

    public Task<bool> SaveAllAsync(CancellationToken ct) { Asked.Add("save"); return Task.FromResult(Save); }
    public Task<IdentityAnswer?> AskIdentityAsync(GitIdentity current, CancellationToken ct) { Asked.Add("identity"); return Task.FromResult(Identity); }

    public Task<CommitAnswer?> ShowCommitSheetAsync(CommitSheet sheet, CancellationToken ct)
    {
        Asked.Add("sheet");
        LastSheet = sheet;
        return Task.FromResult(Sheet(sheet));
    }

    public Task<bool> ConfirmPublicRemoteAsync(string url, CancellationToken ct) { Asked.Add("public:" + url); return Task.FromResult(PushToPublic); }
    public bool WasRemoteChecked(string url) => Checked.Contains(url);
    public void RememberRemoteChecked(string url) => Checked.Add(url);
    public void ReportStage(SyncStage stage) => Stages.Add(stage);
    public IProgress<GitProgress>? Progress => null;

    /// <summary>The last word before each push; null keeps the interface's default (push).</summary>
    public Func<PushPlan, bool>? Push;
    public readonly List<PushPlan> Plans = [];
    public Task<bool> ConfirmPushAsync(PushPlan plan, CancellationToken ct)
    {
        Plans.Add(plan);
        return Task.FromResult(Push?.Invoke(plan) ?? true);
    }

    /// <summary>The pass after a merge stopped on conflicts; null keeps the interface's default (nothing resolved).</summary>
    public Func<IReadOnlyList<string>, Task<IReadOnlyList<string>>>? Resolve;
    public Task<IReadOnlyList<string>> ResolveConflictsAsync(IReadOnlyList<string> files, CancellationToken ct) =>
        Resolve?.Invoke(files) ?? Task.FromResult<IReadOnlyList<string>>([]);
}

internal sealed class FakeProbe(bool? answer) : IPublicRemoteProbe
{
    public int Calls;
    public Task<bool?> IsReadableAnonymouslyAsync(string remoteUrl, CancellationToken ct) { Calls++; return Task.FromResult(answer); }
}
