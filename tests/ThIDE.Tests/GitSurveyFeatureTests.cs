// The survey features of the git screens, with real git on throw-away repositories and invented
// Therion projects (a local bare repository is the remote; nothing is pushed anywhere else): the
// commit message from the survey content and its language, the check before a commit (listed, then
// Commit anyway), the coordinates guard before a push to a public remote and the project's rule, the
// "what changed" report after a pull and from History, the moved-station tolerance setting, and the
// stations the working tree moved (for Mapiah).

using System.Collections.ObjectModel;
using System.Text;
using Therion.Core;
using Therion.Semantics;
using Therion.Syntax;
using Therion.Vcs;
using Therion.Workspace.Editing;
using Therion.Workspace.History;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

public sealed partial class GitSyncServiceTests
{
    // ---- an invented project -----------------------------------------------------------------

    private const string SurveyConfig = "source cave.th\n";
    private const string CaveTh = "survey cave -title \"Sample Cave\"\n  input entrance.th\nendsurvey\n";
    private const string CaveWithLower = "survey cave -title \"Sample Cave\"\n  input entrance.th\n  input lower.th\n  equate 2@entrance 0@lower\nendsurvey\n";

    private static string EntranceTh(string extra = "", string length = "10.0") =>
        "survey entrance\n  centreline\n    date 2026.02.14\n    team \"Sample Caver\"\n" + extra +
        "    data normal from to length compass clino\n    1 2 " + length + " 90 0\n  endcentreline\nendsurvey\n";

    private const string Coordinates = "    cs UTM34N\n    fix 1 500000 5000000 1200\n    station 1 \"Sample entrance\" entrance\n";

    private const string LowerTh =
        "survey lower -title \"Lower passage\"\n  centreline\n    date 2026.02.14\n    team \"Sample Caver\"\n" +
        "    data normal from to length compass clino\n    0 1 4.0 0 -45\n    1 2 3.0 10 0\n  endcentreline\nendsurvey\n";

    /// <summary>A remote holding the invented project (<paramref name="entrance"/> as entrance.th), and two clones.</summary>
    private (string Bare, string A, string B) SurveyTeam(string? entrance = null)
    {
        var seed = Path.Combine(_dir, "seed");
        Directory.CreateDirectory(seed);
        Git(seed, "init", "-q");
        Write(seed, "thconfig", SurveyConfig);
        Write(seed, "cave.th", CaveTh);
        Write(seed, "entrance.th", entrance ?? EntranceTh());
        Git(seed, "add", "-A");
        Git(seed, "commit", "-q", "-m", "Start");
        var bare = Path.Combine(_dir, "remote.git");
        Git(_dir, "clone", "-q", "--bare", seed, bare);
        var a = Path.Combine(_dir, "a");
        var b = Path.Combine(_dir, "b");
        Git(_dir, "clone", "-q", bare, a);
        Git(_dir, "clone", "-q", bare, b);
        _trust.AllowGit(a);
        _trust.AllowGit(b);
        return (bare, a, b);
    }

    private sealed class Probe(bool? answer) : IPublicRemoteProbe
    {
        public int Calls;
        public Task<bool?> IsReadableAnonymouslyAsync(string remoteUrl, CancellationToken ct) { Calls++; return Task.FromResult(answer); }
    }

    private sealed class Successes : INotificationService
    {
        public readonly List<(string Message, string? Label, Action? Action)> Posted = [];
#pragma warning disable CS0067
        event EventHandler<AppNotification>? INotificationService.Posted { add { } remove { } }
        public event EventHandler? UnreadChanged;
#pragma warning restore CS0067
        public ObservableCollection<AppNotification> History { get; } = [];
        public int UnreadCount => 0;
        public void Post(AppNotification notification) { }
        public void Info(string title, string message, string? actionLabel = null, Action? action = null) { }
        public void Success(string title, string message, string? actionLabel = null, Action? action = null) => Posted.Add((message, actionLabel, action));
        public void Warning(string title, string message, string? actionLabel = null, Action? action = null) { }
        public void Error(string title, string message, string? actionLabel = null, Action? action = null) { }
        public void MarkAllRead() { }
        public void Clear() { }
    }

    private GitSurveyService Survey(IGitService git, string root, WorkspaceSemanticModel? model = null) =>
        new(git, _settings, () => Path.Combine(root, "thconfig"), () => model, compiler: null);

    private GitSyncService SurveySync(IGitService git, string root, bool? isPublic = false, WorkspaceSemanticModel? model = null,
        INotificationService? notices = null) =>
        new(git, _trust, _trust, _settings, _dialogs, _remotes, session: null, documents: null, log: null,
            probe: new Probe(isPublic), ops: null, onUi: work => work(), notices, Survey(git, root, model));

    private async Task<FakeGitService> GitAt(string root)
    {
        var runner = RealRunner();
        return new FakeGitService(runner) { Current = await SnapshotAsync(runner, root) };
    }

    private string LastSubject(string dir) => Git(dir, "log", "-1", "--format=%s").Trim();

