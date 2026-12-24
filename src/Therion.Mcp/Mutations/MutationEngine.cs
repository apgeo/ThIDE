// The one path by which an MCP tool is allowed to change a file (02 §B.4, §B.6; D-005).
//
// Everything a mutating tool needs to be safe lives here, so no individual tool has to remember it:
// dry-run by default, the workspace jail (with the project's config folder kept out of it), an
// optional sha256 precondition, a per-edit text-slice check that refuses a stale plan outright
// rather than applying part of it, an atomic encoding-preserving write with rollback, and a re-lint
// of the changed files so the result carries its own evidence.

using Therion.Core;
using Therion.Mcp.Tools;
using Therion.Semantics;
using Therion.Workspace.Editing;

namespace Therion.Mcp.Mutations;

public sealed class MutationEngine(IWorkspaceHost host)
{
    /// <summary>Preview lines returned per file before the rest are elided.</summary>
    private const int MaxPreviewLinesPerFile = 20;

    /// <summary>
    /// One plan at a time from reading its files to writing them: two tool calls arriving in parallel
    /// would otherwise both read the same text and the second write would erase the first.
    /// </summary>
    private readonly SemaphoreSlim _commitLock = new(1, 1);

    /// <summary>
    /// Validates <paramref name="plan"/>, and — unless <paramref name="dryRun"/> — writes it and
    /// re-lints what it touched.
    /// </summary>
    /// <param name="expectedSha256">
    /// Workspace-relative path → digest the caller believes the file has. Any file named here whose
    /// digest has changed fails the whole plan. Omit to skip the precondition.
    /// </param>
    public async Task<ToolResult<MutationResult>> ApplyAsync(
        MutationPlan plan,
        bool dryRun,
        IReadOnlyDictionary<string, string>? expectedSha256 = null,
        CancellationToken ct = default)
    {
        var (snapshot, error) = await host.TryGetSnapshotAsync(ct);
        if (error is not null) return ToolResult<MutationResult>.Failure(error);

        var root = snapshot!.Root;

        if (plan.IsEmpty)
            return ToolResult<MutationResult>.Success(new MutationResult(dryRun, [], [], 0, 0));

        if (DuplicatePath(plan) is { } duplicate)
            return ToolResult<MutationResult>.Failure(ToolErrorCodes.InvalidArgument,
                $"The plan changes '{WorkspacePaths.ToRelative(root, duplicate)}' twice. "
                + "Each file may appear once, or the second change would silently win.");

        // Both sides canonical: a host may report its root as the user opened it (through a symlink), and
        // a plan's paths may come from the jail (resolved) or from the model (as the loader walked them).
        var canonicalRoot = WorkspacePaths.Canonicalize(root);
        foreach (var change in plan.Changes)
            foreach (var path in PathsOf(change))
                if (!WorkspacePaths.IsInside(canonicalRoot, WorkspacePaths.Canonicalize(path)))
                    return ToolResult<MutationResult>.Failure(ToolErrorCodes.PathOutsideWorkspace,
                        $"'{WorkspacePaths.ToRelative(root, path)}' is outside the workspace.");
                else if (WorkspacePaths.IsProjectConfig(root, path))
                    return ToolResult<MutationResult>.Failure(ToolErrorCodes.ProtectedPath,
                        $"'{WorkspacePaths.ToRelative(root, path)}' is in the project's config folder "
                        + $"({Workspace.ProjectLocalConfig.DirectoryName}/), which holds the hooks and tasks that run commands. "
                        + "Agent tools do not change it; ask the user to edit it.");

        if (dryRun)
        {
            var (preview, previewFailure) = PrepareAll(plan, root, expectedSha256);
            return previewFailure is not null
                ? ToolResult<MutationResult>.Failure(previewFailure)
                : ToolResult<MutationResult>.Success(
                    new MutationResult(true, preview!.Select(p => p.Describe(root)).ToList(), [], 0, 0));
        }

        // The whole-project analysis takes a while on a large cave. Run it before the files are read, so
        // it does not widen the window between reading a file and writing it back.
        var before = CountSeverities(DiagnosticsFor(snapshot, plan.Changes.Select(c => c.AbsolutePath)));

        await _commitLock.WaitAsync(ct);
        List<PreparedChange> prepared;
        try
        {
            (var ready, var failure) = PrepareAll(plan, root, expectedSha256);
            if (failure is not null) return ToolResult<MutationResult>.Failure(failure);
            prepared = ready!;

            // In-app dirty-file policy (Q-01, resolved at T-03.6 → D-039: refuse, don't route through buffers):
            // an EditFile splices offsets — taken from the caller's snapshot — into the file's *disk* bytes.
            // When that file is open in the IDE with unsaved edits, the disk bytes are not what the offsets were
            // computed against, so a write could land on the wrong span *and* silently fork the user's buffer.
            // Refuse rather than corrupt or fork. DirtyFiles is empty for the headless host.
            if (FirstDirtyEdit(prepared, snapshot.DirtyFiles) is { } dirtyPath)
                return ToolResult<MutationResult>.Failure(ToolErrorCodes.FileDirty,
                    $"'{WorkspacePaths.ToRelative(root, dirtyPath)}' is open in the IDE with unsaved changes, so it "
                    + "cannot be edited safely right now. Ask the user to save (or close) it, then retry.");

            using var cause = FileChanges.Because(FileChangeCause.Assistant);
            if (Commit(prepared, root) is { } writeFailure)
                return ToolResult<MutationResult>.Failure(writeFailure);
        }
        finally
        {
            _commitLock.Release();
        }

        // The digest a caller passes back on its next call must describe the file as it is now, not as
        // it was before this write.
        var files = prepared.Select(p => p.DescribeAfterWrite(root)).ToList();

        // The workspace on disk has moved; the model must be rebuilt before anything is asked of it.
        WorkspaceSnapshot reloaded;
        try
        {
            reloaded = await host.ReloadAsync(prepared.Select(p => p.Change.AbsolutePath).ToList(), ct);
        }
        catch (Exception ex) when (ex is Workspace.WorkspaceLoadException or WorkspaceNotLoadedException
                                      or IOException or UnauthorizedAccessException)
        {
            // The write already happened. Reporting a failure here would tell the caller its edit was
            // rejected, which is worse than telling it the edit landed but could not be re-checked.
            // WorkspaceNotLoadedException covers the in-app host if the user closes the project mid-write.
            return ToolResult<MutationResult>.Success(new MutationResult(
                DryRun: false, Files: files, Diagnostics: [], NewErrors: 0, NewWarnings: 0,
                LintSkipped: true,
                Note: $"The files were written, but the project could not be reloaded to check them: {ex.Message}. "
                    + "Call load_workspace before relying on any further answer."));
        }

        var after = DiagnosticsFor(reloaded, prepared.Select(p => p.Change.AbsolutePath));
        var afterCounts = CountSeverities(after);

        return ToolResult<MutationResult>.Success(new MutationResult(
            DryRun: false,
            Files: files,
            Diagnostics: after.Select(d => DiagnosticDto.From(d, reloaded.Root)).ToList(),
            NewErrors: afterCounts.Errors - before.Errors,
            NewWarnings: afterCounts.Warnings - before.Warnings));
    }

