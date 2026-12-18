// What the git screens say about the survey data, from Therion.Workspace.History over the files git
// holds: the commit message suggested from the survey content, the check before a commit (ThIDE's
// diagnostics, and a Therion compile when the setting asks for one), what a push would publish about
// where caves are, the "what changed" report over a commit range, and the stations the working tree
// moved against a commit (drawn in Mapiah). Commits are read once per blob
// (GitRevisionFiles keeps them), only the opened project's survey files, and the work runs off the UI
// thread. The project's entry is the active thconfig; without one every survey file is read on its own.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Therion.Core;
using Therion.Processing.Abstractions;
using Therion.Semantics;
using Therion.Vcs;
using Therion.Workspace;
using Therion.Workspace.Editing;
using Therion.Workspace.History;
using ThIDE.Resources;

namespace ThIDE.Services;

/// <summary>The repository, the opened project folder in it, and git.</summary>
public sealed record GitSurveyContext(GitRunner Runner, GitRepository Repository, string ProjectFolder);

/// <summary>The check before a commit: ThIDE's findings in the committed files, and the compile's errors when it ran.</summary>
/// <param name="Diagnostics">Null when no project model was there to check.</param>
/// <param name="CompileRan">The Therion compile ran (the setting is on and the project has a thconfig).</param>
/// <param name="CompileErrors">Therion's errors (its own words, in English).</param>
/// <param name="CompileFailure">Why the compile could not run (Therion not found…); null when it ran or was not asked for.</param>
public sealed record CommitCheck(
    PreCommitResult? Diagnostics,
    bool CompileRan,
    ImmutableArray<Diagnostic> CompileErrors,
    string? CompileFailure)
{
    public static CommitCheck Nothing { get; } = new(null, false, [], null);

    /// <summary>Files the project uses that git does not have and would not get from this commit unless ticked:
    /// new files, and files .gitignore leaves out. Warnings: teammates would not have them.</summary>
    public ImmutableArray<UncommittedFile> Uncommitted { get; init; } = [];

    public bool HasErrors => (Diagnostics?.HasErrors ?? false) || !CompileErrors.IsEmpty;
    public bool IsClean => (Diagnostics?.IsClean ?? true) && CompileErrors.IsEmpty && CompileFailure is null;
}

/// <summary>A file the project pulls in (source, input, load) that is not committed.</summary>
/// <param name="FullPath">The file.</param>
/// <param name="RepoPath">Its repository path, as the commit sheet names files.</param>
/// <param name="Ignored">.gitignore leaves it out (else it is new and not in git yet).</param>
/// <param name="From">The file with the command that pulls it in (full path).</param>
/// <param name="Line">That command's line (1-based).</param>
public sealed record UncommittedFile(string FullPath, string RepoPath, bool Ignored, string From, int Line);

public interface IGitSurveyService
{
    /// <summary>The repository and project of the git service now; null when git is not ready.</summary>
    Task<GitSurveyContext?> ContextAsync();

    /// <summary>
    /// The message suggested for committing <paramref name="files"/> on top of the last commit, from
    /// the survey content, in the commit-message language; null when nothing in the survey data changes.
    /// </summary>
    Task<string?> SuggestCommitMessageAsync(GitSurveyContext ctx, IReadOnlyList<CommitCandidate> files, CancellationToken ct);

    /// <summary>The check before committing <paramref name="fullPaths"/>.</summary>
    Task<CommitCheck> CheckBeforeCommitAsync(IReadOnlyList<string> fullPaths, CancellationToken ct);

    /// <summary>
    /// What pushing <paramref name="after"/> (the last commit, or a tag's) publishes that
    /// <paramref name="before"/> (what the remote has; null or unknown: nothing) did not: fixed points in
    /// real coordinates and entrances.
    /// </summary>
    Task<SensitiveScan> ScanPushAsync(GitSurveyContext ctx, string? before, string after, CancellationToken ct);

    /// <summary>What changed from <paramref name="from"/> to <paramref name="to"/>, per survey, team member and commit.</summary>
    Task<ChangeReport> BuildReportAsync(GitSurveyContext ctx, string from, string to, CancellationToken ct);

    /// <summary>
    /// The stations whose computed position the working tree moved against <paramref name="revision"/> by
    /// more than the report's tolerance (the setting), with the report's numbers: full name → metres.
    /// Empty when either version does not read cleanly; null when git is not ready here.
    /// </summary>
    Task<IReadOnlyDictionary<string, double>?> MovedStationsAsync(string revision, CancellationToken ct);

    /// <summary>The culture suggested commit messages are written in (the setting).</summary>
    CultureInfo MessageCulture { get; }
}

public sealed class GitSurveyService : IGitSurveyService
{
    /// <summary>Commits listed one by one in a report (the totals cover the whole range).</summary>
    public const int MaxCommitRows = 50;