    /// <summary>The project's .th files, parsed from disk, as the editors would see them.</summary>
    private static WorkspaceSemanticModel ModelOf(string root)
    {
        var parsed = Directory.GetFiles(root, "*.th")
            .ToDictionary(f => Path.GetFullPath(f), f => Therion.Workspace.TherionWorkspace.ParseText(Path.GetFullPath(f), File.ReadAllText(f)));
        return WorkspaceSemanticModel.Build(parsed, Array.Empty<XviFile>(), _ => false, FilePaths.Comparer);
    }

    // ---- the commit message --------------------------------------------------------------------

    [GitFactHere]
    public async Task The_commit_message_comes_from_the_survey_content()
    {
        var (_, _, b) = SurveyTeam();
        Write(b, "lower.th", LowerTh);
        Write(b, "cave.th", CaveWithLower);
        var git = await GitAt(b);

        await SurveySync(git, b).CommitAsync();

        Assert.Equal(Tr.Get("Git_Commit_FromSurvey"), _dialogs.LastSheet!.MessageSource);
        Assert.Equal("Add survey Lower passage (2 shots, 7.0 m), team Sample Caver, 2026-02-14", LastSubject(b));
    }

    [GitFactHere]
    public async Task The_commit_message_language_setting_gives_romanian()
    {
        var (_, _, b) = SurveyTeam();
        Write(b, "lower.th", LowerTh);
        Write(b, "cave.th", CaveWithLower);
        _settings.Save(_settings.Current with { GitMessageLanguage = "ro" });
        var git = await GitAt(b);

        await SurveySync(git, b).CommitAsync();

        Assert.Equal("Adaugă topografia Lower passage (2 vize, 7,0 m), echipa Sample Caver, 2026-02-14", LastSubject(b));
    }

    [GitFactHere]
    public async Task Without_survey_changes_the_message_names_the_files()
    {
        var (_, _, b) = SurveyTeam();
        Write(b, "notes.txt", "a note\n");
        var git = await GitAt(b);

        await SurveySync(git, b).CommitAsync();

        Assert.Equal(Tr.Get("Git_Commit_FromFiles"), _dialogs.LastSheet!.MessageSource);
        Assert.Contains("notes.txt", LastSubject(b));
    }

    [GitFactHere]
    public async Task A_message_the_user_wrote_is_kept()
    {
        var (_, _, b) = SurveyTeam();
        Write(b, "lower.th", LowerTh);
        var git = await GitAt(b);
        _dialogs.Sheet = vm =>
        {
            vm.Message = "Trip of 14 February";
            return vm.Answer();
        };

        await SurveySync(git, b).CommitAsync();

        Assert.Equal("Trip of 14 February", LastSubject(b));
        Assert.True(_dialogs.LastSheet!.MessageEdited);
    }

    [GitFactHere]
    public async Task The_service_keeps_the_draft_for_the_next_commit_only()
    {
        var (_, _, b) = SurveyTeam();
        Write(b, "notes.txt", "a note\n");
        var git = await GitAt(b);
        var sync = SurveySync(git, b);
        var ctx = new GitSurveyContext(RealRunner(), git.Current.Repository!, b);

        var first = sync.CommitAssist(ctx);
        Assert.Null(first.Draft);
        first.KeepDraft!("Trip of 14 February");

        Assert.Equal("Trip of 14 February", sync.CommitAssist(ctx).Draft);
        Assert.Null(sync.CommitAssist(ctx).Draft);   // restored once
    }

    // ---- the check before a commit ---------------------------------------------------------------

    [GitFactHere]
    public async Task Errors_in_the_committed_files_are_listed_and_commit_anyway_commits()
    {
        var (_, _, b) = SurveyTeam();
        Write(b, "entrance.th", EntranceTh().Replace("  endcentreline\n", ""));   // 'endsurvey' with a centreline open
        var git = await GitAt(b);

        await SurveySync(git, b, model: ModelOf(b)).CommitAsync();

        var sheet = _dialogs.LastSheet!;
        Assert.True(sheet.HasCheckErrors);
        Assert.Equal(Tr.Get("Git_Check_CommitAnyway"), sheet.CommitLabel);
        Assert.Contains(sheet.CheckItems, i => i.IsError && i.Location.StartsWith("entrance.th:", StringComparison.Ordinal));
        Assert.Equal("", Git(b, "status", "--porcelain").Trim());   // committed anyway
    }

    [GitFactHere]
    public async Task Cancelling_after_the_check_commits_nothing()
    {
        var (_, _, b) = SurveyTeam();
        Write(b, "entrance.th", EntranceTh().Replace("  endcentreline\n", ""));
        var git = await GitAt(b);
        _dialogs.Sheet = _ => null;

        await SurveySync(git, b, model: ModelOf(b)).CommitAsync();

        Assert.True(_dialogs.LastSheet!.HasCheckErrors);
        Assert.Equal("Start", LastSubject(b));
    }

    [GitFactHere]
    public async Task A_clean_project_says_so_and_commits_plainly()
    {
        var (_, _, b) = SurveyTeam();
        Write(b, "lower.th", LowerTh);
        Write(b, "cave.th", CaveWithLower);
        var git = await GitAt(b);

        await SurveySync(git, b, model: ModelOf(b)).CommitAsync();

        var sheet = _dialogs.LastSheet!;
        Assert.False(sheet.HasCheckErrors);
        Assert.Equal(Tr.Get("Git_Commit_Confirm"), sheet.CommitLabel);
        Assert.StartsWith(Tr.Get("Git_Check_Clean"), sheet.CheckSummary);
    }

