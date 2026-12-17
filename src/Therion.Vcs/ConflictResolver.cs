// Resolving a merge that stopped on conflicts, one file at a time, then finishing or aborting it.
//
//   Keep mine     git checkout --ours, then git add      (my version as it was in my last commit)
//   Take theirs   git checkout --theirs, then git add    (the version that came in)
//   Mark resolved git add, after the user edited the file (refused while conflict markers remain,
//                 unless the user says so)
//   Finish        git commit --no-edit (the merge commit, or the revert commit, with git's own message)
//   Abort         git merge --abort or git revert --abort (SyncEngine.AbortMergeAsync)
//   Combine both additions   a survey file where both sides only added input lines, shot rows or
//                 equates: both sides' lines written in place of each conflict block (SurveyMerge),
//                 then git add. Refused (the conflict stays) when that is not provably safe, or when the
//                 caller's check of the combined file says no.
//
// Conflicts also come from bringing back work put aside (stash apply): no operation is in progress
// then, so there is nothing to finish; marking each file resolved is all it takes.
//
// When one side deleted the file, that side has no version to check out: choosing it removes the
// file (git rm) and the other side keeps it. A binary file (a scan) can only be taken whole from
// one side. Sync committed local work before merging, so whatever is chosen here, the user's own
// version stays in history.
//
// Git goes through IGitConflictOperations, the file system through two delegates, so each branch
// is tested without git.

using Therion.Core;

namespace Therion.Vcs;

public enum ConflictSide { Mine, Theirs }

/// <summary>What each side did to a file in conflict (git's unmerged XY codes).</summary>
public enum ConflictKind
{
    /// <summary>UU: both changed it.</summary>
    BothModified,
    /// <summary>AA: both added a file of that name.</summary>
    BothAdded,
    /// <summary>UD: I changed it, they deleted it.</summary>
    DeletedByThem,
    /// <summary>DU: I deleted it, they changed it.</summary>
    DeletedByUs,
    /// <summary>DD: both deleted it (a rename on both sides).</summary>
    BothDeleted,
    /// <summary>AU: only I have it (their side renamed it away).</summary>
    AddedByUs,
    /// <summary>UA: only they have it.</summary>
    AddedByThem,
}

/// <summary>One file in conflict, as the conflicts view shows it.</summary>
/// <param name="IsBinary">Taken whole from one side only: no markers to edit.</param>
/// <param name="MarkerBlocks">Complete conflict blocks still in the file on disk.</param>
/// <param name="HasMarkers">Any marker line still in the file on disk (blocks or stray markers).</param>
/// <param name="OnDisk">The file is in the working tree.</param>
public sealed record ConflictFile(GitChange Change, ConflictKind Kind, bool IsBinary, int MarkerBlocks, bool HasMarkers, bool OnDisk)
{
    public GitFileEntry Entry => Change.Entry;
    public string FullPath => Change.FullPath;
    public string Path => Change.Entry.Path;

    /// <summary>My side has a version of the file (else keeping mine means deleting it).</summary>
    public bool MineExists => ConflictResolver.HasVersion(Kind, ConflictSide.Mine);
    /// <summary>Their side has a version of the file (else taking theirs means deleting it).</summary>
    public bool TheirsExists => ConflictResolver.HasVersion(Kind, ConflictSide.Theirs);
    /// <summary>One side deleted the file: the choice is keep it or accept the deletion.</summary>
    public bool IsDeletion => !MineExists || !TheirsExists;
    /// <summary>Open and edit, and Mark resolved: a text file that is on disk.</summary>
    public bool CanEdit => !IsBinary && OnDisk;
}

