// "Build the project as it was": writes the files of a commit into a temporary folder, makes that copy
// safe to compile (Therion.Build.Isolation), runs Therion there and compares the result with today's
// files. Nothing here goes through the normal build: its results, its lock and the build hooks are not
// touched, and today's files are only read. The survey comparison is the one of "What changed".

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Therion.Build;
using Therion.Build.Isolation;
using Therion.Processing.Abstractions;
using Therion.Vcs;
using Therion.Workspace.History;
using ThIDE.Resources;

namespace ThIDE.Services;

/// <summary>A version offered to build: a tag, or a commit.</summary>
/// <param name="Revision">What git resolves (the full tag ref, or the commit id).</param>
/// <param name="Label">What the user sees it as.</param>
public sealed record PastVersionChoice(string Revision, string Label, string Detail, bool IsTag);

/// <summary>A version to build, and the configurations it has.</summary>
/// <param name="Configurations">Repository paths; the project's own, or all when the project folder had none then.</param>
/// <param name="Preferred">Today's active configuration when it existed then, else the first; null when there is none.</param>
public sealed record PastVersion(GitSurveyContext Context, string Oid, string Label, IReadOnlyList<string> Configurations, string? Preferred)
{
    public string ShortOid => Oid[..7];
}

/// <summary>The files of an old version in a temporary folder, ready to be compiled; disposing removes them.</summary>
public sealed class PastBuildCopy(PastVersion version, string entry, PastBuildFolder folder, IsolatedProject project, bool commandsAsToday = false) : IDisposable
{
    public PastVersion Version { get; } = version;
    /// <summary>The configuration built (repository path).</summary>
    public string Entry { get; } = entry;
    public PastBuildFolder Folder { get; } = folder;
    public IsolatedProject Project { get; } = project;
    /// <summary>Every command the old version would run is one today's configuration of the same name runs too,
    /// and the files the commands name are as they are today.</summary>
    public bool CommandsAsToday { get; } = commandsAsToday;
    public void Dispose() => Folder.Dispose();
}

/// <summary>A length Therion printed in its log.</summary>
/// <param name="IsOld">Today's log is older than today's files.</param>
public sealed record TherionLength(double Metres, bool IsOld);

/// <param name="TodayEntry">The configuration today's numbers are read from; null when the project has none now.</param>
/// <param name="Today">Null when there is no configuration today to read.</param>
/// <param name="TodayByTherion">From the log of today's last build of the same configuration; null when there is none.</param>
/// <param name="TodayNewestInput">When the newest of today's survey files was written.</param>
/// <param name="ThenUnread">Files of the old version that could not be read completely.</param>
public sealed record PastComparison(SurveyTotals Then, SurveyTotals? Today, string? TodayEntry, ChangeReport? Report,
    TherionLength? TodayByTherion, DateTime? TodayNewestInput, IReadOnlyList<string> ThenUnread, IReadOnlyList<string> TodayUnread);

/// <summary>A file the old version's build wrote.</summary>
/// <param name="Name">Its path as the project names it.</param>
/// <param name="TodayPath">Today's file of the same name; null when there is none.</param>
/// <param name="TodayIsOld">Today's file is older than today's survey files.</param>
public sealed record PastBuildOutput(string Path, string Name, string Kind, string? TodayPath, bool TodayIsOld);

/// <param name="TherionFound">False when Therion is not installed (nothing ran).</param>
/// <param name="LengthByTherion">The length Therion reports for the old version.</param>
public sealed record PastBuildRun(bool TherionFound, int ExitCode, double? LengthByTherion, string? TherionVersion, IReadOnlyList<PastBuildOutput> Outputs)
{
    public bool Succeeded => TherionFound && ExitCode == 0;
}

/// <summary>A version cannot be built; <see cref="Exception.Message"/> is for the user.</summary>
public sealed class PastBuildException(string message) : Exception(message);

public interface IPastBuildService
{
    /// <summary>The tags, then the latest commits, to choose from. Throws <see cref="PastBuildException"/> when git is not ready.</summary>
    Task<IReadOnlyList<PastVersionChoice>> VersionsAsync(CancellationToken ct);

    /// <summary>The commit <paramref name="revision"/> names and the configurations it has.</summary>
    Task<PastVersion> ResolveAsync(string revision, string? label, CancellationToken ct);

    /// <summary>Writes that version into a temporary folder and reads what building it would do. Nothing runs yet:
    /// <see cref="IsolatedProject.Apply"/> comes first.</summary>
    Task<PastBuildCopy> CopyAsync(PastVersion version, string entry, CancellationToken ct);

    /// <summary>The survey data of the copy against today's files, as they are saved.</summary>
    Task<PastComparison> CompareAsync(PastBuildCopy copy, CancellationToken ct);

