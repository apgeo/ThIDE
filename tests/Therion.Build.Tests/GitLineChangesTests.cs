// Which lines of a sketch changed since a git revision: hunk parsing, the added/modified/removed
// ranges, and the reader's quiet failures — with a scripted git, no repository needed.

using Therion.Build.Git;

namespace Therion.Build.Tests;

public sealed class GitLineChangesTests
{
    private const string Diff = """
        diff --git a/plan.th2 b/plan.th2
        index 1111111..2222222 100644
        --- a/plan.th2
        +++ b/plan.th2
        @@ -3,0 +4,2 @@ scrap s1
        +point 1 2 station -name 4
        +point 3 4 station -name 5
        @@ -10 +12 @@ endline
        -line wall
        +line wall -id w1
        @@ -20,3 +21,0 @@
        -a
        -b
        -c
        @@ -0,0 +1 @@
        +encoding utf-8
        """;

    [Fact]
    public void Hunk_headers_are_parsed_with_missing_counts_as_one()
    {
        Assert.Equal(
            [new GitHunk(3, 0, 4, 2), new GitHunk(10, 1, 12, 1), new GitHunk(20, 3, 21, 0), new GitHunk(0, 0, 1, 1)],
            GitDiffParser.ParseHunks(Diff));
    }

    [Fact]
    public void Added_modified_and_removed_ranges_follow_the_new_file()
    {
        var changes = GitDiffParser.ToLineChanges(GitDiffParser.ParseHunks(Diff), newLineCount: 40);
        Assert.Equal(
            [
                new GitLineChange(4, 5, GitLineChangeKind.Added),
                new GitLineChange(12, 12, GitLineChangeKind.Modified),
                new GitLineChange(22, 22, GitLineChangeKind.Removed, 3),   // the line after the deletion
                new GitLineChange(1, 1, GitLineChangeKind.Added),
            ],
            changes);
    }

    [Fact]
    public void A_deletion_at_the_end_marks_the_last_line_and_at_the_top_the_first()
    {
        Assert.Equal([new GitLineChange(10, 10, GitLineChangeKind.Removed, 2)],
            GitDiffParser.ToLineChanges([new GitHunk(11, 2, 10, 0)], newLineCount: 10));
        Assert.Equal([new GitLineChange(1, 1, GitLineChangeKind.Removed, 1)],
            GitDiffParser.ToLineChanges([new GitHunk(1, 1, 0, 0)], newLineCount: 5));
    }

    [Fact]
    public void An_empty_diff_has_no_changes_and_an_untracked_file_is_all_added()
    {
        Assert.Empty(GitDiffParser.ParseHunks(""));
        Assert.Empty(GitDiffParser.ParseHunks("diff --git a/x b/x\nBinary files differ\n"));
        Assert.Equal([new GitLineChange(1, 7, GitLineChangeKind.Added)], GitDiffParser.Untracked(7));
        Assert.Empty(GitDiffParser.Untracked(0));
    }

    [Fact]
    public async Task The_reader_diffs_against_HEAD_by_default()
    {
        using var file = new TempSketch(5);
        var calls = new List<string>();
        var reader = new GitLineChangeReader(Script(calls, ("rev-parse", 0, "true\n"), ("ls-files", 0, "plan.th2\n"),
            ("diff", 0, "@@ -2 +2 @@\n-a\n+b\n")));

        var changes = await reader.ReadAsync(file.Path, GitDiffBase.Head);

        Assert.Equal([new GitLineChange(2, 2, GitLineChangeKind.Modified)], changes);
        var diff = calls.Single(c => c.Contains(" diff "));
        Assert.Contains("-U0 HEAD -- ", diff);
    }

    [Fact]
    public async Task The_merge_base_uses_origin_HEAD_first()
    {
        using var file = new TempSketch(5);
        var calls = new List<string>();
        var reader = new GitLineChangeReader(Script(calls, ("rev-parse", 0, "true\n"), ("ls-files", 0, "x\n"),
            ("symbolic-ref", 0, "refs/remotes/origin/trunk\n"), ("merge-base", 0, "abc123\n"), ("diff", 0, "")));

        Assert.Empty((await reader.ReadAsync(file.Path, GitDiffBase.MergeBase))!);
        Assert.Contains(calls, c => c.Contains("merge-base HEAD refs/remotes/origin/trunk"));
        Assert.Contains(calls, c => c.Contains("-U0 abc123 -- "));
    }

    [Fact]
    public async Task An_untracked_file_is_all_added()
    {
        using var file = new TempSketch(3);
        var reader = new GitLineChangeReader(Script([], ("rev-parse", 0, "true\n"), ("ls-files", 1, "")));
        Assert.Equal([new GitLineChange(1, 3, GitLineChangeKind.Added)], await reader.ReadAsync(file.Path, GitDiffBase.Head));
    }

    [Fact]
    public async Task No_git_no_repository_no_commit_or_no_base_give_no_information()
    {
        using var file = new TempSketch(3);
        GitCommandRunner noGit = (_, _, _) => Task.FromResult<(int, string)?>(null);
        Assert.Null(await new GitLineChangeReader(noGit).ReadAsync(file.Path, GitDiffBase.Head));
        Assert.Null(await new GitLineChangeReader(Script([], ("rev-parse", 128, ""))).ReadAsync(file.Path, GitDiffBase.Head));
        Assert.Null(await new GitLineChangeReader(Script([], ("rev-parse", 0, "true"), ("ls-files", 0, "x"), ("diff", 128, "")))
            .ReadAsync(file.Path, GitDiffBase.Head));
        Assert.Null(await new GitLineChangeReader(Script([], ("rev-parse", 0, "true"), ("ls-files", 0, "x"), ("symbolic-ref", 1, ""), ("merge-base", 1, "")))
            .ReadAsync(file.Path, GitDiffBase.MergeBase));
        Assert.Null(await new GitLineChangeReader(noGit).ReadAsync("/no/such/file.th2", GitDiffBase.Head));
    }

    // Answers by the first git subcommand word (after any -c options); unknown commands fail.
    private static GitCommandRunner Script(List<string> calls, params (string Command, int Exit, string Output)[] answers) =>
        (dir, args, _) =>
        {
            calls.Add(dir + " " + string.Join(' ', args));
            var sub = args.SkipWhile((a, i) => a == "-c" || (i > 0 && args[i - 1] == "-c")).First();
            foreach (var (command, exit, output) in answers)
                if (command == sub) return Task.FromResult<(int, string)?>((exit, output));
            return Task.FromResult<(int, string)?>((1, ""));
        };

    private sealed class TempSketch : IDisposable
    {
        public string Path { get; }
        public TempSketch(int lines)
        {
            Path = System.IO.Path.Combine(Directory.CreateTempSubdirectory("thide-git-").FullName, "plan.th2");
            File.WriteAllText(Path, string.Concat(Enumerable.Range(1, lines).Select(i => $"line {i}\n")));
        }
        public void Dispose() { try { Directory.Delete(System.IO.Path.GetDirectoryName(Path)!, true); } catch { } }
    }
}