    private readonly IGitService _git;
    private readonly IAppSettingsService _settings;
    private readonly Func<string?> _activeThconfig;
    private readonly Func<WorkspaceSemanticModel?> _model;
    private readonly ITherionCompiler? _compiler;
    private readonly object _gate = new();
    private (string Top, GitRevisionFiles Files)? _reader;
    // The moved stations have a reader of their own, one run at a time: a superseded run may still be
    // reading when the next starts, and a reader's blob cache is not for two at once.
    private (string Top, GitRevisionFiles Files)? _movedReader;
    private readonly SemaphoreSlim _movedGate = new(1, 1);

    public GitSurveyService(IGitService git, IAppSettingsService settings, IWorkspaceSession session, ITherionCompiler? compiler = null)
        : this(git, settings, () => session.ActiveThconfig?.FullPath, () => session.Model, compiler) { }

    /// <param name="activeThconfig">The project's entry (full path), or null.</param>
    /// <param name="model">The project as the editors see it, for the diagnostics; null when none is loaded.</param>
    internal GitSurveyService(IGitService git, IAppSettingsService settings, Func<string?> activeThconfig,
        Func<WorkspaceSemanticModel?> model, ITherionCompiler? compiler)
    {
        _git = git;
        _settings = settings;
        _activeThconfig = activeThconfig;
        _model = model;
        _compiler = compiler;
    }

    public CultureInfo MessageCulture => CultureFor(_settings.Current.GitMessageLanguage);

    /// <summary>"en", "ro", or (anything else, "ui" by default) the app's language.</summary>
    public static CultureInfo CultureFor(string? setting) => setting switch
    {
        "ro" => CultureInfo.GetCultureInfo("ro"),
        "en" => CultureInfo.GetCultureInfo("en"),
        _ => Tr.Culture,
    };

    /// <summary>The text of <paramref name="key"/> in the app's string resources for <paramref name="culture"/>
    /// (English when that language has none): the commit-message templates live there with the other texts.</summary>
    internal static string? MessageText(string key, CultureInfo culture)
    {
        try { return Tr.Manager.GetString(key, culture); }
        catch { return null; }
    }

    public async Task<GitSurveyContext?> ContextAsync()
    {
        var snap = _git.Current;
        if (snap.State != GitRepoState.Ready || snap.Repository is not { } repo || snap.Root is not { } root) return null;
        return await _git.GetRunnerAsync().ConfigureAwait(false) is { } runner ? new GitSurveyContext(runner, repo, root) : null;
    }

    // ---- reading versions ------------------------------------------------------------------

    private GitRevisionFiles Reader(GitSurveyContext ctx)
    {
        lock (_gate)
        {
            if (_reader is { } r && FilePaths.Comparer.Equals(r.Top, ctx.Repository.TopLevel)) return r.Files;
            var files = new GitRevisionFiles(ctx.Runner, ctx.Repository);
            _reader = (ctx.Repository.TopLevel, files);
            return files;
        }
    }

    /// <summary>The project folder as a repository path prefix ("" at the top, "caves/" below it).</summary>
    private static string Prefix(GitSurveyContext ctx) =>
        GitStatusIndex.RelativePath(ctx.Repository.TopLevel, ctx.ProjectFolder) is { Length: > 0 } p ? p.TrimEnd('/') + "/" : "";

    private static Func<string, bool> InProject(GitSurveyContext ctx)
    {
        var prefix = Prefix(ctx);
        var cmp = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return p => ProjectFiles.IsSurveyFile(p) && p.StartsWith(prefix, cmp);
    }

    /// <summary>The files of <paramref name="revision"/> in the project; empty when there is no such revision.</summary>
    private async Task<IReadOnlyDictionary<string, byte[]>> ReadAsync(GitSurveyContext ctx, string? revision, CancellationToken ct)
    {
        if (revision is null) return new Dictionary<string, byte[]>();
        return await Reader(ctx).ReadAsync(revision, InProject(ctx), ct).ConfigureAwait(false) ?? new Dictionary<string, byte[]>();
    }

    /// <summary>The entry (active thconfig) relative to the repository top, when it is inside it.</summary>
    private string? Entry(GitSurveyContext ctx) =>
        _activeThconfig() is { } full ? GitStatusIndex.RelativePath(ctx.Repository.TopLevel, full) : null;

    private SurveyDiffOptions Options(IReadOnlyList<(string, string)>? renames = null) => new(
        MovedTolerance: Math.Max(0, _settings.Current.GitMovedStationTolerance),
        Renames: renames);

    // ---- the commit message ------------------------------------------------------------------