    /// <summary>Runs Therion on the copy.</summary>
    Task<PastBuildRun> BuildAsync(PastBuildCopy copy, PastComparison comparison, IProgress<CompilerOutputLine>? progress, CancellationToken ct);
}

public sealed class PastBuildService : IPastBuildService
{
    /// <summary>Commits offered besides the tags.</summary>
    public const int CommitChoices = 50;

    // Companions of another output (a shapefile's parts) are not listed on their own.
    private static readonly HashSet<string> Companions = new(StringComparer.OrdinalIgnoreCase) { ".dbf", ".shx", ".prj", ".tlx" };

    private readonly Func<Task<GitSurveyContext?>> _context;
    private readonly IAppSettingsService _settings;
    private readonly Func<string?> _activeThconfig;
    private readonly ITherionCompiler _compiler;
    private readonly string _root;

    public PastBuildService(IGitSurveyService survey, IAppSettingsService settings, IWorkspaceSession session, ITherionCompiler compiler)
        : this(survey.ContextAsync, settings, () => session.ActiveThconfig?.FullPath, compiler, PastBuildFolder.DefaultRoot)
    {
        // Copies left by a run that ended without removing them.
        _ = Task.Run(() => PastBuildFolder.RemoveLeftovers(PastBuildFolder.DefaultRoot));
    }

    /// <param name="root">The folder the temporary copies go under.</param>
    internal PastBuildService(Func<Task<GitSurveyContext?>> context, IAppSettingsService settings, Func<string?> activeThconfig, ITherionCompiler compiler, string root)
    {
        _context = context;
        _settings = settings;
        _activeThconfig = activeThconfig;
        _compiler = compiler;
        _root = root;
    }

    private static StringComparison PathComparison => OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    private async Task<GitSurveyContext> ContextAsync() =>
        await _context().ConfigureAwait(false) ?? throw new PastBuildException(Tr.Get("Git_History_NotReady"));

    // ---- the version ---------------------------------------------------------------------------

    public async Task<IReadOnlyList<PastVersionChoice>> VersionsAsync(CancellationToken ct)
    {
        var ctx = await ContextAsync().ConfigureAwait(false);
        using var logged = GitCommandLog.BeginOperation(GitOperationNames.PastBuild);
        var list = new List<PastVersionChoice>();
        foreach (var t in await new GitTags(ctx.Runner, ctx.Repository).ListAsync(ct).ConfigureAwait(false))
            list.Add(new PastVersionChoice("refs/tags/" + t.Name, t.Name, t.ShortOid + "  ·  " + When(t.When) + "  ·  " + t.Subject, true));
        var page = await new GitLog(ctx.Runner, ctx.Repository).ReadAsync(HistoryScope.Repository, 0, CommitChoices, null, ct).ConfigureAwait(false);
        foreach (var c in page.Entries)
            list.Add(new PastVersionChoice(c.Oid, c.Subject, c.ShortOid + "  ·  " + When(c.When) + "  ·  " + c.Author, false));
        return list;
    }

    private static string When(DateTimeOffset when) => when == DateTimeOffset.MinValue ? "" : when.LocalDateTime.ToString("g", CultureInfo.CurrentCulture);

    public async Task<PastVersion> ResolveAsync(string revision, string? label, CancellationToken ct)
    {
        var ctx = await ContextAsync().ConfigureAwait(false);
        using var logged = GitCommandLog.BeginOperation(GitOperationNames.PastBuild);
        var export = new GitRevisionExport(ctx.Runner, ctx.Repository);
        var oid = await export.ResolveAsync(revision, ct).ConfigureAwait(false)
            ?? throw new PastBuildException(string.Format(Tr.Culture, Tr.Get("Past_NoSuchVersionFmt"), revision.Trim()));
        var configurations = (await export.FilesAsync(oid, ct).ConfigureAwait(false)).Where(SurveyMerge.IsConfigFile)
            .OrderBy(p => p.Count(c => c == '/')).ThenBy(p => p, StringComparer.Ordinal).ToList();
        // The project may be one folder of a larger repository: its own configurations, unless it had none then.
        var folder = Relative(ctx.Repository.TopLevel, ctx.ProjectFolder) is { Length: > 0 } f ? f + "/" : "";
        if (configurations.Where(p => p.StartsWith(folder, PathComparison)).ToList() is { Count: > 0 } own) configurations = own;
        var active = ActiveEntry(ctx);
        var preferred = configurations.FirstOrDefault(p => string.Equals(p, active, PathComparison)) ?? configurations.FirstOrDefault();
        return new PastVersion(ctx, oid, string.IsNullOrWhiteSpace(label) ? oid[..7] : label, configurations, preferred);
    }

    private string? ActiveEntry(GitSurveyContext ctx) =>
        _activeThconfig() is { } a ? Relative(ctx.Repository.TopLevel, a) : null;

