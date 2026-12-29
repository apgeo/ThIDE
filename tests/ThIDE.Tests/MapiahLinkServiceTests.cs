// The Mapiah live link inside ThIDE, end to end over a real loopback socket with a fake Mapiah:
// launching linked, switching the linked Mapiah to a file, selection both ways (with the echo guard),
// highlight layers, the overwrite question for sketches with unsaved Mapiah edits, and the reload sent
// after ThIDE writes a sketch. Invented project in a temp folder; git is scripted.

using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Therion.Build.Git;
using Therion.Build.Mapiah.Bridge;
using Therion.Core;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

public sealed class MapiahLinkServiceTests
{
    /// <summary>Ends a wait whose signal never comes, so a fault fails the test instead of hanging the run.
    /// Nothing is timed by it: every wait below ends on its signal.</summary>
    internal static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);

    private const string Thconfig = "encoding utf-8\nsource cave.th\n";
    private static readonly string CaveTh = """
        encoding utf-8
        survey cave
          centreline
            fix 1 100 200 300
            data normal from to length compass clino
            1 2 10 90 0
            2 3 10 90 0
          endcentreline
          input plan.th2
        endsurvey
        """.ReplaceLineEndings("\n");
    // Lines: 1 encoding, 2 scrap, 3 station 1 (fixed), 4 station 3, 5 station 77 (unknown), 6 wall, 7 endline, 8 endscrap.
    private static readonly string PlanTh2 = """
        encoding utf-8
        scrap s1 -projection plan
          point 10 20 station -name 1
          point 30 40 station -name 3
          point 50 60 station -name 77
          line wall -id w1
          endline
        endscrap
        """.ReplaceLineEndings("\n");

    private sealed class Harness : IAsyncDisposable
    {
        public TempDir Dir { get; } = new();
        public FakeSettings Settings { get; } = new();
        public WorkspaceSessionService Session { get; }
        public DocumentService Documents { get; }
        public RecordingMapiah Mapiah { get; } = new();
        public MapiahLinkService Link { get; }
        /// <summary>The link's clock: it stands still unless the test moves it.</summary>
        public ManualTime Time { get; } = new();
        public string Plan { get; }
        public string Cave { get; }
        public List<string> GitCalls { get; } = new();
        /// <summary>What the scripted <c>git diff</c> answers: by default one changed line, 6.</summary>
        public string Diff { get; set; } = "@@ -6 +6 @@\n-line wall\n+line wall -id w1\n";
        /// <summary>What the scripted <c>git show &lt;rev&gt;:&lt;path&gt;</c> answers (the sketch as it was); null: it fails.</summary>
        public string? Show { get; set; }
        /// <summary>The commits git knows by name (for <c>rev-parse --verify name^{commit}</c>); a name not in here does not exist.</summary>
        public Dictionary<string, string> Refs { get; } = new();

        private readonly object _posted = new();

        public Harness(TimeSpan? linkWait = null, IGitService? gitService = null, IGitSurveyService? survey = null)
        {
            Dir.Write("cave.thconfig", Thconfig);
            Cave = Dir.Write("cave.th", CaveTh);
            Plan = Dir.Write("plan.th2", PlanTh2);
            Session = new WorkspaceSessionService(new StubSniffer(), Settings);
            Documents = new DocumentService(new StubResolver(), Session, Settings);
            GitCommandRunner git = (_, args, _) =>
            {
                lock (GitCalls) GitCalls.Add(string.Join(' ', args));
                var answer = args[0] switch
                {
                    "rev-parse" when args.Contains("--verify") =>
                        Refs.TryGetValue(args[^1].Replace("^{commit}", ""), out var oid) ? (0, oid + "\n") : (1, ""),
                    "rev-parse" => (0, "true\n"),
                    "ls-files" => (0, "plan.th2\n"),
                    "show" => Show is null ? (1, "") : (0, Show),
                    _ => args.Contains("diff") ? (0, Diff) : (1, ""),
                };
                return Task.FromResult<(int, string)?>(answer);
            };
            Link = new MapiahLinkService(Settings, Mapiah, Documents, Session, options: new MapiahLinkOptions
            {
                // One at a time, as on the UI thread the service's state belongs to: the bridge, the watcher and
                // the timers each post from a thread of their own.
                Post = a => { lock (_posted) a(); },
                Time = Time,
                AnswerWait = Wait,
                FollowDelay = TimeSpan.FromMilliseconds(20),
                ReloadDelay = TimeSpan.FromMilliseconds(20),
                ModelRefreshDelay = TimeSpan.FromMilliseconds(20),
                LinkWait = linkWait ?? TimeSpan.FromSeconds(30),
                Git = new GitLineChangeReader(git),
                GitRefreshDelay = TimeSpan.FromMilliseconds(20),
            }, git: gitService, survey: survey);
        }

        public async Task<FakeLinkedMapiah> LaunchAndLinkAsync()
        {
            await Session.SetRootAsync(Dir.Path);
            var result = await Link.EditAsync(Plan);
            Assert.Equal(MapiahEditOutcome.Launched, result.Outcome);
            var launch = Assert.Single(Mapiah.Launches);
            Assert.NotNull(launch.Bridge);
            var linked = WaitFor(() => Link.IsLinked);
            var mapiah = await FakeLinkedMapiah.ConnectAsync(launch.Bridge!.Port, launch.Bridge.Token);
            await linked;
            return mapiah;
        }

        public Task WaitFor(Func<bool> condition)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            // Listening first: a change between a check and the subscription would go unseen.
            Link.StateChanged += (_, _) => { if (condition()) tcs.TrySetResult(); };
            if (condition()) tcs.TrySetResult();
            return tcs.Task.WaitAsync(Wait);
        }

        public async ValueTask DisposeAsync()
        {
            await Link.DisposeAsync();
            await Session.DisposeAsync();
            Dir.Dispose();
        }
    }

    [Fact]
    public async Task Edit_with_Mapiah_launches_it_linked_and_then_switches_the_linked_one_to_the_file()
    {
        await using var h = new Harness();
        await using var mapiah = await h.LaunchAndLinkAsync();
        Assert.True(h.Link.HasLaunchedLinked);
        Assert.Equal("Mapiah 1.4.0", h.Link.PeerDescription);

        var second = h.Link.EditAsync(h.Plan);
        var request = await mapiah.ReadUntilAsync("document/open");
        Assert.Equal(h.Plan, (string?)request["params"]!["file"]);
        Assert.True((bool)request["params"]!["focus"]!);
        await mapiah.AnswerAsync(request, new JsonObject { ["ok"] = true });

        Assert.Equal(MapiahEditOutcome.OpenedInLinkedMapiah, (await second.WaitAsync(Wait)).Outcome);
        Assert.Single(h.Mapiah.Launches);   // no second Mapiah
    }

    [Fact]
    public async Task A_Mapiah_that_does_not_connect_in_time_is_reported_as_not_linked()
    {
        await using var h = new Harness(linkWait: TimeSpan.FromSeconds(30));
        await h.Session.SetRootAsync(h.Dir.Path);
        Assert.Equal(MapiahEditOutcome.Launched, (await h.Link.EditAsync(h.Plan)).Outcome);
        h.Time.Advance(TimeSpan.FromSeconds(29));
        Assert.False(h.Link.LinkWatch.IsCompleted);
        Assert.Null(h.Link.UnlinkedMapiahPath);

        h.Time.Advance(TimeSpan.FromSeconds(1));
        await h.WaitFor(() => h.Link.UnlinkedMapiahPath is not null);
        Assert.Equal("/opt/mapiah/mapiah", h.Link.UnlinkedMapiahPath);
        Assert.False(h.Link.IsLinked);

        // A late link clears the report.
        var launch = Assert.Single(h.Mapiah.Launches);
        await using var mapiah = await FakeLinkedMapiah.ConnectAsync(launch.Bridge!.Port, launch.Bridge.Token);
        await h.WaitFor(() => h.Link.IsLinked && h.Link.UnlinkedMapiahPath is null);
    }

    [Fact]
    public async Task A_Mapiah_that_links_in_time_is_not_reported()
    {
        await using var h = new Harness(linkWait: TimeSpan.FromSeconds(30));
        await using var mapiah = await h.LaunchAndLinkAsync();
        h.Time.Advance(TimeSpan.FromSeconds(30));
        await h.Link.LinkWatch.WaitAsync(Wait);
        Assert.Null(h.Link.UnlinkedMapiahPath);
        Assert.True(h.Link.IsLinked);
    }

    [Fact]
    public async Task With_the_link_off_Mapiah_starts_as_before_without_the_bridge()
    {
        await using var h = new Harness();
        h.Settings.Save(h.Settings.Current with { MapiahLinkEnabled = false });
        Assert.Equal(MapiahEditOutcome.Launched, (await h.Link.EditAsync(h.Plan)).Outcome);
        Assert.Null(Assert.Single(h.Mapiah.Launches).Bridge);
        Assert.False(h.Link.HasLaunchedLinked);
    }

    [Fact]
    public async Task An_opened_sketch_gets_its_station_diagnostic_and_git_layers()
    {
        await using var h = new Harness();
        await using var mapiah = await h.LaunchAndLinkAsync();
        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = h.Plan });

        var layers = new Dictionary<string, JsonNode>();
        while (layers.Count < 3)
        {
            var m = await mapiah.ReadUntilAsync("overlay/set");
            Assert.Equal(h.Plan, (string?)m["params"]!["file"]);
            layers[(string)m["params"]!["layer"]!] = m["params"]!["items"]!;
        }

        var stations = layers["stations"].AsArray();
        Assert.Contains(stations, i => (int)i!["firstLine"]! == 5 && (string?)i["style"] == "error" && ((string?)i["tooltip"])!.Contains("77"));
        Assert.Contains(stations, i => (int)i!["firstLine"]! == 3 && (string?)i["style"] == "info");
        var git = Assert.Single(layers["git"].AsArray());
        Assert.Equal(6, (int)git!["firstLine"]!);
        Assert.Equal("modified", (string?)git["style"]);
        Assert.Contains(h.GitCalls, c => c.Contains("-U0 HEAD --"));
        Assert.True(h.Link.IsOpenInMapiah(h.Plan));
    }

    [Fact]
    public async Task Turning_a_layer_off_clears_it_and_changing_the_git_base_resends_git()
    {
        await using var h = new Harness();
        await using var mapiah = await h.LaunchAndLinkAsync();
        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = h.Plan });
        await h.WaitFor(() => h.Link.IsOpenInMapiah(h.Plan));

        h.Settings.Save(h.Settings.Current with { MapiahShowStationChecks = false });
        var clear = await mapiah.ReadUntilAsync("overlay/clear");
        Assert.Equal("""{"layer":"stations"}""", clear["params"]!.ToJsonString());

        h.Settings.Save(h.Settings.Current with { MapiahGitBase = GitDiffBase.MergeBase });
        var git = await mapiah.ReadUntilAsync("overlay/set", m => (string?)m["params"]!["layer"] == "git" && h.GitCalls.Any(c => c.StartsWith("merge-base")));
        Assert.NotNull(git);
    }

    [Fact]
    public async Task A_named_ref_is_the_diff_base_and_its_tooltips_say_since_that_ref()
    {
        await using var h = new Harness();
        h.Refs["release/1"] = "aaa111";
        h.Settings.Save(h.Settings.Current with { MapiahGitBase = GitDiffBase.Ref, MapiahGitBaseRef = "release/1" });
        await using var mapiah = await h.LaunchAndLinkAsync();
        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = h.Plan });
        var git = await mapiah.ReadUntilAsync("overlay/set", m => (string?)m["params"]!["layer"] == "git");
        Assert.Contains("-U0 aaa111 --", string.Join('\n', h.GitCalls));
        Assert.Contains("since release/1", git["params"]!.ToJsonString());
        Assert.Null(h.Link.GitNote);
    }

    [Fact]
    public async Task A_git_tooltip_says_what_changed_under_the_since_line()
    {
        await using var h = new Harness();
        await using var mapiah = await h.LaunchAndLinkAsync();
        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = h.Plan });
        var git = await mapiah.ReadUntilAsync("overlay/set", m => (string?)m["params"]!["layer"] == "git");
        // The scripted diff turns "line wall" (line 6) into "line wall -id w1".
        var item = Assert.Single(git["params"]!["items"]!.AsArray());
        Assert.Equal("Changed since the last commit\nOptions: — → `-id w1`", (string?)item!["tooltip"]);
    }

    [Fact]
    public async Task A_point_that_only_moved_in_the_file_is_an_info_item_saying_the_drawing_order_changed()
    {
        await using var h = new Harness();
        // The last commit had stations 3 and 1 the other way round; the file on disk has 1 (line 3) before 3 (line 4).
        h.Show = PlanTh2.Replace("point 10 20 station -name 1\n  point 30 40 station -name 3", "point 30 40 station -name 3\n  point 10 20 station -name 1");
        Assert.NotEqual(PlanTh2, h.Show);
        await using var mapiah = await h.LaunchAndLinkAsync();
        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = h.Plan });
        var git = await mapiah.ReadUntilAsync("overlay/set", m => (string?)m["params"]!["layer"] == "git");

        var item = Assert.Single(git["params"]!["items"]!.AsArray());
        Assert.Equal(3, (int)item!["firstLine"]!);
        Assert.Equal(3, (int)item["lastLine"]!);
        Assert.Equal("info", (string?)item["style"]);
        Assert.Equal("Drawing order changed since the last commit", (string?)item["tooltip"]);
        Assert.Contains(h.GitCalls, c => c == "show --no-textconv HEAD:plan.th2");
        Assert.DoesNotContain(h.GitCalls, c => c.Contains(" diff "));

        // Moving between changes works on the element-aware items.
        Assert.Equal("Git change 1 / 1", await h.Link.GoToGitChangeAsync(forward: true));
        Assert.Equal((3, 3), Lines(await NextRevealAsync(mapiah)));
    }

    [Fact]
    public async Task A_base_version_that_does_not_parse_falls_back_to_the_line_diff()
    {
        await using var h = new Harness();
        h.Show = "scrap s1\n  line wall\n    0 0\n";   // no endline, no endscrap
        await using var mapiah = await h.LaunchAndLinkAsync();
        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = h.Plan });
        var git = await mapiah.ReadUntilAsync("overlay/set", m => (string?)m["params"]!["layer"] == "git");

        var item = Assert.Single(git["params"]!["items"]!.AsArray());
        Assert.Equal(6, (int)item!["firstLine"]!);
        Assert.Equal("modified", (string?)item["style"]);
        Assert.Contains(h.GitCalls, c => c.StartsWith("show "));
        Assert.Contains(h.GitCalls, c => c.Contains(" diff "));
    }

    [Fact]
    public async Task The_git_layer_is_read_again_when_the_named_branch_moves()
    {
        var repo = new SourceControlViewModelTests.FakeGit { Current = GitSnapshot.Nothing with { State = GitRepoState.Ready } };
        await using var h = new Harness(gitService: repo);
        h.Refs["topic"] = "aaa111";
        h.Settings.Save(h.Settings.Current with { MapiahGitBase = GitDiffBase.Ref, MapiahGitBaseRef = "topic" });
        await using var mapiah = await h.LaunchAndLinkAsync();
        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = h.Plan });
        await mapiah.ReadUntilAsync("overlay/set", m => (string?)m["params"]!["layer"] == "git");
        int Diffs(string oid) { lock (h.GitCalls) return h.GitCalls.Count(c => c.Contains(" diff ") && c.Contains(" " + oid + " ")); }

        repo.Raise();   // nothing moved
        await Task.Delay(150);
        Assert.Equal(1, Diffs("aaa111"));

        h.Refs["topic"] = "bbb222";   // the branch moves; HEAD and status stay as they are
        repo.Raise();
        await mapiah.ReadUntilAsync("overlay/set", m => (string?)m["params"]!["layer"] == "git");
        Assert.Equal(1, Diffs("bbb222"));
    }

    [Fact]
    public async Task A_deleted_base_ref_empties_the_git_layer_and_leaves_a_note()
    {
        var repo = new SourceControlViewModelTests.FakeGit { Current = GitSnapshot.Nothing with { State = GitRepoState.Ready } };
        await using var h = new Harness(gitService: repo);
        h.Refs["topic"] = "aaa111";
        h.Settings.Save(h.Settings.Current with { MapiahGitBase = GitDiffBase.Ref, MapiahGitBaseRef = "topic" });
        await using var mapiah = await h.LaunchAndLinkAsync();
        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = h.Plan });
        await mapiah.ReadUntilAsync("overlay/set", m => (string?)m["params"]!["layer"] == "git");

        h.Refs.Remove("topic");
        repo.Raise();
        var empty = await mapiah.ReadUntilAsync("overlay/set", m => (string?)m["params"]!["layer"] == "git");
        Assert.Empty((JsonArray)empty["params"]!["items"]!);
        Assert.Contains("topic", h.Link.GitNote);
        Assert.Null(await h.Link.ResolveGitRefAsync("topic", h.Plan));
    }

    [Fact]
    public async Task A_commit_or_branch_switch_resends_the_git_layer_but_a_plain_status_refresh_does_not()
    {
        var repo = new SourceControlViewModelTests.FakeGit { Current = GitSnapshot.Nothing with { State = GitRepoState.Ready } };
        await using var h = new Harness(gitService: repo);
        await using var mapiah = await h.LaunchAndLinkAsync();
        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = h.Plan });
        await mapiah.ReadUntilAsync("overlay/set", m => (string?)m["params"]!["layer"] == "git");
        int Diffs() { lock (h.GitCalls) return h.GitCalls.Count(c => c.Contains(" diff ")); }
        var before = Diffs();

        // Same HEAD and branch (a status refresh after an edit): nothing is read again.
        repo.Raise();
        await Task.Delay(150);
        Assert.Equal(before, Diffs());

        // A commit moves HEAD: the git layer is read and sent again.
        repo.Current = repo.Current with { Status = new Therion.Vcs.RepoStatus(new Therion.Vcs.GitBranchInfo("main", "abc123", null, 0, 0), []) };
        repo.Raise();
        await mapiah.ReadUntilAsync("overlay/set", m => (string?)m["params"]!["layer"] == "git");
        await h.WaitFor(() => Diffs() > before);
    }

    /// <summary>The moved stations the survey comparison gives, the same for every base; counts the computations.</summary>
    private sealed class FakeSurvey : IGitSurveyService
    {
        private readonly List<string> _calls = new();
        public Dictionary<string, double> Moved { get; } = new();
        public string[] Calls { get { lock (_calls) return [.. _calls]; } }

        public Task<IReadOnlyDictionary<string, double>?> MovedStationsAsync(string revision, CancellationToken ct)
        {
            lock (_calls) _calls.Add(revision);
            return Task.FromResult<IReadOnlyDictionary<string, double>?>(new Dictionary<string, double>(Moved));
        }

        public Task<GitSurveyContext?> ContextAsync() => throw new NotSupportedException();
        public Task<string?> SuggestCommitMessageAsync(GitSurveyContext ctx, IReadOnlyList<Therion.Vcs.CommitCandidate> files, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<CommitCheck> CheckBeforeCommitAsync(IReadOnlyList<string> fullPaths, CancellationToken ct) => throw new NotSupportedException();
        public Task<Therion.Workspace.History.SensitiveScan> ScanPushAsync(GitSurveyContext ctx, string? before, string after, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<Therion.Workspace.History.ChangeReport> BuildReportAsync(GitSurveyContext ctx, string from, string to, CancellationToken ct) =>
            throw new NotSupportedException();
        public System.Globalization.CultureInfo MessageCulture => System.Globalization.CultureInfo.InvariantCulture;
    }

    private static bool IsLayer(JsonNode m, string layer) => (string?)m["params"]!["layer"] == layer;

    [Fact]
    public async Task Stations_the_survey_data_moved_are_warnings_in_the_git_stations_layer()
    {
        var survey = new FakeSurvey();
        survey.Moved["3@cave"] = 0.4243;
        survey.Moved["9@cave"] = 1.5;   // not drawn in this sketch
        await using var h = new Harness(survey: survey);
        h.Refs["HEAD"] = "head01";
        await using var mapiah = await h.LaunchAndLinkAsync();
        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = h.Plan });

        var layer = await mapiah.ReadUntilAsync("overlay/set", m => IsLayer(m, "git-stations"));
        Assert.Equal(h.Plan, (string?)layer["params"]!["file"]);
        var item = Assert.Single(layer["params"]!["items"]!.AsArray());
        Assert.Equal(4, (int)item!["firstLine"]!);
        Assert.Equal("warning", (string?)item["style"]);
        Assert.Equal("3 moved 0.42 m since the last commit — this scrap will morph", (string?)item["tooltip"]);
        Assert.Equal(["head01"], survey.Calls);
    }

    [Fact]
    public async Task Moved_stations_are_computed_once_per_base_and_model_and_again_when_either_changes()
    {
        var survey = new FakeSurvey();
        survey.Moved["3@cave"] = 0.5;
        await using var h = new Harness(survey: survey);
        h.Refs["HEAD"] = "head01";
        h.Refs["topic"] = "topic01";
        await using var mapiah = await h.LaunchAndLinkAsync();
        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = h.Plan });
        await mapiah.ReadUntilAsync("overlay/set", m => IsLayer(m, "git-stations"));

        // Sending the layers again (a save, another sketch) uses what was computed.
        await h.Link.RefreshOverlaysAsync(h.Plan, MapiahOverlayLayers.All);
        await h.Link.RefreshOverlaysAsync(h.Plan, MapiahOverlayLayers.GitStations);
        await mapiah.ReadUntilAsync("overlay/set", m => IsLayer(m, "git-stations"));
        await mapiah.ReadUntilAsync("overlay/set", m => IsLayer(m, "git-stations"));
        Assert.Equal(["head01"], survey.Calls);

        // Another base: computed for its commit, and the tooltip says since when.
        h.Settings.Save(h.Settings.Current with { MapiahGitBase = GitDiffBase.Ref, MapiahGitBaseRef = "topic" });
        var layer = await mapiah.ReadUntilAsync("overlay/set", m => IsLayer(m, "git-stations"));
        Assert.Equal("3 moved 0.50 m since topic — this scrap will morph", (string?)Assert.Single(layer["params"]!["items"]!.AsArray())!["tooltip"]);
        Assert.Equal(["head01", "topic01"], survey.Calls);

        // The survey data changed (a .th file edited outside and re-read): computed again for the new
        // model. Re-reading a file whose text did not change keeps the model as it is.
        File.AppendAllText(h.Cave, "# edited outside\n");
        await h.Session.ReloadFilesFromDiskAsync([h.Cave]);
        await mapiah.ReadUntilAsync("overlay/set", m => IsLayer(m, "git-stations") && survey.Calls.Length == 3);
        Assert.Equal(["head01", "topic01", "topic01"], survey.Calls);
    }

    [Fact]
    public async Task Turning_git_changes_off_clears_the_git_stations_layer_and_without_a_base_it_is_empty()
    {
        var survey = new FakeSurvey();
        survey.Moved["3@cave"] = 0.5;
        await using var h = new Harness(survey: survey);   // no commit: HEAD names nothing
        await using var mapiah = await h.LaunchAndLinkAsync();
        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = h.Plan });

        var empty = await mapiah.ReadUntilAsync("overlay/set", m => IsLayer(m, "git-stations"));
        Assert.Empty(empty["params"]!["items"]!.AsArray());
        Assert.Empty(survey.Calls);

        h.Settings.Save(h.Settings.Current with { MapiahShowGitChanges = false });
        var clear = await mapiah.ReadUntilAsync("overlay/clear", m => IsLayer(m, "git-stations"));
        Assert.Equal("""{"layer":"git-stations"}""", clear["params"]!.ToJsonString());
    }

    // Three changes in plan.th2: line 3 modified, line 6 modified, lines 8-9 added.
    private const string ThreeChanges = "@@ -3 +3 @@\n-a\n+b\n@@ -6 +6 @@\n-line wall\n+line wall -id w1\n@@ -7,0 +8,2 @@\n+x\n+y\n";

    private static async Task<JsonNode> NextRevealAsync(FakeLinkedMapiah mapiah)
    {
        var reveal = await mapiah.ReadUntilAsync("reveal");
        return reveal["params"]!;
    }

    private static (int First, int Last) Lines(JsonNode reveal)
    {
        var t = Assert.Single(reveal["targets"]!.AsArray());
        return ((int)t!["firstLine"]!, (int)t["lastLine"]!);
    }

    [Fact]
    public async Task Next_and_previous_change_reveal_the_git_hunks_in_order_and_wrap_around()
    {
        await using var h = new Harness { Diff = ThreeChanges };
        await using var mapiah = await h.LaunchAndLinkAsync();
        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = h.Plan });
        await mapiah.ReadUntilAsync("overlay/set", m => (string?)m["params"]!["layer"] == "git");
        var messages = new List<string>();
        h.Link.ChangeNavigated += (_, m) => messages.Add(m);

        var seen = new List<(int, int)>();
        foreach (var forward in new[] { true, true, true, true })   // 3 hunks, then around to the first
        {
            Assert.NotNull(await h.Link.GoToGitChangeAsync(forward));
            var reveal = await NextRevealAsync(mapiah);
            Assert.Equal(h.Plan, (string?)reveal["targets"]![0]!["file"]);
            Assert.True((bool)reveal["open"]!);
            Assert.False((bool)reveal["focus"]!);
            seen.Add(Lines(reveal));
        }
        Assert.Equal([(3, 3), (6, 6), (8, 9), (3, 3)], seen);
        Assert.Equal(["Git change 1 / 3", "Git change 2 / 3", "Git change 3 / 3", "Git change 1 / 3"], messages);

        // Backwards from the first one wraps to the last, then steps back.
        await h.Link.GoToGitChangeAsync(forward: false);
        Assert.Equal((8, 9), Lines(await NextRevealAsync(mapiah)));
        await h.Link.GoToGitChangeAsync(forward: false);
        Assert.Equal((6, 6), Lines(await NextRevealAsync(mapiah)));
    }

    [Fact]
    public async Task The_next_change_starts_from_the_line_the_user_selected_in_Mapiah()
    {
        await using var h = new Harness { Diff = ThreeChanges };
        await using var mapiah = await h.LaunchAndLinkAsync();
        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = h.Plan });
        await mapiah.ReadUntilAsync("overlay/set", m => (string?)m["params"]!["layer"] == "git");

        await h.Link.OnSelectionChangedAsync(Selection(h.Plan, "user", 5, 7));
        await h.Link.GoToGitChangeAsync(forward: true);
        Assert.Equal((6, 6), Lines(await NextRevealAsync(mapiah)));

        // The echo of that reveal (Mapiah selects the whole element, starting earlier) does not move the position.
        await h.Link.OnSelectionChangedAsync(Selection(h.Plan, "reveal", 5, 7));
        await h.Link.GoToGitChangeAsync(forward: true);
        Assert.Equal((8, 9), Lines(await NextRevealAsync(mapiah)));
    }

    [Fact]
    public async Task Without_git_changes_or_with_the_layer_off_navigation_says_so_and_reveals_nothing()
    {
        await using var h = new Harness { Diff = "" };
        await using var mapiah = await h.LaunchAndLinkAsync();
        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = h.Plan });
        await mapiah.ReadUntilAsync("overlay/set", m => (string?)m["params"]!["layer"] == "git");

        Assert.Equal("No git changes in this sketch", await h.Link.GoToGitChangeAsync(forward: true));

        h.Settings.Save(h.Settings.Current with { MapiahShowGitChanges = false });
        await mapiah.ReadUntilAsync("overlay/clear");
        Assert.Contains("Show Git Changes is off", await h.Link.GoToGitChangeAsync(forward: false));
    }

    [Fact]
    public async Task Navigation_without_a_link_does_nothing()
    {
        await using var h = new Harness { Diff = ThreeChanges };
        Assert.Null(await h.Link.GoToGitChangeAsync(forward: true));
    }

    [Fact]
    public async Task Show_Changes_in_Mapiah_opens_the_sketch_turns_the_git_layer_on_and_reveals_the_first_change()
    {
        await using var h = new Harness { Diff = ThreeChanges };
        h.Settings.Save(h.Settings.Current with { MapiahShowGitChanges = false });
        await using var mapiah = await h.LaunchAndLinkAsync();
        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = h.Plan });
        await h.WaitFor(() => h.Link.IsOpenInMapiah(h.Plan));

        var shown = h.Link.ShowGitChangesAsync(h.Plan);
        var open = await mapiah.ReadUntilAsync("document/open");
        Assert.Equal(h.Plan, (string?)open["params"]!["file"]);
        await mapiah.AnswerAsync(open, new JsonObject { ["ok"] = true });
        Assert.True(await shown.WaitAsync(Wait));

        Assert.True(h.Settings.Current.MapiahShowGitChanges);
        var layer = await mapiah.ReadUntilAsync("overlay/set", m => (string?)m["params"]!["layer"] == "git");
        Assert.Equal(3, layer["params"]!["items"]!.AsArray().Count);
        Assert.Equal((3, 3), Lines(await NextRevealAsync(mapiah)));
    }

    [Fact]
    public async Task Show_Changes_in_Mapiah_is_for_sketches_only()
    {
        await using var h = new Harness { Diff = ThreeChanges };
        Assert.False(await h.Link.ShowGitChangesAsync(h.Cave));
    }

    [Fact]
    public async Task A_selection_in_Mapiah_selects_its_lines_in_ThIDE_without_focus_and_echoes_are_ignored()
    {
        await using var h = new Harness();
        await using var mapiah = await h.LaunchAndLinkAsync();
        h.Settings.Save(h.Settings.Current with { MapiahStationShowsDefinition = false });
        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = h.Plan });
        await h.WaitFor(() => h.Link.IsOpenInMapiah(h.Plan));

        await h.Link.OnSelectionChangedAsync(Selection(h.Plan, "reveal", 6, 7));
        Assert.Empty(h.Documents.Documents);   // an echo of a reveal does nothing

        await h.Link.OnSelectionChangedAsync(Selection(h.Plan, "user", 6, 7));
        var doc = Assert.Single(h.Documents.Documents);
        Assert.Equal(h.Plan, doc.FilePath);
        Assert.Equal(6, doc.PendingScroll!.Value.Start.Line);
        Assert.Equal(7, doc.PendingScroll!.Value.End.Line);
        Assert.True(doc.PendingScrollSelectLines);
        Assert.False(doc.PendingScrollFocus);

        // The caret the reveal put there is not sent back to Mapiah as a new selection.
        Assert.Empty(h.Link.CaretTargets(h.Plan, 0, 6, explicitShow: false));
        // A moment later a caret there is the user's own.
        h.Time.Advance(MapiahLinkService.EchoAfterReveal);
        Assert.Equal([new RevealTarget(h.Plan, 6, 6)], h.Link.CaretTargets(h.Plan, 0, 6, explicitShow: false));
    }

    [Fact]
    public async Task A_selection_whose_file_opens_slowly_is_not_sent_back_to_Mapiah()
    {
        await using var h = new Harness();
        await using var mapiah = await h.LaunchAndLinkAsync();
        h.Settings.Save(h.Settings.Current with { MapiahStationShowsDefinition = false });
        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = h.Plan });
        await h.WaitFor(() => h.Link.IsOpenInMapiah(h.Plan));

        // The file takes longer to open than the echo lasts.
        h.Documents.DocumentChanged += (_, _) => h.Time.Advance(TimeSpan.FromSeconds(10));
        var before = h.Time.GetUtcNow();
        await h.Link.OnSelectionChangedAsync(Selection(h.Plan, "user", 6, 7));
        Assert.True(h.Time.GetUtcNow() > before, "opening the file did not move the clock");
        Assert.Empty(h.Link.CaretTargets(h.Plan, 0, 6, explicitShow: false));
    }

    [Fact]
    public async Task A_station_point_picked_in_Mapiah_shows_the_station_definition()
    {
        await using var h = new Harness();
        await using var mapiah = await h.LaunchAndLinkAsync();

        var e = Selection(h.Plan, "user", 4, 4) with
        {
            Elements = [new BridgeElement { Kind = "point", Type = "station", Name = "3", Scrap = "s1", FirstLine = 4, LastLine = 4 }],
        };
        await h.Link.OnSelectionChangedAsync(e);
        var doc = Assert.Single(h.Documents.Documents);
        Assert.Equal(h.Cave, doc.FilePath);
        Assert.False(doc.PendingScrollFocus);
        Assert.Equal(7, doc.PendingScroll!.Value.Start.Line);   // "2 3 10 90 0" declares station 3
    }

    [Fact]
    public async Task The_caret_in_ThIDE_reveals_sketch_lines_and_the_points_that_draw_a_station()
    {
        await using var h = new Harness();
        await using var mapiah = await h.LaunchAndLinkAsync();
        Assert.Empty(h.Link.CaretTargets(h.Plan, 0, 4, explicitShow: false));   // not open in Mapiah yet

        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = h.Plan });
        await h.WaitFor(() => h.Link.IsOpenInMapiah(h.Plan));

        Assert.Equal([new RevealTarget(h.Plan, 4, 4)], h.Link.CaretTargets(h.Plan, 0, 4, explicitShow: false));
        Assert.Equal([new RevealTarget(h.Plan, 2, 6)], h.Link.CaretTargets(h.Plan, 0, 2, explicitShow: false));   // a scrap: all of it

        int at = CaveTh.IndexOf("2 3 10", StringComparison.Ordinal) + 2;   // on "3"
        Assert.Equal([new RevealTarget(h.Plan, 4, 4)], h.Link.CaretTargets(h.Cave, at, 7, explicitShow: false));

        await h.Link.FollowCaretAsync(new SourceSpan(h.Plan, new SourceLocation(3, 1), new SourceLocation(3, 1), 0, 0));
        var reveal = await mapiah.ReadUntilAsync("reveal");
        Assert.Equal($$"""[{"file":{{System.Text.Json.JsonSerializer.Serialize(h.Plan)}},"firstLine":3,"lastLine":3}]""", reveal["params"]!["targets"]!.ToJsonString());
        Assert.False((bool)reveal["params"]!["focus"]!);
    }

    [Fact]
    public async Task Writing_a_sketch_with_unsaved_Mapiah_edits_asks_first_and_sends_reload_after()
    {
        await using var h = new Harness();
        await using var mapiah = await h.LaunchAndLinkAsync();
        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = h.Plan });
        await mapiah.NotifyAsync("document/dirty", new JsonObject { ["file"] = h.Plan, ["dirty"] = true });
        await h.WaitFor(() => h.Link.IsDirtyInMapiah(h.Plan));

        var asked = new List<IReadOnlyList<string>>();
        bool answer = false;
        h.Link.AskOverwrite = paths => { asked.Add(paths); return Task.FromResult(answer); };

        await h.Documents.OpenFileAsync(h.Plan);
        var doc = h.Documents.Documents.Single();
        doc.DocumentText = PlanTh2.Replace("-name 77", "-name 2");

        Assert.False(await h.Documents.SaveDocumentAsync(doc));
        Assert.Equal(PlanTh2, File.ReadAllText(h.Plan));
        Assert.Equal([h.Plan], Assert.Single(asked));

        answer = true;
        Assert.True(await h.Documents.SaveDocumentAsync(doc));
        Assert.Contains("-name 2", File.ReadAllText(h.Plan));
        var reload = await mapiah.ReadUntilAsync("document/reload");
        Assert.Equal(h.Plan, (string?)reload["params"]!["file"]);

        // Agreed once for this round of Mapiah edits: the next write does not ask again.
        doc.DocumentText += "\n";
        Assert.True(await h.Documents.SaveDocumentAsync(doc));
        Assert.Equal(2, asked.Count);
    }

    [Fact]
    public async Task A_sketch_changed_by_another_program_is_reloaded_in_Mapiah_but_not_after_Mapiahs_own_save()
    {
        await using var h = new Harness();
        await using var mapiah = await h.LaunchAndLinkAsync();
        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = h.Plan });
        await h.WaitFor(() => h.Link.IsOpenInMapiah(h.Plan));

        // Mapiah saves: it has that text already, whenever the watcher reports the write.
        await mapiah.NotifyAsync("document/dirty", new JsonObject { ["file"] = h.Plan, ["dirty"] = true });
        await h.WaitFor(() => h.Link.IsDirtyInMapiah(h.Plan));
        File.WriteAllText(h.Plan, PlanTh2.Replace("-name 77", "-name 3"));
        await mapiah.NotifyAsync("document/saved", new JsonObject { ["file"] = h.Plan });
        await h.WaitFor(() => !h.Link.IsDirtyInMapiah(h.Plan));
        while (h.Link.LastSave is null) await Task.Delay(5);
        await h.Link.LastSave.WaitAsync(Wait);   // the project holds the saved text now
        h.Link.OnChangedOutside(h.Plan);
        Assert.False(h.Link.IsReloadPending(h.Plan));

        // A checkout outside ThIDE does the same through the watcher.
        File.WriteAllText(h.Plan, PlanTh2.Replace("-name 77", "-name 2"));
        var reload = await mapiah.ReadUntilAsync("document/reload");
        Assert.Equal(h.Plan, (string?)reload["params"]!["file"]);
    }

    [Fact]
    public async Task Without_Mapiah_edits_ThIDE_writes_without_asking()
    {
        await using var h = new Harness();
        h.Link.AskOverwrite = _ => throw new InvalidOperationException("must not ask");
        Assert.True(await h.Link.ConfirmWriteAsync([h.Plan]));
    }

    [Fact]
    public async Task Disconnecting_clears_what_Mapiah_had_open()
    {
        await using var h = new Harness();
        await using var mapiah = await h.LaunchAndLinkAsync();
        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = h.Plan });
        await h.WaitFor(() => h.Link.IsOpenInMapiah(h.Plan));

        var gone = h.WaitFor(() => !h.Link.IsLinked);
        await h.Link.DisconnectAsync();
        await gone;
        Assert.False(h.Link.IsOpenInMapiah(h.Plan));
        Assert.Equal("shutdown", (string?)(await mapiah.ReadUntilAsync("shutdown"))["method"]);
    }

    [Fact]
    public void Station_and_git_items_carry_the_spec_styles_and_tooltips()
    {
        var equated = MapiahLinkService.StationItem(new Therion.Semantics.Sketches.SketchStationCheck(
            new Therion.Semantics.Sketches.LineRange(4, 4), "3", Therion.Semantics.Sketches.SketchStationStatus.Equated)
        { EquatedWith = ["1@deep"] });
        Assert.Equal(new OverlayItem(4, 4, "equated", "= 1@deep"), equated);

        var git = MapiahLinkService.GitItems(
            [new GitLineChange(1, 2, GitLineChangeKind.Added), new GitLineChange(5, 5, GitLineChangeKind.Removed, 3)], GitDiffBase.Head);
        Assert.Equal(["added", "removed"], git.Select(i => i.Style));
        Assert.Empty(MapiahLinkService.GitItems(null, GitDiffBase.Head));
    }

    private static SelectionChangedParams Selection(string file, string cause, int first, int last) => new()
    {
        Seq = 1,
        File = file,
        Cause = cause,
        Elements = [new BridgeElement { Kind = "line", Type = "wall", Id = "w1", Scrap = "s1", FirstLine = first, LastLine = last }],
    };

    private sealed class StubResolver : Therion.Processing.Abstractions.IProjectEntryPointResolver
    {
        public ValueTask<Therion.Processing.Abstractions.EntryPointResolution> ResolveAsync(string pathOrFolder, CancellationToken ct = default)
            => new(new Therion.Processing.Abstractions.EntryPointResolution(
                System.Collections.Immutable.ImmutableArray<string>.Empty, pathOrFolder, System.Collections.Immutable.ImmutableArray<Diagnostic>.Empty));
    }
}