    public async Task<string?> SuggestCommitMessageAsync(GitSurveyContext ctx, IReadOnlyList<CommitCandidate> files, CancellationToken ct)
    {
        var inProject = InProject(ctx);
        if (!files.Any(f => inProject(f.Entry.Path) || f.Entry.OriginalPath is { } o && inProject(o))) return null;
        var head = await ReadAsync(ctx, "HEAD", ct).ConfigureAwait(false);
        var entry = Entry(ctx);
        var culture = MessageCulture;
        return await Task.Run(() =>
        {
            var after = new Dictionary<string, byte[]>(head, FilePaths.Comparer);
            var renames = new List<(string, string)>();
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                if (f.Entry.OriginalPath is { } old)
                {
                    after.Remove(old);
                    renames.Add((old, f.Entry.Path));
                }
                if (!inProject(f.Entry.Path)) continue;
                if (f.Entry.State == GitFileState.Deleted || ReadDisk(f.FullPath) is not { } bytes) after.Remove(f.Entry.Path);
                else after[f.Entry.Path] = bytes;
            }
            var top = ctx.Repository.TopLevel;
            var changes = SurveyDiff.Compare(ProjectFiles.FromMemory(top, head), ProjectFiles.FromMemory(top, after), entry, Options(renames));
            return SurveyCommitMessage.Build(changes) is { } data
                ? CommitMessageRenderer.Render(data, key => MessageText(key, culture), culture)
                : null;
        }, ct).ConfigureAwait(false);
    }

    private static byte[]? ReadDisk(string fullPath)
    {
        try { return File.Exists(fullPath) ? File.ReadAllBytes(fullPath) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    // ---- the check before a commit --------------------------------------------------------------

    public async Task<CommitCheck> CheckBeforeCommitAsync(IReadOnlyList<string> fullPaths, CancellationToken ct)
    {
        var model = _model();
        var settings = _settings.Current;
        PreCommitResult? diagnostics = null;
        if (model is not null)
        {
            var options = new ProjectDiagnosticOptions { LocalFixGrounds = settings.LocalFixGroundsDisconnected };
            diagnostics = await Task.Run(() => PreCommitCheck.Run(model, fullPaths, options), ct).ConfigureAwait(false);
        }
        var uncommitted = await UncommittedAsync(ct).ConfigureAwait(false);
        if (!settings.GitCompileBeforeCommit || _activeThconfig() is not { } config || !File.Exists(config))
            return new CommitCheck(diagnostics, false, [], null) { Uncommitted = uncommitted };
        if (_compiler is null) return new CommitCheck(diagnostics, false, [], Tr.Get("Git_Check_CompileUnavailable")) { Uncommitted = uncommitted };
        try
        {
            var errors = await CompileAsync(config, ct).ConfigureAwait(false);
            return new CommitCheck(diagnostics, true, errors, null) { Uncommitted = uncommitted };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new CommitCheck(diagnostics, false, [], ex.Message) { Uncommitted = uncommitted };
        }
    }

    /// <summary>
    /// The files the project pulls in (from its thconfig, through source, input and load, as the workspace
    /// resolves them) that git does not have: new ones, and ones .gitignore leaves out. Files outside the
    /// repository are not git's to keep and are left out.
    /// </summary>
    internal async Task<ImmutableArray<UncommittedFile>> UncommittedAsync(CancellationToken ct)
    {
        var snap = _git.Current;
        if (snap.State != GitRepoState.Ready || _activeThconfig() is not { } config || !File.Exists(config)) return [];
        var index = snap.Index;
        try
        {
            return await Task.Run(() => WorkspaceReachability.ReferencesFrom([config], ct)
                .Select(r => (Ref: r, State: index.StateOf(r.Target), RepoPath: index.Relative(r.Target)))
                .Where(x => x.State is GitFileState.Untracked or GitFileState.Ignored && x.RepoPath is { Length: > 0 })
                .Select(x => new UncommittedFile(x.Ref.Target, x.RepoPath!, x.State == GitFileState.Ignored, x.Ref.From, x.Ref.Span.Start.Line))
                .ToImmutableArray(), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>
    /// Compiles the project as Therion reads it, in a folder of its own: the project's thconfig with its
    /// exports and shell commands left out (only a 3-D model is written there), so nothing in the
    /// project changes. Therion's errors come back.
    /// </summary>
    private async Task<ImmutableArray<Diagnostic>> CompileAsync(string config, CancellationToken ct)
    {
        var root = Therion.Blender.Execution.PrivateFolders.Of("commit-check");
        Therion.Blender.Execution.PrivateFolders.Ensure(root, tighten: true);
        var folder = Path.Combine(root, Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(folder);
        try
        {
            var text = Therion.Build.ModelExportConfig.Create(config, ReadLatin1, "check.lox");
            var entry = Path.Combine(folder, "check.thconfig");
            await File.WriteAllTextAsync(entry, text, Encoding.Latin1, ct).ConfigureAwait(false);
            var result = await _compiler!.CompileAsync(entry, progress: null, ct).ConfigureAwait(false);
            return [.. result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)];
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch { /* a file still open: the next check's folder is new */ }
        }

        static string? ReadLatin1(string path)
        {
            try { return File.Exists(path) ? File.ReadAllText(path, Encoding.Latin1) : null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
    }

    // ---- what a push publishes -----------------------------------------------------------------

    public async Task<SensitiveScan> ScanPushAsync(GitSurveyContext ctx, string? before, string after, CancellationToken ct)
    {
        var pushed = await ReadAsync(ctx, after, ct).ConfigureAwait(false);
        var old = await ReadAsync(ctx, before, ct).ConfigureAwait(false);
        var entry = Entry(ctx);
        var top = ctx.Repository.TopLevel;
        return await Task.Run(() => SensitiveDataScan.ScanNew(
            SurveySnapshotReader.Read(ProjectFiles.FromMemory(top, old), entry),
            SurveySnapshotReader.Read(ProjectFiles.FromMemory(top, pushed), entry)), ct).ConfigureAwait(false);
    }

    // ---- stations the working tree moved ----------------------------------------------------------

    public async Task<IReadOnlyDictionary<string, double>?> MovedStationsAsync(string revision, CancellationToken ct)
    {
        if (await ContextAsync().ConfigureAwait(false) is not { } ctx) return null;
        await _movedGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            GitRevisionFiles reader;
            lock (_gate)
            {
                if (_movedReader is not { } r || !FilePaths.Comparer.Equals(r.Top, ctx.Repository.TopLevel))
                    _movedReader = r = (ctx.Repository.TopLevel, new GitRevisionFiles(ctx.Runner, ctx.Repository));
                reader = r.Files;
            }
            var committed = await reader.ReadAsync(revision, InProject(ctx), ct).ConfigureAwait(false) ?? new Dictionary<string, byte[]>();
            var entry = Entry(ctx);
            var top = ctx.Repository.TopLevel;
            var tolerance = Options().MovedTolerance;
            return await Task.Run(() => SketchStationMoves.Compute(ProjectFiles.FromMemory(top, committed),
                ProjectFiles.FromDiskUnder(top, ctx.ProjectFolder), entry, tolerance, ct), ct).ConfigureAwait(false);
        }
        finally { _movedGate.Release(); }
    }

    // ---- the report ----------------------------------------------------------------------------

    public async Task<ChangeReport> BuildReportAsync(GitSurveyContext ctx, string from, string to, CancellationToken ct)
    {
        var reader = Reader(ctx);
        var entry = Entry(ctx);
        var top = ctx.Repository.TopLevel;
        var snapshots = new Dictionary<string, SurveySnapshot>(StringComparer.Ordinal);

        async Task<SurveySnapshot> Snapshot(string? rev)
        {
            var key = rev ?? "";
            if (snapshots.TryGetValue(key, out var known)) return known;
            var files = await ReadAsync(ctx, rev, ct).ConfigureAwait(false);
            var snap = await Task.Run(() => SurveySnapshotReader.Read(ProjectFiles.FromMemory(top, files), entry), ct).ConfigureAwait(false);
            return snapshots[key] = snap;
        }

        async Task<SurveyChangeSet> Compare(string? a, string b)
        {
            var renames = a is null ? [] : await reader.RenamesAsync(a, b, ct).ConfigureAwait(false);
            var before = await Snapshot(a).ConfigureAwait(false);
            var after = await Snapshot(b).ConfigureAwait(false);
            return await Task.Run(() => SurveyDiff.Compare(before, after, Options([.. renames.Select(r => (r.OldPath, r.NewPath))])), ct)
                .ConfigureAwait(false);
        }

        var range = await Compare(from, to).ConfigureAwait(false);
        var (commits, _) = await new GitLog(ctx.Runner, ctx.Repository).RangeAsync(from, to, MaxCommitRows, ct).ConfigureAwait(false);
        var rows = new List<(ReportCommit, SurveyChangeSet)>();
        foreach (var c in commits)
        {
            ct.ThrowIfCancellationRequested();
            var changes = await Compare(c.Parents.Count > 0 ? c.Parents[0] : null, c.Oid).ConfigureAwait(false);
            rows.Add((new ReportCommit(c.Oid, c.Author, c.When == DateTimeOffset.MinValue ? null : c.When, c.Subject), changes));
            // Each commit's snapshot is needed by the next one only.
            if (c.Parents.Count > 0) snapshots.Remove(c.Parents[0]);
        }
        return ChangeReportBuilder.Build(range, from, to, rows);
    }
}
