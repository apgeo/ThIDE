// Reading a commit's files for the survey comparison: the parsers of ls-tree and diff --name-status,
// and, against the real git on throw-away repositories with invented surveys, two commits (and a
// commit and the working tree) compared survey by survey.

using System.Diagnostics;
using System.Text;
using Therion.Workspace.History;

namespace Therion.Vcs.Tests;

public sealed class GitRevisionFilesParsingTests
{
    [Fact]
    public void Reads_the_tree_listing_and_leaves_out_submodules()
    {
        var output = Encoding.UTF8.GetBytes(
            "100644 blob 1111111111111111111111111111111111111111      12\tcave.th\0" +
            "100644 blob 2222222222222222222222222222222222222222       0\tsub dir/empty é.th\0" +
            "160000 commit 3333333333333333333333333333333333333333       -\tvendor\0");

        var files = GitRevisionFiles.ParseTree(output);

        Assert.Equal(
            [new GitTreeFile("cave.th", "1111111111111111111111111111111111111111", 12),
             new GitTreeFile("sub dir/empty é.th", "2222222222222222222222222222222222222222", 0)],
            files);
    }

    [Fact]
    public void Reads_renames_from_name_status()
    {
        var output = Encoding.UTF8.GetBytes("M\0cave.th\0R087\0old.th\0new/old.th\0A\0side.th\0C100\0a.th\0b.th\0D\0gone.th\0");

        Assert.Equal([new GitRename("old.th", "new/old.th", 87)], GitRevisionFiles.ParseRenames(output));
    }

    [Fact]
    public void Cuts_concatenated_blobs_by_size_or_refuses()
    {
        var parts = GitRevisionFiles.Split([1, 2, 3, 4, 5, 6], [2, 0, 4]);
        Assert.NotNull(parts);
        Assert.Equal([new byte[] { 1, 2 }, [], new byte[] { 3, 4, 5, 6 }], parts!);
        Assert.Null(GitRevisionFiles.Split([1, 2, 3], [1, 1]));
    }
}