    /// <summary>The path relative to <paramref name="root"/> with '/', "" for the root itself; null when outside it.</summary>
    private static string? Relative(string root, string path)
    {
        var rel = Path.GetRelativePath(root, Path.GetFullPath(path));
        if (rel == ".") return "";
        return rel == ".." || rel.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(rel)
            ? null : rel.Replace(Path.DirectorySeparatorChar, '/');
    }

    // ---- the copy ------------------------------------------------------------------------------

    public async Task<PastBuildCopy> CopyAsync(PastVersion version, string entry, CancellationToken ct)
    {
        using var logged = GitCommandLog.BeginOperation(GitOperationNames.PastBuild);
        var folder = PastBuildFolder.Create(_root);
        try
        {
            var target = folder.Copy;
            var export = await new GitRevisionExport(version.Context.Runner, version.Context.Repository)
                .WriteAsync(version.Oid, target, ct).ConfigureAwait(false);
            var project = await Task.Run(() => IsolatedProject.Read(new IsolationSource
            {
                CopyRoot = export.Folder,
                Entry = entry,
                OriginalRoot = version.Context.Repository.TopLevel,
                Unavailable = export.Gaps.ToDictionary(g => g.Key, g => g.Value switch
                {
                    ExportGap.LfsPointer => MissingInputReason.LfsPointer,
                    ExportGap.Submodule => MissingInputReason.Submodule,
                    _ => MissingInputReason.SymbolicLink,
                }),
            }, ct), ct).ConfigureAwait(false);
            var asToday = await Task.Run(() => CommandsAsToday(project, export.Folder, version.Context.Repository.TopLevel, entry, ct), ct).ConfigureAwait(false);
            return new PastBuildCopy(version, entry, folder, project, asToday);
        }
        catch (Exception ex)
        {
            folder.Dispose();
            if (ex is InvalidDataException or FileNotFoundException)
                throw new PastBuildException(string.Format(Tr.Culture, Tr.Get("Past_CannotCheckFmt"), entry));
            throw;
        }
    }

    private static readonly char[] CommandSeparators = [' ', '\t', '\n', '\r', '"', '\'', '`', ';', '|', '&', '(', ')', '<', '>', '=', ','];