    [GitFactHere]
    public async Task A_file_the_project_uses_that_is_left_out_of_the_commit_is_a_warning()
    {
        var (_, _, b) = SurveyTeam();
        Write(b, "lower.th", LowerTh);
        Write(b, "cave.th", CaveWithLower);
        var git = await GitAt(b);
        _dialogs.Sheet = vm =>
        {
            vm.Files.Single(f => f.Path == "lower.th").IsTicked = false;   // only cave.th goes in
            return null;
        };

        await SurveySync(git, b, model: ModelOf(b)).CommitAsync();

        var sheet = _dialogs.LastSheet!;
        var item = Assert.Single(sheet.CheckItems, i => i.Message == string.Format(Tr.Culture, Tr.Get("Git_Check_NewFileFmt"), "lower.th"));
        Assert.False(item.IsError);
        Assert.Equal(("cave.th:3", Path.Combine(b, "cave.th"), 3), (item.Location, item.FullPath, item.Line));   // Go to: the input line

        sheet.Files.Single(f => f.Path == "lower.th").IsTicked = true;
        Assert.DoesNotContain(sheet.CheckItems, i => i.Message.Contains("lower.th", StringComparison.Ordinal));
    }

    [GitFactHere]
    public async Task A_file_the_project_uses_that_gitignore_leaves_out_is_a_warning()
    {
        var (_, _, b) = SurveyTeam();
        Write(b, ".gitignore", "lower.th\n");
        Write(b, "lower.th", LowerTh);
        Write(b, "cave.th", CaveWithLower);
        var git = await GitAt(b);
        _dialogs.Sheet = _ => null;

        await SurveySync(git, b, model: ModelOf(b)).CommitAsync();

        Assert.Contains(_dialogs.LastSheet!.CheckItems,
            i => !i.IsError && i.Message == string.Format(Tr.Culture, Tr.Get("Git_Check_IgnoredFileFmt"), "lower.th"));
    }

    // ---- the coordinates guard before a push -----------------------------------------------------

    private void CommitCoordinates(string dir)
    {
        Write(dir, "entrance.th", EntranceTh(Coordinates));
        Git(dir, "commit", "-q", "-am", "Coordinates");
    }

    private string RemoteSubject(string bare) => Git(bare, "log", "-1", "--format=%s", "main").Trim();

    [GitFactHere]
    public async Task A_push_that_adds_coordinates_to_a_public_remote_shows_the_guard()
    {
        var (bare, _, b) = SurveyTeam();
        CommitCoordinates(b);
        _settings.Save(_settings.Current with { GitCheckPublicRemotes = true });
        var git = await GitAt(b);

        await SurveySync(git, b, isPublic: true).PushAsync();

        var guard = Assert.Single(_dialogs.Guards);
        Assert.False(guard.RuleForbids);
        Assert.Equal(["1@entrance.cave", "1@entrance.cave"], guard.Scan.Located.Select(i => i.Station));
        Assert.Contains(guard.Scan.Located, i => i is { Kind: SensitiveKind.FixedPoint, Cs: "UTM34N" });
        Assert.Equal("Coordinates", RemoteSubject(bare));   // pushed anyway
    }

    [GitFactHere]
    public async Task Cancel_on_the_guard_pushes_nothing()
    {
        var (bare, _, b) = SurveyTeam();
        CommitCoordinates(b);
        _settings.Save(_settings.Current with { GitCheckPublicRemotes = true });
        _dialogs.Guard = new PushGuardAnswer(false, false);
        var git = await GitAt(b);

        await SurveySync(git, b, isPublic: true).SyncAsync();

        Assert.Single(_dialogs.Guards);
        Assert.Equal("Start", RemoteSubject(bare));
    }

    [GitFactHere]
    public async Task A_private_remote_gets_no_guard()
    {
        var (bare, _, b) = SurveyTeam();
        CommitCoordinates(b);
        _settings.Save(_settings.Current with { GitCheckPublicRemotes = true });
        var git = await GitAt(b);

        await SurveySync(git, b, isPublic: false).PushAsync();

        Assert.Empty(_dialogs.Guards);
        Assert.Equal("Coordinates", RemoteSubject(bare));
    }

    [GitFactHere]
    public async Task Coordinates_the_remote_already_has_get_no_guard()
    {
        var (bare, _, b) = SurveyTeam(EntranceTh(Coordinates));
        Write(b, "entrance.th", EntranceTh(Coordinates).Replace("    1 2 10.0 90 0\n", "    1 2 10.0 90 0\n    2 3 4.0 0 0\n"));
        Git(b, "commit", "-q", "-am", "One more shot");
        _settings.Save(_settings.Current with { GitCheckPublicRemotes = true });
        var git = await GitAt(b);

        await SurveySync(git, b, isPublic: true).PushAsync();

        Assert.Empty(_dialogs.Guards);
        Assert.Contains("public", _dialogs.Shown);   // the once-per-remote warning still came
        Assert.Equal("One more shot", RemoteSubject(bare));
    }

