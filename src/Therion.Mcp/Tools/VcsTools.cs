using System.ComponentModel;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Server;
using Therion.Build;
using Therion.Processing.Abstractions;
using Therion.Vcs;
using Therion.Workspace.History;

namespace Therion.Mcp.Tools;

/// <param name="Path">Workspace-relative, forward slashes.</param>
/// <param name="Status">modified, added, deleted, renamed, untracked or conflicted.</param>
/// <param name="Staged">Part of the change is staged for the next commit.</param>
/// <param name="Unstaged">Part of the change is only in the working tree.</param>
/// <param name="OldPath">The path before, for a rename.</param>
public sealed record VcsFileStatus(string Path, string Status, bool Staged, bool Unstaged, string? OldPath);

/// <param name="Branch">The branch checked out; null when HEAD is detached or there is no commit yet.</param>
/// <param name="Head">The short id of the commit HEAD is at; null before the first commit.</param>
/// <param name="Upstream">The branch it tracks, e.g. origin/main; null when it tracks none.</param>
/// <param name="AheadCount">Commits here that the upstream lacks, as of the last fetch (nothing is fetched).</param>
/// <param name="BehindCount">Commits on the upstream not here yet, as of the last fetch.</param>
/// <param name="Operation">A git operation started and not finished: none, merge, rebase, cherryPick, revert.</param>
/// <param name="Total">Changed files in the project folder.</param>
/// <param name="OutsideProjectCount">Changed files of the same repository outside the project folder (not listed).</param>
public sealed record VcsStatus(
    string? Branch,
    bool Detached,
    string? Head,
    string? Upstream,
    bool UpstreamGone,
    int AheadCount,
    int BehindCount,
    string Operation,
    IReadOnlyList<VcsFileStatus> Files,
    int Total,
    int Offset,
    bool Truncated,
    int OutsideProjectCount);

/// <param name="Path">Workspace-relative, forward slashes.</param>
/// <param name="Status">added, modified, deleted, renamed, copied, typeChanged or untracked.</param>
public sealed record VcsDiffFile(string Path, string Status, string? OldPath);

/// <summary>A shot added, removed or changed. Lengths in metres, angles in degrees.</summary>
public sealed record VcsShotChange(string Kind, string From, string To, double Length, double LengthDelta,
    double BearingDelta, double GradientDelta, string File, int Line);

public sealed record VcsMovedStation(string Station, double Distance);

/// <param name="Survey">Therion's full name (inner.outer); empty for the top level.</param>
/// <param name="Kind">added, removed or changed.</param>
/// <param name="Detached">No input line of the project reaches its file.</param>
public sealed record VcsSurveyChange(
    string Survey, string? Title, string Kind, bool Detached,
    int AddedShotCount, int RemovedShotCount, int ChangedShotCount,
    double LengthAdded, double LengthRemoved, double LengthChange,
    int AddedSplayCount, int RemovedSplayCount,
    IReadOnlyList<VcsShotChange> Shots, bool ShotsTruncated,
    IReadOnlyList<string> StationsAdded, IReadOnlyList<string> StationsRemoved, IReadOnlyList<VcsMovedStation> StationsMoved,
    IReadOnlyList<string> Team, IReadOnlyList<string> Dates);

/// <param name="Cs">The coordinate system (before, for a removed fix); null for local coordinates.</param>
public sealed record VcsFixChange(string Kind, string Station, string Survey, string? Cs, IReadOnlyList<string> Values,
    string? OldCs, IReadOnlyList<string> OldValues, string File, int Line);

public sealed record VcsEquateChange(string Kind, IReadOnlyList<string> Stations, string File, int Line);

/// <summary>An input (or source) line that appeared or went: <paramref name="From"/> brings in <paramref name="To"/>.</summary>
public sealed record VcsIncludeChange(string Kind, string From, string To);

/// <summary>What changed in the survey data, survey by survey: the survey-aware reading of a diff.</summary>
public sealed record VcsSurveySummary(
    int AddedSurveyCount, int RemovedSurveyCount, int ChangedSurveyCount,
    int AddedShotCount, int RemovedShotCount, int ChangedShotCount,
    double LengthAdded, double LengthRemoved, double LengthChange,
    int AddedStationCount, int RemovedStationCount, int MovedStationCount, bool MovedStationsComputed,
    int ChangedFixCount, int ChangedEquateCount,
    IReadOnlyList<VcsSurveyChange> Surveys, bool SurveysTruncated,
    IReadOnlyList<VcsFixChange> Fixes, IReadOnlyList<VcsEquateChange> Equates, IReadOnlyList<VcsIncludeChange> Includes,
    IReadOnlyList<string> Problems);

