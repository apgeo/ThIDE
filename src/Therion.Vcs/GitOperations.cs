// The git commands Sync and the Source Control panel run, one method each, for one repository.
// IGitOperations is the seam SyncEngine is tested through; GitOperations runs the real git.
//
// Rules kept here: every path goes to git as a literal pathspec from the top of the repository
// (":(top,literal)…"), so a name with * or [ means only itself and the folder ThIDE opened does
// not matter; output is read only where it is machine-readable (-z name lists, push --porcelain);
// nothing destructive runs (no reset --hard, clean or forced push). The one command that overwrites
// files, Discard, is offered only for tracked files and asks first (in the app).

using System.Text;

namespace Therion.Vcs;

/// <summary>A user name and email for commits.</summary>
public sealed record GitIdentity(string? Name, string? Email)
{
    public bool IsComplete => !string.IsNullOrWhiteSpace(Name) && !string.IsNullOrWhiteSpace(Email);
}

/// <summary>How a git command ended, in the words the user sees.</summary>
public sealed record GitOpResult(bool Succeeded, string Message = "", bool SignInCancelled = false, bool Cancelled = false, bool SignInNeeded = false)
{
    public static GitOpResult Ok { get; } = new(true);

    public static GitOpResult From(GitResult r) => new(r.Succeeded, r.Succeeded ? "" : r.Message, r.SignInCancelled, r.Cancelled, r.SignInNeeded);
}

/// <summary>The branch's upstream: which remote, which branch there, and the remote's address.</summary>
public sealed record GitUpstream(string Remote, string MergeRef, string? Url);

public enum PushKind
{
    /// <summary>The remote took the commits.</summary>
    Pushed,
    /// <summary>The remote has commits this branch does not: fetch and merge first.</summary>
    Rejected,
    /// <summary>Anything else (no network, no permission, a hook on the server said no).</summary>
    Failed,
}

public sealed record PushResult(PushKind Kind, GitOpResult Run);

public interface IGitOperations
{
    /// <summary>The status, with the index refreshed (never coalesced with an older request).</summary>
    Task<RepoStatus> StatusAsync(CancellationToken ct);
    Task<GitIdentity> ReadIdentityAsync(CancellationToken ct);
    /// <summary>Writes the identity to the user's global git configuration, or to this repository's.</summary>
    Task<GitOpResult> WriteIdentityAsync(GitIdentity identity, bool onlyThisRepository, CancellationToken ct);
    /// <summary>Commits exactly <paramref name="files"/> (new, changed, deleted or renamed), nothing else.</summary>
    Task<GitOpResult> CommitAsync(IReadOnlyList<GitFileEntry> files, string message, CancellationToken ct);
    Task<GitOpResult> FetchAsync(IProgress<GitProgress>? progress, bool interactive, CancellationToken ct);
    /// <summary>The files the upstream changed since this branch and it parted (what a merge would touch).</summary>
    Task<IReadOnlyList<string>> UpstreamChangedPathsAsync(CancellationToken ct);
    /// <summary>The commit HEAD points at, or null before the first commit.</summary>
    Task<string?> HeadAsync(CancellationToken ct);
    /// <summary><c>merge --no-edit @{upstream}</c>.</summary>
    Task<GitOpResult> MergeUpstreamAsync(CancellationToken ct);
    /// <summary>The files <paramref name="revision"/> changed since this branch and it parted (what merging it would touch).</summary>
    Task<IReadOnlyList<string>> IncomingChangedPathsAsync(string revision, CancellationToken ct);
    /// <summary><c>merge --no-edit</c> of <paramref name="revision"/> (a full ref name or a commit).</summary>
    Task<GitOpResult> MergeAsync(string revision, CancellationToken ct);
    Task<GitOpResult> AbortMergeAsync(CancellationToken ct);
    /// <summary><c>commit --no-edit</c>: the merge commit, once no file is in conflict.</summary>
    Task<GitOpResult> CommitMergeAsync(CancellationToken ct) => Task.FromResult(new GitOpResult(false, "commit of a merge is not available"));
    /// <summary><c>revert --abort</c>: a revert that stopped on conflicts is undone.</summary>
    Task<GitOpResult> AbortRevertAsync(CancellationToken ct);
    /// <summary>Repository paths that differ between <paramref name="from"/> and <paramref name="to"/>
    /// (null: the working tree).</summary>
    Task<IReadOnlyList<string>> ChangedPathsAsync(string from, string? to, CancellationToken ct);
    /// <summary>The text diff of <paramref name="paths"/> between two commits.</summary>
    Task<string> DiffAsync(string from, string to, IReadOnlyList<string> paths, CancellationToken ct);
    Task<GitUpstream?> UpstreamAsync(CancellationToken ct);
    Task<IReadOnlyList<string>> RemotesAsync(CancellationToken ct);
    Task<string?> RemoteUrlAsync(string remote, CancellationToken ct);
    /// <summary>Pushes HEAD to the upstream branch.</summary>
    Task<PushResult> PushAsync(GitUpstream upstream, IProgress<GitProgress>? progress, CancellationToken ct);
    /// <summary>Pushes <paramref name="branch"/> to <paramref name="remote"/> under the same name and makes it the upstream.</summary>
    Task<PushResult> PublishAsync(string remote, string branch, IProgress<GitProgress>? progress, CancellationToken ct);
    /// <summary>Puts tracked files back as they are in the last commit (working tree and index).</summary>
    Task<GitOpResult> DiscardAsync(IReadOnlyList<string> paths, CancellationToken ct);
    Task<GitOpResult> AddRemoteAsync(string name, string url, CancellationToken ct);
}

