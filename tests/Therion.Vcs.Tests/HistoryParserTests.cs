using System.Text;

namespace Therion.Vcs.Tests;

/// <summary>The history, blame and branch parsers on fixed, invented git output.</summary>
public class HistoryParserTests
{
    private const string A = "1111111111111111111111111111111111111111";
    private const string B = "2222222222222222222222222222222222222222";
    private const string C = "3333333333333333333333333333333333333333";
    private const string M = "4444444444444444444444444444444444444444";

    private static string Header(string oid, string parents, string author, string subject, string body = "", string refs = "") =>
        "\x1e" + string.Join('\x1f', oid, parents, author, "caver@example.invalid", "1767225600", refs, subject, body);

    private static byte[] Z(params string[] tokens) => Encoding.UTF8.GetBytes(string.Join('\0', tokens) + "\0");

    [Fact]
    public void A_repository_log_with_non_ascii_names_bodies_and_refs()
    {
        var bytes = Z(Header(C, B, "Ștefan Ică", "Adaugă galeria", "Echipa: Ana, Ion\nlinia a doua", "HEAD -> main, tag: v1"),
                      Header(B, A, "Zoë Brontë", "Second"),
                      Header(A, "", "First Caver", "Start"));
        var list = GitLogParser.Parse(bytes);
        Assert.Equal(3, list.Count);
        Assert.Equal("Ștefan Ică", list[0].Author);
        Assert.Equal("Adaugă galeria", list[0].Subject);
        Assert.Equal("Echipa: Ana, Ion\nlinia a doua", list[0].Body);
        Assert.Equal("HEAD -> main, tag: v1", list[0].Refs);
        Assert.Equal([B], list[0].Parents);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1767225600), list[0].When);
        Assert.True(list[2].IsRoot);
        Assert.Equal("3333333", list[0].ShortOid);
        Assert.Equal("Adaugă galeria\n\nEchipa: Ana, Ion\nlinia a doua", list[0].Message);
    }

    [Fact]
    public void A_file_log_follows_a_rename_and_fills_in_merges()
    {
        // As `log -z --follow --name-status` writes it: header, then "\n" + status tokens.
        var bytes = Z(Header(M, C + " " + B, "Ana", "Merge"),
                      Header(C, B, "Ana", "Edit"), "\nM", "cave/pestera.th",
                      Header(B, A, "Ion", "Rename"), "\nR100", "old/peştera.th", "cave/pestera.th",
                      Header(A, "", "Ion", "Start"), "\nA", "old/peştera.th");
        var parsed = GitLogParser.Parse(bytes);
        Assert.Null(parsed[0].Path);
        Assert.Equal(('M', "cave/pestera.th"), (parsed[1].Status, parsed[1].Path));
        Assert.Equal(('R', "cave/pestera.th", "old/peştera.th"), (parsed[2].Status, parsed[2].Path, parsed[2].OldPath));
        Assert.Equal(('A', "old/peştera.th"), (parsed[3].Status, parsed[3].Path));

        var (tracked, next) = GitLogParser.TrackPath(parsed, "cave/pestera.th");
        Assert.Equal("cave/pestera.th", tracked[0].Path);
        Assert.Equal("old/peştera.th", next);
    }

    [Fact]
    public void A_page_carries_the_path_across_a_page_break()
    {
        var bytes = Z(Header(M, C + " " + B, "Ana", "Merge of old work"));
        var (tracked, next) = GitLogParser.TrackPath(GitLogParser.Parse(bytes), "old/peştera.th");
        Assert.Equal("old/peştera.th", tracked[0].Path);
        Assert.Equal("old/peştera.th", next);
    }

    [Fact]
    public void Name_status_of_a_commit_with_rename_copy_and_delete()
    {
        var bytes = Z("M", "index.th", "R087", "a b.th", "c d.th", "C100", "x.th", "y.th", "D", "gone.th", "A", "nouă.th");
        var files = GitLogParser.ParseNameStatus(bytes);
        Assert.Equal(5, files.Count);
        Assert.Equal(new CommitFile('R', "c d.th", "a b.th"), files[1]);
        Assert.True(files[1].IsRename);
        Assert.Equal(new CommitFile('C', "y.th", "x.th"), files[2]);
        Assert.Equal(new CommitFile('D', "gone.th"), files[3]);
        Assert.Equal("nouă.th", files[4].Path);
    }

    [Fact]
    public void Empty_output_is_an_empty_history()
    {
        Assert.Empty(GitLogParser.Parse([]));
        Assert.Empty(GitLogParser.ParseNameStatus([]));
    }

    [Fact]
    public void Blame_porcelain_with_repeated_commits_non_ascii_authors_and_uncommitted_lines()
    {
        var text =
            A + " 1 1 2\n" +
            "author Ștefan Ică\nauthor-mail <stefan@example.invalid>\nauthor-time 1767225600\nauthor-tz +0200\n" +
            "committer Ștefan Ică\ncommitter-mail <stefan@example.invalid>\ncommitter-time 1767225600\ncommitter-tz +0200\n" +
            "summary Prima tură\nboundary\nfilename old/peştera.th\n\tsurvey a\n" +
            A + " 2 2\n\t  centreline\n" +
            "0000000000000000000000000000000000000000 3 3 1\n" +
            "author Not Committed Yet\nauthor-mail <not.committed.yet>\nauthor-time 1767229200\nauthor-tz +0000\n" +
            "summary Version of cave/pestera.th from cave/pestera.th\nfilename cave/pestera.th\n\t    1 2 5.5 90 0\n" +
            B + " 3 4 1\n" +
            "author Zoë\nauthor-mail <zoe@example.invalid>\nauthor-time 1767312000\nauthor-tz -0130\n" +
            "summary Rename\nprevious " + A + " old/peştera.th\nfilename cave/pestera.th\n\tendsurvey\n";
        // The line text may be in any encoding: a Latin-1 byte there must not matter.
        var bytes = Encoding.UTF8.GetBytes(text).ToList();
        var tab = bytes.LastIndexOf((byte)'\t');
        bytes.Insert(tab + 1, 0xE9);
        var lines = GitBlameParser.Parse(bytes.ToArray());

        Assert.Equal(4, lines.Count);
        Assert.Equal([0, 1, 2, 3], lines.Select(l => l.Line));
        Assert.Same(lines[0].Commit, lines[1].Commit);
        Assert.Equal("Ștefan Ică", lines[0].Commit.Author);
        Assert.Equal("Prima tură", lines[0].Commit.Summary);
        Assert.Equal("old/peştera.th", lines[0].Commit.Filename);
        Assert.Equal(TimeSpan.FromHours(2), lines[0].Commit.When.Offset);
        Assert.True(lines[2].Commit.IsUncommitted);
        Assert.Equal(new TimeSpan(-1, -30, 0), lines[3].Commit.When.Offset);
        Assert.Equal(2, lines[3].OriginalLine);
        Assert.Equal("stefan@example.invalid", lines[0].Commit.AuthorEmail);
    }

    [Fact]
    public void Blame_for_unsaved_edits_keeps_unchanged_lines_and_marks_the_rest()
    {
        var c1 = new BlameCommit(A, "Ana", "", DateTimeOffset.UnixEpoch, "one", null);
        var c2 = new BlameCommit(B, "Ion", "", DateTimeOffset.UnixEpoch, "two", null);
        var blame = new[] { new BlameLine(0, c1, 0), new BlameLine(1, c1, 1), new BlameLine(2, c2, 2), new BlameLine(3, c2, 3) };
        var shown = BlameMap.ToShown(blame, "a\nb\nc\nd", "a\nNEW\nb\nc\nD");
        Assert.Equal([c1, null, c1, c2, null], shown);
        var groups = BlameMap.Groups(shown);
        Assert.Equal([new BlameGroup(0, 1, c1), new BlameGroup(1, 1, null), new BlameGroup(2, 1, c1), new BlameGroup(3, 1, c2), new BlameGroup(4, 1, null)], groups);
        Assert.Equal([new BlameGroup(0, 2, c1)], BlameMap.Groups([c1, c1]));
        Assert.Empty(BlameMap.Groups([]));
    }

    [Fact]
    public void Branch_list_with_remotes_upstreams_and_merged_flags()
    {
        string Row(string refName, string oid, string upstream, string head, string subject) =>
            string.Join('\0', refName, oid, upstream, head, "1767225600", subject);
        var text = string.Join('\n',
            Row("refs/heads/main", A, "origin/main", "*", "Start"),
            Row("refs/heads/expediție-2026", B, "", " ", "Tură nouă"),
            Row("refs/heads/old", C, "", " ", "Old"),
            Row("refs/remotes/origin/HEAD", A, "", " ", "Start"),
            Row("refs/remotes/origin/main", A, "", " ", "Start"),
            Row("refs/remotes/origin/feature/x", C, "", " ", "Old")) + "\n";
        var merged = new HashSet<string> { "refs/heads/main", "refs/heads/old" };
        var list = GitBranchParser.Parse(Encoding.UTF8.GetBytes(text), merged);
        Assert.Equal(["expediție-2026", "main", "old", "origin/feature/x", "origin/main"], list.Select(b => b.Name));
        var main = list.Single(b => b.Name == "main");
        Assert.True(main.IsCurrent);
        Assert.Equal("origin/main", main.Upstream);
        Assert.True(list.Single(b => b.Name == "old").IsMerged);
        Assert.False(list.Single(b => b.Name == "expediție-2026").IsMerged);
        var feature = list.Single(b => b.Name == "origin/feature/x");
        Assert.True(feature.IsRemote);
        Assert.Equal("origin", feature.Remote);
        Assert.Equal("feature/x", feature.LocalName);
        Assert.False(feature.IsMerged);
    }

    [Theory]
    [InlineData("expediție-2026", true)]
    [InlineData("feature/plan", true)]
    [InlineData("-x", false)]
    [InlineData("a..b", false)]
    [InlineData("a b", false)]
    [InlineData("x.lock", false)]
    [InlineData("HEAD", false)]
    [InlineData("a:b", false)]
    [InlineData("", false)]
    public void Branch_names_are_checked_before_git(string name, bool ok) => Assert.Equal(ok, GitBranches.LooksValid(name));
}
