// The history graph with the real git, offline: branches, tags and the current position, every branch or
// the current one, filters by path, author and text (and hostile filter text), pages, what is not pushed
// or not pulled. Invented survey files only. Skipped when git is not installed.

using System.Diagnostics;
using System.Text;

namespace Therion.Vcs.Tests;

public sealed class HistoryGraphPiecesTests
{
    [Fact]
    public void Refs_are_read_with_their_kind_and_the_commit_they_lead_to()
    {
        string[][] lines =
        [
            ["refs/heads/main", "commit", "aaa", "", "", "", "*", "refs/remotes/origin/main"],
            ["refs/heads/origin/main", "commit", "bbb", "", "", "", " ", ""],
            ["refs/remotes/origin/HEAD", "commit", "ccc", "", "", "refs/remotes/origin/main", " ", ""],
            ["refs/remotes/origin/main", "commit", "ccc", "", "", "", " ", ""],
            ["refs/tags/v1", "tag", "ttt", "commit", "aaa", "", " ", ""],
            ["refs/tags/picture", "blob", "ddd", "", "", "", " ", ""],
        ];
        var snap = HistoryGraph.ParseRefs(Encoding.UTF8.GetBytes(string.Concat(lines.Select(l => string.Join('\0', l) + "\n"))), "aaa");
        Assert.Equal([("main", GitRefKind.LocalBranch, "aaa", true), ("origin/main", GitRefKind.LocalBranch, "bbb", false),
                ("origin/main", GitRefKind.RemoteBranch, "ccc", false), ("v1", GitRefKind.Tag, "aaa", false)],
            snap.Refs.Select(r => (r.Name, r.Kind, r.Oid, r.IsCurrent)));
        Assert.Equal("ccc", snap.UpstreamOid);
        Assert.Equal(["aaa", "ccc"], snap.Tips(false));   // with what waits on the remote
        Assert.Equal(["aaa", "bbb", "ccc"], snap.Tips(true).Order());
    }

    [Theory]
    [InlineData("Merge branch 'trip' into main", "trip", "main")]
    [InlineData("Merge branch 'trip'", "trip", null)]
    [InlineData("Merge remote-tracking branch 'origin/main' into trip", "origin/main", "trip")]
    [InlineData("Merge branch 'main' of example.invalid:club/cave", "main", null)]
    [InlineData("Merge pull request #5 from club/trip", "club/trip", null)]
    [InlineData("Merge tag 'v1' into main", "v1", "main")]
    public void A_merge_subject_names_its_branches(string subject, string from, string? into) =>
        Assert.Equal((from, into), MergeSubject.TryParse(subject));

    [Theory]
    [InlineData("Merge the two maps")]
    [InlineData("Merge branch '")]
    [InlineData("Survey north")]
    public void Other_subjects_name_none(string subject) => Assert.Null(MergeSubject.TryParse(subject));

    [Theory]
    [InlineData("Ștefan Ică <x@example.invalid>", "stefan", true)]
    [InlineData("Ștefan Ică <x@example.invalid>", "ICA", true)]
    [InlineData("Stefan", " ștefan ", true)]
    [InlineData("Ana", "dan", false)]
    [InlineData("Ana", "  ", true)]
    public void Text_matches_whatever_the_case_and_diacritics(string text, string part, bool expected) =>
        Assert.Equal(expected, HistoryGraph.Contains(text, part));
}