public sealed class GitOperations : IGitOperations, IGitConflictOperations
{
    /// <summary>A limit for local commands that may run the repository's hooks (commit, merge).</summary>
    public static readonly TimeSpan HookTimeout = TimeSpan.FromMinutes(5);

    private readonly GitRunner _runner;
    private readonly GitRepository _repo;

    public GitOperations(GitRunner runner, GitRepository repo)
    {
        _runner = runner;
        _repo = repo;
    }

    /// <summary>A path as git should take it: literally, from the top of the repository.</summary>
    public static string Pathspec(string repoPath) => ":(top,literal)" + repoPath.TrimEnd('/');

    private Task<GitResult> Run(IReadOnlyList<string> args, CancellationToken ct, GitRunOptions? options = null) =>
        _runner.RunAsync(_repo.Folder, args, options ?? GitRunOptions.Local, ct);

    public async Task<RepoStatus> StatusAsync(CancellationToken ct)
    {
        var result = await Run(GitRunner.StatusArgs(includeIgnored: false), ct).ConfigureAwait(false);
        if (!result.Succeeded) throw new GitCommandException(result);
        return GitStatusParser.Parse(result.Output) with { Operation = _repo.DetectOperation() };
    }

    public async Task<GitIdentity> ReadIdentityAsync(CancellationToken ct)
    {
        async Task<string?> Get(string key)
        {
            var r = await Run(["config", "--get", key], ct).ConfigureAwait(false);
            return r.Succeeded ? r.OutputText.Trim() : null;
        }
        return new GitIdentity(await Get("user.name").ConfigureAwait(false), await Get("user.email").ConfigureAwait(false));
    }

    public async Task<GitOpResult> WriteIdentityAsync(GitIdentity identity, bool onlyThisRepository, CancellationToken ct)
    {
        if (!onlyThisRepository) return await GitGlobalConfig.WriteIdentityAsync(_runner, identity, ct).ConfigureAwait(false);
        foreach (var (key, value) in new[] { ("user.name", identity.Name), ("user.email", identity.Email) })
        {
            var r = await Run(["config", key, (value ?? "").Trim()], ct).ConfigureAwait(false);
            if (!r.Succeeded) return GitOpResult.From(r);
        }
        return GitOpResult.Ok;
    }

