// Opening a comparison in another program: finding the program (never in the project), building its
// arguments (never a shell line), and the temporary files of older versions.

namespace Therion.Vcs.Tests;

public sealed class ExternalCompareTests : IDisposable
{
    private readonly string _root = ShortTemp.Directory();

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, true);
        }
        catch { /* best effort */ }
    }

    private static readonly CompareFiles Files = new("/tmp/a b/north.abc123.th", "/home/ana/cave/north.th", "abc123 north.th", "Working file");

    [Theory]
    [InlineData("meld", "--label=abc123 north.th|--label=Working file|/tmp/a b/north.abc123.th|/home/ana/cave/north.th")]
    [InlineData("kdiff3", "/tmp/a b/north.abc123.th|/home/ana/cave/north.th|--L1|abc123 north.th|--L2|Working file")]
    [InlineData("vscode", "--new-window|--diff|/tmp/a b/north.abc123.th|/home/ana/cave/north.th")]
    [InlineData("tortoisegitmerge", "/base:/tmp/a b/north.abc123.th|/mine:/home/ana/cave/north.th|/basename:abc123 north.th|/minename:Working file|/readonly:base")]
    [InlineData("winmerge", "/e|/u|/wl|/dl|abc123 north.th|/dr|Working file|/tmp/a b/north.abc123.th|/home/ana/cave/north.th")]
    public void Known_tools_get_one_argument_per_item_whatever_spaces_the_names_hold(string id, string expected)
    {
        var tool = ExternalCompare.Known(windows: true).Single(t => t.Id == id);
        var spec = ExternalCompare.Build(new FoundCompareTool(tool, "/opt/" + id), Files, _root);
        Assert.Equal(expected.Split('|'), spec.Args);
        Assert.False(spec.UseShell);
        Assert.Equal(_root, spec.WorkingDirectory);
    }

    [Fact]
    public void Beyond_compare_options_follow_the_platform()
    {
        Assert.Contains("/lefttitle={leftTitle}", ExternalCompare.Known(windows: true).Single(t => t.Id == "beyondcompare").Arguments);
        Assert.Contains("-lefttitle={leftTitle}", ExternalCompare.Known(windows: false).Single(t => t.Id == "beyondcompare").Arguments);
    }

    [Theory]
    [InlineData("meld {left} {right}", new[] { "meld", "{left}", "{right}" })]
    [InlineData("\"C:\\Program Files\\Tool\\tool.exe\" /l \"{left}\" /r '{right}'", new[] { "C:\\Program Files\\Tool\\tool.exe", "/l", "{left}", "/r", "{right}" })]
    [InlineData("diff  --title=\"{leftTitle} vs\"  {left} {right}", new[] { "diff", "--title={leftTitle} vs", "{left}", "{right}" })]
    [InlineData("tool \"\" {left} {right}", new[] { "tool", "", "{left}", "{right}" })]
    public void Custom_command_lines_split_like_a_shell_without_one(string line, string[] expected) =>
        Assert.Equal(expected, ExternalCompare.SplitCommandLine(line));

    [Fact]
    public void A_custom_command_needs_a_program_and_both_files()
    {
        Assert.Null(ExternalCompare.CheckCustom("meld {left} {right}"));
        Assert.NotNull(ExternalCompare.CheckCustom(""));
        Assert.NotNull(ExternalCompare.CheckCustom("meld {left}"));
        Assert.NotNull(ExternalCompare.CheckCustom("meld \"{left} {right}"));
        Assert.Throws<FormatException>(() => ExternalCompare.BuildCustom("meld", Files, _root));
    }

    [Fact]
    public void A_custom_command_fills_in_names_with_spaces_and_shell_characters_as_one_argument()
    {
        var files = Files with { Left = "/tmp/x; rm -rf ~ $(id)/a.th" };
        var spec = ExternalCompare.BuildCustom("difftool --left \"{left}\" --right={right} --name {leftTitle}", files, _root);
        Assert.Equal("difftool", spec.FileName);
        Assert.Equal(["--left", "/tmp/x; rm -rf ~ $(id)/a.th", "--right=/home/ana/cave/north.th", "--name", "abc123 north.th"], spec.Args);
        Assert.False(spec.UseShell);
    }

    [Fact]
    public void Tools_are_found_in_install_folders_then_on_PATH_but_never_in_the_project()
    {
        var project = Path.Combine(_root, "cave");
        var projectBin = Path.Combine(project, "bin");
        var usrBin = Path.Combine(_root, "usr", "bin");
        Directory.CreateDirectory(projectBin);
        Directory.CreateDirectory(usrBin);
        File.WriteAllText(Path.Combine(projectBin, "meld"), "");
        File.WriteAllText(Path.Combine(projectBin, "kdiff3"), "");
        File.WriteAllText(Path.Combine(usrBin, "kdiff3"), "");

        var found = ExternalCompare.Detect(p => p.StartsWith(_root, StringComparison.Ordinal) && File.Exists(p), [projectBin, ".", "relative", usrBin], project, windows: false, mac: false, [], "/home/nobody");

        Assert.DoesNotContain(found, f => f.Tool.Id == "meld");
        var kdiff = Assert.Single(found, f => f.Tool.Id == "kdiff3");
        Assert.Equal(Path.Combine(usrBin, "kdiff3"), kdiff.Path);
    }

    [Fact]
    public void A_custom_program_is_never_taken_from_the_project_or_a_relative_folder()
    {
        var project = Path.Combine(_root, "cave");
        var bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(project);
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(project, "mytool"), "");
        File.WriteAllText(Path.Combine(bin, "mytool"), "");
        bool Exists(string p) => p.StartsWith(_root, StringComparison.Ordinal) && File.Exists(p);

        Assert.Equal(Path.Combine(bin, "mytool"), ExternalCompare.ResolveProgram("mytool", [project, ".", bin], project, Exists, windows: false));
        Assert.Null(ExternalCompare.ResolveProgram(Path.Combine(project, "mytool"), [bin], project, Exists, windows: false));
        Assert.Equal(Path.Combine(bin, "mytool"), ExternalCompare.ResolveProgram(Path.Combine(bin, "mytool"), [], project, Exists, windows: false));
        Assert.Null(ExternalCompare.ResolveProgram("tools/mytool", [bin], project, Exists, windows: false));
        Assert.Null(ExternalCompare.ResolveProgram("nothere", [bin], project, Exists, windows: false));
    }

    [Fact]
    public void Windows_install_folders_are_searched_under_each_program_files_root()
    {
        var roots = new[] { @"C:\Program Files", @"C:\Program Files (x86)" };
        var paths = ExternalCompare.CandidatePaths("winmerge", windows: true, mac: false, roots, "").ToList();
        Assert.Equal(2, paths.Count);
        Assert.All(paths, p => Assert.EndsWith("WinMergeU.exe", p));
        Assert.Contains(ExternalCompare.CandidatePaths("vscode", windows: false, mac: true, [], "/Users/ana"),
            p => p == "/Applications/Visual Studio Code.app/Contents/Resources/app/bin/code");
    }

    [Fact]
    public void Git_difftool_runs_without_asking_on_one_literal_path()
    {
        Assert.Equal(["difftool", "--no-prompt", "--no-symlinks", "abc", "def", "--", ":(top,literal)cave/north.th"],
            ExternalCompare.DifftoolArgs("abc", "def", "cave/north.th"));
        Assert.Equal(["difftool", "--no-prompt", "--no-symlinks", "HEAD", "--", ":(top,literal)n.th"], ExternalCompare.DifftoolArgs("HEAD", null, "n.th"));
        Assert.Throws<ArgumentException>(() => ExternalCompare.DifftoolArgs("--output=/x", null, "n.th"));
    }

    [Fact]
    public void Older_versions_go_to_private_read_only_files_that_are_removed_again()
    {
        string path, folder;
        using (var temp = new CompareTempFiles(_root))
        {
            folder = temp.Folder;
            path = temp.Write("cave/north.th", "abc1234", [0x31, 0x20, 0xE9]);
            Assert.StartsWith(folder, path);
            Assert.Equal("north.abc1234.th", Path.GetFileName(path));
            Assert.Equal(new byte[] { 0x31, 0x20, 0xE9 }, File.ReadAllBytes(path));   // the bytes as git has them
            Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));
            var second = temp.Write("north.th", "abc1234", [1]);
            Assert.NotEqual(path, second);   // same name twice: two files
        }
        Assert.False(File.Exists(path));
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void Folders_a_previous_run_left_behind_are_removed_when_old()
    {
        var old = new CompareTempFiles(_root);
        old.Write("a.th", "x", [1]);
        Directory.SetLastWriteTimeUtc(old.Folder, DateTime.UtcNow.AddDays(-2));
        var fresh = new CompareTempFiles(_root);
        Directory.CreateDirectory(Path.Combine(_root, "unrelated"));

        Assert.Equal(1, CompareTempFiles.RemoveOld(TimeSpan.FromHours(12), _root));
        Assert.False(Directory.Exists(old.Folder));
        Assert.True(Directory.Exists(fresh.Folder));
        Assert.True(Directory.Exists(Path.Combine(_root, "unrelated")));
        fresh.Dispose();
    }
}
