// The pieces of the everyday git commands that need no git: .gitignore lines, ssh targets, tag names,
// LFS detection, the parsers of stash, log and tag lists, the key-file check, and the large-file limit.

using System.Text;

namespace Therion.Vcs.Tests;

public sealed class EverydayGitPiecesTests
{
    [Theory]
    [InlineData(IgnoreKind.File, "outputs/plan.pdf", "/outputs/plan.pdf")]
    [InlineData(IgnoreKind.Folder, "scans", "/scans/")]
    [InlineData(IgnoreKind.Folder, "scans/old/", "/scans/old/")]
    [InlineData(IgnoreKind.Extension, "scans/peștera.TIF", "*.TIF")]
    [InlineData(IgnoreKind.File, "#notes.txt", "/\\#notes.txt")]
    [InlineData(IgnoreKind.File, "!x/a*[1]?.th", "/\\!x/a\\*\\[1\\]\\?.th")]
    [InlineData(IgnoreKind.File, "trail ", "/trail\\ ")]
    [InlineData(IgnoreKind.File, "a\\b.th", "/a/b.th")]
    public void Ignore_lines_mean_exactly_that_path(IgnoreKind kind, string rel, string expected) =>
        Assert.Equal(expected, GitIgnoreEditor.PatternFor(kind, rel));

    [Theory]
    [InlineData("Makefile")]
    [InlineData(".project")]
    [InlineData("dir/name.")]
    public void No_extension_rule_without_an_extension(string rel) =>
        Assert.Null(GitIgnoreEditor.PatternFor(IgnoreKind.Extension, rel));

    [Fact]
    public void Appending_keeps_line_endings_and_skips_duplicates()
    {
        Assert.Equal("*.pdf\n", GitIgnoreEditor.Append(null, "*.pdf", out var added));
        Assert.True(added);
        Assert.Equal("therion.log\r\n*.pdf\r\n", GitIgnoreEditor.Append("therion.log\r\n", "*.pdf", out _));
        Assert.Equal("therion.log\n*.pdf\n", GitIgnoreEditor.Append("therion.log", "*.pdf", out _));
        Assert.Equal("*.pdf\r\nx\r\n", GitIgnoreEditor.Append("*.pdf\r\nx\r\n", "*.pdf", out added));
        Assert.False(added);
    }