    [GitFactHere]
    public async Task The_projects_rule_stops_the_push_even_when_the_public_check_is_off()
    {
        var (bare, _, b) = SurveyTeam();
        CommitCoordinates(b);
        Write(b, ".thide/project.json", "{ \"git\": { \"neverPushCoordinatesPublicly\": true } }\n");
        var git = await GitAt(b);   // GitCheckPublicRemotes is off in these tests

        await SurveySync(git, b, isPublic: true).PushAsync();

        Assert.True(Assert.Single(_dialogs.Guards).RuleForbids);
        Assert.Equal("Start", RemoteSubject(bare));   // the fake said "push": the rule still stops it
    }

    [GitFactHere]
    public async Task The_guard_can_turn_the_projects_rule_on()
    {
        var (bare, _, b) = SurveyTeam();
        CommitCoordinates(b);
        _settings.Save(_settings.Current with { GitCheckPublicRemotes = true });
        _dialogs.Guard = new PushGuardAnswer(false, true);
        var git = await GitAt(b);

        await SurveySync(git, b, isPublic: true).PushAsync();

        Assert.Equal("Start", RemoteSubject(bare));
        Assert.True(ProjectGitRules.NeverPushCoordinatesPublicly(b, Therion.Workspace.ProjectConfigLocation.ProjectFolder));
        Assert.Contains("neverPushCoordinatesPublicly", File.ReadAllText(Path.Combine(b, ".thide", "project.json")));
    }

    private const string RuleOn = "{ \"git\": { \"neverPushCoordinatesPublicly\": true } }\n";

    [GitFactHere]
    public async Task With_the_rule_on_a_remote_that_cannot_be_told_gets_a_warning_that_says_so()
    {
        var (bare, _, b) = SurveyTeam();
        Write(b, ".thide/project.json", RuleOn);
        CommitCoordinates(b);
        _dialogs.Guard = new PushGuardAnswer(true, false, RemoteIsPrivate: true);
        var git = await GitAt(b);

        await SurveySync(git, b, isPublic: null).PushAsync();

        var guard = Assert.Single(_dialogs.Guards);
        Assert.True(guard.RemoteUnknown);
        Assert.False(guard.RuleForbids);   // the user decides: only they know
        Assert.Equal("Coordinates", RemoteSubject(bare));
        Assert.False(_remotes.IsPublic(bare));   // "it is private" is remembered
    }

    [GitFactHere]
    public async Task Cancel_on_the_unknown_remote_warning_pushes_nothing()
    {
        var (bare, _, b) = SurveyTeam();
        Write(b, ".thide/project.json", RuleOn);
        CommitCoordinates(b);
        _dialogs.Guard = new PushGuardAnswer(false, false);
        var git = await GitAt(b);

        await SurveySync(git, b, isPublic: null).PushAsync();

        Assert.True(Assert.Single(_dialogs.Guards).RemoteUnknown);
        Assert.Equal("Start", RemoteSubject(bare));
        Assert.Null(_remotes.IsPublic(bare));
    }

    [GitFactHere]
    public async Task Without_the_rule_a_remote_that_cannot_be_told_gets_no_warning()
    {
        var (bare, _, b) = SurveyTeam();
        CommitCoordinates(b);
        _settings.Save(_settings.Current with { GitCheckPublicRemotes = true });
        var git = await GitAt(b);

        await SurveySync(git, b, isPublic: null).PushAsync();

        Assert.Empty(_dialogs.Guards);
        Assert.Equal("Coordinates", RemoteSubject(bare));
    }

    private string RemoteTags(string bare) => Git(bare, "tag", "--list").Trim();

    [GitFactHere]
    public async Task Pushing_a_tag_that_carries_coordinates_shows_the_guard()
    {
        var (bare, _, b) = SurveyTeam();
        CommitCoordinates(b);   // not pushed: only the tag would carry it
        Git(b, "tag", "-a", "-m", "Edition", "edition-2026");
        _settings.Save(_settings.Current with { GitCheckPublicRemotes = true });
        _dialogs.Guard = new PushGuardAnswer(false, false);
        _dialogs.Tag = tags => new TagChoice(TagAction.Push, tags.Single(t => t.Name == "edition-2026"));
        var git = await GitAt(b);

        await SurveySync(git, b, isPublic: true).ShowTagsAsync();

        var guard = Assert.Single(_dialogs.Guards);
        Assert.True(guard.Tags);
        Assert.Contains(guard.Scan.Located, i => i is { Kind: SensitiveKind.FixedPoint, Cs: "UTM34N" });
        Assert.Equal("", RemoteTags(bare));   // cancelled
    }

    [GitFactHere]
    public async Task The_projects_rule_stops_a_push_of_every_tag()
    {
        var (bare, _, b) = SurveyTeam();
        Write(b, ".thide/project.json", RuleOn);
        CommitCoordinates(b);
        Git(b, "tag", "edition-2026");
        _dialogs.Tag = _ => new TagChoice(TagAction.PushAll);
        var git = await GitAt(b);

        await SurveySync(git, b, isPublic: true).ShowTagsAsync();

        Assert.True(Assert.Single(_dialogs.Guards).RuleForbids);
        Assert.Equal("", RemoteTags(bare));
    }