    public async Task<GitOpResult> CommitAsync(IReadOnlyList<GitFileEntry> files, string message, CancellationToken ct)
    {
        if (files.Count == 0) return GitOpResult.Ok;
        // Stage the files' current state (new, changed or deleted), then commit only those paths: other
        // changes someone staged in a terminal stay staged and out of this commit.
        var toAdd = files.Select(f => f.Path).ToList();
        var toCommit = files.SelectMany(f => f.OriginalPath is { } old ? new[] { f.Path, old } : [f.Path]).Distinct().ToList();
        using var addList = PathspecFile.Create(toAdd);
        var add = await Run(["add", "-A", "--pathspec-from-file=" + addList.Path, "--pathspec-file-nul"], ct).ConfigureAwait(false);
        if (!add.Succeeded) return GitOpResult.From(add);
        using var commitList = PathspecFile.Create(toCommit);
        var commit = await Run(["commit", "-m", message, "--pathspec-from-file=" + commitList.Path, "--pathspec-file-nul"], ct,
            new GitRunOptions { Timeout = HookTimeout }).ConfigureAwait(false);
        return GitOpResult.From(commit);
    }

    public async Task<GitOpResult> FetchAsync(IProgress<GitProgress>? progress, bool interactive, CancellationToken ct) =>
        GitOpResult.From(await Run(["fetch", "--progress"], ct,
            new GitRunOptions { Network = true, Interactive = interactive, Progress = progress }).ConfigureAwait(false));

    public Task<IReadOnlyList<string>> UpstreamChangedPathsAsync(CancellationToken ct) => IncomingChangedPathsAsync("@{upstream}", ct);

    public async Task<IReadOnlyList<string>> IncomingChangedPathsAsync(string revision, CancellationToken ct)
    {
        var r = await Run(["diff", "--name-only", "-z", "--no-renames", "--no-ext-diff", "--no-textconv", "HEAD..." + revision, "--"], ct).ConfigureAwait(false);
        if (!r.Succeeded) throw new GitCommandException(r);
        return SplitZ(r.Output);
    }

    public async Task<string?> HeadAsync(CancellationToken ct)
    {
        var r = await Run(["rev-parse", "--verify", "-q", "HEAD"], ct).ConfigureAwait(false);
        return r.Succeeded ? r.OutputText.Trim() : null;
    }

    public Task<GitOpResult> MergeUpstreamAsync(CancellationToken ct) => MergeAsync("@{upstream}", ct);

    public async Task<GitOpResult> MergeAsync(string revision, CancellationToken ct)
    {
        if (revision.StartsWith('-')) throw new ArgumentException("Not a revision.", nameof(revision));
        return GitOpResult.From(await Run(["merge", "--no-edit", revision], ct, new GitRunOptions { Timeout = HookTimeout }).ConfigureAwait(false));
    }

    public async Task<GitOpResult> AbortMergeAsync(CancellationToken ct) =>
        GitOpResult.From(await Run(["merge", "--abort"], ct).ConfigureAwait(false));

    public async Task<GitOpResult> AbortRevertAsync(CancellationToken ct) =>
        GitOpResult.From(await Run(["revert", "--abort"], ct).ConfigureAwait(false));

    public async Task<IReadOnlyList<string>> ChangedPathsAsync(string from, string? to, CancellationToken ct)
    {
        var args = new List<string> { "diff", "--name-only", "-z", "--no-renames", "--no-ext-diff", "--no-textconv", from };
        if (to is not null) args.Add(to);
        var r = await Run(args, ct).ConfigureAwait(false);
        if (!r.Succeeded) throw new GitCommandException(r);
        return SplitZ(r.Output);
    }

    public async Task<string> DiffAsync(string from, string to, IReadOnlyList<string> paths, CancellationToken ct)
    {
        var args = new List<string> { "diff", "--no-ext-diff", "--no-textconv", "--no-color", from, to, "--" };
        args.AddRange(paths.Select(Pathspec));
        var r = await Run(args, ct).ConfigureAwait(false);
        return r.Succeeded ? r.OutputText : r.Message;
    }

    public async Task<GitUpstream?> UpstreamAsync(CancellationToken ct)
    {
        var branch = await Run(["symbolic-ref", "-q", "--short", "HEAD"], ct).ConfigureAwait(false);
        if (!branch.Succeeded) return null;
        var name = branch.OutputText.Trim();
        var remote = await Run(["config", "--get", "branch." + name + ".remote"], ct).ConfigureAwait(false);
        var merge = await Run(["config", "--get", "branch." + name + ".merge"], ct).ConfigureAwait(false);
        if (!remote.Succeeded || !merge.Succeeded) return null;
        var remoteName = remote.OutputText.Trim();
        return new GitUpstream(remoteName, merge.OutputText.Trim(), await RemoteUrlAsync(remoteName, ct).ConfigureAwait(false));
    }