/// <param name="From">The commit compared from (full id).</param>
/// <param name="To">The commit compared to; null for the working tree (files as saved on disk).</param>
/// <param name="Path">The one file compared, when one was asked for.</param>
/// <param name="Survey">The survey-aware summary, when survey files changed and it was asked for.</param>
/// <param name="Diff">The unified diff text (tracked files only), cut to the byte budget; null when not asked for.</param>
/// <param name="Truncated">The diff text was cut short.</param>
public sealed record VcsDiff(
    string From,
    string? To,
    string? Path,
    IReadOnlyList<VcsDiffFile> Files,
    int FileCount,
    bool FilesTruncated,
    VcsSurveySummary? Survey,
    string? Diff,
    bool Truncated);

/// <summary>
/// Ring R1 — the project's git state and its changes, read-only. No git process starts unless git is
/// allowed in the project folder (<see cref="IGitAccess"/>), and none of them writes: every run takes no
/// optional locks, nothing is fetched, and external diff and text conversion programs are off. Only the
/// project folder is looked at, even when the repository is larger.
/// </summary>
[McpServerToolType]
public sealed class VcsTools(IWorkspaceHost host, IExternalToolLocator locator, IGitAccess? access = null)
{
    private const int MaxFiles = 500;
    private const int MaxSurveys = 50;
    private const int MaxShotsPerSurvey = 20;
    private const int MaxNames = 30;
    private const int MaxFixes = 50;
    private const int MaxProblems = 20;

    private readonly IGitAccess _access = access ?? RefuseGitAccess.Instance;