    [GitFactHere]
    public async Task A_tag_on_a_commit_the_remote_has_gets_no_guard()
    {
        var (bare, _, b) = SurveyTeam(EntranceTh(Coordinates));
        Git(b, "tag", "-a", "-m", "Start", "start");
        _settings.Save(_settings.Current with { GitCheckPublicRemotes = true });
        _dialogs.Tag = _ => new TagChoice(TagAction.PushAll);
        var git = await GitAt(b);

        await SurveySync(git, b, isPublic: true).ShowTagsAsync();

        Assert.Empty(_dialogs.Guards);
        Assert.Equal("start", RemoteTags(bare));
    }

    // ---- what changed --------------------------------------------------------------------------

    [GitFactHere]
    public async Task After_a_pull_the_report_shows_what_teammates_added()
    {
        var (_, a, b) = SurveyTeam();
        Write(a, "lower.th", LowerTh);
        Write(a, "cave.th", CaveWithLower);
        Git(a, "add", "-A");
        Git(a, "commit", "-q", "-m", "Lower passage");
        Git(a, "push", "-q");
        var git = await GitAt(b);
        var notices = new Successes();
        var sync = SurveySync(git, b, notices: notices);

        await sync.PullAsync();

        var range = Assert.IsType<ChangeRange>(sync.LastIncoming);
        var (_, label, action) = Assert.Single(notices.Posted, p => p.Message == Tr.Get("Git_Report_Arrived"));
        Assert.Equal(Tr.Get("Git_Report_SeeWhatChanged"), label);

        var highlight = new PassageHighlightService(Survey(git, b), sync);
        var report = new ChangeReportViewModel(Survey(git, b), sync, highlight);
        ChangeRange? asked = null;
        sync.WhatChangedRequested += (_, r) => asked = r;
        action!();   // "See what changed"
        Assert.Equal(range, asked);

        await report.ShowAsync(range);
        Assert.True(report.HasReport);
        var lower = Assert.Single(report.Surveys);
        Assert.Equal(("lower.cave", "Lower passage", Tr.Get("Git_Report_Added")), (lower.Survey, lower.Title, lower.Change));
        Assert.Equal("Sample Caver", Assert.Single(report.Team).Name);
        Assert.Equal("Lower passage", Assert.Single(report.Commits).Subject);
        Assert.Contains("lower.th", report.ToMarkdown());
        Assert.Contains("lower.cave,Lower passage,", report.ToCsv());

        // the new passages: the report's legs are highlighted, and Show in 3D frames a survey's or a caver's
        Assert.True(highlight.IsOn);
        Assert.Equal([("0@lower.cave", "1@lower.cave"), ("1@lower.cave", "2@lower.cave")], highlight.Legs.Select(l => (l.From, l.To)));
        Assert.True(lower.CanShow3D);
        var framed = new List<PassageFocus>();
        highlight.FocusRequested += (_, f) => framed.Add(f);
        report.ShowSurveyIn3DCommand.Execute(lower);
        report.ShowTeamIn3DCommand.Execute(report.Team[0]);
        Assert.Equal([2, 2], framed.Select(f => f.Legs.Count));
        Assert.Equal("Sample Caver", framed[1].Label);

        // the highlight's own way in: with nothing shown, the last pull's range
        highlight.Clear();
        Assert.True(await highlight.TurnOnAsync());
        Assert.Equal(2, highlight.Legs.Count);
        Assert.Equal(range.Title, highlight.Label);
    }

    /// <summary>b pulls a's new survey: the range the pull brought in.</summary>
    private async Task<(string B, FakeGitService Git, ChangeRange Range)> PulledLowerPassageAsync()
    {
        var (_, a, b) = SurveyTeam();
        Write(a, "lower.th", LowerTh);
        Write(a, "cave.th", CaveWithLower);
        Git(a, "add", "-A");
        Git(a, "commit", "-q", "-m", "Lower passage");
        Git(a, "push", "-q");
        var git = await GitAt(b);
        var sync = SurveySync(git, b);
        await sync.PullAsync();
        return (b, git, Assert.IsType<ChangeRange>(sync.LastIncoming));
    }

    [GitFactHere]
    public async Task The_last_sync_range_is_kept_for_the_project_and_read_after_a_restart()
    {
        var (b, git, range) = await PulledLowerPassageAsync();
        var file = Path.Combine(b, ".thide", "git-last-sync.json");
        Assert.True(File.Exists(file));
        Assert.Equal("", Git(b, "status", "--porcelain").Trim());   // this computer's state: never committed
        Assert.Contains("/.thide/git-last-sync.json", File.ReadAllText(Path.Combine(b, ".git", "info", "exclude")));

        var restarted = SurveySync(git, b);
        Assert.Null(restarted.LastIncoming);
        await restarted.LoadLastIncomingAsync();

        Assert.Equal(range, restarted.LastIncoming);
    }

    [GitFactHere]
    public async Task A_last_sync_range_whose_commits_are_gone_is_forgotten()
    {
        var (b, git, range) = await PulledLowerPassageAsync();
        var file = Path.Combine(b, ".thide", "git-last-sync.json");
        File.WriteAllText(file, File.ReadAllText(file).Replace(range.From, new string('0', 40)));   // as after cloning again

        var restarted = SurveySync(git, b);
        await restarted.LoadLastIncomingAsync();

        Assert.Null(restarted.LastIncoming);
        Assert.False(File.Exists(file));
    }