    /// <summary>See <see cref="PastBuildCopy.CommandsAsToday"/>. Anything that cannot be told apart for sure is "no".</summary>
    private static bool CommandsAsToday(IsolatedProject then, string copy, string top, string entry, CancellationToken ct)
    {
        if (then.Commands.Count == 0 || !File.Exists(Full(top, entry))) return false;
        try
        {
            // Read only: nothing is applied to today's files.
            var today = IsolatedProject.Read(new IsolationSource { CopyRoot = top, Entry = entry }, ct).Commands
                .Select(c => (c.Text, c.From)).ToHashSet();
            if (!then.Commands.All(c => today.Contains((c.Text, c.From)))) return false;

            // The same line can start another script: the files it names must be the same too. Therion runs
            // the commands in the configuration's folder.
            var (thenFolder, todayFolder) = (Path.GetDirectoryName(Full(copy, entry))!, Path.GetDirectoryName(Full(top, entry))!);
            foreach (var word in then.Commands.SelectMany(c => c.Text.Split(CommandSeparators, StringSplitOptions.RemoveEmptyEntries)).Distinct(StringComparer.Ordinal))
            {
                if (Path.IsPathRooted(word)) continue;   // the same file then and now
                var name = word.Replace('\\', '/');
                var (old, now) = (Full(thenFolder, name), Full(todayFolder, name));
                // One the old version does not have starts nothing (a map the command opens, say).
                if (File.Exists(old) && (!File.Exists(now) || !SameContent(File.ReadAllBytes(old), File.ReadAllBytes(now)))) return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException) { return false; }
    }

    /// <summary>The same bytes, or the same text with other line ends: git writes those as the computer is set up.</summary>
    private static bool SameContent(byte[] a, byte[] b)
    {
        return a.AsSpan().SequenceEqual(b) || Lf(a).AsSpan().SequenceEqual(Lf(b));

        static byte[] Lf(byte[] text) => [.. text.Where((c, i) => c != '\r' || i + 1 >= text.Length || text[i + 1] != '\n')];
    }

    // ---- the comparison ------------------------------------------------------------------------

    public Task<PastComparison> CompareAsync(PastBuildCopy copy, CancellationToken ct) => Task.Run(() =>
    {
        var ctx = copy.Version.Context;
        var top = ctx.Repository.TopLevel;
        // Only the entry is named, so the files it brings in are read, wherever in the repository they are,
        // and files the project does not use are not counted.
        var then = SurveySnapshotReader.Read(ProjectFiles.FromDisk(copy.Folder.Copy, [copy.Entry]), copy.Entry);
        ct.ThrowIfCancellationRequested();
        var todayEntry = File.Exists(Full(top, copy.Entry)) ? copy.Entry
            : ActiveEntry(ctx) is { } active && File.Exists(Full(top, active)) ? active : null;
        if (todayEntry is null) return new PastComparison(SurveyTotals.Of(then), null, null, null, null, null, Unread(then), []);

        var today = SurveySnapshotReader.Read(ProjectFiles.FromDisk(top, [todayEntry]), todayEntry);
        ct.ThrowIfCancellationRequested();
        var changes = SurveyDiff.Compare(then, today, new SurveyDiffOptions(MovedTolerance: Math.Max(0, _settings.Current.GitMovedStationTolerance)));
        DateTime? newest = null;
        foreach (var file in today.Files.Append(todayEntry))
            if (Full(top, file) is var full && File.Exists(full) && File.GetLastWriteTimeUtc(full) is var at && (newest is null || at > newest)) newest = at;
        return new PastComparison(SurveyTotals.Of(then), SurveyTotals.Of(today), todayEntry,
            ChangeReportBuilder.Build(changes, copy.Version.Oid, null), TodayByTherion(Full(top, todayEntry), newest), newest, Unread(then), Unread(today));
    }, ct);

    private static string Full(string root, string relative) => Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));

    private static List<string> Unread(SurveySnapshot s) => [.. s.Problems.Select(p => p.File).Distinct(StringComparer.Ordinal)];

    /// <summary>The length in the log of the last build of <paramref name="entry"/>, when the log beside it is that build's.</summary>
    private static TherionLength? TodayByTherion(string entry, DateTime? newestInput)
    {
        try
        {
            var log = Path.Combine(Path.GetDirectoryName(entry)!, TherionCompiler.DefaultLogFileName);
            if (!File.Exists(log)) return null;
            var summary = TherionLogParser.Parse(File.ReadAllText(log));
            if (summary.TotalLength is not { } metres || summary.ConfigurationFile is not { } configuration
                || !string.Equals(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(entry)!, configuration)), entry, PathComparison)) return null;
            return new TherionLength(metres, newestInput is { } n && File.GetLastWriteTimeUtc(log) < n);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    // ---- the build -----------------------------------------------------------------------------

    public async Task<PastBuildRun> BuildAsync(PastBuildCopy copy, PastComparison comparison, IProgress<CompilerOutputLine>? progress, CancellationToken ct)
    {
        // Outputs may have been committed too: what counts is what this run writes.
        var before = await Task.Run(() => Files(copy.Folder.Copy), ct).ConfigureAwait(false);
        var result = await _compiler.CompileAsync(copy.Project.EntryPath, progress, ct).ConfigureAwait(false);
        if (result.ExitCode != 0 && result.Diagnostics.Any(d => d.Code.Value == "TH_BUILD_001"))
            return new PastBuildRun(false, result.ExitCode, null, null, []);
        return await Task.Run(() =>
        {
            TherionLogSummary? log = null;
            try { if (result.LogPath is { } path) log = TherionLogParser.Parse(File.ReadAllText(path)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* no numbers from it */ }
            return new PastBuildRun(true, result.ExitCode, log?.TotalLength, log?.TherionVersion, Outputs(copy, comparison, before));
        }, ct).ConfigureAwait(false);
    }

    private static Dictionary<string, (long Length, DateTime Written)> Files(string folder) =>
        new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
            .ToDictionary(f => f.FullName, f => (f.Length, f.LastWriteTimeUtc), StringComparer.Ordinal);

    private static List<PastBuildOutput> Outputs(PastBuildCopy copy, PastComparison comparison, Dictionary<string, (long, DateTime)> before)
    {
        var top = copy.Version.Context.Repository.TopLevel;
        var list = new List<PastBuildOutput>();
        foreach (var (path, state) in Files(copy.Folder.Copy))
        {
            if (before.TryGetValue(path, out var old) && old == state) continue;
            if (!OutputArtifactCollector.KnownKinds.TryGetValue(Path.GetExtension(path), out var kind) || Companions.Contains(Path.GetExtension(path))) continue;
            var redirected = copy.Project.Redirected.FirstOrDefault(r => string.Equals(r.ActualPath, path, PathComparison));
            var relative = Path.GetRelativePath(copy.Folder.Copy, path);
            var today = redirected is null ? Path.Combine(top, relative) : redirected.OriginalPath;
            if (today is not null && !File.Exists(today)) today = null;
            list.Add(new PastBuildOutput(path, redirected?.Requested ?? relative.Replace(Path.DirectorySeparatorChar, '/'), kind, today,
                today is not null && comparison.TodayNewestInput is { } newest && File.GetLastWriteTimeUtc(today) < newest));
        }
        return [.. list.OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase)];
    }
}