    [Theory]
    [InlineData("github.com", "git@github.com", null)]
    [InlineData("git@gitlab.com", "git@gitlab.com", null)]
    [InlineData("caver@club.example.invalid:2222", "caver@club.example.invalid", 2222)]
    [InlineData("ssh://git@127.0.0.1:2222/", "git@127.0.0.1", 2222)]
    [InlineData("thide-git", "git@thide-git", null)]
    public void Ssh_targets_are_read(string text, string target, int? port)
    {
        var parsed = SshKeys.ParseTarget(text);
        Assert.NotNull(parsed);
        Assert.Equal(target, parsed.Value.Target);
        Assert.Equal(port, parsed.Value.Port);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-oProxyCommand=x")]
    [InlineData("git@-x")]
    [InlineData("host:99999")]
    [InlineData("host name")]
    [InlineData("a;b")]
    public void Option_like_or_broken_targets_are_refused(string text) => Assert.Null(SshKeys.ParseTarget(text));

    [Fact]
    public void The_test_command_ends_options_before_the_host() =>
        Assert.Equal(["-T", "-o", "ConnectTimeout=15", "-p", "2222", "--", "git@h"], SshKeys.TestArgs("git@h", 2222));

    [Theory]
    [InlineData("map-2026", true)]
    [InlineData("v1.0", true)]
    [InlineData("expedition/2026-end", true)]
    [InlineData("-x", false)]
    [InlineData("a b", false)]
    [InlineData("a..b", false)]
    [InlineData("a~1", false)]
    [InlineData("x.lock", false)]
    [InlineData("x.", false)]
    [InlineData("a@{b", false)]
    public void Tag_names(string name, bool valid) => Assert.Equal(valid, GitTags.LooksValid(name));

    [Theory]
    [InlineData("*.tif filter=lfs diff=lfs merge=lfs -text\n", true)]
    [InlineData("# *.tif filter=lfs\n*.th text\n", false)]
    [InlineData("*.th text\r\n*.pdf binary\r\n", false)]
    public void Lfs_is_told_from_gitattributes(string text, bool uses) => Assert.Equal(uses, GitLfs.UsesLfsText(text));

    [Fact]
    public void Stash_list_is_read_newest_first()
    {
        var output = Encoding.UTF8.GetBytes("aaa\u001f" + "1700000000\u001fOn main: survey half done\0bbb\u001f" + "1600000000\u001fWIP on main: 1234567 Start\0");
        var list = GitStash.Parse(output);
        Assert.Equal(2, list.Count);
        Assert.Equal("stash@{0}", list[0].Ref);
        Assert.Equal("aaa", list[0].Oid);
        Assert.Equal("On main: survey half done", list[0].Message);
        Assert.Equal("stash@{1}", list[1].Ref);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1600000000), list[1].When);
    }

    [Fact]
    public void Log_records_carry_parents()
    {
        var output = Encoding.UTF8.GetBytes("c1\u001fAna\u001f" + "1700000000\u001fp1 p2\u001fMerge\0c2\u001fIon Ș\u001f" + "1600000000\u001f\u001f" + "First\0");
        var list = GitHistory.ParseLog(output);
        Assert.True(list[0].IsMerge);
        Assert.Equal(0, list[1].ParentCount);
        Assert.Equal("Ion Ș", list[1].Author);
    }

    [Fact]
    public void Tag_records_name_the_commit_of_annotated_and_lightweight_tags()
    {
        var output = Encoding.UTF8.GetBytes(
            "refs/tags/map-2026\u001ftag\u001ftagoid\u001f" + "commit1\u001f" + "1700000000\u001fMap edition 2026\0\n" +
            "refs/tags/light\u001f" + "commit\u001f" + "commit2\u001f\u001f" + "1600000000\u001fStart\0\n");
        var list = GitTags.Parse(output);
        Assert.Equal(2, list.Count);
        Assert.True(list[0].Annotated);
        Assert.Equal("commit1", list[0].CommitOid);
        Assert.False(list[1].Annotated);
        Assert.Equal("commit2", list[1].CommitOid);
        Assert.Equal("Start", list[1].Subject);
    }

    [Fact]
    public void A_key_file_in_another_format_is_not_judged()
    {
        Assert.Null(SshKeys.IsEncrypted("-----BEGIN RSA PRIVATE KEY-----\nAAAA\n-----END RSA PRIVATE KEY-----\n"));
        Assert.Null(SshKeys.IsEncrypted("not a key"));
    }

    [Fact]
    public void The_large_file_limit_is_a_setting()
    {
        var entry = new GitFileEntry("scan.tif", GitFileState.Untracked, '?', '?');
        var file = new CommitCandidate(entry, "/x/scan.tif", 20L * 1024 * 1024);
        Assert.False(file.IsLarge);
        Assert.True((file with { LargeAt = 10L * 1024 * 1024 }).IsLarge);
    }

    [Theory]
    [InlineData("snapshot", true)]
    [InlineData("other", false)]
    public void Only_folders_under_the_snapshot_root_count_as_copies(string where, bool expected)
    {
        var path = where == "snapshot" ? ReadOnlySnapshot.NewFolder("cave", "v1") : Path.Combine(Path.GetTempPath(), "cave");
        Assert.Equal(expected, ReadOnlySnapshot.IsSnapshot(path));
        Assert.False(ReadOnlySnapshot.IsSnapshot(ReadOnlySnapshot.Root));
    }
}
