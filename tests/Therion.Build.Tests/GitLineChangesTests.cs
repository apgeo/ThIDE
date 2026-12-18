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
    public void Hunk_headers_are_parsed_with_missing_counts_as_one_and_keep_their_text()
    {
        Assert.Equal(
            [
                new GitHunk(3, 0, 4, 2, null, "point 1 2 station -name 4\npoint 3 4 station -name 5"),
                new GitHunk(10, 1, 12, 1, "line wall", "line wall -id w1"),
                new GitHunk(20, 3, 21, 0, "a\nb\nc"),
                new GitHunk(0, 0, 1, 1, null, "encoding utf-8"),
            ],
            GitDiffParser.ParseHunks(Diff));
    }

    [Fact]
    public void Hunk_text_drops_carriage_returns_and_the_no_newline_note_and_stops_at_the_header_counts()
    {
        const string diff = "@@ -1 +1 @@\r\n-line wall\r\n\\ No newline at end of file\r\n+line wall -id w1\r\n"
            + "diff --git a/b.th2 b/b.th2\n--- a/b.th2\n+++ b/b.th2\n@@ -2,0 +3 @@\n+point 1 2 station\n";
        Assert.Equal(
            [new GitHunk(1, 1, 1, 1, "line wall", "line wall -id w1"), new GitHunk(2, 0, 3, 1, null, "point 1 2 station")],
            GitDiffParser.ParseHunks(diff));
    }

    [Fact]
    public void Added_modified_and_removed_ranges_follow_the_new_file()
    {
        var changes = GitDiffParser.ToLineChanges(GitDiffParser.ParseHunks(Diff), newLineCount: 40);
        Assert.Equal(
            [
                new GitLineChange(4, 5, GitLineChangeKind.Added, NewText: "point 1 2 station -name 4\npoint 3 4 station -name 5"),
                new GitLineChange(12, 12, GitLineChangeKind.Modified, OldText: "line wall", NewText: "line wall -id w1"),
                new GitLineChange(22, 22, GitLineChangeKind.Removed, 3, "a\nb\nc"),   // the line after the deletion
                new GitLineChange(1, 1, GitLineChangeKind.Added, NewText: "encoding utf-8"),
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

        Assert.Equal([new GitLineChange(2, 2, GitLineChangeKind.Modified, 0, "a", "b")], changes);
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

    [Fact]
    public async Task A_named_ref_is_resolved_with_rev_parse_verify_and_the_diff_runs_against_its_oid()
    {
        using var file = new TempSketch(5);
        var calls = new List<string>();
        // The scripted rev-parse answers "true" for every call, so resolve through a runner that tells them apart.
        GitCommandRunner git = (dir, args, ct) => args.Contains("--verify")
            ? Task.FromResult<(int, string)?>(args[^1] == "release/1^{commit}" ? (0, "c0ffee\n") : (1, ""))
            : Script(calls, ("rev-parse", 0, "true\n"), ("ls-files", 0, "x\n"), ("diff", 0, "@@ -2 +2 @@\n-a\n+b\n"))(dir, args, ct);
        var reader = new GitLineChangeReader(git);

        Assert.Equal([new GitLineChange(2, 2, GitLineChangeKind.Modified, 0, "a", "b")], await reader.ReadAsync(file.Path, GitDiffBase.Ref, "release/1"));
        Assert.Contains(calls, c => c.Contains("-U0 c0ffee -- "));
        Assert.Null(await reader.ReadAsync(file.Path, GitDiffBase.Ref, "gone"));   // a ref that is not there: no information
        Assert.Null(await reader.ReadAsync(file.Path, GitDiffBase.Ref, null));
    }

    [Fact]
    public async Task The_base_resolves_to_a_commit_id_for_HEAD_the_merge_base_and_a_named_ref()
    {
        var oids = new Dictionary<string, string> { ["HEAD^{commit}"] = "head01", ["topic^{commit}"] = "topic01" };
        GitCommandRunner git = (_, args, _) => Task.FromResult<(int, string)?>(args[0] switch
        {
            "rev-parse" => oids.TryGetValue(args[^1], out var oid) ? (0, oid + "\n") : (1, ""),
            "symbolic-ref" => (1, ""),
            "merge-base" when args[^1] == "refs/remotes/origin/main" => (0, "base01\n"),
            _ => (1, ""),
        });
        var reader = new GitLineChangeReader(git);

        Assert.Equal("head01", await reader.ResolveBaseAsync("/repo", GitDiffBase.Head));
        Assert.Equal("base01", await reader.ResolveBaseAsync("/repo", GitDiffBase.MergeBase));
        Assert.Equal("topic01", await reader.ResolveBaseAsync("/repo", GitDiffBase.Ref, "topic"));
        Assert.Null(await reader.ResolveBaseAsync("/repo", GitDiffBase.Ref, "gone"));
        oids.Clear();   // no commit yet
        Assert.Null(await reader.ResolveBaseAsync("/repo", GitDiffBase.Head));
    }

    [Theory]
    [InlineData("main", true)]
    [InlineData("origin/feature-1", true)]
    [InlineData("HEAD~3", true)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData("--output=x", false)]
    [InlineData("a b", false)]
    [InlineData("a\nb", false)]
    public void Only_plausible_refs_are_passed_to_git(string gitRef, bool ok) => Assert.Equal(ok, GitLineChangeReader.IsPlausibleRef(gitRef));

    [Fact]
    public async Task With_a_real_repository_a_branch_a_tag_and_a_commit_resolve_and_a_deleted_branch_does_not()
    {
        var dir = Path.Combine(Path.GetTempPath(), "thide-ref-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string[] ident = ["-c", "user.name=t", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false"];
            async Task<string> Git(params string[] args)
            {
                var r = await GitLineChangeReader.RunGitAsync(dir, [.. ident, .. args], default);
                return r is { ExitCode: 0 } ? r.Value.Output.Trim() : "";
            }
            if (await GitLineChangeReader.RunGitAsync(dir, ["--version"], default) is not { ExitCode: 0 }) return;   // no git here
            await Git("init", "-q");
            var file = Path.Combine(dir, "plan.th2");
            await File.WriteAllTextAsync(file, "a\nb\nc\n");
            await Git("add", "."); await Git("commit", "-q", "-m", "one");
            var first = await Git("rev-parse", "HEAD");
            await Git("branch", "base-branch"); await Git("tag", "v1");
            await File.WriteAllTextAsync(file, "a\nB\nc\nd\n");
            await Git("commit", "-q", "-a", "-m", "two");

            var reader = new GitLineChangeReader();
            Assert.Equal(first, await reader.ResolveCommitAsync(dir, "base-branch"));
            Assert.Equal(first, await reader.ResolveCommitAsync(dir, "v1"));
            Assert.Equal(first, await reader.ResolveCommitAsync(dir, first[..8]));
            Assert.Null(await reader.ResolveCommitAsync(dir, "nope"));
            Assert.Equal(
                [new GitLineChange(2, 2, GitLineChangeKind.Modified, 0, "b", "B"), new GitLineChange(4, 4, GitLineChangeKind.Added, 0, null, "d")],
                await reader.ReadAsync(file, GitDiffBase.Ref, "base-branch"));

            await Git("branch", "-D", "base-branch");
            Assert.Null(await reader.ResolveCommitAsync(dir, "base-branch"));
            Assert.Null(await reader.ReadAsync(file, GitDiffBase.Ref, "base-branch"));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    private const string Moved = "scrap s1\n  point 1 1 station\n  point 2 2 station\nendscrap\n";
    private const string MovedBase = "scrap s1\n  point 2 2 station\n  point 1 1 station\nendscrap\n";

    [Fact]
    public async Task A_sketch_is_compared_element_by_element_with_the_base_version_git_shows()
    {
        using var file = new TempSketch(Moved);
        var calls = new List<string>();
        var reader = new GitLineChangeReader(Script(calls, ("rev-parse", 0, "true\n"), ("ls-files", 0, "cave/plan.th2\0"),
            ("show", 0, MovedBase), ("diff", 0, "@@ -2 +2 @@\n-a\n+b\n")));

        Assert.Equal([new GitLineChange(2, 2, GitLineChangeKind.Reordered)], await reader.ReadSketchAsync(file.Path, GitDiffBase.Head));
        Assert.Contains(calls, c => c.EndsWith(" show --no-textconv HEAD:cave/plan.th2"));
        Assert.DoesNotContain(calls, c => c.Contains(" diff "));
    }

    [Fact]
    public async Task A_sketch_falls_back_to_the_line_diff_when_git_cannot_show_the_base_or_it_does_not_parse()
    {
        using var file = new TempSketch(Moved);
        var lineDiff = new[] { new GitLineChange(2, 2, GitLineChangeKind.Modified, 0, "a", "b") };
        foreach (var show in new[] { ("show", 128, ""), ("show", 0, "scrap s1\n  line wall\n") })
        {
            var reader = new GitLineChangeReader(Script([], ("rev-parse", 0, "true\n"), ("ls-files", 0, "plan.th2\0"), show,
                ("diff", 0, "@@ -2 +2 @@\n-a\n+b\n")));
            Assert.Equal(lineDiff, await reader.ReadSketchAsync(file.Path, GitDiffBase.Head));
        }
        // A file git does not track is all added, as with the line diff.
        Assert.Equal([new GitLineChange(1, 4, GitLineChangeKind.Added)],
            await new GitLineChangeReader(Script([], ("rev-parse", 0, "true\n"), ("ls-files", 1, ""))).ReadSketchAsync(file.Path, GitDiffBase.Head));
    }

    [Fact]
    public async Task With_a_real_repository_a_reordered_sketch_in_a_subfolder_is_reordered_against_a_branch()
    {
        var dir = Path.Combine(Path.GetTempPath(), "thide-th2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "cave"));
        try
        {
            string[] ident = ["-c", "user.name=t", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false"];
            async Task Git(params string[] args) => await GitLineChangeReader.RunGitAsync(dir, [.. ident, .. args], default);
            if (await GitLineChangeReader.RunGitAsync(dir, ["--version"], default) is not { ExitCode: 0 }) return;   // no git here
            await Git("init", "-q");
            var file = Path.Combine(dir, "cave", "plan.th2");
            await File.WriteAllTextAsync(file, MovedBase);
            await Git("add", "."); await Git("commit", "-q", "-m", "one");
            await Git("branch", "base-branch");
            await File.WriteAllTextAsync(file, Moved.Replace("\n", "\r\n"));
            await Git("commit", "-q", "-a", "-m", "two");

            Assert.Equal([new GitLineChange(2, 2, GitLineChangeKind.Reordered)],
                await new GitLineChangeReader().ReadSketchAsync(file, GitDiffBase.Ref, "base-branch"));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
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
        public TempSketch(int lines) : this(string.Concat(Enumerable.Range(1, lines).Select(i => $"line {i}\n"))) { }
        public TempSketch(string text)
        {
            Path = System.IO.Path.Combine(Directory.CreateTempSubdirectory("thide-git-").FullName, "plan.th2");
            File.WriteAllText(Path, text);
        }
        public void Dispose() { try { Directory.Delete(System.IO.Path.GetDirectoryName(Path)!, true); } catch { } }
    }
}
