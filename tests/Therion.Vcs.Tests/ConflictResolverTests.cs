// ConflictResolver without git: what each unmerged status code means, which command each choice runs,
// and what is refused before git is asked. Invented paths and text.

using System.Text;

namespace Therion.Vcs.Tests;

public sealed class ConflictResolverTests
{
    private static readonly string Top = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "thide-resolver", "area"));
    private static readonly string Project = Path.Combine(Top, "cave");

    private sealed class FakeConflictGit : IGitConflictOperations
    {
        public readonly List<string> Calls = [];
        public RepoStatus Status = new(new GitBranchInfo("main", "abc1234def", "origin/main", 1, 1), [], GitOperation.Merge);
        public GitOpResult Result = GitOpResult.Ok;
        public readonly Dictionary<int, byte[]> Stages = new();

        public Task<RepoStatus> StatusAsync(CancellationToken ct) => Task.FromResult(Status);
        public Task<GitOpResult> CheckoutSideAsync(string path, ConflictSide side, CancellationToken ct) { Calls.Add($"checkout-{side}:{path}"); return Task.FromResult(Result); }
        public Task<GitOpResult> RemoveAsync(string path, CancellationToken ct) { Calls.Add("rm:" + path); return Task.FromResult(Result); }
        public Task<GitOpResult> StageAsync(IReadOnlyList<string> paths, CancellationToken ct) { Calls.Add("add:" + string.Join(",", paths)); return Task.FromResult(Result); }
        public Task<GitOpResult> CommitMergeAsync(CancellationToken ct) { Calls.Add("commit"); return Task.FromResult(Result); }
        public bool Staged = true;
        public Task<bool> HasStagedChangesAsync(CancellationToken ct) { Calls.Add("staged?"); return Task.FromResult(Staged); }
        public Task<GitOpResult> QuitRevertAsync(CancellationToken ct) { Calls.Add("quit-revert"); return Task.FromResult(Result); }
        public Task<byte[]?> ShowStageAsync(string path, int stage, CancellationToken ct) =>
            Task.FromResult(Stages.TryGetValue(stage, out var b) ? b : null);
        /// <summary>conflict-marker-size by path; the others get git's default.</summary>
        public readonly Dictionary<string, int> MarkerSizes = new();
        public Task<IReadOnlyDictionary<string, int>> ConflictMarkerSizesAsync(IReadOnlyCollection<string> paths, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<string, int>>(paths.ToDictionary(p => p, p => MarkerSizes.TryGetValue(p, out var n) ? n : 7));
    }

    private static GitFileEntry U(string path, char x, char y) => new(path, GitFileState.Conflicted, x, y);

    private readonly FakeConflictGit _git = new();
    private readonly Dictionary<string, byte[]> _disk = new();

    private ConflictResolver Resolver() => new(_git, new SyncScope(Top, Project), p => _disk.TryGetValue(p, out var b) ? b : null);

    private void OnDisk(string repoPath, string text) => _disk[GitChangeGroups.FullPath(Top, repoPath)] = Encoding.UTF8.GetBytes(text);

    [Theory]
    [InlineData('U', 'U', ConflictKind.BothModified, true, true)]
    [InlineData('A', 'A', ConflictKind.BothAdded, true, true)]
    [InlineData('U', 'D', ConflictKind.DeletedByThem, true, false)]
    [InlineData('D', 'U', ConflictKind.DeletedByUs, false, true)]
    [InlineData('D', 'D', ConflictKind.BothDeleted, false, false)]
    [InlineData('A', 'U', ConflictKind.AddedByUs, true, false)]
    [InlineData('U', 'A', ConflictKind.AddedByThem, false, true)]
    public void Each_unmerged_code_says_which_sides_have_the_file(char x, char y, ConflictKind kind, bool mine, bool theirs)
    {
        Assert.Equal(kind, ConflictResolver.KindOf(U("a.th", x, y)));
        Assert.Equal(mine, ConflictResolver.HasVersion(kind, ConflictSide.Mine));
        Assert.Equal(theirs, ConflictResolver.HasVersion(kind, ConflictSide.Theirs));
    }

    [Fact]
    public async Task A_side_with_the_file_is_checked_out_and_a_side_that_deleted_it_removes_it()
    {
        var file = U("cave/a.th", 'U', 'D');

        var keep = await Resolver().TakeSideAsync(file, ConflictSide.Mine);
        var delete = await Resolver().TakeSideAsync(file, ConflictSide.Theirs);

        Assert.Equal(["checkout-Mine:cave/a.th", "rm:cave/a.th"], _git.Calls);
        Assert.Equal([Path.Combine(Project, "a.th")], keep.ChangedPaths);
        Assert.Equal(ConflictOutcome.Done, delete.Outcome);
    }

    [Fact]
    public async Task Git_s_failure_is_reported_in_its_words()
    {
        _git.Result = new GitOpResult(false, "error: path 'cave/a.th' does not have our version");
        var r = await Resolver().TakeSideAsync(U("cave/a.th", 'U', 'U'), ConflictSide.Mine);
        Assert.Equal(ConflictOutcome.Failed, r.Outcome);
        Assert.Contains("does not have our version", r.Message);
        Assert.Empty(r.ChangedPaths);
    }

    [Fact]
    public async Task Mark_resolved_is_refused_while_markers_remain_and_git_is_not_asked()
    {
        OnDisk("cave/a.th", "<<<<<<< HEAD\na\n=======\nb\n>>>>>>> x\n<<<<<<< HEAD\nc\n=======\nd\n>>>>>>> x\n");

        var r = await Resolver().MarkResolvedAsync(U("cave/a.th", 'U', 'U'));

        Assert.Equal(ConflictOutcome.MarkersRemain, r.Outcome);
        Assert.Equal(2, r.MarkerBlocks);
        Assert.Empty(_git.Calls);

        Assert.Equal(ConflictOutcome.Done, (await Resolver().MarkResolvedAsync(U("cave/a.th", 'U', 'U'), evenWithMarkers: true)).Outcome);
        Assert.Equal(["add:cave/a.th"], _git.Calls);
    }

    [Fact]
    public async Task Mark_resolved_stages_a_clean_file_or_one_the_user_deleted()
    {
        OnDisk("cave/a.th", "survey a\nendsurvey\n");
        await Resolver().MarkResolvedAsync(U("cave/a.th", 'U', 'U'));
        await Resolver().MarkResolvedAsync(U("cave/gone.th", 'U', 'D'));
        Assert.Equal(["add:cave/a.th", "add:cave/gone.th"], _git.Calls);
    }

    [Fact]
    public async Task Finish_needs_a_merge_and_no_file_in_conflict()
    {
        _git.Status = _git.Status with { Operation = GitOperation.None };
        Assert.Equal(ConflictOutcome.NotMerging, (await Resolver().FinishAsync()).Outcome);

        _git.Status = _git.Status with { Operation = GitOperation.Merge, Entries = [U("cave/b.th", 'U', 'U'), U("cave/a.th", 'U', 'U')] };
        var remain = await Resolver().FinishAsync();
        Assert.Equal(ConflictOutcome.ConflictsRemain, remain.Outcome);
        Assert.Equal(["cave/a.th", "cave/b.th"], remain.Files);
        Assert.Empty(_git.Calls);

        _git.Status = _git.Status with { Entries = [] };
        Assert.Equal(ConflictOutcome.Done, (await Resolver().FinishAsync()).Outcome);
        Assert.Equal(["commit"], _git.Calls);
    }

    [Fact]
    public async Task The_list_describes_each_file_from_its_code_and_its_bytes()
    {
        _git.Status = _git.Status with
        {
            Entries =
            [
                U("cave/a.th", 'U', 'U'),
                U("cave/scan.png", 'U', 'U'),
                U("cave/gone.th", 'D', 'U'),
                new GitFileEntry("cave/b.th", GitFileState.Modified, '.', 'M'),
            ],
        };
        OnDisk("cave/a.th", "survey a\n<<<<<<< HEAD\nx\n=======\ny\n>>>>>>> z\nendsurvey\n");
        _disk[GitChangeGroups.FullPath(Top, "cave/scan.png")] = [0x89, 0x50, 0, 1, 2];

        var files = await Resolver().ListAsync();

        Assert.Equal(["cave/a.th", "cave/gone.th", "cave/scan.png"], files.Select(f => f.Path));
        Assert.Equal((1, true, false, true), (files[0].MarkerBlocks, files[0].HasMarkers, files[0].IsBinary, files[0].CanEdit));
        Assert.Equal((ConflictKind.DeletedByUs, false, true), (files[1].Kind, files[1].OnDisk, files[1].IsDeletion));
        Assert.Equal((true, false), (files[2].IsBinary, files[2].CanEdit));
    }

    [Fact]
    public async Task The_three_versions_come_from_stages_one_two_and_three()
    {
        _git.Stages[1] = [1];
        _git.Stages[3] = [3];
        var v = await Resolver().ReadVersionsAsync("cave/a.th");
        Assert.Equal([1], v.Ancestor);
        Assert.Null(v.Mine);
        Assert.Equal([3], v.Theirs);
    }

    [Fact]
    public void Binary_is_a_NUL_in_the_first_8000_bytes_as_git_decides()
    {
        Assert.True(ConflictResolver.LooksBinary([1, 2, 0, 4]));
        Assert.False(ConflictResolver.LooksBinary(Encoding.UTF8.GetBytes("survey a\n")));
        var late = new byte[9000];
        Array.Fill(late, (byte)'a');
        late[8500] = 0;
        Assert.False(ConflictResolver.LooksBinary(late));
    }

    [Fact]
    public async Task Markers_are_looked_for_at_the_size_the_file_s_attribute_sets()
    {
        const string text = "survey a\n<<<<<<<<<< HEAD\n  1 2 3.0 0 0\n==========\n  1 2 4.0 0 0\n>>>>>>>>>> theirs\nendsurvey\n";
        _git.Status = _git.Status with { Entries = [U("cave/long.th", 'U', 'U'), U("cave/short.th", 'U', 'U')] };
        _git.MarkerSizes["cave/long.th"] = 10;
        OnDisk("cave/long.th", text);
        OnDisk("cave/short.th", text);

        var files = await Resolver().ListAsync();
        Assert.Equal(1, files.Single(f => f.Path == "cave/long.th").MarkerBlocks);
        // At git's default size those lines are not markers.
        Assert.False(files.Single(f => f.Path == "cave/short.th").HasMarkers);

        var refused = await Resolver().MarkResolvedAsync(U("cave/long.th", 'U', 'U'));
        Assert.Equal(ConflictOutcome.MarkersRemain, refused.Outcome);
        Assert.Equal(ConflictOutcome.Done, (await Resolver().MarkResolvedAsync(U("cave/short.th", 'U', 'U'))).Outcome);
    }
}
