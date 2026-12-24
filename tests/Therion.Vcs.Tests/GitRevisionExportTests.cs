// A commit written out for building it: the whole repository from a project in a subfolder, links,
// files kept out of archives, LFS pointers and submodules. Real git, offline, invented files.

using System.Diagnostics;

namespace Therion.Vcs.Tests;

public sealed class GitRevisionExportTests : IDisposable
{
    private const string LfsId = "4d7a214614ab2935c943f9e0ff69d22eadbb8f32b1258daaa5e2ca24d17e2393";
    private const string LfsPointer = "version https://git-lfs.github.com/spec/v1\noid sha256:" + LfsId + "\nsize 12345\n";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "thide-revision-it-" + Guid.NewGuid().ToString("N"));
    private readonly string _globalConfig;
    private string Repo => Path.Combine(_root, "repo");
    private string Out => Path.Combine(_root, "out", "copy");

    public GitRevisionExportTests()
    {
        Directory.CreateDirectory(Repo);
        _globalConfig = Path.Combine(_root, "gitconfig");
        File.WriteAllText(_globalConfig, "[user]\n\tname = Caver\n\temail = caver@example.invalid\n[init]\n\tdefaultBranch = main\n[core]\n\tautocrlf = false\n");
    }

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, true);
        }
        catch { /* best effort */ }
    }

    private Dictionary<string, string> Env => new() { ["GIT_CONFIG_GLOBAL"] = _globalConfig, ["GIT_CONFIG_NOSYSTEM"] = "1" };

    private string Git(string? stdin, params string[] args)
    {
        var psi = new ProcessStartInfo(RealGit.Executable!)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in (string[])["-C", Repo, .. args]) psi.ArgumentList.Add(a);
        foreach (var (k, v) in Env) psi.Environment[k] = v;
        using var p = Process.Start(psi)!;
        p.StandardInput.Write(stdin ?? "");
        p.StandardInput.Close();
        var stderr = p.StandardError.ReadToEndAsync();
        var stdout = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode == 0 ? stdout.Trim() : throw new InvalidOperationException($"git {string.Join(' ', args)}: {stderr.Result}");
    }

    private void Write(string rel, string text)
    {
        var full = Path.Combine(Repo, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    /// <summary>A link put straight into the index, so the test needs no right to create links.</summary>
    private void Link(string path, string target) =>
        Git(null, "update-index", "--add", "--cacheinfo", "120000," + Git(target, "hash-object", "-w", "--stdin") + "," + path);

    private string Commit()
    {
        Git(null, "commit", "-q", "-m", "x");
        return Git(null, "rev-parse", "HEAD");
    }

    private async Task<GitRevisionExport> ExportAsync(string? folder = null)
    {
        var runner = new GitRunner(RealGit.Executable!, _ => true) { ExtraEnvironment = Env };
        var (repo, error) = await runner.DiscoverAsync(folder ?? Repo);
        Assert.Null(error);
        return new GitRevisionExport(runner, repo!);
    }

    private static string[] FilesOf(string folder) =>
        [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    [GitFact]
    public async Task A_project_in_a_subfolder_gets_the_whole_repository_as_it_was()
    {
        Git(null, "init", "-q");
        Write("caves/north/thconfig", "source north.th\n");
        Write("caves/north/north.th", "old\n");
        Write("common/grades.th", "grades\n");
        Write("caves/north/.thide/hooks.json", "{}");
        Git(null, "add", "-A");
        var old = Commit();
        Git(null, "tag", "v1");
        Write("caves/north/north.th", "new\n");
        Git(null, "add", "-A");
        Commit();

        var export = await ExportAsync(Path.Combine(Repo, "caves", "north"));
        Assert.Equal(old, await export.ResolveAsync("v1"));
        Assert.Equal(old, await export.ResolveAsync(old[..8]));
        Assert.Null(await export.ResolveAsync("none"));
        Assert.Null(await export.ResolveAsync("--all"));
        Assert.Contains("common/grades.th", await export.FilesAsync(old));

        var written = await export.WriteAsync(old, Out);

        Assert.Equal(["caves/north/north.th", "caves/north/thconfig", "common/grades.th"], FilesOf(Out));
        Assert.Equal("old\n", File.ReadAllText(Path.Combine(Out, "caves", "north", "north.th")));
        Assert.Empty(written.Gaps);
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(Out)!));   // no archive left
        Assert.Equal("new\n", File.ReadAllText(Path.Combine(Repo, "caves", "north", "north.th")));
        await Assert.ThrowsAsync<IOException>(() => export.WriteAsync(old, Out));
    }

    [GitFact]
    public async Task Links_become_copies_inside_the_commit_and_are_never_created()
    {
        Git(null, "init", "-q");
        var outside = Path.Combine(_root, "today");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "map.pdf"), "today's map");
        Write("data/a.th", "a\n");
        Git(null, "add", "-A");
        Link("cave/a.th", "../data/a.th");
        Link("cave/again.th", "a.th");
        Link("cave/out", outside.Replace('\\', '/'));
        Link("cave/up.pdf", "../../today/map.pdf");
        Link("cave/folder", "../data");
        Link("cave/none.th", "missing.th");
        var oid = Commit();

        var written = await (await ExportAsync()).WriteAsync(oid, Out);

        Assert.Equal(["cave/a.th", "cave/again.th", "data/a.th"], FilesOf(Out));
        Assert.Equal("a\n", File.ReadAllText(Path.Combine(Out, "cave", "again.th")));
        Assert.All(Directory.EnumerateFileSystemEntries(Out, "*", SearchOption.AllDirectories), e => Assert.Null(new FileInfo(e).LinkTarget));
        Assert.Equal(["cave/folder", "cave/none.th", "cave/out", "cave/up.pdf"], written.Gaps.Keys.Order(StringComparer.Ordinal));
        Assert.All(written.Gaps.Values, g => Assert.Equal(ExportGap.SymbolicLink, g));
    }

    [GitFact]
    public async Task Files_kept_out_of_archives_are_written_and_submodules_and_pointers_reported()
    {
        Git(null, "init", "-q");
        Write(".gitattributes", "notes/** export-ignore\n*.jpg filter=lfs diff=lfs merge=lfs -text\n");
        Write("notes/team.th", "notes\n");
        Git(null, "add", "-A");
        var pointer = Git(LfsPointer, "hash-object", "-w", "--stdin");
        Git(null, "update-index", "--add", "--cacheinfo", "100644," + pointer + ",scan.jpg");
        Git(null, "update-index", "--add", "--cacheinfo", "160000," + new string('1', 40) + ",shared");
        var oid = Commit();

        var export = await ExportAsync();
        var written = await export.WriteAsync(oid, Out);
        Assert.Equal("notes\n", File.ReadAllText(Path.Combine(Out, "notes", "team.th")));
        Assert.Equal(new Dictionary<string, ExportGap> { ["scan.jpg"] = ExportGap.LfsPointer, ["shared"] = ExportGap.Submodule }, written.Gaps);

        // With the object downloaded already, the picture itself is written.
        var stored = Path.Combine(Repo, ".git", "lfs", "objects", LfsId[..2], LfsId[2..4]);
        Directory.CreateDirectory(stored);
        File.WriteAllText(Path.Combine(stored, LfsId), "picture");
        written = await export.WriteAsync(oid, Out + "2");
        Assert.Equal("picture", File.ReadAllText(Path.Combine(Out + "2", "scan.jpg")));
        Assert.Equal(["shared"], written.Gaps.Keys);
    }
}