    [GitFactHere]
    public async Task A_last_sync_range_no_longer_in_the_branch_is_forgotten()
    {
        var (b, git, range) = await PulledLowerPassageAsync();
        Git(b, "reset", "-q", "--hard", range.From);   // history rewritten: the range's end is not in the branch any more

        var restarted = SurveySync(git, b);
        await restarted.LoadLastIncomingAsync();

        Assert.Null(restarted.LastIncoming);
        Assert.False(File.Exists(Path.Combine(b, ".thide", "git-last-sync.json")));
    }

    [GitFactHere]
    public async Task The_moved_station_tolerance_setting_is_applied()
    {
        var (_, _, b) = SurveyTeam();
        var start = Git(b, "rev-parse", "HEAD").Trim();
        Write(b, "entrance.th", EntranceTh(length: "10.1"));   // station 2 moves by 0.1 m
        Git(b, "commit", "-q", "-am", "Corrected");
        var end = Git(b, "rev-parse", "HEAD").Trim();
        var git = await GitAt(b);
        var survey = Survey(git, b);
        var ctx = (await survey.ContextAsync())!;

        var strict = await survey.BuildReportAsync(ctx, start, end, CancellationToken.None);
        _settings.Save(_settings.Current with { GitMovedStationTolerance = 0.5 });
        var loose = await survey.BuildReportAsync(ctx, start, end, CancellationToken.None);

        Assert.Equal(1, strict.Totals.StationsMoved);   // default 0.05 m
        Assert.Equal(0, loose.Totals.StationsMoved);
        Assert.Equal(1, loose.Totals.ShotsChanged);
    }

    [GitFactHere]
    public async Task Moved_stations_of_the_working_tree_have_the_numbers_of_the_report()
    {
        var (_, _, b) = SurveyTeam();
        var head = Git(b, "rev-parse", "HEAD").Trim();
        Write(b, "entrance.th", EntranceTh(length: "10.42"));   // not committed: station 2 moves by 0.42 m
        var git = await GitAt(b);
        var survey = Survey(git, b);

        var moved = await survey.MovedStationsAsync(head, CancellationToken.None);
        Assert.Equal(0.42, Assert.Single(moved!, kv => kv.Key == "2@entrance.cave").Value, 3);

        Git(b, "commit", "-q", "-am", "Corrected");
        var report = await survey.BuildReportAsync((await survey.ContextAsync())!, head, "HEAD", CancellationToken.None);
        Assert.Equal(report.Totals.StationsMoved, moved!.Count);

        // A survey that does not read: nothing.
        Write(b, "entrance.th", EntranceTh(length: "10.42").Replace("  endcentreline\n", ""));
        Assert.Empty((await survey.MovedStationsAsync(head, CancellationToken.None))!);
    }

    [GitFactHere]
    public async Task History_asks_for_the_report_since_a_commit_or_between_two()
    {
        var (root, git) = await RepoAsync();
        using var _ = git;
        Write(root, "a.th", "survey a\nendsurvey\n");
        Commit(root, "One");
        Write(root, "b.th", "survey b\nendsurvey\n");
        Commit(root, "Two");
        Write(root, "c.th", "survey c\nendsurvey\n");
        Commit(root, "Three");
        await git.RefreshAsync();
        var vm = new HistoryViewModel(git, null, _ => { });
        var asked = new List<ChangeRange>();
        vm.WhatChangedRequested += (_, r) => asked.Add(r);
        await vm.ShowRepositoryAsync();
        var (three, two, one) = (vm.Commits[0], vm.Commits[1], vm.Commits[2]);

        vm.SelectedCommit = one;
        Assert.True(vm.CanShowWhatChanged);
        Assert.Equal(Tr.Get("Git_History_WhatChangedSince"), vm.WhatChangedLabel);
        vm.WhatChangedCommand.Execute(null);

        vm.SelectedCommits = [three, one];   // Ctrl+click, in any order
        Assert.Equal(Tr.Get("Git_History_WhatChangedBetween"), vm.WhatChangedLabel);
        vm.WhatChangedCommand.Execute(null);

        vm.SelectedCommits = [three, two, one];
        Assert.False(vm.CanShowWhatChanged);

        Assert.Equal((one.Oid, three.Oid), (asked[0].From, asked[0].To));   // since One, up to the branch's last commit
        Assert.Equal((one.Oid, three.Oid), (asked[1].From, asked[1].To));   // older to newer
    }

    // ---- Preferences ▸ Git -------------------------------------------------------------------------

