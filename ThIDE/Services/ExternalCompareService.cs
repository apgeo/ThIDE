// "Open in external compare": hands the two versions of a file to the compare program chosen in
// Settings ▸ Git (a known tool found on this computer, git's own configured diff tool, or a custom
// command line). Older versions are written, byte for byte as git has them, to private read-only
// temporary files, one folder per comparison, kept as long as the compare program runs and removed
// when it ends. A program still open when ThIDE closes keeps its files; a later start removes them once
// that program has ended (and they are old enough). A program that ends at once has most likely handed
// the files to a copy of itself that was already open: its files are kept too, for that later clean-up.
// The working file itself is handed over by its path, so edits made in the tool are saved to it.
// Finding tools and building their arguments is Therion.Vcs's ExternalCompare.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Therion.Build.Automation;
using Therion.Vcs;
using ThIDE.Resources;

namespace ThIDE.Services;

/// <summary>Where the two sides of a comparison come from, so a compare program gets the real bytes.</summary>
/// <param name="FileName">The file's name (for the temporary files' names and extension).</param>
/// <param name="LeftRevision">The older side's commit; null when that side is empty (a new file).</param>
/// <param name="LeftRepoPath">Its repository path; null with <paramref name="RightWorkingFile"/>: the
/// working file's path in that commit (following a rename).</param>
/// <param name="RightRevision">The newer side's commit; null when it is the working file or empty.</param>
/// <param name="RightWorkingFile">The working file (full path), when the newer side is the file on disk.</param>
public sealed record ExternalCompareSource(string FileName, string? LeftRevision, string? LeftRepoPath,
    string? RightRevision, string? RightRepoPath, string? RightWorkingFile = null);

/// <summary>A compare program that started: its process (id and start time, when known) and its end.</summary>
internal sealed record StartedCompare(int? ProcessId, DateTime? StartTimeUtc, Task Exited);

/// <summary>One choice in Settings ▸ Git ▸ Compare program.</summary>
public sealed record CompareToolOption(string Id, string Name, string? Path);

public interface IExternalCompareService
{
    /// <summary>The choices for Settings ▸ Git: the known tools found, git's diff tool when one is set, and custom.</summary>
    Task<IReadOnlyList<CompareToolOption>> OptionsAsync(CancellationToken ct = default);

    /// <summary>Opens the comparison in the chosen program. Returns null when it started, else what went wrong.</summary>
    Task<string?> OpenAsync(string title, string leftTitle, string leftText, string rightTitle, string rightText,
        ExternalCompareSource? source, CancellationToken ct = default);
}

public sealed class ExternalCompareService : IExternalCompareService, IDisposable
{
    private readonly IAppSettingsService _settings;
    private readonly IGitService _git;
    private readonly Func<string?>? _root;
    private readonly ILogService? _log;
    private readonly Func<ProcessStartInfo, StartedCompare?> _start;
    private readonly object _gate = new();
    /// <summary>The comparisons whose files are still there, with when their program started.</summary>
    private readonly List<(CompareTempFiles Files, DateTime Started)> _open = new();

    public ExternalCompareService(IAppSettingsService settings, IGitService git, ILogService? log = null)
        : this(settings, git, null, log, null) { }

    /// <param name="root">The project folder (no program is taken from it); default: the git snapshot's root.</param>
    /// <param name="start">Starts a process (tests record instead).</param>
    internal ExternalCompareService(IAppSettingsService settings, IGitService git, Func<string?>? root, ILogService? log,
        Func<ProcessStartInfo, StartedCompare?>? start, string? tempRoot = null)
    {
        _settings = settings;
        _git = git;
        _root = root;
        _log = log;
        _start = start ?? StartProcess;
        TempRoot = tempRoot;
        // Folders a run that did not close cleanly left behind.
        _ = Task.Run(() => { try { CompareTempFiles.RemoveOld(TimeSpan.FromHours(12), tempRoot); } catch { /* next start */ } });
    }

    internal string? TempRoot { get; }

    /// <summary>A program that ends sooner than this after it started is taken to have handed the files
    /// to a copy of itself already open (TortoiseMerge, Beyond Compare, WinMerge and VS Code can): its
    /// files are kept for the clean-up of a later start.</summary>
    internal TimeSpan HandOffTime { get; set; } = TimeSpan.FromSeconds(3);