    public async Task<IReadOnlyList<string>> RemotesAsync(CancellationToken ct)
    {
        var r = await Run(["remote"], ct).ConfigureAwait(false);
        return r.Succeeded
            ? r.OutputText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [];
    }

    public async Task<string?> RemoteUrlAsync(string remote, CancellationToken ct)
    {
        // "." as a remote is this repository itself (a branch tracking another local branch).
        if (remote == ".") return null;
        var r = await Run(["remote", "get-url", "--", remote], ct).ConfigureAwait(false);
        return r.Succeeded ? r.OutputText.Trim() : null;
    }

    public async Task<PushResult> PushAsync(GitUpstream upstream, IProgress<GitProgress>? progress, CancellationToken ct)
    {
        var r = await Run(["push", "--porcelain", "--progress", "--", upstream.Remote, "HEAD:" + upstream.MergeRef], ct,
            new GitRunOptions { Network = true, Progress = progress }).ConfigureAwait(false);
        return PushParser.Read(r);
    }

    public async Task<PushResult> PublishAsync(string remote, string branch, IProgress<GitProgress>? progress, CancellationToken ct)
    {
        var refName = "refs/heads/" + branch;
        var r = await Run(["push", "--porcelain", "--progress", "--set-upstream", "--", remote, refName + ":" + refName], ct,
            new GitRunOptions { Network = true, Progress = progress }).ConfigureAwait(false);
        return PushParser.Read(r);
    }

    public async Task<GitOpResult> DiscardAsync(IReadOnlyList<string> paths, CancellationToken ct)
    {
        if (paths.Count == 0) return GitOpResult.Ok;
        var args = new List<string> { "checkout", "HEAD", "--" };
        args.AddRange(paths.Select(Pathspec));
        return GitOpResult.From(await Run(args, ct).ConfigureAwait(false));
    }

    public async Task<GitOpResult> AddRemoteAsync(string name, string url, CancellationToken ct) =>
        GitOpResult.From(await Run(["remote", "add", "--", name, url], ct).ConfigureAwait(false));

    // ---- resolving conflicts ----------------------------------------------------------------

    public async Task<GitOpResult> CheckoutSideAsync(string path, ConflictSide side, CancellationToken ct)
    {
        using (var list = PathspecFile.Create([path]))
        {
            var checkout = await Run(["checkout", side == ConflictSide.Mine ? "--ours" : "--theirs",
                "--pathspec-from-file=" + list.Path, "--pathspec-file-nul"], ct).ConfigureAwait(false);
            if (!checkout.Succeeded) return GitOpResult.From(checkout);
        }
        return await StageAsync([path], ct).ConfigureAwait(false);
    }

    public async Task<GitOpResult> RemoveAsync(string path, CancellationToken ct) =>
        // `rm` reads pathspecs from a file only from git 2.26 on (ThIDE needs 2.25): one literal
        // pathspec on the command line instead.
        GitOpResult.From(await Run(["rm", "-q", "--ignore-unmatch", "--", Pathspec(path)], ct).ConfigureAwait(false));

    public async Task<GitOpResult> StageAsync(IReadOnlyList<string> paths, CancellationToken ct)
    {
        if (paths.Count == 0) return GitOpResult.Ok;
        using var list = PathspecFile.Create(paths);
        return GitOpResult.From(await Run(["add", "-A", "--pathspec-from-file=" + list.Path, "--pathspec-file-nul"], ct).ConfigureAwait(false));
    }

    public async Task<GitOpResult> CommitMergeAsync(CancellationToken ct) =>
        GitOpResult.From(await Run(["commit", "--no-edit"], ct, new GitRunOptions { Timeout = HookTimeout }).ConfigureAwait(false));