    [Fact]
    public void Preferences_keep_the_survey_settings_and_the_projects_rule()
    {
        var root = Path.Combine(_dir, "prefs-project");
        Directory.CreateDirectory(root);
        var vm = new GitPreferencesViewModel(new Settings(AppSettings.Default), projectRoot: root);
        Assert.Equal(0, vm.CommitMessageLanguageIndex);   // the interface's language by default
        vm = new GitPreferencesViewModel(_settings, projectRoot: root);
        Assert.Equal(1, vm.CommitMessageLanguageIndex);   // English, as these tests set it
        Assert.False(vm.CompileBeforeCommit);
        Assert.Equal(0.05m, vm.MovedStationTolerance);
        Assert.True(vm.HasProject);
        Assert.False(vm.NeverPushCoordinates);

        vm.CommitMessageLanguageIndex = 2;
        vm.CompileBeforeCommit = true;
        vm.MovedStationTolerance = 0.2m;
        vm.NeverPushCoordinates = true;
        vm.Apply();

        Assert.Equal(("ro", true, 0.2), (_settings.Current.GitMessageLanguage, _settings.Current.GitCompileBeforeCommit, _settings.Current.GitMovedStationTolerance));
        Assert.True(ProjectGitRules.NeverPushCoordinatesPublicly(root, Therion.Workspace.ProjectConfigLocation.ProjectFolder));
        Assert.False(new GitPreferencesViewModel(_settings).HasProject);
    }

    [Fact]
    public void The_message_language_follows_the_interface_unless_set()
    {
        Assert.Equal("ui", AppSettings.Default.GitMessageLanguage);
        Assert.Same(Tr.Culture, GitSurveyService.CultureFor("ui"));
        Assert.Equal("ro", GitSurveyService.CultureFor("ro").Name);
        Assert.Equal("en", GitSurveyService.CultureFor("en").Name);
    }

    [Theory]
    [InlineData("en", "ui")]   // the old default, which cannot be told from a choice: follows the interface now
    [InlineData("ro", "ro")]
    [InlineData("ui", "ui")]
    public void An_older_settings_file_keeps_a_sensible_message_language(string stored, string now)
    {
        var path = Path.Combine(_dir, "old-settings.json");
        File.WriteAllText(path, "{ \"GitCommitMessageLanguage\": \"" + stored + "\" }");

        var service = new AppSettingsService(path);
        Assert.Equal(now, service.Current.GitMessageLanguage);
        Assert.Null(service.Current.GitCommitMessageLanguage);

        service.Save(service.Current);
        Assert.DoesNotContain("GitCommitMessageLanguage", File.ReadAllText(path));
    }

    [Fact]
    public void Every_label_of_the_report_export_has_a_text()
    {
        foreach (var name in ChangeReportExport.Labels.Keys)
            Assert.False(string.IsNullOrEmpty(Tr.Find("Git_Report_Col_" + name)), name);
    }
}