    private static StartedCompare? StartProcess(ProcessStartInfo psi)
    {
        var p = Process.Start(psi);
        if (p is null) return null;
        int? id = null;
        DateTime? started = null;
        try
        {
            id = p.Id;
            started = p.StartTime.ToUniversalTime();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        var exited = p.WaitForExitAsync().ContinueWith(_ => p.Dispose(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return new StartedCompare(id, started, exited);
    }

    private string? ProjectFolder => _root?.Invoke() ?? _git.Current.Root;

    private static IReadOnlyList<string> ProgramFilesRoots()
    {
        var list = new List<string>();
        foreach (var f in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            var p = Environment.GetFolderPath(f);
            if (p.Length > 0 && !list.Contains(p, StringComparer.OrdinalIgnoreCase)) list.Add(p);
        }
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (local.Length > 0) list.Add(Path.Combine(local, "Programs"));
        return list;
    }

    private static IEnumerable<string> PathDirectories() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The known tools on this computer.</summary>
    internal IReadOnlyList<FoundCompareTool> Detect() =>
        ExternalCompare.Detect(File.Exists, PathDirectories(), ProjectFolder, OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(),
            ProgramFilesRoots(), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    public async Task<IReadOnlyList<CompareToolOption>> OptionsAsync(CancellationToken ct = default)
    {
        var options = new List<CompareToolOption> { new("", Tr.Get("Pref_Git_Compare_Auto"), null) };
        foreach (var t in await Task.Run(Detect, ct).ConfigureAwait(false)) options.Add(new CompareToolOption(t.Tool.Id, t.Tool.Name, t.Path));
        if (await DiffToolAsync(ct).ConfigureAwait(false) is { } tool)
            options.Add(new CompareToolOption(ExternalCompare.GitDifftoolId, string.Format(Tr.Get("Pref_Git_Compare_GitFmt"), tool), null));
        options.Add(new CompareToolOption(ExternalCompare.CustomId, Tr.Get("Pref_Git_Compare_Custom"), null));
        return options;
    }

    /// <summary>The diff tool git's configuration names (diff.tool, else merge.tool), or null.</summary>
    private async Task<string?> DiffToolAsync(CancellationToken ct)
    {
        if (await _git.GetRunnerAsync().ConfigureAwait(false) is not { } runner) return null;
        var snap = _git.Current;
        foreach (var key in new[] { "diff.tool", "merge.tool" })
        {
            try
            {
                var r = snap is { State: GitRepoState.Ready, Repository: { } repo }
                    ? await runner.RunAsync(repo.Folder, ["config", "--get", key], background: true, ct).ConfigureAwait(false)
                    : await runner.RunOutsideRepositoryAsync(["config", "--get", key], GitRunOptions.Local, ct).ConfigureAwait(false);
                if (r.Succeeded && r.OutputText.Trim() is { Length: > 0 } name) return name;
            }
            catch (GitNotAllowedException) { return null; }
        }
        return null;
    }

    public async Task<string?> OpenAsync(string title, string leftTitle, string leftText, string rightTitle, string rightText,
        ExternalCompareSource? source, CancellationToken ct = default)
    {
        var s = _settings.Current;
        var id = s.GitCompareTool ?? "";
        CompareTempFiles? temp = null;
        try
        {
            if (id == ExternalCompare.GitDifftoolId) return await OpenDifftoolAsync(source, ct).ConfigureAwait(false);

            temp = new CompareTempFiles(TempRoot);
            var name = source?.FileName ?? "file.txt";
            var left = await WriteSideAsync(temp, name, source?.LeftRevision, source?.LeftRepoPath, source?.RightWorkingFile, leftText, "old", ct).ConfigureAwait(false);
            string right;
            if (source?.RightWorkingFile is { } working && File.Exists(working)) right = working;
            else right = await WriteSideAsync(temp, name, source?.RightRevision, source?.RightRepoPath, null, rightText, "new", ct).ConfigureAwait(false);
            var files = new CompareFiles(left, right, leftTitle, rightTitle);

            ProcessSpec spec;
            if (id == ExternalCompare.CustomId)
            {
                if (ExternalCompare.CheckCustom(s.GitCompareCommand) is not null) return Tr.Get("Git_Compare_CustomInvalid");
                spec = ExternalCompare.BuildCustom(s.GitCompareCommand, files, temp.Folder);
                var program = ExternalCompare.ResolveProgram(spec.FileName, PathDirectories(), ProjectFolder, File.Exists, OperatingSystem.IsWindows());
                if (program is null) return string.Format(Tr.Get("Git_Compare_ProgramMissingFmt"), spec.FileName);
                spec = spec with { FileName = program };
            }
            else
            {
                var found = Detect();
                var tool = id.Length == 0 ? found.FirstOrDefault() : found.FirstOrDefault(t => t.Tool.Id == id);
                if (tool is null) return Tr.Get(id.Length == 0 ? "Git_Compare_NoneFound" : "Git_Compare_ChosenMissing");
                spec = ExternalCompare.Build(tool, files, temp.Folder);
            }
            var error = Start(spec, title, temp);
            if (error is null) temp = null;   // the program has the files now: they go when it ends
            return error;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or GitNotAllowedException or GitCommandException or ArgumentException)
        {
            return ex.Message;
        }
        finally
        {
            temp?.Dispose();   // nothing was started: no program needs them
        }
    }

    /// <summary>One side as a temporary file: the bytes git has for it, else the text shown (UTF-8).</summary>
    private async Task<string> WriteSideAsync(CompareTempFiles temp, string name, string? revision, string? repoPath, string? workingFile,
        string text, string label, CancellationToken ct)
    {
        byte[]? bytes = null;
        if (revision is not null && await _git.GetRunnerAsync().ConfigureAwait(false) is { } runner
            && _git.Current is { State: GitRepoState.Ready, Repository: { } repo } snap)
        {
            var path = repoPath ?? (workingFile is null ? null : HeadPath(snap, workingFile));
            if (path is not null)
            {
                var r = await new GitLog(runner, repo).ShowAsync(revision, path, ct).ConfigureAwait(false);
                if (r.Succeeded) bytes = r.Output;
            }
        }
        bytes ??= new UTF8Encoding(false).GetBytes(text);
        var shortRev = revision is null ? label : revision.Length > 10 ? revision[..10] : revision;
        return temp.Write(name, shortRev, bytes);
    }

    /// <summary>The working file's path in the last commit (its old path when it was renamed).</summary>
    private static string? HeadPath(GitSnapshot snap, string fullPath)
    {
        var rel = snap.Index.Relative(Path.GetFullPath(fullPath));
        if (string.IsNullOrEmpty(rel)) return null;
        foreach (var e in snap.Status.Entries)
            if (e.OriginalPath is { } old && e.Path == rel) return old;
        return rel;
    }

    private async Task<string?> OpenDifftoolAsync(ExternalCompareSource? source, CancellationToken ct)
    {
        if (source?.LeftRevision is null) return Tr.Get("Git_Compare_DifftoolNeedsGit");
        if (await _git.GetRunnerAsync().ConfigureAwait(false) is not { } runner
            || _git.Current is not { State: GitRepoState.Ready, Repository: { } repo } snap) return Tr.Get("Git_NotReady");
        var path = source.RightRepoPath ?? source.LeftRepoPath ?? (source.RightWorkingFile is { } w ? snap.Index.Relative(Path.GetFullPath(w)) : null);
        if (string.IsNullOrEmpty(path)) return Tr.Get("Git_Compare_DifftoolNeedsGit");
        var args = ExternalCompare.DifftoolArgs(source.LeftRevision, source.RightWorkingFile is null ? source.RightRevision : null, path);
        // A compare program stays open as long as the user likes: no time limit, and not in the
        // repository's queue (other git commands go on meanwhile).
        var spec = runner.BuildSpec(repo.Folder, args, background: true, timeout: TimeSpan.FromDays(1));
        using var logged = GitCommandLog.BeginOperation(GitOperationNames.ExternalCompare);
        _ = Task.Run(async () =>
        {
            var r = await ProcessRunner.RunAsync(spec, null, CancellationToken.None).ConfigureAwait(false);
            if (!r.Succeeded) _log?.Warning("git difftool: exit " + r.ExitCode + (r.StartError is { } e ? " " + e : ""));
        }, CancellationToken.None);
        return null;
    }

    private string? Start(ProcessSpec spec, string title, CompareTempFiles temp)
    {
        var psi = new ProcessStartInfo(spec.FileName)
        {
            UseShellExecute = false,
            CreateNoWindow = false,
            WorkingDirectory = spec.WorkingDirectory ?? temp.Folder,
        };
        foreach (var a in spec.Args) psi.ArgumentList.Add(a);
        StartedCompare? started;
        try
        {
            started = _start(psi);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return ex.Message;
        }
        if (started is null) return string.Format(Tr.Get("Git_Compare_ProgramMissingFmt"), spec.FileName);
        _log?.Info($"Compare: {Path.GetFileName(spec.FileName)} for {title}");
        var at = DateTime.UtcNow;
        // A later start leaves the folder alone while this program runs, should ThIDE close first.
        if (started is { ProcessId: { } pid, StartTimeUtc: { } since })
        {
            try { temp.SetOwner(pid, since); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the age rule still holds */ }
        }
        lock (_gate) _open.Add((temp, at));
        _ = started.Exited.ContinueWith(_ => Ended(temp, at), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return null;
    }

    /// <summary>The compare program ended: its files go, unless it ended so soon that it most likely
    /// handed them to a copy of itself that is still open.</summary>
    private void Ended(CompareTempFiles temp, DateTime started)
    {
        lock (_gate) _open.RemoveAll(o => ReferenceEquals(o.Files, temp));
        if (DateTime.UtcNow - started < HandOffTime)
        {
            _log?.Info("Compare: the program ended at once; its files are kept until a later start removes them.");
            return;
        }
        temp.Dispose();
    }

    /// <summary>The folders of comparisons whose program has not ended yet.</summary>
    internal IReadOnlyList<string> OpenFolders()
    {
        lock (_gate) return _open.Select(o => o.Files.Folder).ToList();
    }

    /// <summary>ThIDE closes: the files of compare programs still open stay (a later start removes them
    /// once those programs have ended).</summary>
    public void Dispose() { }
}