    [McpServerTool(Name = "vcs_status", Title = "Git status", ReadOnly = true, Idempotent = true)]
    [Description("The project's git state, read-only: the branch, its upstream, commits ahead and behind "
               + "(as of the last fetch; nothing is fetched), a merge or rebase in progress, and the files of "
               + "the project folder that differ from the last commit, each with its status (modified, added, "
               + "deleted, renamed, untracked, conflicted). Fails with not_a_repository when the project is not "
               + "in git, or git_not_allowed when the user has not allowed git in this folder.")]
    public async Task<ToolResult<VcsStatus>> Status(
        [Description("First file to return, 0-based.")] int offset = 0,
        [Description("Maximum files to return; capped at 2000, defaults to 200.")] int limit = 0,
        CancellationToken ct = default)
    {
        var (git, error) = await OpenAsync(ct);
        if (error is not null) return ToolResult<VcsStatus>.Failure(error);
        var (runner, repo, _, prefix, _) = git!.Value;

        RepoStatus status;
        try { status = await runner.StatusAsync(repo, includeIgnored: false, refreshIndex: false, ct); }
        catch (GitNotAllowedException) { return ToolResult<VcsStatus>.Failure(ToolErrorCodes.GitNotAllowed, _access.DeclinedReason); }
        catch (GitCommandException ex) { return ToolResult<VcsStatus>.Failure(ToolErrorCodes.GitFailed, ex.Message); }

        var inProject = new List<VcsFileStatus>();
        int outside = 0;
        foreach (var e in status.Changes)
        {
            if (InProject(prefix, e.Path) is not { } rel) { outside++; continue; }
            var old = e.OriginalPath is { } o ? InProject(prefix, o) : null;
            inProject.Add(new VcsFileStatus(rel, StateName(e.State), Staged(e.IndexCode), Changed(e.WorktreeCode), old));
        }
        inProject.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));

        int start = Math.Clamp(offset, 0, inProject.Count);
        var page = inProject.Skip(start).Take(ToolLimits.ClampLimit(limit)).ToList();
        var b = status.Branch;
        return ToolResult<VcsStatus>.Success(new VcsStatus(
            b.Head, b.IsDetached, b.ShortOid, b.Upstream, b.UpstreamGone, b.Ahead, b.Behind, Camel(status.Operation.ToString()),
            page, inProject.Count, start, start + page.Count < inProject.Count, outside));
    }

    [McpServerTool(Name = "vcs_diff", Title = "Git diff", ReadOnly = true, Idempotent = true)]
    [Description("What changed in the project, read-only. By default the working tree (files as saved on disk) "
               + "against the last commit; give from and to (a commit, branch or tag) to compare two versions, and "
               + "path for one file. Returns the changed files with their status, a survey-aware summary when "
               + "survey files changed (surveys, shots, length, stations, fixed points, equates, input lines: prefer "
               + "it to the text), and the unified diff text cut to maxBytes. Untracked files are listed but not in "
               + "the text. Fails with not_a_repository, git_not_allowed or revision_not_found.")]
    public async Task<ToolResult<VcsDiff>> Diff(
        [Description("One workspace-relative file to compare; omit for the whole project folder.")] string? path = null,
        [Description("The older version: a commit id, branch, tag or HEAD~1. Default HEAD (the last commit).")] string? from = null,
        [Description("The newer version; omit for the working tree.")] string? to = null,
        [Description("Include the survey-aware summary (default true).")] bool survey = true,
        [Description("Include the unified diff text (default true).")] bool text = true,
        [Description("Byte budget for the whole answer; capped at 1000000, defaults to 100000.")] int maxBytes = 0,
        CancellationToken ct = default)
    {
        var (git, error) = await OpenAsync(ct);
        if (error is not null) return ToolResult<VcsDiff>.Failure(error);
        var (runner, repo, root, prefix, entryPoint) = git!.Value;

        string? relPath = null;
        if (!string.IsNullOrWhiteSpace(path))
        {
            if (!WorkspacePaths.TryResolve(root, path, out var full, out var reason))
                return ToolResult<VcsDiff>.Failure(ToolErrorCodes.PathOutsideWorkspace, reason);
            relPath = WorkspacePaths.ToRelative(WorkspacePaths.Canonicalize(root), full);
            if (relPath is "." or "") relPath = null;
        }

        var query = new GitDiffQuery(runner, repo);
        try
        {
            var fromName = string.IsNullOrWhiteSpace(from) ? "HEAD" : from.Trim();
            var toName = string.IsNullOrWhiteSpace(to) ? null : to.Trim();
            if (await query.ResolveCommitAsync(fromName, ct) is not { } fromOid)
                return ToolResult<VcsDiff>.Failure(ToolErrorCodes.RevisionNotFound,
                    fromName == "HEAD" ? "The repository has no commit yet; vcs_status lists the new files."
                    : $"'{fromName}' does not name a commit.");
            string? toOid = null;
            if (toName is not null && (toOid = await query.ResolveCommitAsync(toName, ct)) is null)
                return ToolResult<VcsDiff>.Failure(ToolErrorCodes.RevisionNotFound, $"'{toName}' does not name a commit.");

            // Paths relative to the project folder (git runs there, with --relative).
            IReadOnlyList<string> specs = relPath is null ? [] : [GitDiffQuery.Literal(relPath)];
            var changed = (await query.NameStatusAsync(fromOid, toOid, specs, ct)).ToList();
            var files = changed.Select(c => new VcsDiffFile(c.Path, DiffStatus(c.Status), c.OldPath)).ToList();
            var untracked = new List<string>();
            if (toOid is null)
            {
                var status = await runner.StatusAsync(repo, includeIgnored: false, refreshIndex: false, ct);
                foreach (var e in status.Entries.Where(e => e.State == GitFileState.Untracked && !e.IsDirectory))
                    if (InProject(prefix, e.Path) is { } rel && (relPath is null || rel == relPath))
                        untracked.Add(rel);
                untracked.Sort(StringComparer.Ordinal);
                files.AddRange(untracked.Select(u => new VcsDiffFile(u, "untracked", null)));
            }

            int budget = ToolLimits.ClampBytes(maxBytes);
            var listed = files.Take(MaxFiles).ToList();

            VcsSurveySummary? summary = null;
            var surveyPaths = files.Select(f => f.Path).Concat(files.Select(f => f.OldPath).OfType<string>());
            if (survey && surveyPaths.Any(ProjectFiles.IsSurveyFile))
            {
                var changes = await CompareSurveysAsync(runner, repo, root, prefix, entryPoint, fromOid, toOid, changed, untracked, ct);
                summary = Summarize(changes, prefix);
            }

            string? diffText = null;
            bool truncated = false;
            if (text)
            {
                int used = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(new { listed, summary }));
                int room = Math.Max(0, budget - used - 512);
                var full = await query.TextAsync(fromOid, toOid, specs, ct);
                diffText = Cut(full, room, out truncated);
            }

            return ToolResult<VcsDiff>.Success(new VcsDiff(fromOid, toOid, relPath, listed, files.Count, listed.Count < files.Count,
                summary, diffText, truncated));
        }
        catch (GitNotAllowedException) { return ToolResult<VcsDiff>.Failure(ToolErrorCodes.GitNotAllowed, _access.DeclinedReason); }
        catch (GitCommandException ex) { return ToolResult<VcsDiff>.Failure(ToolErrorCodes.GitFailed, ex.Message); }
    }

    // ---- opening the repository ----------------------------------------------------------------

    /// <summary>The runner and repository of the workspace, or why there are none. Git starts only after
    /// the folder was found to be in a repository (a file check) and git is allowed there.</summary>
    private async Task<((GitRunner Runner, GitRepository Repo, string Root, string Prefix, string EntryPoint)? Git, ToolError? Error)> OpenAsync(CancellationToken ct)
    {
        var (snapshot, error) = await host.TryGetSnapshotAsync(ct);
        if (error is not null) return (null, error);
        var root = snapshot!.Root;
        if (GitRepository.FindMarker(root) is null)
            return (null, new ToolError(ToolErrorCodes.NotARepository, "The project folder is not in a git repository."));
        var full = Path.GetFullPath(root);
        if (!_access.IsGitAllowed(full))
            return (null, new ToolError(ToolErrorCodes.GitNotAllowed, _access.DeclinedReason));

        ToolInfo? tool = null;
        try { tool = await locator.FindAsync(ExternalToolLocator.Git, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* not found */ }
        if (tool is null) return (null, new ToolError(ToolErrorCodes.ToolNotFound, "git was not found on this computer."));
        if (!GitVersion.IsSupported(tool.Version))
            return (null, new ToolError(ToolErrorCodes.ToolNotFound, $"git {tool.Version} is too old; {GitVersion.Minimum} or newer is needed."));

        var runner = new GitRunner(tool.Path, _access.IsGitAllowed);
        try
        {
            var (repo, message) = await runner.DiscoverAsync(full, ct);
            if (repo is null) return (null, new ToolError(ToolErrorCodes.GitFailed, message ?? "git found no repository here."));
            var prefix = GitStatusIndex.RelativePath(repo.TopLevel, repo.Folder) is { Length: > 0 } p ? p.TrimEnd('/') + "/" : "";
            return ((runner, repo, full, prefix, snapshot.EntryPointPath), null);
        }
        catch (GitNotAllowedException) { return (null, new ToolError(ToolErrorCodes.GitNotAllowed, _access.DeclinedReason)); }
    }

    /// <summary>A repository path made relative to the project folder; null when it lies outside it.</summary>
    private static string? InProject(string prefix, string repoPath)
    {
        if (prefix.Length == 0) return repoPath;
        var cmp = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return repoPath.StartsWith(prefix, cmp) && repoPath.Length > prefix.Length ? repoPath[prefix.Length..] : null;
    }

    // ---- the survey-aware summary ----------------------------------------------------------------

    private static async Task<SurveyChangeSet> CompareSurveysAsync(GitRunner runner, GitRepository repo, string root, string prefix,
        string entryPoint, string fromOid, string? toOid, IReadOnlyList<GitNameStatus> changed, IReadOnlyList<string> untracked, CancellationToken ct)
    {
        var cmp = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        bool Include(string p) => ProjectFiles.IsSurveyFile(p) && p.StartsWith(prefix, cmp);
        var reader = new GitRevisionFiles(runner, repo);
        var before = await reader.ReadAsync(fromOid, Include, ct) ?? new Dictionary<string, byte[]>();
        IReadOnlyDictionary<string, byte[]> after;
        if (toOid is not null) after = await reader.ReadAsync(toOid, Include, ct) ?? new Dictionary<string, byte[]>();
        else
        {
            var disk = new Dictionary<string, byte[]>(before, StringComparer.Ordinal);
            void FromDisk(string rel)
            {
                var repoPath = prefix + rel;
                if (!Include(repoPath)) return;
                var file = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
                try
                {
                    if (File.Exists(file)) disk[repoPath] = File.ReadAllBytes(file);
                    else disk.Remove(repoPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { disk.Remove(repoPath); }
            }
            foreach (var c in changed)
            {
                if (c.OldPath is { } old && c.Status == 'R') disk.Remove(prefix + old);
                if (c.Status == 'D') disk.Remove(prefix + c.Path);
                else FromDisk(c.Path);
            }
            foreach (var u in untracked) FromDisk(u);
            after = disk;
        }
        var renames = changed.Where(c => c.Status == 'R' && c.OldPath is not null).Select(c => (prefix + c.OldPath!, prefix + c.Path)).ToList();
        string? entry = null;
        if (!string.IsNullOrEmpty(entryPoint))
        {
            var rel = WorkspacePaths.ToRelative(WorkspacePaths.Canonicalize(root), WorkspacePaths.Canonicalize(entryPoint));
            if (!rel.StartsWith("../", StringComparison.Ordinal) && !Path.IsPathRooted(rel)) entry = prefix + rel;
        }
        var top = repo.TopLevel;
        return await Task.Run(() => SurveyDiff.Compare(ProjectFiles.FromMemory(top, before), ProjectFiles.FromMemory(top, after), entry,
            new SurveyDiffOptions(Renames: renames)), ct);
    }

    private static VcsSurveySummary Summarize(SurveyChangeSet c, string prefix)
    {
        string Rel(string repoPath) => InProject(prefix, repoPath) ?? repoPath;
        string Kind(ChangeKind k) => Camel(k.ToString());
        var t = c.Totals;
        var surveys = c.Surveys.Take(MaxSurveys).Select(s => new VcsSurveyChange(
            s.Survey, s.Title, Kind(s.Kind), s.Detached, s.ShotsAdded, s.ShotsRemoved, s.ShotsChanged,
            Round(s.LengthAdded), Round(s.LengthRemoved), Round(s.LengthChange), s.SplaysAdded, s.SplaysRemoved,
            s.Shots.Take(MaxShotsPerSurvey).Select(x => new VcsShotChange(Kind(x.Kind), x.From, x.To, Round(x.Length), Round(x.LengthDelta),
                Round(x.BearingDelta), Round(x.GradientDelta), Rel(x.File), x.Line)).ToList(),
            s.Shots.Length > MaxShotsPerSurvey,
            s.StationsAdded.Take(MaxNames).ToList(), s.StationsRemoved.Take(MaxNames).ToList(),
            s.StationsMoved.Take(MaxNames).Select(m => new VcsMovedStation(m.Station, Round(m.Distance))).ToList(),
            s.Team.Take(MaxNames).ToList(), s.Dates.Take(MaxNames).ToList())).ToList();
        var fixes = c.Fixes.Take(MaxFixes).Select(f => new VcsFixChange(Kind(f.Kind), f.Station, f.Survey, f.Cs, f.Values.ToList(),
            f.OldCs, f.OldValues.ToList(), Rel(f.File), f.Line)).ToList();
        var equates = c.Equates.Take(MaxFixes).Select(e => new VcsEquateChange(Kind(e.Kind), e.Stations.ToList(), Rel(e.File), e.Line)).ToList();
        var includes = c.Includes.Take(MaxFixes).Select(i => new VcsIncludeChange(Kind(i.Kind), Rel(i.From), Rel(i.To))).ToList();
        var problems = c.Problems.Take(MaxProblems).Select(p => $"{Camel(p.Side.ToString())}: {Rel(p.Problem.File)}: {p.Problem.Message}").ToList();
        return new VcsSurveySummary(
            t.SurveysAdded, t.SurveysRemoved, t.SurveysChanged, t.ShotsAdded, t.ShotsRemoved, t.ShotsChanged,
            Round(t.LengthAdded), Round(t.LengthRemoved), Round(t.LengthChange),
            t.StationsAdded, t.StationsRemoved, t.StationsMoved, c.MovedStationsComputed, t.FixesChanged, t.EquatesChanged,
            surveys, c.Surveys.Length > MaxSurveys, fixes, equates, includes, problems);
    }

    // ---- small pieces ----------------------------------------------------------------------------

    private static double Round(double v) => double.IsFinite(v) ? Math.Round(v, 3) : 0;

    private static string Camel(string name) => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];

    private static string StateName(GitFileState s) => Camel(s.ToString());

    private static bool Staged(char index) => index is not ('.' or '?' or '!' or ' ');

    private static bool Changed(char worktree) => worktree is not ('.' or '!' or ' ');

    private static string DiffStatus(char status) => status switch
    {
        'A' => "added",
        'D' => "deleted",
        'R' => "renamed",
        'C' => "copied",
        'T' => "typeChanged",
        'U' => "conflicted",
        _ => "modified",
    };

    /// <summary>The longest run of whole lines of <paramref name="text"/> that fits in <paramref name="budget"/> UTF-8 bytes.</summary>
    internal static string Cut(string text, int budget, out bool truncated)
    {
        truncated = Encoding.UTF8.GetByteCount(text) > budget;
        if (!truncated) return text;
        var prefix = ToolLimits.Utf8Prefix(text, budget);
        int nl = prefix.LastIndexOf('\n');
        return nl >= 0 ? prefix[..(nl + 1)] : "";
    }
}