public enum ConflictOutcome
{
    Done,
    /// <summary>Mark resolved: the file still has conflict markers (<see cref="ConflictResult.MarkerBlocks"/>).</summary>
    MarkersRemain,
    /// <summary>Finish: files are still in conflict (<see cref="ConflictResult.Files"/>).</summary>
    ConflictsRemain,
    /// <summary>No merge is in progress.</summary>
    NotMerging,
    /// <summary>Git failed; <see cref="ConflictResult.Message"/> holds its words.</summary>
    Failed,
    /// <summary>Combine both additions: not provably safe (<see cref="ConflictResult.Refusal"/>); the conflict stays.</summary>
    NotCombined,
}

public sealed record ConflictResult(ConflictOutcome Outcome)
{
    public string Message { get; init; } = "";
    /// <summary>Repository paths still in conflict.</summary>
    public IReadOnlyList<string> Files { get; init; } = [];
    /// <summary>Full paths of files git wrote or removed (to reload).</summary>
    public IReadOnlyList<string> ChangedPaths { get; init; } = [];
    public int MarkerBlocks { get; init; }
    /// <summary>Finish: the resolution kept everything as it was, so there was nothing to commit (a revert).</summary>
    public bool NothingToCommit { get; init; }
    /// <summary>Combine both additions: why not.</summary>
    public CombineRefusal Refusal { get; init; }
    /// <summary>Combine both additions: the 1-based line of the conflict block refused (0 when none).</summary>
    public int Line { get; init; }

    public static ConflictResult From(GitOpResult r, IReadOnlyList<string>? changed = null) =>
        r.Succeeded ? new ConflictResult(ConflictOutcome.Done) { ChangedPaths = changed ?? [] }
                    : new ConflictResult(ConflictOutcome.Failed) { Message = r.Message };
}

/// <summary>The three versions of a file in conflict, as bytes; null where that side has none.</summary>
public sealed record ConflictVersions(byte[]? Ancestor, byte[]? Mine, byte[]? Theirs);

/// <summary>The last word on a combined file before it is written: its full path, its bytes and the three versions.</summary>
public delegate bool CombinedFileCheck(string fullPath, byte[] combined, ConflictVersions versions);

/// <summary>What one automatic pass of Combine both additions did.</summary>
/// <param name="Resolved">Repository paths combined and marked resolved.</param>
/// <param name="Refused">Survey files in conflict left as they are, and why.</param>
public sealed record CombinePass(IReadOnlyList<string> Resolved, IReadOnlyList<(string Path, CombineRefusal Why, int Line)> Refused)
{
    public static CombinePass Nothing { get; } = new([], []);
}

/// <summary>The git commands a conflict resolution runs.</summary>
public interface IGitConflictOperations
{
    Task<RepoStatus> StatusAsync(CancellationToken ct);
    /// <summary><c>checkout --ours</c> or <c>--theirs</c> of <paramref name="path"/>, then <c>add</c>.</summary>
    Task<GitOpResult> CheckoutSideAsync(string path, ConflictSide side, CancellationToken ct);
    /// <summary><c>rm</c>: the file leaves the working tree and the index (a deletion is accepted).</summary>
    Task<GitOpResult> RemoveAsync(string path, CancellationToken ct);
    /// <summary><c>add -A</c>: the files as they are on disk (a missing one is staged as deleted).</summary>
    Task<GitOpResult> StageAsync(IReadOnlyList<string> paths, CancellationToken ct);
    /// <summary><c>commit --no-edit</c>: the merge commit with git's prepared message.</summary>
    Task<GitOpResult> CommitMergeAsync(CancellationToken ct);
    /// <summary>Whether the index differs from the last commit (<c>diff --cached --quiet</c>).</summary>
    Task<bool> HasStagedChangesAsync(CancellationToken ct);
    /// <summary><c>revert --quit</c>: forget a revert whose resolution changed nothing (the files stay as they are).</summary>
    Task<GitOpResult> QuitRevertAsync(CancellationToken ct);
    /// <summary>The bytes of index stage <paramref name="stage"/> (1 ancestor, 2 mine, 3 theirs) of
    /// <paramref name="path"/> as checkout would write them (line endings as in the working tree), or
    /// null when that stage has no such file.</summary>
    Task<byte[]?> ShowStageAsync(string path, int stage, CancellationToken ct);
    /// <summary>The conflict marker size git uses for each of <paramref name="paths"/> (repository paths):
    /// their <c>conflict-marker-size</c> attribute, else the default.</summary>
    Task<IReadOnlyDictionary<string, int>> ConflictMarkerSizesAsync(IReadOnlyCollection<string> paths, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<string, int>>(paths.Distinct(StringComparer.Ordinal)
            .ToDictionary(p => p, _ => ConflictMarkerScanner.MarkerSize, StringComparer.Ordinal));
}

public sealed class ConflictResolver
{
    /// <summary>Git's own test for a binary file: a NUL byte in the first 8000 bytes.</summary>
    public const int BinarySniffBytes = 8000;

