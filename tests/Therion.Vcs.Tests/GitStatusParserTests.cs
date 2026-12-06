// The porcelain v2 status parser on fixed sample output (invented paths; no git runs).

namespace Therion.Vcs.Tests;

public class GitStatusParserTests
{
    private const string Hash = "1111111111111111111111111111111111111111";

    private static string Z(params string[] records) => string.Join('\0', records) + '\0';

    private static string One(string xy, string path) => $"1 {xy} N... 100644 100644 100644 {Hash} {Hash} {path}";

    [Fact]
    public void Reads_the_branch_upstream_and_ahead_behind()
    {
        var s = GitStatusParser.Parse(Z(
            "# branch.oid 0123456789abcdef0123456789abcdef01234567",
            "# branch.head main",
            "# branch.upstream origin/main",
            "# branch.ab +2 -5"));

        Assert.Equal("main", s.Branch.Head);
        Assert.Equal("origin/main", s.Branch.Upstream);
        Assert.Equal(2, s.Branch.Ahead);
        Assert.Equal(5, s.Branch.Behind);
        Assert.False(s.Branch.IsDetached);
        Assert.False(s.Branch.UpstreamGone);
        Assert.Equal("0123456", s.Branch.ShortOid);
        Assert.Empty(s.Entries);
    }

    [Fact]
    public void Detached_head_and_initial_commit_are_told_apart()
    {
        var detached = GitStatusParser.Parse(Z("# branch.oid 0123456789abcdef0123456789abcdef01234567", "# branch.head (detached)"));
        Assert.True(detached.Branch.IsDetached);
        Assert.Null(detached.Branch.Head);

        var initial = GitStatusParser.Parse(Z("# branch.oid (initial)", "# branch.head main"));
        Assert.True(initial.Branch.IsInitial);
        Assert.False(initial.Branch.IsDetached);
        Assert.Equal("main", initial.Branch.Head);
    }

    [Fact]
    public void An_upstream_without_ahead_behind_is_gone()
    {
        var s = GitStatusParser.Parse(Z("# branch.oid " + Hash, "# branch.head topic", "# branch.upstream origin/topic"));
        Assert.True(s.Branch.UpstreamGone);
        Assert.Equal(0, s.Branch.Ahead);
    }

    [Theory]
    [InlineData(".M", GitFileState.Modified)]
    [InlineData("M.", GitFileState.Modified)]
    [InlineData("MM", GitFileState.Modified)]
    [InlineData(".T", GitFileState.Modified)]
    [InlineData("A.", GitFileState.Added)]
    [InlineData("AM", GitFileState.Added)]
    [InlineData("AD", GitFileState.Deleted)]
    [InlineData("D.", GitFileState.Deleted)]
    [InlineData(".D", GitFileState.Deleted)]
    public void Ordinary_entries_map_to_one_state(string xy, GitFileState expected)
    {
        var e = Assert.Single(GitStatusParser.Parse(Z(One(xy, "cave/entrance.th"))).Entries);
        Assert.Equal(expected, e.State);
        Assert.Equal("cave/entrance.th", e.Path);
        Assert.Equal(xy[0], e.IndexCode);
        Assert.Equal(xy[1], e.WorktreeCode);
    }

    [Fact]
    public void Non_ascii_names_and_spaces_come_through_unchanged()
    {
        var name = "Peștera Urșilor/sală mare ăîâșț.th";
        var s = GitStatusParser.Parse(System.Text.Encoding.UTF8.GetBytes(Z(One(".M", name), "? Peșteră nouă/hartă.th2")));

        Assert.Equal(name, s.Entries[0].Path);
        Assert.Equal(GitFileState.Untracked, s.Entries[1].State);
        Assert.Equal("Peșteră nouă/hartă.th2", s.Entries[1].Path);
        Assert.Equal("U", s.Entries[1].Badge);
    }

    [Fact]
    public void A_rename_takes_its_original_path_from_the_next_record()
    {
        var s = GitStatusParser.Parse(Z(
            $"2 R. N... 100644 100644 100644 {Hash} {Hash} R100 survey/new name.th",
            "survey/old name.th",
            One(".M", "after.th")));

        Assert.Equal(2, s.Entries.Count);
        var r = s.Entries[0];
        Assert.Equal(GitFileState.Renamed, r.State);
        Assert.Equal("survey/new name.th", r.Path);
        Assert.Equal("survey/old name.th", r.OriginalPath);
        Assert.Equal("R", r.Badge);
        Assert.Equal("after.th", s.Entries[1].Path);
    }

    [Fact]
    public void A_renamed_file_deleted_from_the_working_tree_shows_as_deleted()
    {
        var s = GitStatusParser.Parse(Z($"2 RD N... 100644 100644 000000 {Hash} {Hash} R100 b.th", "a.th"));
        Assert.Equal(GitFileState.Deleted, Assert.Single(s.Entries).State);
    }

    [Theory]
    [InlineData("UU")]
    [InlineData("AA")]
    [InlineData("DU")]
    [InlineData("UD")]
    public void Unmerged_entries_are_conflicts(string xy)
    {
        var s = GitStatusParser.Parse(Z($"u {xy} N... 100644 100644 100644 100644 {Hash} {Hash} {Hash} index file.th"));
        var e = Assert.Single(s.Entries);
        Assert.Equal(GitFileState.Conflicted, e.State);
        Assert.Equal("index file.th", e.Path);
        Assert.Equal("!", e.Badge);
        Assert.True(s.HasConflicts);
        Assert.Equal(1, s.ConflictCount);
    }

    [Fact]
    public void Ignored_entries_are_kept_apart_from_changes()
    {
        var s = GitStatusParser.Parse(Z("! outputs/", "! therion.log", One(".M", "a.th")));

        Assert.Equal(3, s.Entries.Count);
        Assert.True(s.Entries[0].IsDirectory);
        Assert.Equal(GitFileState.Ignored, s.Entries[1].State);
        Assert.Equal("", s.Entries[1].Badge);
        Assert.Equal(["a.th"], s.Changes.Select(c => c.Path));
    }

    [Fact]
    public void Unknown_and_malformed_records_are_skipped()
    {
        var s = GitStatusParser.Parse(Z("# stash 3", "# branch.ab nonsense", "1 M", "x something new", "?", One(".M", "kept.th")));
        Assert.Equal("kept.th", Assert.Single(s.Entries).Path);
    }

    [Fact]
    public void Empty_output_is_an_empty_status()
    {
        var s = GitStatusParser.Parse("");
        Assert.Empty(s.Entries);
        Assert.Null(s.Branch.Head);
    }
}