    public async Task<bool> HasStagedChangesAsync(CancellationToken ct)
    {
        // Exit 0: the index is the last commit; 1: it differs; anything else is an error.
        var r = await Run(["diff", "--cached", "--quiet", "--no-ext-diff", "--no-textconv"], ct).ConfigureAwait(false);
        if (r.ExitCode is 0 or 1 && !r.TimedOut && !r.Cancelled && r.StartError is null) return r.ExitCode == 1;
        throw new GitCommandException(r);
    }

    public async Task<GitOpResult> QuitRevertAsync(CancellationToken ct) =>
        GitOpResult.From(await Run(["revert", "--quit"], ct).ConfigureAwait(false));

    public Task<IReadOnlyDictionary<string, int>> ConflictMarkerSizesAsync(IReadOnlyCollection<string> paths, CancellationToken ct) =>
        GitAttributes.ConflictMarkerSizesAsync(_runner, _repo, paths, ct);

    public async Task<byte[]?> ShowStageAsync(string path, int stage, CancellationToken ct)
    {
        if (stage is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(stage));
        // ":<stage>:<path>" names a path from the top of the repository. Read as checkout writes it (the
        // file is compared and combined with the one in the working tree). The "--" after the raw form
        // makes git read it as a revision only: without it, a stage that is missing is taken for a
        // pathspec and git shows nothing, successfully.
        var name = ":" + stage.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + path.TrimEnd('/');
        var r = await GitCheckoutContent.ReadAsync((args, c) => Run(args, c), _repo.TopLevel, name, path,
            ["show", "--no-textconv", name, "--"], ct).ConfigureAwait(false);
        if (r.Refused) return null;
        if (!r.Succeeded) throw new GitCommandException(r);
        return r.Output;
    }

    internal static IReadOnlyList<string> SplitZ(byte[] output) =>
        Encoding.UTF8.GetString(output).Split('\0', StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>Reads <c>git push --porcelain</c>: one status line per ref, a <c>!</c> flag for a rejected one.</summary>
public static class PushParser
{
    public static PushResult Read(GitResult r)
    {
        // "!\tHEAD:refs/heads/main\t[rejected] (fetch first)" is the remote having commits we do not
        // ("[remote rejected]" is a server hook saying no, which another try will not change).
        var rejected = false;
        foreach (var line in r.OutputText.Split('\n'))
        {
            if (line.Length < 2 || line[0] != '!' || line[1] != '\t') continue;
            var summary = line.Split('\t') is { Length: >= 3 } parts ? parts[2] : "";
            if (summary.StartsWith("[rejected]", StringComparison.Ordinal)) rejected = true;
        }
        if (r.Succeeded) return new PushResult(PushKind.Pushed, GitOpResult.Ok);
        return new PushResult(rejected ? PushKind.Rejected : PushKind.Failed, GitOpResult.From(r));
    }
}

/// <summary>The user's global git configuration, written without entering any repository.</summary>
public static class GitGlobalConfig
{
    public static async Task<GitIdentity> ReadIdentityAsync(GitRunner runner, CancellationToken ct = default)
    {
        async Task<string?> Get(string key)
        {
            var r = await runner.RunOutsideRepositoryAsync(["config", "--global", "--get", key], GitRunOptions.Local, ct).ConfigureAwait(false);
            return r.Succeeded ? r.OutputText.Trim() : null;
        }
        return new GitIdentity(await Get("user.name").ConfigureAwait(false), await Get("user.email").ConfigureAwait(false));
    }

    public static async Task<GitOpResult> WriteIdentityAsync(GitRunner runner, GitIdentity identity, CancellationToken ct = default)
    {
        foreach (var (key, value) in new[] { ("user.name", identity.Name), ("user.email", identity.Email) })
        {
            var r = await runner.RunOutsideRepositoryAsync(["config", "--global", key, (value ?? "").Trim()], GitRunOptions.Local, ct).ConfigureAwait(false);
            if (!r.Succeeded) return GitOpResult.From(r);
        }
        return GitOpResult.Ok;
    }
}

/// <summary>A temporary file of NUL-separated pathspecs, for <c>--pathspec-from-file</c> (no command-line length limit).</summary>
internal sealed class PathspecFile : IDisposable
{
    public string Path { get; }

    private PathspecFile(string path) => Path = path;

    public static PathspecFile Create(IEnumerable<string> repoPaths)
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "thide-pathspec-" + Guid.NewGuid().ToString("N"));
        var bytes = new List<byte>();
        foreach (var p in repoPaths)
        {
            bytes.AddRange(Encoding.UTF8.GetBytes(GitOperations.Pathspec(p)));
            bytes.Add(0);
        }
        File.WriteAllBytes(path, bytes.ToArray());
        return new PathspecFile(path);
    }