    private readonly IGitConflictOperations _git;
    private readonly SyncScope _scope;
    private readonly Func<string, byte[]?> _readFile;
    private readonly Action<string, byte[]> _writeFile;

    /// <param name="readFile">Reads a file by full path; null when it is not there (default: from disk).</param>
    /// <param name="writeFile">Writes a file by full path (default: to disk).</param>
    public ConflictResolver(IGitConflictOperations git, SyncScope scope, Func<string, byte[]?>? readFile = null, Action<string, byte[]>? writeFile = null)
    {
        _git = git;
        _scope = scope;
        _readFile = readFile ?? ReadOrNull;
        _writeFile = writeFile ?? File.WriteAllBytes;
    }

    private static byte[]? ReadOrNull(string fullPath)
    {
        try { return File.Exists(fullPath) ? File.ReadAllBytes(fullPath) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    // ---- what each conflict is -------------------------------------------------------------

    /// <summary>The kind of conflict an unmerged status entry's XY code means.</summary>
    public static ConflictKind KindOf(GitFileEntry e) => (e.IndexCode, e.WorktreeCode) switch
    {
        ('D', 'D') => ConflictKind.BothDeleted,
        ('A', 'U') => ConflictKind.AddedByUs,
        ('U', 'D') => ConflictKind.DeletedByThem,
        ('U', 'A') => ConflictKind.AddedByThem,
        ('D', 'U') => ConflictKind.DeletedByUs,
        ('A', 'A') => ConflictKind.BothAdded,
        _ => ConflictKind.BothModified,
    };

    /// <summary>Whether <paramref name="side"/> has a version of a file in a <paramref name="kind"/> conflict.</summary>
    public static bool HasVersion(ConflictKind kind, ConflictSide side) => side == ConflictSide.Mine
        ? kind is not (ConflictKind.DeletedByUs or ConflictKind.BothDeleted or ConflictKind.AddedByThem)
        : kind is not (ConflictKind.DeletedByThem or ConflictKind.BothDeleted or ConflictKind.AddedByUs);

    /// <summary>A NUL byte in the first <see cref="BinarySniffBytes"/> bytes, as git decides.</summary>
    public static bool LooksBinary(ReadOnlySpan<byte> bytes) =>
        bytes[..Math.Min(bytes.Length, BinarySniffBytes)].IndexOf((byte)0) >= 0;

    /// <summary>A file in conflict, described from its status entry and the file on disk.</summary>
    /// <param name="markerSize">The file's conflict marker size (its <c>conflict-marker-size</c> attribute).</param>
    public static ConflictFile Describe(GitChange change, Func<string, byte[]?> readFile, int markerSize = ConflictMarkerScanner.MarkerSize)
    {
        var bytes = readFile(change.FullPath);
        var binary = bytes is not null && LooksBinary(bytes);
        var scan = bytes is null || binary ? ConflictScan.None : ConflictMarkerScanner.Scan(bytes, markerSize);
        return new ConflictFile(change, KindOf(change.Entry), binary, scan.Blocks.Count, scan.HasMarkers, bytes is not null);
    }

    /// <summary>The files in conflict now, sorted by path.</summary>
    public async Task<IReadOnlyList<ConflictFile>> ListAsync(CancellationToken ct = default)
    {
        var status = await _git.StatusAsync(ct).ConfigureAwait(false);
        var conflicts = GitChangeGroups.Split(status, _scope.TopLevel, _scope.ProjectFolder).Conflicts;
        var sizes = conflicts.Count == 0 ? null
            : await _git.ConflictMarkerSizesAsync(conflicts.Select(c => c.Entry.Path).ToList(), ct).ConfigureAwait(false);
        return conflicts.Select(c => Describe(c, _readFile, SizeOf(sizes, c.Entry.Path))).ToList();
    }

    private static int SizeOf(IReadOnlyDictionary<string, int>? sizes, string path) =>
        sizes is not null && sizes.TryGetValue(path, out var n) ? n : ConflictMarkerScanner.MarkerSize;

    private async Task<int> MarkerSizeAsync(string path, CancellationToken ct) =>
        SizeOf(await _git.ConflictMarkerSizesAsync([path], ct).ConfigureAwait(false), path);

    // ---- the actions ---------------------------------------------------------------------

    /// <summary>
    /// Keep mine or take theirs for the whole file. A side that deleted the file removes it; a side
    /// that has it puts its version in the working tree. Either way the file is marked resolved.
    /// </summary>
    public async Task<ConflictResult> TakeSideAsync(GitFileEntry file, ConflictSide side, CancellationToken ct = default)
    {
        var r = HasVersion(KindOf(file), side)
            ? await _git.CheckoutSideAsync(file.Path, side, ct).ConfigureAwait(false)
            : await _git.RemoveAsync(file.Path, ct).ConfigureAwait(false);
        return ConflictResult.From(r, [Full(file.Path)]);
    }

    /// <summary>
    /// Marks the file resolved as it is on disk (a file the user deleted counts as deleted). Refused
    /// while conflict markers remain in it, unless <paramref name="evenWithMarkers"/>.
    /// </summary>
    public async Task<ConflictResult> MarkResolvedAsync(GitFileEntry file, bool evenWithMarkers = false, CancellationToken ct = default)
    {
        if (!evenWithMarkers && _readFile(Full(file.Path)) is { } bytes && !LooksBinary(bytes))
        {
            var size = await MarkerSizeAsync(file.Path, ct).ConfigureAwait(false);
            var scan = ConflictMarkerScanner.Scan(bytes, size);
            if (scan.HasMarkers)
                return new ConflictResult(ConflictOutcome.MarkersRemain) { MarkerBlocks = Math.Max(1, scan.Blocks.Count), Files = [file.Path] };
        }
        return ConflictResult.From(await _git.StageAsync([file.Path], ct).ConfigureAwait(false));
    }

    /// <summary>Whether Combine both additions applies to a file: a survey or configuration file both sides changed, with conflict blocks in it.</summary>
    public static bool CanCombine(ConflictFile file) =>
        file.Kind == ConflictKind.BothModified && file.CanEdit && file.MarkerBlocks > 0 && SurveyMerge.CanCombine(file.Path);

    /// <summary>
    /// Combine both additions: when both sides only added input lines, shot rows or equates, every
    /// conflict block of the file is replaced by both sides' lines (mine first, nothing twice) and the
    /// file is marked resolved. Otherwise, or when <paramref name="check"/> says no, nothing is written
    /// and the outcome says why (<see cref="ConflictOutcome.NotCombined"/>).
    /// </summary>
    public async Task<ConflictResult> CombineAdditionsAsync(GitFileEntry file, CombinedFileCheck? check = null, CancellationToken ct = default)
    {
        var full = Full(file.Path);
        if (_readFile(full) is not { } working || LooksBinary(working))
            return new ConflictResult(ConflictOutcome.NotCombined) { Refusal = CombineRefusal.NoConflict, Files = [file.Path] };
        var versions = await ReadVersionsAsync(file.Path, ct).ConfigureAwait(false);
        if (versions.Mine is null || versions.Theirs is null)
            return new ConflictResult(ConflictOutcome.NotCombined) { Refusal = CombineRefusal.NoAncestor, Files = [file.Path] };
        var (result, bytes) = SurveyMerge.CombineFile(working, versions.Ancestor, versions.Mine, versions.Theirs,
            await MarkerSizeAsync(file.Path, ct).ConfigureAwait(false));
        if (bytes is null)
            return new ConflictResult(ConflictOutcome.NotCombined) { Refusal = result.Refusal, Line = result.Line, Files = [file.Path] };
        if (check is not null && !check(full, bytes, versions))
            return new ConflictResult(ConflictOutcome.NotCombined) { Refusal = CombineRefusal.NewDiagnostics, Files = [file.Path] };
        try { _writeFile(full, bytes); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ConflictResult(ConflictOutcome.Failed) { Message = ex.Message };
        }
        return ConflictResult.From(await _git.StageAsync([file.Path], ct).ConfigureAwait(false), [full]);
    }

    /// <summary>
    /// Combine both additions on every survey file in conflict where that is provably safe (the
    /// automatic pass after a merge stopped); the others stay as they are.
    /// </summary>
    public async Task<CombinePass> CombineAllAsync(CombinedFileCheck? check = null, CancellationToken ct = default)
    {
        var resolved = new List<string>();
        var refused = new List<(string, CombineRefusal, int)>();
        foreach (var file in await ListAsync(ct).ConfigureAwait(false))
        {
            if (!CanCombine(file)) continue;
            ct.ThrowIfCancellationRequested();
            var r = await CombineAdditionsAsync(file.Entry, check, ct).ConfigureAwait(false);
            if (r.Outcome == ConflictOutcome.Done) resolved.Add(file.Path);
            else refused.Add((file.Path, r.Refusal, r.Line));
        }
        return new CombinePass(resolved, refused);
    }

    /// <summary>Commits the merge (or the revert) once no file is in conflict.</summary>
    public async Task<ConflictResult> FinishAsync(CancellationToken ct = default)
    {
        var status = await _git.StatusAsync(ct).ConfigureAwait(false);
        if (!CanFinish(status.Operation)) return new ConflictResult(ConflictOutcome.NotMerging);
        if (status.HasConflicts)
            return new ConflictResult(ConflictOutcome.ConflictsRemain)
            {
                Files = status.Entries.Where(e => e.State == GitFileState.Conflicted).Select(e => e.Path).OrderBy(p => p, StringComparer.Ordinal).ToList(),
            };
        // A revert resolved by keeping every file as it is changes nothing: git would refuse an empty
        // commit, so the revert is simply ended. (A merge commit is never empty: it has two parents.)
        if (status.Operation == GitOperation.Revert && !await _git.HasStagedChangesAsync(ct).ConfigureAwait(false))
        {
            var quit = await _git.QuitRevertAsync(ct).ConfigureAwait(false);
            return ConflictResult.From(quit) with { NothingToCommit = quit.Succeeded };
        }
        return ConflictResult.From(await _git.CommitMergeAsync(ct).ConfigureAwait(false));
    }

    /// <summary>The common ancestor's, my and their version of <paramref name="path"/> (a repository path).</summary>
    public async Task<ConflictVersions> ReadVersionsAsync(string path, CancellationToken ct = default) =>
        new(await _git.ShowStageAsync(path, 1, ct).ConfigureAwait(false),
            await _git.ShowStageAsync(path, 2, ct).ConfigureAwait(false),
            await _git.ShowStageAsync(path, 3, ct).ConfigureAwait(false));

    /// <summary>An operation ThIDE finishes with a commit (and aborts): a merge or a revert.</summary>
    public static bool CanFinish(GitOperation op) => op is GitOperation.Merge or GitOperation.Revert;

    private string Full(string repoPath) => GitChangeGroups.FullPath(_scope.TopLevel, repoPath);
}