public sealed class HistoryGraphIntegrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "thide-graph-it-" + Guid.NewGuid().ToString("N"));
    private readonly string _config;
    private int _minute;

    public HistoryGraphIntegrationTests()
    {
        Directory.CreateDirectory(_root);
        _config = Path.Combine(_root, "gitconfig");
        File.WriteAllText(_config, "[user]\n\tname = Ștefan Ică\n\temail = caver@example.invalid\n[init]\n\tdefaultBranch = main\n[commit]\n\tgpgsign = false\n[core]\n\tautocrlf = false\n");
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

    private Dictionary<string, string> Env => new() { ["GIT_CONFIG_GLOBAL"] = _config, ["GIT_CONFIG_NOSYSTEM"] = "1" };

    private string Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo(RealGit.Executable!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(dir);
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var (k, v) in Env) psi.Environment[k] = v;
        // Each commit a minute after the last, whatever the clock says: the order is the test's.
        var date = $"2026-01-01T{10 + _minute / 60:00}:{_minute % 60:00}:00Z";
        psi.Environment["GIT_AUTHOR_DATE"] = psi.Environment["GIT_COMMITTER_DATE"] = date;
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {stderr}");
        return stdout.Result.Trim();
    }

    private void Commit(string dir, string message, string file, string? author = null)
    {
        _minute++;
        var full = Path.Combine(dir, file.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.AppendAllText(full, $"# {message}\n");
        Git(dir, "add", "-A");
        Git(dir, author is null ? ["commit", "-q", "-m", message] : ["commit", "-q", "-m", message, "--author", author]);
    }

    /// <summary>main: Start, North 1, (merge of trip), North 2; trip: South 1, South 2; idea (not merged): Idea.</summary>
    private string Project()
    {
        var dir = Path.Combine(_root, "project");
        Directory.CreateDirectory(dir);
        Git(dir, "init", "-q");
        Commit(dir, "Start", "index.th");
        Git(dir, "switch", "-q", "-c", "trip");
        Commit(dir, "South 1", "south/a.th", "Ana Pop <ana@example.invalid>");
        Git(dir, "switch", "-q", "main");
        Commit(dir, "North 1", "north/n.th");
        Git(dir, "switch", "-q", "trip");
        Commit(dir, "South 2", "south/a.th", "Ana Pop <ana@example.invalid>");
        Git(dir, "switch", "-q", "main");
        _minute++;
        Git(dir, "merge", "-q", "--no-ff", "--no-edit", "trip");
        Git(dir, "tag", "-a", "season", "-m", "A season");
        Git(dir, "switch", "-q", "-c", "idea");
        Commit(dir, "Idea", "idea.th");
        Git(dir, "switch", "-q", "main");
        Commit(dir, "North 2", "north/n.th");
        return dir;
    }

    private async Task<HistoryGraph> OpenAsync(string dir, IGitProcessStarter? starter = null)
    {
        var runner = new GitRunner(RealGit.Executable!, _ => true, starter) { ExtraEnvironment = Env };
        var (repo, error) = await runner.DiscoverAsync(dir);
        Assert.Null(error);
        return new HistoryGraph(runner, repo!);
    }

    private static async Task<string[]> RowsAsync(HistoryGraph graph, HistoryQuery query)
    {
        var refs = await graph.RefsAsync();
        var index = await graph.IndexAsync(query, refs);
        var page = await graph.PageAsync(index, 0, 100);
        return page.Select(p => p.Entry.Subject + "@" + p.Row.Lane + string.Concat(p.Row.Lines.Where(l => l.Part == GraphLinePart.Out)
            .Select(l => (l.SkipsCommits ? "~" : "<") + l.Lane))).ToArray();
    }

    private static HistoryQuery Path_(string path, bool file) => new(new HistoryScope(path, file));

    [GitFact]
    public async Task The_current_branch_or_every_branch()
    {
        var graph = await OpenAsync(Project());
        Assert.Equal(["North 2@0<0", "Merge branch 'trip'@0<0<1", "South 2@1<1", "North 1@0<0", "South 1@1<1", "Start@0"],
            (await RowsAsync(graph, HistoryQuery.Everything with { Order = HistoryOrder.ByDate })).Select(s => s.Replace(" into main", "")));
        Assert.Equal(["North 2@0<0", "Idea@1<1"], (await RowsAsync(graph, HistoryQuery.Everything with { AllBranches = true })).Take(2));

        var refs = await graph.RefsAsync();
        Assert.Equal("main", refs.CurrentBranch!.Name);
        Assert.Equal(["idea", "main", "trip", "season"], refs.Refs.Select(r => r.Name));
        Assert.True(refs.SameAs(await graph.RefsAsync()));
    }

    [GitFact]
    public async Task By_branch_keeps_a_line_of_work_together()
    {
        var graph = await OpenAsync(Project());
        var subjects = (await RowsAsync(graph, HistoryQuery.Everything)).Select(s => s[..s.IndexOf('@')]).ToList();
        Assert.Equal(6, subjects.Count);
        Assert.Equal("Start", subjects[^1]);
        Assert.Equal(1, Math.Abs(subjects.IndexOf("South 2") - subjects.IndexOf("South 1")));
    }

    [GitFact]
    public async Task The_current_branch_shows_what_waits_for_it_on_the_remote()
    {
        var dir = Project();
        Git(dir, "remote", "add", "origin", "https://example.invalid/cave.git");
        Git(dir, "switch", "-q", "-c", "theirs");
        Commit(dir, "From a teammate", "north/n.th");
        Git(dir, "update-ref", "refs/remotes/origin/main", "theirs");
        Git(dir, "switch", "-q", "main");
        Git(dir, "branch", "-q", "-D", "theirs");
        Commit(dir, "Mine", "south/a.th");
        Git(dir, "branch", "-q", "--set-upstream-to=origin/main");
        var graph = await OpenAsync(dir);

        var refs = await graph.RefsAsync();
        var index = await graph.IndexAsync(HistoryQuery.Everything, refs);
        var page = await graph.PageAsync(index, 0, 100);
        var waiting = page.Single(p => p.Entry.Subject == "From a teammate");
        Assert.Equal(1, waiting.Row.Lane);
        Assert.Equal(0, page.Single(p => p.Entry.Subject == "Mine").Row.Lane);
        Assert.DoesNotContain(page, p => p.Entry.Subject == "Idea");
        var marks = await graph.MarksAsync(refs, allBranches: false);
        Assert.Equal([waiting.Entry.Oid], marks.NotPulled);
        Assert.Equal([waiting.Entry.Oid], marks.Elsewhere);
        Assert.Contains("From a teammate", (await RowsAsync(graph, Path_("north/n.th", true))).Select(s => s[..s.IndexOf('@')]));
    }

    [GitFact]
    public async Task Filters_combine_and_bridge_the_hidden_commits()
    {
        var graph = await OpenAsync(Project());
        Assert.Equal(["North 2@0~0", "North 1@0"], await RowsAsync(graph, Path_("north", false)));
        Assert.Equal(["South 2@0<0", "South 1@0"], await RowsAsync(graph, HistoryQuery.Everything with { Author = "ana pop" }));
        Assert.Equal(["South 2@0<0", "South 1@0"], await RowsAsync(graph, Path_("south/a.th", true)));
        Assert.Equal(["South 1@0"], await RowsAsync(graph, Path_("south", false) with { Author = "ana@", Text = "H 1" }));
        Assert.Equal([], await RowsAsync(graph, Path_("north", false) with { Author = "Ana" }));
        Assert.Equal(["North 2@0~0", "North 1@0"], await RowsAsync(graph, HistoryQuery.Everything with { Author = "stefan ica", Text = "NORTH" }));
    }

    [GitFact]
    public async Task A_file_is_followed_across_a_rename_and_found_on_other_branches()
    {
        var dir = Project();
        Git(dir, "switch", "-q", "idea");
        Commit(dir, "Idea for the south", "south/a.th");
        Git(dir, "switch", "-q", "main");
        _minute++;
        Git(dir, "mv", "south/a.th", "south/b.th");
        Git(dir, "commit", "-q", "-m", "Rename");
        Commit(dir, "South 3", "south/b.th", "Ana Pop <ana@example.invalid>");
        var graph = await OpenAsync(dir);
        var query = Path_("south/b.th", true);

        Assert.Equal(["South 3@0<0", "Rename@0~0", "South 2@0<0", "South 1@0"], await RowsAsync(graph, query));
        // The rename was made by someone else: the older name's commits are found all the same.
        Assert.Equal(["South 3@0~0", "South 2@0<0", "South 1@0"], await RowsAsync(graph, query with { Author = "Ana" }));
        Assert.Contains("Idea for the south@1~1", await RowsAsync(graph, query with { AllBranches = true }));

        var index = await graph.IndexAsync(query, await graph.RefsAsync());
        var rename = (await graph.PageAsync(index, 1, 1)).Single().Entry;
        Assert.Equal(("south/b.th", "south/a.th", 'R'), (rename.Path, rename.OldPath, rename.Status));
    }

    [GitFact]
    public async Task What_the_user_types_never_becomes_an_option()
    {
        var dir = Project();
        var spy = new Spy();
        var graph = await OpenAsync(dir, spy);
        var trap = Path.Combine(_root, "trap");
        foreach (var text in new[] { "--output=" + trap, "-n1", "$(touch x)", "a\0b\nc", "[", "^" })
        {
            Assert.Equal([], await RowsAsync(graph, HistoryQuery.Everything with { Author = text }));
            Assert.Equal([], await RowsAsync(graph, HistoryQuery.Everything with { Text = text }));
            if (!text.Contains('\0')) Assert.Equal([], await RowsAsync(graph, Path_(text, false)));
        }
        Assert.False(File.Exists(trap));
        // Paths come after "--", as literal pathspecs, author and text in no run at all; every run is a
        // background one.
        Assert.All(spy.Runs, run =>
        {
            Assert.Contains("--no-optional-locks", run);
            Assert.DoesNotContain(run.TakeWhile(a => a != "--"), a => a.Contains("--output", StringComparison.Ordinal));
            Assert.All(run.SkipWhile(a => a != "--").Skip(1), a => Assert.StartsWith(":(top,literal)", a));
        });
    }

    [GitFact]
    public async Task Pages_stay_put_while_the_branch_moves_on()
    {
        var dir = Path.Combine(_root, "long");
        Directory.CreateDirectory(dir);
        Git(dir, "init", "-q");
        for (int i = 0; i < 12; i++) Commit(dir, "Trip " + i, "log.th");
        var graph = await OpenAsync(dir);
        var index = await graph.IndexAsync(HistoryQuery.Everything, await graph.RefsAsync());
        var first = await graph.PageAsync(index, 0, 5);
        Commit(dir, "Trip 12", "log.th");
        var next = await graph.PageAsync(index, 5, 5);
        Assert.Equal(Enumerable.Range(2, 10).Reverse().Select(i => "Trip " + i), first.Concat(next).Select(p => p.Entry.Subject));
        Assert.Equal((12, 12), (index.Count, index.Total));
        Assert.Equal(11, index.IndexOf(Git(dir, "rev-list", "--max-parents=0", "HEAD")[..9]));
        Assert.Empty(await graph.PageAsync(index, 12, 5));
    }

    [GitFact]
    public async Task Marks_tell_what_is_not_pushed_not_pulled_and_elsewhere()
    {
        var dir = Project();
        Assert.Empty((await MarksAsync(dir)).NotPushed);   // no remote: nothing to say

        var bare = Path.Combine(_root, "server.git");
        Git(_root, "init", "-q", "--bare", bare);
        Git(dir, "remote", "add", "origin", bare);
        Git(dir, "push", "-q", "-u", "origin", "main");
        Commit(dir, "Pushed by another", "x.th");
        Git(dir, "push", "-q", "origin", "main");
        Git(dir, "reset", "-q", "--hard", "HEAD~1");
        Commit(dir, "Mine", "y.th");

        var marks = await MarksAsync(dir);
        Assert.Equal(["Idea", "Mine"], Subjects(marks.NotPushed));
        Assert.Equal(["Pushed by another"], Subjects(marks.NotPulled));
        Assert.Equal(["Idea", "Pushed by another"], Subjects(marks.Elsewhere));

        IEnumerable<string> Subjects(IEnumerable<string> oids) => oids.Select(o => Git(dir, "log", "-1", "--format=%s", o)).Order();
    }

    private async Task<HistoryMarks> MarksAsync(string dir)
    {
        var graph = await OpenAsync(dir);
        return await graph.MarksAsync(await graph.RefsAsync(), allBranches: true);
    }

    [GitFact]
    public async Task An_empty_repository_has_no_history_and_a_stopped_load_says_so()
    {
        var dir = Path.Combine(_root, "empty");
        Directory.CreateDirectory(dir);
        Git(dir, "init", "-q");
        var graph = await OpenAsync(dir);
        Assert.Equal([], await RowsAsync(graph, HistoryQuery.Everything with { AllBranches = true }));
        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => graph.RefsAsync(stopped.Token));
    }

    [GitFact]
    public async Task A_files_list_does_not_repeat_commits_on_its_next_page()
    {
        var dir = Path.Combine(_root, "file");
        Directory.CreateDirectory(dir);
        Git(dir, "init", "-q");
        for (int i = 0; i < 4; i++) { Commit(dir, "File " + i, "a.th"); Commit(dir, "Other " + i, "b.th"); }
        var runner = new GitRunner(RealGit.Executable!, _ => true) { ExtraEnvironment = Env };
        var (repo, _) = await runner.DiscoverAsync(dir);
        var page = await new GitLog(runner, repo!).ReadAsync(new HistoryScope("a.th", true), 2, 2);
        Assert.Equal(["File 1", "File 0"], page.Entries.Select(e => e.Subject));
        Assert.False(page.HasMore);
    }

    private sealed class Spy : IGitProcessStarter
    {
        public List<IReadOnlyList<string>> Runs { get; } = [];
        public Task<GitResult> StartAsync(Therion.Build.Automation.ProcessSpec spec, CancellationToken ct)
        {
            lock (Runs) Runs.Add(spec.Args.ToList());
            return ProcessRunnerGitStarter.Instance.StartAsync(spec, ct);
        }
    }
}