/// <summary>Records launches instead of starting Mapiah.</summary>
internal sealed class RecordingMapiah : IMapiahService
{
    public List<(string File, MapiahBridgeLaunch? Bridge)> Launches { get; } = new();
    public ValueTask<string?> ResolvePathAsync(CancellationToken ct = default) => new("/opt/mapiah/mapiah");
    public ValueTask<MapiahLaunchResult> EditAsync(string th2Path, MapiahBridgeLaunch? bridge, CancellationToken ct = default)
    {
        Launches.Add((th2Path, bridge));
        return new(new MapiahLaunchResult(MapiahLaunchStatus.Launched, "/opt/mapiah/mapiah"));
    }
}

/// <summary>A linked fake Mapiah: handshake done; reads ThIDE's messages in the background.</summary>
internal sealed class FakeLinkedMapiah : IAsyncDisposable
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    // Awaited, not blocked on: a blocked pool thread is one the bridge's own handlers may be waiting for.
    private readonly Channel<JsonNode> _inbox = Channel.CreateUnbounded<JsonNode>();
    private readonly Task _reader;

    private FakeLinkedMapiah(TcpClient client)
    {
        _client = client;
        _stream = client.GetStream();
        _reader = Task.Run(async () =>
        {
            try
            {
                while (await BridgeFraming.ReadAsync(_stream) is { } body) _inbox.Writer.TryWrite(JsonNode.Parse(body)!);
            }
            catch (Exception) { }
            finally { _inbox.Writer.TryComplete(); }
        });
    }

    public static async Task<FakeLinkedMapiah> ConnectAsync(int port, string token)
    {
        var client = new TcpClient();
        await client.ConnectAsync(System.Net.IPAddress.Loopback, port);
        var m = new FakeLinkedMapiah(client);
        await m.SendAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "initialize",
            ["params"] = new JsonObject
            {
                ["protocolVersion"] = 1, ["token"] = token,
                ["client"] = new JsonObject { ["name"] = "Mapiah", ["version"] = "1.4.0" },
                ["capabilities"] = new JsonArray("reveal", "selection", "overlay", "documentEvents", "open", "reload"),
            },
        });
        var answer = await m.ReadUntilAsync(null, n => n["id"] is not null && n["result"] is not null);
        Assert.Equal("ThIDE", (string?)answer["result"]!["server"]!["name"]);
        await m.NotifyAsync("initialized", new JsonObject());
        return m;
    }

    public Task NotifyAsync(string method, JsonNode @params) =>
        SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = @params });

    public Task AnswerAsync(JsonNode request, JsonNode result) =>
        SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = request["id"]!.DeepClone(), ["result"] = result });

    private Task SendAsync(JsonNode message) => BridgeFraming.WriteAsync(_stream, Encoding.UTF8.GetBytes(message.ToJsonString()));

    /// <summary>The next message with this method (and matching <paramref name="also"/>), skipping others.</summary>
    public async Task<JsonNode> ReadUntilAsync(string? method, Func<JsonNode, bool>? also = null)
    {
        using var limit = new CancellationTokenSource(MapiahLinkServiceTests.Wait);
        try
        {
            await foreach (var m in _inbox.Reader.ReadAllAsync(limit.Token))
                if ((method is null || (string?)m["method"] == method) && (also is null || also(m))) return m;
        }
        catch (OperationCanceledException) { throw new TimeoutException("no " + (method ?? "matching") + " message"); }
        throw new IOException("the link closed before a " + (method ?? "matching") + " message");
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        try { await _reader.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
    }
}
