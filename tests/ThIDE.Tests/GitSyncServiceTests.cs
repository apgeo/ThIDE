// GitSyncService: what the app does around SyncEngine. Trust again after a pull changed the
// project's automation, offline, fetch on open, clone (git allowed automatically), put under git,
// and that no git process starts where git is not allowed. Real git on throw-away repositories
// with invented content; a local bare repository is the remote. Skipped without git.

using System.Diagnostics;
using Therion.Build.Automation;
using Therion.Vcs;
using ThIDE.Services;

namespace ThIDE.Tests;

public sealed partial class GitSyncServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thide-gitsync-" + Guid.NewGuid().ToString("N"));
    private readonly string _globalConfig;
    private readonly WorkspaceTrustService _trust;
    private readonly FakeDialogs _dialogs = new();
    // English messages whatever the language of the machine running the tests (the default follows the interface).
    private readonly Settings _settings = new(AppSettings.Default with { GitFetchOnOpen = false, GitCheckPublicRemotes = false, GitMessageLanguage = "en" });
    private readonly GitRemoteMemory _remotes;

    public GitSyncServiceTests()
    {
        Directory.CreateDirectory(_dir);
        _trust = new WorkspaceTrustService(Path.Combine(_dir, "trust.json"));
        _remotes = new GitRemoteMemory(Path.Combine(_dir, "git-remotes.json"));
        _globalConfig = Path.Combine(_dir, "gitconfig");
        File.WriteAllText(_globalConfig, "[user]\n\tname = Test Caver\n\temail = caver@example.invalid\n[init]\n\tdefaultBranch = main\n[commit]\n\tgpgsign = false\n[core]\n\tautocrlf = false\n");
    }

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_dir, true);
        }
        catch { /* best effort */ }
    }

    // ---- fakes -------------------------------------------------------------------------

    private sealed class Settings(AppSettings current) : IAppSettingsService
    {
        public AppSettings Current { get; private set; } = current;
#pragma warning disable CS0067
        public event EventHandler? Changed;
#pragma warning restore CS0067
        public void Save(AppSettings settings) => Current = settings;
    }

    internal sealed class FakeDialogs : IGitDialogs
    {
        public readonly List<string> Shown = [];
        public bool Retrust = true;
        public bool AbortOnConflict = true;
        public CloneRequest? Clone;
        public Func<string, string, PutUnderGitAnswer?> PutUnderGit = (i, a) => new PutUnderGitAnswer(i, a);
        public string? IgnoreOffered;

        public Task<bool> ConfirmSaveAllAsync(IReadOnlyList<string> fileNames) { Shown.Add("save"); return Task.FromResult(true); }
        public Task<IdentityAnswer?> AskIdentityAsync(GitIdentity current) { Shown.Add("identity"); return Task.FromResult<IdentityAnswer?>(null); }
        /// <summary>The last commit sheet shown, after its message and check finished.</summary>
        public ThIDE.ViewModels.CommitSheetViewModel? LastSheet;
        /// <summary>What the sheet answers; default: Commit (or Commit anyway) with what it shows.</summary>
        public Func<ThIDE.ViewModels.CommitSheetViewModel, CommitAnswer?> Sheet = vm => vm.Answer();
        public async Task<CommitAnswer?> ShowCommitSheetAsync(ThIDE.ViewModels.CommitSheetViewModel sheet)
        {
            Shown.Add("sheet:" + string.Join(",", sheet.Files.Select(f => f.Path)));
            await sheet.StartAsync();
            LastSheet = sheet;
            return Sheet(sheet);
        }
        public readonly List<PushGuardInfo> Guards = [];
        public PushGuardAnswer Guard = new(true, false);
        public Task<PushGuardAnswer> ConfirmPushGuardAsync(PushGuardInfo info) { Shown.Add("guard"); Guards.Add(info); return Task.FromResult(Guard); }
        public Task<bool> ConfirmPublicRemoteAsync(string url) { Shown.Add("public"); return Task.FromResult(true); }
        public Task<bool> ConfirmRetrustAsync(string root, AutomationChange change) { Shown.Add("retrust:" + string.Join(",", change.Paths)); return Task.FromResult(Retrust); }
        public OverwriteChoice Overwrite = OverwriteChoice.Cancel;
        public Task<OverwriteChoice> OfferCommitForOverwriteAsync(IReadOnlyList<string> files) { Shown.Add("overwrite"); return Task.FromResult(Overwrite); }
        public string? StashMessage = "aside";
        public Task<string?> AskStashMessageAsync(string suggested) { Shown.Add("stash-message"); return Task.FromResult(StashMessage); }
        public Func<IReadOnlyList<StashEntry>, StashChoice?> Stash = _ => null;
        public Task<StashChoice?> ChooseStashAsync(IReadOnlyList<StashEntry> entries) { Shown.Add("stash-list:" + entries.Count); return Task.FromResult(Stash(entries)); }
        public Func<IReadOnlyList<BranchInfo>, BranchChoice?> Branch = _ => null;
        public Task<BranchChoice?> ChooseBranchAsync(IReadOnlyList<BranchInfo> branches) { Shown.Add("branches:" + branches.Count); return Task.FromResult(Branch(branches)); }
        public NewBranchAnswer? NewBranch;
        public Task<NewBranchAnswer?> AskNewBranchAsync(IReadOnlyList<string> existingNames, string target) { Shown.Add("new-branch:" + target); return Task.FromResult(NewBranch); }
        public bool PutAsideBeforeSwitch;
        public Task<bool> OfferPutAsideBeforeSwitchAsync(string branch, IReadOnlyList<string> changedFiles, IReadOnlyList<string> unsavedFiles)
        {
            Shown.Add("switch-blocked:" + branch + ":" + string.Join(",", changedFiles) + "|" + string.Join(",", unsavedFiles));
            return Task.FromResult(PutAsideBeforeSwitch);
        }
        public Func<IReadOnlyList<TagInfo>, TagChoice?> Tag = _ => null;
        public Task<TagChoice?> ChooseTagAsync(IReadOnlyList<TagInfo> tags) { Shown.Add("tags:" + tags.Count); return Task.FromResult(Tag(tags)); }
        public TagAnswer? NewTag;
        public Task<TagAnswer?> AskCreateTagAsync(IReadOnlyList<string> existingNames, string target) { Shown.Add("new-tag"); return Task.FromResult(NewTag); }
        public Task<bool> OfferAbortMergeAsync(IReadOnlyList<string> files, string message) { Shown.Add("conflicts:" + string.Join(",", files)); return Task.FromResult(AbortOnConflict); }
        public Task<bool> ConfirmDiscardAsync(IReadOnlyList<string> fileNames) { Shown.Add("discard"); return Task.FromResult(true); }
        public Task<CloneRequest?> AskCloneAsync() { Shown.Add("clone"); return Task.FromResult(Clone); }
        public Task<PutUnderGitAnswer?> AskPutUnderGitAsync(string root, string gitIgnore, string gitAttributes)
        {
            Shown.Add("init");
            IgnoreOffered = gitIgnore;
            return Task.FromResult(PutUnderGit(gitIgnore, gitAttributes));
        }
        public Task<RemoteAnswer?> AskAddRemoteAsync(IReadOnlyList<string> existingNames) { Shown.Add("add-remote"); return Task.FromResult<RemoteAnswer?>(null); }
        public bool Confirm;
        public Task<bool> ConfirmAsync(string title, string message, string confirmLabel) { Shown.Add("confirm:" + message); return Task.FromResult(Confirm); }
        public Task ShowMessageAsync(string title, string message) { Shown.Add("message:" + message); return Task.CompletedTask; }
        public Func<BundleExportQuestion, BundleExportAnswer?> BundleExport = _ => new BundleExportAnswer(BundleBasis.Everything);
        public BundleExportQuestion? LastBundleQuestion;
        public Task<BundleExportAnswer?> AskBundleExportAsync(BundleExportQuestion question)
        {
            Shown.Add("bundle-export");
            LastBundleQuestion = question;
            return Task.FromResult(BundleExport(question));
        }
        public string? BundleSavePath;
        public string? SuggestedBundleName;
        public Task<string?> PickBundleToSaveAsync(string suggestedFileName) { SuggestedBundleName = suggestedFileName; return Task.FromResult(BundleSavePath); }
        public string? BundleOpenPath;
        public Task<string?> PickBundleToOpenAsync() => Task.FromResult(BundleOpenPath);
    }

    /// <summary>A git service over a real runner, with a snapshot the test sets.</summary>
    private sealed class FakeGitService(GitRunner? runner) : IGitService
    {
        public GitSnapshot Current { get; set; } = GitSnapshot.Nothing;
        public event EventHandler? Changed;
        public int Refreshes;
        public Func<Task>? OnRefresh;
        public void Raise() => Changed?.Invoke(this, EventArgs.Empty);
        public void RequestRefresh(bool refreshIndex = false) { }
        public async Task<GitSnapshot> RefreshAsync(bool refreshIndex = false)
        {
            Refreshes++;
            if (OnRefresh is not null) await OnRefresh();
            return Current;
        }
        public Task AllowGitHereAsync() => Task.CompletedTask;
        public Task<HeadVersion> ReadHeadVersionAsync(string fullPath, CancellationToken ct = default) => Task.FromResult(new HeadVersion(false, ""));
        public Task<GitRunner?> GetRunnerAsync() => Task.FromResult(runner);
    }

    /// <summary>Counts every process the runner would start (and starts none).</summary>
    private sealed class Spy : IGitProcessStarter
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<ProcessSpec> Started = new();
        public Task<GitResult> StartAsync(ProcessSpec spec, CancellationToken ct) { Started.Enqueue(spec); return Task.FromResult(new GitResult(0, [], "")); }
    }

    private GitRunner RealRunner() => new(GitBin.Executable!, _trust.IsGitAllowed)
    {
        ExtraEnvironment = new Dictionary<string, string> { ["GIT_CONFIG_GLOBAL"] = _globalConfig, ["GIT_CONFIG_NOSYSTEM"] = "1" },
    };

    private GitSyncService Service(IGitService git, IGitOperations? ops = null, IScriptHookService? hooks = null) =>
        new(git, _trust, _trust, _settings, _dialogs, _remotes, session: null, documents: null, log: null,
            probe: new NoProbe(), ops: ops is null ? null : (_, _) => ops, onUi: work => work(), hooks: hooks);

    private sealed class NoProbe : IPublicRemoteProbe
    {
        public Task<bool?> IsReadableAnonymouslyAsync(string remoteUrl, CancellationToken ct) => Task.FromResult<bool?>(false);
    }

    private string Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo(GitBin.Executable!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            // git writes UTF-8; on Windows the default would be the console code page.
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8 };
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(dir);
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["GIT_CONFIG_GLOBAL"] = _globalConfig;
        psi.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {stderr}");
        return stdout.Result;
    }

    private static void Write(string dir, string rel, string text)
    {
        var full = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    /// <summary>A remote, and two clones of it where git is allowed.</summary>
    private (string Bare, string A, string B) Team()
    {
        var seed = Path.Combine(_dir, "seed");
        Directory.CreateDirectory(seed);
        Git(seed, "init", "-q");
        Write(seed, "index.th", "survey cave\nendsurvey\n");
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

    private static async Task<GitSnapshot> SnapshotAsync(GitRunner runner, string root)
    {
        var (repo, error) = await runner.DiscoverAsync(root);
        Assert.Null(error);
        var status = await runner.StatusAsync(repo!, refreshIndex: true);
        return new GitSnapshot(GitRepoState.Ready, root, repo, status, new GitStatusIndex(repo!.TopLevel, status));
    }

    // ---- trust again after the automation changed ---------------------------------------------

    [GitFactHere]
    public async Task A_pull_that_changes_the_hooks_of_a_trusted_project_takes_the_trust_away_and_asks_again()
    {
        var (_, a, b) = Team();
        Write(a, ".thide/hooks.json", "{ \"hooks\": [ { \"event\": \"WorkspaceOpened\", \"command\": \"echo hi\" } ] }\n");
        Git(a, "add", "-A");
        Git(a, "commit", "-q", "-m", "Hook");
        Git(a, "push", "-q");
        _trust.Trust(b);
        _dialogs.Retrust = false;
        var runner = RealRunner();
        var git = new FakeGitService(runner) { Current = await SnapshotAsync(runner, b) };

        await Service(git).PullAsync();

        Assert.Contains("retrust:.thide/hooks.json", _dialogs.Shown);
        Assert.Equal(TrustState.Untrusted, _trust.Get(b));
        Assert.True(File.Exists(Path.Combine(b, ".thide", "hooks.json")));
    }

    [GitFactHere]
    public async Task Trusting_again_after_reading_the_diff_restores_the_trust()
    {
        var (_, a, b) = Team();
        Write(a, ".thide/tasks.json", "{ \"tasks\": [] }\n");
        Git(a, "add", "-A");
        Git(a, "commit", "-q", "-m", "Tasks");
        Git(a, "push", "-q");
        _trust.Trust(b);
        var runner = RealRunner();
        var git = new FakeGitService(runner) { Current = await SnapshotAsync(runner, b) };

        await Service(git).PullAsync();

        Assert.Contains("retrust:.thide/tasks.json", _dialogs.Shown);
        Assert.Equal(TrustState.Trusted, _trust.Get(b));
    }

    [Fact]
    public async Task An_untrusted_folder_is_not_asked_about_its_automation()
    {
        var root = Path.Combine(_dir, "p");
        await Service(new FakeGitService(null)).RetrustAsync(root, new AutomationChange([".thide/hooks.json"], "diff"));
        Assert.Empty(_dialogs.Shown);
        Assert.Equal(TrustState.Untrusted, _trust.Get(root));
    }

    // ---- conflicts, offline, fetch on open -----------------------------------------------------

    [GitFactHere]
    public async Task A_conflict_is_reported_and_abort_puts_the_local_commit_back()
    {
        var (_, a, b) = Team();
        Write(a, "index.th", "survey cave\n# from a\nendsurvey\n");
        Git(a, "commit", "-q", "-am", "A");
        Git(a, "push", "-q");
        Write(b, "index.th", "survey cave\n# from b\nendsurvey\n");
        var runner = RealRunner();
        var git = new FakeGitService(runner) { Current = await SnapshotAsync(runner, b) };

        await Service(git).SyncAsync();

        Assert.Contains("conflicts:index.th", _dialogs.Shown);
        Assert.Contains("# from b", File.ReadAllText(Path.Combine(b, "index.th")));
        Assert.DoesNotContain("<<<<<<<", File.ReadAllText(Path.Combine(b, "index.th")));
        Assert.False(File.Exists(Path.Combine(b, ".git", "MERGE_HEAD")));
    }

    [GitFactHere]
    public async Task A_remote_that_cannot_be_reached_shows_offline_until_a_fetch_works()
    {
        var (bare, _, b) = Team();
        var runner = RealRunner();
        var git = new FakeGitService(runner) { Current = await SnapshotAsync(runner, b) };
        var service = Service(git);
        Directory.Move(bare, bare + ".away");

        await service.FetchAsync();
        Assert.True(service.IsOffline);
        Assert.False(string.IsNullOrWhiteSpace(service.OfflineMessage));

        Directory.Move(bare + ".away", bare);
        await service.FetchAsync();
        Assert.False(service.IsOffline);
    }

    [GitFactHere]
    public async Task Fetch_on_open_runs_once_per_project_when_the_setting_is_on()
    {
        var (_, a, b) = Team();
        Write(a, "north.th", "survey north\nendsurvey\n");
        Git(a, "add", "-A");
        Git(a, "commit", "-q", "-m", "North");
        Git(a, "push", "-q");
        var runner = RealRunner();
        var git = new FakeGitService(runner) { Current = await SnapshotAsync(runner, b) };
        var service = Service(git);

        git.Raise();   // setting off: nothing
        Assert.Equal(0, git.Refreshes);

        _settings.Save(_settings.Current with { GitFetchOnOpen = true });
        var done = new TaskCompletionSource();
        git.OnRefresh = () => { done.TrySetResult(); return Task.CompletedTask; };
        git.Raise();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
        git.Raise();   // the same project again: no second fetch

        Assert.Equal(1, git.Refreshes);
        Assert.Contains("refs/remotes/origin/main", Git(b, "for-each-ref", "--format=%(refname)"));
        Assert.Equal("1", Git(b, "rev-list", "--count", "HEAD..origin/main").Trim());
        Assert.Empty(_dialogs.Shown);
    }

    // ---- security: no git where it is not allowed ------------------------------------------------

    [Fact]
    public async Task Nothing_runs_while_git_is_not_allowed_in_the_folder()
    {
        var root = Path.Combine(_dir, "unallowed");
        var spy = new Spy();
        var git = new FakeGitService(new GitRunner("/opt/test/git", _trust.IsGitAllowed, spy))
        {
            Current = GitSnapshot.Nothing with { State = GitRepoState.NotAllowed, Root = root },
        };
        var service = Service(git);

        await service.SyncAsync();
        await service.FetchAsync();
        await service.CommitAsync();
        await service.PushAsync();

        Assert.Empty(spy.Started);
        Assert.All(_dialogs.Shown, s => Assert.StartsWith("message:", s));
    }

    [Fact]
    public async Task Even_a_stale_ready_snapshot_cannot_run_git_after_the_permission_was_withdrawn()
    {
        var root = Path.Combine(_dir, "withdrawn");
        var spy = new Spy();
        var g = Path.Combine(root, ".git");
        var repo = new GitRepository(root, root, g, g, "MH", "RM", "RA", "CP", "RV");
        var git = new FakeGitService(new GitRunner("/opt/test/git", _trust.IsGitAllowed, spy))
        {
            Current = new GitSnapshot(GitRepoState.Ready, root, repo,
                new RepoStatus(new GitBranchInfo("main", "abc1234def", "origin/main", 1, 0), []), GitStatusIndex.Empty),
        };

        await Service(git).SyncAsync();

        Assert.Empty(spy.Started);
        Assert.Contains(_dialogs.Shown, s => s.StartsWith("message:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Clone_refuses_a_command_transport_without_starting_git()
    {
        var spy = new Spy();
        var git = new FakeGitService(new GitRunner("/opt/test/git", _ => true, spy));
        _dialogs.Clone = new CloneRequest("ext::sh -c touch% /tmp/x", Path.Combine(_dir, "x"));

        await Service(git).CloneAsync();

        Assert.Empty(spy.Started);
        Assert.Contains(_dialogs.Shown, s => s.StartsWith("message:", StringComparison.Ordinal));
        Assert.False(_trust.IsGitAllowed(Path.Combine(_dir, "x")));
    }

    // ---- clone and put under git ---------------------------------------------------------------

    [GitFactHere]
    public async Task A_clone_is_allowed_for_git_automatically_and_nothing_else_is_trusted()
    {
        var (bare, _, _) = Team();
        var dest = Path.Combine(_dir, "cloned");
        _dialogs.Clone = new CloneRequest(bare, dest);

        await Service(new FakeGitService(RealRunner())).CloneAsync();

        Assert.True(File.Exists(Path.Combine(dest, "index.th")));
        Assert.True(_trust.IsGitAllowed(dest));
        Assert.Equal(TrustState.Untrusted, _trust.Get(dest));
    }

    [GitFactHere]
    public async Task A_clone_whose_checkout_left_files_out_is_reported_and_not_opened()
    {
        var seed = Path.Combine(_dir, "seed");
        Directory.CreateDirectory(seed);
        Git(seed, "init", "-q");
        Write(seed, "index.th", "survey cave\nendsurvey\n");
        Git(seed, "add", "-A");
        // A file name no file system takes (over 255 characters in one part), the way a path over 260
        // characters fails on Windows.
        var blob = Git(seed, "hash-object", "-w", "index.th").Trim();
        Git(seed, "update-index", "--add", "--cacheinfo", "100644," + blob + "," + new string('n', 300) + ".th");
        Git(seed, "commit", "-q", "-m", "Start");
        var dest = Path.Combine(_dir, "cloned");
        _dialogs.Clone = new CloneRequest(seed, dest);

        await Service(new FakeGitService(RealRunner())).CloneAsync();

        var message = Assert.Single(_dialogs.Shown, s => s.StartsWith("message:", StringComparison.Ordinal));
        Assert.Contains(new string('n', 300) + ".th", message);
        Assert.False(_trust.IsGitAllowed(dest));
    }

    [GitFactHere]
    public async Task Put_under_git_writes_the_reviewed_files_and_offers_the_first_commit()
    {
        var root = Path.Combine(_dir, "new-cave");
        Write(root, "index.th", "survey cave\nendsurvey\n");
        Write(root, "outputs/cave.lox", "x");
        var runner = RealRunner();
        var git = new FakeGitService(runner) { Current = GitSnapshot.Nothing with { Root = root } };
        git.OnRefresh = async () => git.Current = await SnapshotAsync(runner, root);
        _dialogs.PutUnderGit = (i, a) => new PutUnderGitAnswer("/outputs/\n", a);

        await Service(git).PutUnderGitAsync();

        Assert.True(_trust.IsGitAllowed(root));
        Assert.Equal("/outputs/\n", File.ReadAllText(Path.Combine(root, ".gitignore")));
        Assert.StartsWith("* text=auto", File.ReadAllText(Path.Combine(root, ".gitattributes")));
        Assert.Contains("sheet:.gitattributes,.gitignore,index.th", _dialogs.Shown);
        Assert.Contains("index.th", Git(root, "ls-files"));
        Assert.DoesNotContain("outputs", Git(root, "ls-files"));
        Assert.Contains(".thide-*", _dialogs.IgnoreOffered);
    }

    [Fact]
    public async Task Put_under_git_is_refused_inside_an_existing_repository()
    {
        var root = Path.Combine(_dir, "inside", "cave");
        Directory.CreateDirectory(Path.Combine(_dir, "inside", ".git"));
        Directory.CreateDirectory(root);
        var git = new FakeGitService(null) { Current = GitSnapshot.Nothing with { Root = root } };

        await Service(git).PutUnderGitAsync();

        Assert.DoesNotContain("init", _dialogs.Shown);
        Assert.False(_trust.IsGitAllowed(root));
    }

    // ---- the remembered remotes ---------------------------------------------------------------

    [Fact]
    public void Checked_remotes_are_kept_without_any_password_in_the_address()
    {
        var path = Path.Combine(_dir, "remotes.json");
        var memory = new GitRemoteMemory(path);
        memory.RememberChecked("https://ana:s3cret@example.invalid/club/cave.git");

        Assert.True(new GitRemoteMemory(path).WasChecked("https://example.invalid/club/cave.git"));
        Assert.DoesNotContain("s3cret", File.ReadAllText(path));
        memory.Forget();
        Assert.Empty(new GitRemoteMemory(path).Checked);
    }
}

/// <summary>Runs only where git is installed.</summary>
public sealed class GitFactHereAttribute : FactAttribute
{
    public GitFactHereAttribute()
    {
        if (GitBin.Executable is null) Skip = "git was not found on PATH; the tests that run real git are skipped.";
    }
}

internal static class GitBin
{
    private static readonly Lazy<string?> Found = new(() =>
    {
        var name = OperatingSystem.IsWindows() ? "git.exe" : "git";
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir) || !Path.IsPathFullyQualified(dir)) continue;
            var full = Path.Combine(dir, name);
            if (File.Exists(full)) return full;
        }
        return null;
    });

    public static string? Executable => Found.Value;
}