/// <summary>The commit sheet's view-model on its own: suggestions, ticks, the check's findings.</summary>
public sealed class CommitSheetViewModelTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "thide-sheet-fixture");

    private static CommitCandidate File(string path, GitFileState state = GitFileState.Modified) =>
        new(new GitFileEntry(path, state, '.', 'M'), Path.Combine(Root, path), 100);

    private static Diagnostic Error(string path, int line) =>
        Diagnostic.Create("TH0001", DiagnosticSeverity.Error, "Something is wrong",
            new SourceSpan(Path.Combine(Root, path), new SourceLocation(line, 1), new SourceLocation(line, 5), 0, 4));

    [Fact]
    public async Task The_survey_suggestion_follows_the_ticks_until_the_user_types()
    {
        var sheet = new CommitSheet([File("a.th"), File("b.th")], "Update a.th, b.th");
        var asked = new List<string>();
        var vm = new CommitSheetViewModel(sheet, new CommitSheetAssist(
            SurveyMessage: (files, _) =>
            {
                asked.Add(string.Join(",", files.Select(f => f.Entry.Path)));
                return Task.FromResult<string?>(files.Any(f => f.Entry.Path == "a.th") ? "Extend survey a" : null);
            },
            FileMessage: files => "Update " + string.Join(", ", files.Select(f => f.Entry.Path))));

        await vm.StartAsync();
        Assert.Equal("Extend survey a", vm.Message);
        Assert.Equal(Tr.Get("Git_Commit_FromSurvey"), vm.MessageSource);

        vm.Files[0].IsTicked = false;
        await vm.WhenIdleAsync();
        Assert.Equal("Update b.th", vm.Message);   // no survey change left: the file names
        Assert.Equal(Tr.Get("Git_Commit_FromFiles"), vm.MessageSource);
        Assert.False(vm.AllTicked);

        vm.Message = "My own words";
        vm.Files[0].IsTicked = true;
        await vm.WhenIdleAsync();
        Assert.Equal("My own words", vm.Message);
        Assert.True(vm.MessageEdited);
        Assert.Equal(["a.th,b.th", "b.th", "a.th,b.th"], asked);
        Assert.Equal(["a.th", "b.th"], vm.Answer().Files.Select(f => f.Path));
    }

    [Fact]
    public async Task The_checks_findings_follow_the_ticks_and_name_commit_anyway()
    {
        var sheet = new CommitSheet([File("a.th"), File("b.th")], "Update");
        IReadOnlyList<string>? checkedPaths = null;
        var result = new PreCommitResult([Error("a.th", 3)], [], 2, 0);
        var vm = new CommitSheetViewModel(sheet, new CommitSheetAssist(
            Check: (paths, _) => { checkedPaths = paths; return Task.FromResult(new CommitCheck(result, false, [], null)); }));

        Assert.True(vm.HasCheck);
        await vm.StartAsync();
        Assert.Equal([Path.Combine(Root, "a.th"), Path.Combine(Root, "b.th")], checkedPaths);
        var item = Assert.Single(vm.CheckItems);
        Assert.Equal(("a.th:3", true), (item.Location, item.IsError));
        Assert.Equal(Tr.Get("Git_Check_CommitAnyway"), vm.CommitLabel);
        Assert.Contains(string.Format(Tr.Culture, Tr.Get("Git_Check_ElsewhereFmt"), 2), vm.CheckSummary);

        vm.Files[0].IsTicked = false;   // the file with the error stays out of this commit
        Assert.Empty(vm.CheckItems);
        Assert.False(vm.HasCheckErrors);
        Assert.Equal(Tr.Get("Git_Commit_Confirm"), vm.CommitLabel);
    }

    [Fact]
    public async Task Go_to_closes_the_sheet_keeps_the_message_and_goes_to_the_line()
    {
        var sheet = new CommitSheet([File("a.th")], "Update");
        var result = new PreCommitResult([Error("a.th", 7)], [], 0, 0);
        var shown = new List<(string, int)>();
        var kept = new List<string>();
        var vm = new CommitSheetViewModel(sheet, new CommitSheetAssist(
            Check: (_, _) => Task.FromResult(new CommitCheck(result, false,
                [Diagnostic.Create("TH9", DiagnosticSeverity.Error, "Therion stopped", SourceSpan.None)], null)),
            GoTo: (path, line) => { shown.Add((path, line)); return Task.CompletedTask; },
            KeepDraft: kept.Add));
        int closed = 0;
        vm.CloseRequested += (_, _) => closed++;

        await vm.StartAsync();
        Assert.True(vm.CanGoTo);
        vm.Message = "Trip of 14 February";
        var inFile = vm.CheckItems.Single(i => i.HasPlace);
        await vm.GoToAsync(inFile);
        Assert.Equal([(Path.Combine(Root, "a.th"), 7)], shown);
        Assert.Equal(1, closed);
        Assert.Equal(["Trip of 14 February"], kept);
        Assert.Equal(string.Format(Tr.Culture, Tr.Get("Git_Check_GoToFmt"), "a.th:7"), inFile.GoToName);

        // A finding without a place (Therion's own failure) goes nowhere and closes nothing.
        var nowhere = vm.CheckItems.Single(i => !i.HasPlace);
        await vm.GoToAsync(nowhere);
        Assert.Single(shown);
        Assert.Equal(1, closed);
    }

    [Fact]
    public async Task A_suggested_message_is_not_kept_as_a_draft()
    {
        var sheet = new CommitSheet([File("a.th")], "Update");
        var kept = new List<string>();
        var vm = new CommitSheetViewModel(sheet, new CommitSheetAssist(
            Check: (_, _) => Task.FromResult(new CommitCheck(new PreCommitResult([Error("a.th", 7)], [], 0, 0), false, [], null)),
            GoTo: (_, _) => Task.CompletedTask,
            KeepDraft: kept.Add));
        await vm.StartAsync();

        await vm.GoToAsync(vm.CheckItems.Single());

        Assert.Empty(kept);   // the next sheet suggests again, from the files as they are then
    }

    [Fact]
    public async Task The_kept_draft_starts_the_next_sheet_and_stays_the_users()
    {
        var sheet = new CommitSheet([File("a.th")], "Update a.th");
        var vm = new CommitSheetViewModel(sheet, new CommitSheetAssist(
            SurveyMessage: (_, _) => Task.FromResult<string?>("Add survey a"),
            Draft: "Trip of 14 February"));

        await vm.StartAsync();

        Assert.Equal("Trip of 14 February", vm.Message);
        Assert.True(vm.MessageEdited);
        Assert.Equal(Tr.Get("Git_Commit_FromDraft"), vm.MessageSource);
    }

    [Fact]
    public async Task Without_an_editor_to_show_it_in_a_finding_has_no_go_to()
    {
        var sheet = new CommitSheet([File("a.th")], "Update");
        var vm = new CommitSheetViewModel(sheet, new CommitSheetAssist(
            Check: (_, _) => Task.FromResult(new CommitCheck(new PreCommitResult([Error("a.th", 7)], [], 0, 0), false, [], null))));
        await vm.StartAsync();
        Assert.False(vm.CanGoTo);
        await vm.GoToAsync(vm.CheckItems.Single());   // nothing happens
    }

    [Fact]
    public async Task An_amend_has_no_check_and_keeps_its_message()
    {
        var sheet = new CommitSheet([File("a.th")], "Old message", new HashSet<string>()) { IsAmend = true };
        var vm = new CommitSheetViewModel(sheet, new CommitSheetAssist(
            SurveyMessage: (_, _) => Task.FromResult<string?>("Survey"),
            Check: (_, _) => throw new InvalidOperationException("not for an amend")));

        await vm.StartAsync();

        Assert.False(vm.HasCheck);
        Assert.Equal("Old message", vm.Message);
        Assert.Equal(Tr.Get("Git_Amend"), vm.CommitLabel);
        Assert.Empty(vm.Answer().Files);
    }
}