    public void Dispose()
    {
        try { File.Delete(Path); } catch { /* temp file */ }
    }
}

/// <summary>Clone and init: the two commands that make a repository rather than work in one.</summary>
public static class GitRepositorySetup
{
    /// <summary>
    /// Clones <paramref name="source"/> (an address, or a folder such as a USB stick or a share) into
    /// <paramref name="destination"/>, which must not exist or be empty. Runs outside any repository;
    /// the caller allows git in <paramref name="destination"/> afterwards, since its .git/config came
    /// from ThIDE's own clone.
    /// </summary>
    public static async Task<GitResult> CloneAsync(GitRunner runner, string source, string destination,
        IProgress<GitProgress>? progress, CancellationToken ct = default)
    {
        if (GitUrl.Validate(source) is { } problem) throw new ArgumentException($"Not a usable source ({problem}).", nameof(source));
        var src = source.Trim();
        // A folder is passed by full path: the clone runs in a folder of its own.
        if (GitUrl.Classify(src) == GitUrlKind.Local && !src.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            src = Path.GetFullPath(src);
        var dest = Path.GetFullPath(destination);
        var result = await runner.RunOutsideRepositoryAsync(["clone", "--progress", "--", src, dest],
            new GitRunOptions { Network = true, Progress = progress }, ct).ConfigureAwait(false);
        // A clone whose checkout left files out (a path too long for Windows) is a failure, whether git
        // said so or not: every tracked file must be in the working tree. Git keeps the repository it
        // downloaded when only the checkout failed; that is what is looked at then.
        bool downloaded = result.Succeeded
            || (result.Refused && (Directory.Exists(Path.Combine(dest, ".git")) || File.Exists(Path.Combine(dest, ".git"))));
        if (downloaded && await MissingAfterCheckoutAsync(runner, dest, ct).ConfigureAwait(false) is { Count: > 0 } missing)
            return result with { CheckoutIncomplete = true, MissingFiles = missing };
        return result;
    }

    /// <summary>The files of the fresh clone in <paramref name="folder"/> that its checkout did not write:
    /// not on disk, and listed by git as deleted from the working tree (or from the index, when git gave
    /// up before writing it). Null when git could not say. Runs in the clone, whose configuration is
    /// ThIDE's own.</summary>
    internal static async Task<IReadOnlyList<string>?> MissingAfterCheckoutAsync(GitRunner runner, string folder, CancellationToken ct)
    {
        var r = await runner.RunOutsideRepositoryAsync(
            ["-C", folder, "status", "--porcelain=v2", "-z", "--untracked-files=no", "--ignore-submodules=all"],
            GitRunOptions.Local, ct).ConfigureAwait(false);
        if (!r.Succeeded) return null;
        return GitStatusParser.Parse(r.Output).Entries
            .Where(e => (e.WorktreeCode == 'D' || e.IndexCode == 'D') && !File.Exists(GitChangeGroups.FullPath(folder, e.Path)))
            .Select(e => e.Path).ToList();
    }

    /// <summary><c>git init</c> in <paramref name="folder"/> (git must already be allowed there).</summary>
    public static Task<GitResult> InitAsync(GitRunner runner, string folder, CancellationToken ct = default) =>
        runner.RunAsync(folder, ["init"], GitRunOptions.Local, ct);

    /// <summary>A name git accepts for a remote: letters, digits, '.', '_' and '-', not starting with '-'.</summary>
    public static bool IsValidRemoteName(string? name) =>
        !string.IsNullOrEmpty(name) && name[0] != '-' && name != "." && name != ".."
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');
}