public sealed class GitRevisionFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "thide-vcs-rev-" + Guid.NewGuid().ToString("N"));

    public GitRevisionFilesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, true);
        }
        catch { /* best effort */ }
    }

    private static string Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo(RealGit.Executable!)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in new[] { "-C", dir, "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false",
                     "-c", "init.defaultBranch=main", "-c", "core.autocrlf=false" }.Concat(args))
            psi.ArgumentList.Add(a);
        psi.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        psi.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {stderr}");
        return stdout.Result;
    }

    private static void Write(string dir, string rel, string text) => Write(dir, rel, Encoding.UTF8.GetBytes(text));

    private static void Write(string dir, string rel, byte[] bytes)
    {
        var full = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
    }

    private string Commit(string repo, string message)
    {
        Git(repo, "add", "-A");
        Git(repo, "commit", "-q", "-m", message);
        return Git(repo, "rev-parse", "HEAD").Trim();
    }

    /// <summary>The real git, with the arguments of every run kept.</summary>
    private sealed class Recording : IGitProcessStarter
    {
        public List<IReadOnlyList<string>> Runs { get; } = new();

        public Task<GitResult> StartAsync(Therion.Build.Automation.ProcessSpec spec, CancellationToken ct)
        {
            lock (Runs) Runs.Add(spec.Args);
            return ProcessRunnerGitStarter.Instance.StartAsync(spec, ct);
        }
    }

    private readonly Recording _git = new();

    private async Task<(GitRevisionFiles Files, GitRepository Repo)> Open(string repo)
    {
        var runner = new GitRunner(RealGit.Executable!, _ => true, _git);
        var (found, error) = await runner.DiscoverAsync(repo);
        Assert.Null(error);
        return (new GitRevisionFiles(runner, found!), found!);
    }

    private string NewRepo()
    {
        var repo = Path.Combine(_root, "area");
        Directory.CreateDirectory(repo);
        Git(repo, "init", "-q");
        return repo;
    }

    private static readonly string Cave = Lf("""
        survey cave
          input entrance.th
          input lower.th
          equate 2@entrance 0@lower
        endsurvey
        """);

    private static readonly string Lower = Lf("""
        survey lower
          centreline
            team "Dan Vasile"
            data normal from to length compass clino
            0 1 4.0 0 -45
          endcentreline
        endsurvey
        """);

    /// <summary>LF line ends whatever the checkout gave this file.</summary>
    private static string Lf(string text) => text.Replace("\r\n", "\n");

    private static byte[] EntranceLatin1(string extra = "") => Encoding.Latin1.GetBytes(Lf($$"""
        encoding iso8859-1
        survey entrance -title "Entrée"
          centreline
            date 2026.02.14
            team "Hélène Dupré"
            data normal from to length compass clino
            1 2 10.0 90 0
        {{extra}}
          endcentreline
        endsurvey
        """));

    [GitFact]
    public async Task Two_commits_compare_survey_by_survey()
    {
        var repo = NewRepo();
        Write(repo, "caves/thconfig", "source cave.th\n");
        Write(repo, "caves/cave.th", Cave);
        Write(repo, "caves/entrance.th", EntranceLatin1());
        Write(repo, "caves/lower.th", Lower);
        Write(repo, "caves/plan.th2", "encoding utf-8\n");
        Write(repo, "README.md", "not a survey file\n");
        var first = Commit(repo, "first");

        Write(repo, "caves/entrance.th", EntranceLatin1("    2 3 6.5 180 -5\n    3 - 1.0 0 0\n    3 - 1.0 90 0"));
        File.Delete(Path.Combine(repo, "caves", "lower.th"));
        Write(repo, "caves/deep/lower.th", Lower.Replace("4.0", "4.2"));
        Write(repo, "caves/cave.th", Cave.Replace("input lower.th", "input deep/lower.th"));
        var second = Commit(repo, "second");

        var (reader, found) = await Open(repo);
        var before = await reader.ReadAsync(first, ProjectFiles.IsSurveyFile);
        var after = await reader.ReadAsync(second, ProjectFiles.IsSurveyFile);
        var renames = await reader.RenamesAsync(first, second);
        var changes = SurveyDiff.Compare(
            ProjectFiles.FromMemory(found.TopLevel, before!), ProjectFiles.FromMemory(found.TopLevel, after!), "caves/thconfig",
            new SurveyDiffOptions(Renames: [.. renames.Select(r => (r.OldPath, r.NewPath))]));

        Assert.DoesNotContain("README.md", before!.Keys);
        var entrance = Assert.Single(changes.Surveys, s => s.Survey == "entrance.cave");
        Assert.Equal(("Entrée", 1, 6.5, 2), (entrance.Title, entrance.ShotsAdded, entrance.LengthAdded, entrance.SplaysAdded));
        Assert.Equal(["Hélène Dupré"], entrance.Team);
        var lower = Assert.Single(changes.Surveys, s => s.Survey == "lower.cave");
        Assert.Equal(1, lower.ShotsChanged);
        Assert.Contains(new FileChange(FileChangeKind.Renamed, "caves/deep/lower.th", "caves/lower.th"), changes.Files);
        Assert.Contains(changes.Includes, i => i is { Kind: ChangeKind.Added, From: "caves/cave.th", To: "caves/deep/lower.th" });
        Assert.Empty(changes.Problems);

        var message = SurveyCommitMessage.Build(changes)!;
        Assert.Equal(CommitMessageKeys.UpdateSurveys, message.Subject.Key);
    }

    [GitFact]
    public async Task A_commit_compares_with_the_working_tree()
    {
        var repo = NewRepo();
        Write(repo, "thconfig", "source cave.th\n");
        Write(repo, "cave.th", Cave);
        Write(repo, "entrance.th", EntranceLatin1());
        Write(repo, "lower.th", Lower);
        Commit(repo, "first");
        Write(repo, "lower.th", Lower.Replace("    0 1 4.0 0 -45", "    0 1 4.0 0 -45\n    1 2 3.5 0 0"));

        var (reader, found) = await Open(repo);
        var head = await reader.ReadAsync("HEAD", ProjectFiles.IsSurveyFile);
        var changes = SurveyDiff.Compare(ProjectFiles.FromMemory(found.TopLevel, head!), ProjectFiles.FromDisk(found.TopLevel), "thconfig");

        var lower = Assert.Single(changes.Surveys);
        Assert.Equal(("lower.cave", 1, 3.5), (lower.Survey, lower.ShotsAdded, lower.LengthAdded));
        Assert.Equal([new FileChange(FileChangeKind.Modified, "lower.th")], changes.Files);
    }

    [GitFact]
    public async Task Many_files_come_back_byte_for_byte()
    {
        var repo = NewRepo();
        var written = new Dictionary<string, byte[]>();
        var rnd = new Random(3);
        for (int i = 0; i < GitRevisionFiles.BatchSize + 90; i++)
        {
            var bytes = new byte[i % 5 == 0 ? 0 : rnd.Next(1, 300)];
            rnd.NextBytes(bytes);
            if (i % 7 == 0) bytes = Encoding.UTF8.GetBytes("same content\n");   // one blob, many paths
            written[$"d{i % 4}/f{i}.th"] = bytes;
            Write(repo, $"d{i % 4}/f{i}.th", bytes);
        }
        var commit = Commit(repo, "many");

        var (reader, _) = await Open(repo);
        var files = await reader.ReadAsync(commit, _ => true);

        Assert.Equal(written.Count, files!.Count);
        foreach (var (path, bytes) in written) Assert.Equal(bytes, files[path]);
        // Read in batches, each blob once: no file had to be read on its own.
        int blobs = written.Values.Select(Convert.ToBase64String).Distinct().Count();
        int batches = (blobs + GitRevisionFiles.BatchSize - 1) / GitRevisionFiles.BatchSize;
        Assert.True(batches >= 2);
        Assert.Equal(batches, _git.Runs.Count(r => r.Contains("show")));
        Assert.DoesNotContain(_git.Runs, r => r.Contains("cat-file"));

        // A second read of the same commit reads no blob again.
        await reader.ReadAsync(commit, _ => true);
        Assert.Equal(batches, _git.Runs.Count(r => r.Contains("show")));
    }

    [GitFact]
    public async Task No_commit_or_a_wrong_name_is_null()
    {
        var repo = NewRepo();
        var (reader, _) = await Open(repo);

        Assert.Null(await reader.ListAsync("HEAD"));
        Write(repo, "a.th", "survey a\nendsurvey\n");
        Commit(repo, "one");
        Assert.Null(await reader.ReadAsync("no-such-branch", _ => true));
        Assert.Single((await reader.ListAsync("HEAD"))!);
    }
}