    /// <summary>Validates every file of the plan, in order; the first failure stops it.</summary>
    private static (List<PreparedChange>? Prepared, ToolError? Failure) PrepareAll(
        MutationPlan plan, string root, IReadOnlyDictionary<string, string>? expectedSha256)
    {
        // Validate every file before touching any of them: a plan that would fail halfway must fail
        // before it starts, or the caller is left with a workspace in a state nobody planned.
        var prepared = new List<PreparedChange>(plan.Changes.Count);
        foreach (var change in plan.Changes)
        {
            var (preparedChange, failure) = Prepare(change, root, expectedSha256);
            if (failure is not null) return (null, failure);
            prepared.Add(preparedChange!);
        }
        return (prepared, null);
    }

    /// <summary>
    /// Writes every change, rolling the committed ones back if a later one fails. Per-file writes are
    /// atomic on their own; without this the second of three writes failing would leave the first
    /// permanently applied and the caller none the wiser.
    /// </summary>
    private static ToolError? Commit(List<PreparedChange> prepared, string root)
    {
        var committed = new List<PreparedChange>(prepared.Count);
        foreach (var change in prepared)
        {
            try
            {
                change.Write();
                committed.Add(change);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UnrepresentableCharacterException)
            {
                try { change.RemoveMadeFolders(); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { /* empty folders; the failure matters more */ }
                var unrolled = RollBack(committed, root);
                var code = ex switch
                {
                    UnrepresentableCharacterException => ToolErrorCodes.UnrepresentableCharacter,
                    ChangedOnDiskException => ToolErrorCodes.FileChanged,
                    _ => ToolErrorCodes.WriteFailed,
                };

                var message = $"'{WorkspacePaths.ToRelative(root, change.Change.AbsolutePath)}': {ex.Message}";
                return new ToolError(code, unrolled is null
                    ? $"{message} Nothing was written; the files already changed were restored."
                    : $"{message} WARNING: rolling back left '{unrolled}' in an unknown state.");
            }
        }
        return null;
    }

    /// <summary>Undoes committed writes, newest first. Returns the path it failed to restore, or null.</summary>
    private static string? RollBack(List<PreparedChange> committed, string root)
    {
        for (int i = committed.Count - 1; i >= 0; i--)
        {
            try { committed[i].Undo(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return WorkspacePaths.ToRelative(root, committed[i].Change.AbsolutePath);
            }
        }
        return null;
    }

    /// <summary>
    /// The absolute path of the first <see cref="EditFile"/> or <see cref="WriteFile"/> whose target is open
    /// with unsaved edits, or null. An offset edit would land on the wrong span; a whole-file write would
    /// replace the disk copy under the user's buffer, forking the two. Creates and copies only make new
    /// files, which cannot be open. <paramref name="dirtyFiles"/> is empty on the headless host, so this is
    /// a no-op there.
    /// </summary>
    private static string? FirstDirtyEdit(List<PreparedChange> prepared, IReadOnlyCollection<string> dirtyFiles)
    {
        if (dirtyFiles.Count == 0) return null;
        var dirty = new HashSet<string>(dirtyFiles.Select(WorkspacePaths.Canonicalize), PathComparer);
        foreach (var p in prepared)
            if (p.Change is EditFile or WriteFile && dirty.Contains(WorkspacePaths.Canonicalize(p.Change.AbsolutePath)))
                return p.Change.AbsolutePath;
        return null;
    }

    /// <summary>The first path a plan changes twice, or null. Two edits to one file would fight over its offsets.</summary>
    private static string? DuplicatePath(MutationPlan plan)
    {
        var seen = new HashSet<string>(PathComparer);
        foreach (var change in plan.Changes)
            if (!seen.Add(change.AbsolutePath)) return change.AbsolutePath;
        return null;
    }

    /// <summary>Every path a change touches — a copy reads one file and writes another, and both must be jailed.</summary>
    private static IEnumerable<string> PathsOf(FileChange change) => change switch
    {
        CopyFile copy => [copy.AbsolutePath, copy.SourceAbsolutePath],
        _ => [change.AbsolutePath],
    };

    private static (PreparedChange? Prepared, ToolError? Failure) Prepare(
        FileChange change, string root, IReadOnlyDictionary<string, string>? expectedSha256)
    {
        var relative = WorkspacePaths.ToRelative(root, change.AbsolutePath);

        switch (change)
        {
            case CreateFile create:
                if (File.Exists(create.AbsolutePath) || Directory.Exists(create.AbsolutePath))
                    return (null, new ToolError(ToolErrorCodes.FileExists,
                        $"'{relative}' already exists. Nothing was written; delete or rename it first."));
                return (PreparedChange.ForCreate(create), null);

            case WriteFile:
                if (Directory.Exists(change.AbsolutePath))
                    return (null, new ToolError(ToolErrorCodes.FileExists,
                        $"'{relative}' is a directory."));
                return (PreparedChange.ForWrite((WriteFile)change), null);

            case CreateDirectory directory:
                if (File.Exists(directory.AbsolutePath))
                    return (null, new ToolError(ToolErrorCodes.FileExists,
                        $"'{relative}' is a file, so it cannot also be a directory."));
                return (PreparedChange.ForDirectory(directory), null);

            case CopyFile copy:
                if (!File.Exists(copy.SourceAbsolutePath))
                    return (null, new ToolError(ToolErrorCodes.FileNotFound,
                        $"No such file to copy: {WorkspacePaths.ToRelative(root, copy.SourceAbsolutePath)}"));
                if (File.Exists(copy.AbsolutePath) || Directory.Exists(copy.AbsolutePath))
                    return (null, new ToolError(ToolErrorCodes.FileExists,
                        $"'{relative}' already exists. Nothing was written; delete or rename it first."));
                return (PreparedChange.ForCopy(copy), null);

            case EditFile edit:
                if (!File.Exists(edit.AbsolutePath))
                    return (null, new ToolError(ToolErrorCodes.FileNotFound, $"No such file: {relative}"));

                SourceFile source;
                try { source = SourceFileIo.Read(edit.AbsolutePath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { return (null, new ToolError(ToolErrorCodes.ReadFailed, ex.Message)); }

                if (expectedSha256 is not null
                    && expectedSha256.TryGetValue(relative, out var expected)
                    && !string.Equals(expected, source.Sha256, StringComparison.OrdinalIgnoreCase))
                    return (null, new ToolError(ToolErrorCodes.FileChanged,
                        $"'{relative}' changed since the plan was made. Re-plan against the current file."));

                if (Splice(source.Text, edit.Edits) is not { } rewritten)
                    return (null, new ToolError(ToolErrorCodes.StalePlan,
                        $"'{relative}' no longer holds the text this plan expected. Nothing was written; "
                        + "call load_workspace to pick up the current file, then re-plan."));

                return (PreparedChange.ForEdit(edit, source, rewritten), null);

            default:
                return (null, new ToolError(ToolErrorCodes.InvalidArgument, $"Unsupported change for '{relative}'."));
        }
    }

    /// <summary>
    /// Applies the edits to <paramref name="text"/>, or null when any of them overlaps, runs past the
    /// end, or no longer slices to the text it was planned against. All-or-nothing: a partially
    /// applied rename is worse than none.
    /// </summary>
    public static string? Splice(string text, IReadOnlyList<TextEdit> edits) => TextSplicer.Splice(text, edits);

    /// <summary>Diagnostics belonging to the touched files only — the caller changed nothing else.</summary>
    private static List<Diagnostic> DiagnosticsFor(WorkspaceSnapshot snapshot, IEnumerable<string> paths)
    {
        var touched = new HashSet<string>(paths.Select(WorkspacePaths.Canonicalize), PathComparer);

        bool Touched(Diagnostic d) =>
            !string.IsNullOrEmpty(d.Span.FilePath) && touched.Contains(WorkspacePaths.Canonicalize(d.Span.FilePath));

        var diagnostics = new List<Diagnostic>();
        foreach (var model in snapshot.Model.PerFile.Values)
            foreach (var d in model.Diagnostics)
                if (Touched(d)) diagnostics.Add(d);

        try
        {
            foreach (var d in ProjectDiagnostics.Analyze(snapshot.Model, null, File.Exists))
                if (Touched(d)) diagnostics.Add(d);
        }
        catch { /* best-effort, as `lint` is */ }

        return diagnostics;
    }

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static (int Errors, int Warnings) CountSeverities(List<Diagnostic> diagnostics) =>
        (diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error),
         diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning));

    /// <summary>
    /// A change that has passed every check, carrying the text it verified so nothing is re-read
    /// between the check and the write, and the bytes needed to undo it.
    /// </summary>
    private sealed record PreparedChange(FileChange Change, SourceFile? Source, string NewText)
    {
        private byte[]? _originalBytes;
        private string? _newDigest;

        /// <summary>The folders this change brought into being, innermost first; only these are removed on rollback.</summary>
        private readonly List<string> _madeFolders = [];

        /// <summary>Whether the target already existed when the plan was prepared, for an honest action label.</summary>
        private bool _replaced;

        public static PreparedChange ForCreate(CreateFile create) => new(create, null, create.Content);
        public static PreparedChange ForWrite(WriteFile write) =>
            new(write, null, write.Content) { _replaced = File.Exists(write.AbsolutePath) };
        public static PreparedChange ForDirectory(CreateDirectory directory) => new(directory, null, "");
        public static PreparedChange ForCopy(CopyFile copy) => new(copy, null, "");

        public static PreparedChange ForEdit(EditFile edit, SourceFile source, string newText) =>
            new(edit, source, newText);

        public void Write()
        {
            switch (Change)
            {
                case CreateDirectory:
                    MakeFolder(Change.AbsolutePath);
                    return;

                case CopyFile copy:
                    MakeFolder(Path.GetDirectoryName(copy.AbsolutePath));
                    using (FileChanges.Track(copy.AbsolutePath))
                        File.Copy(copy.SourceAbsolutePath, copy.AbsolutePath, overwrite: false);
                    break;

                case CreateFile:
                    MakeFolder(Path.GetDirectoryName(Change.AbsolutePath));
                    SourceFileIo.Create(Change.AbsolutePath, NewText);
                    break;

                case WriteFile:
                    if (_replaced)
                    {
                        _originalBytes = File.ReadAllBytes(Change.AbsolutePath);
                        SourceFileIo.WriteOver(Change.AbsolutePath, System.Text.Encoding.UTF8.GetBytes(NewText));
                    }
                    else
                    {
                        MakeFolder(Path.GetDirectoryName(Change.AbsolutePath));
                        SourceFileIo.Create(Change.AbsolutePath, NewText);
                    }
                    break;

                default:
                    // NewText was spliced into the text read at Prepare. If anyone wrote the file since
                    // (the user's Ctrl+S, another writer), writing it now would erase their change.
                    var current = File.ReadAllBytes(Change.AbsolutePath);
                    if (!string.Equals(SourceFileIo.Digest(current), Source!.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new ChangedOnDiskException(
                            "it changed on disk after it was read, so this edit would have erased that change; "
                            + "call load_workspace to pick up the current file, then re-plan.");
                    _originalBytes = current;
                    SourceFileIo.Write(Source, NewText);
                    break;
            }

            _newDigest = SourceFileIo.DigestOf(Change.AbsolutePath);
        }

        /// <summary>Restores what <see cref="Write"/> replaced: the original bytes, or nothing at all.</summary>
        public void Undo()
        {
            if (Change is not CreateDirectory)
            {
                if (_originalBytes is { } original) SourceFileIo.WriteOver(Change.AbsolutePath, original);
                else
                    using (FileChanges.Track(Change.AbsolutePath)) File.Delete(Change.AbsolutePath);
            }
            RemoveMadeFolders();
        }

        /// <summary>
        /// Removes the folders this change made, innermost first, as long as they are empty: after a
        /// rollback, or after the change itself failed part-way (it is then not in the committed list).
        /// </summary>
        public void RemoveMadeFolders()
        {
            foreach (var folder in _madeFolders)
                if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                    Directory.Delete(folder, recursive: false);
        }

        // Creates the folder and any missing parents, remembering which of them were not there before.
        private void MakeFolder(string? folder)
        {
            for (var dir = folder; !string.IsNullOrEmpty(dir) && !Directory.Exists(dir); dir = Path.GetDirectoryName(dir))
                _madeFolders.Add(dir);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        }

        public FileChangeDto Describe(string root) => Describe(root, Source?.Sha256);

        /// <summary>The digest of the file as it now stands, so a caller can chain a second edit onto it.</summary>
        public FileChangeDto DescribeAfterWrite(string root) => Describe(root, _newDigest);

        private FileChangeDto Describe(string root, string? sha256)
        {
            var relative = WorkspacePaths.ToRelative(root, Change.AbsolutePath);

            switch (Change)
            {
                case CreateDirectory:
                    return new FileChangeDto(relative, "createDirectory", 0, null, [], false);

                case CopyFile copy:
                    return new FileChangeDto(relative, "copy", 1, sha256, [], false);

                case CreateFile:
                    return new FileChangeDto(relative, "create", 1, sha256, [], false);

                case WriteFile:
                    return new FileChangeDto(relative, _replaced ? "replace" : "create", 1, sha256, [], false);

                default:
                    var edits = ((EditFile)Change).Edits;
                    var preview = Preview.Build(Source!.Text, edits, MaxPreviewLinesPerFile);
                    return new FileChangeDto(relative, "edit", edits.Count, sha256, preview.Lines, preview.Truncated);
            }
        }
    }

    /// <summary>A file was written by someone else between being read and being written back.</summary>
    private sealed class ChangedOnDiskException(string message) : IOException(message);
}
