// Expedition sync without a network: the commits another laptop lacks, written to one file
// (`git bundle`) to carry on a stick or send, and read back there. No remote is needed.
//
// Export: the branch's commits since a basis go into the file — since the last file exchanged with
// the other side (sent or received, remembered per branch as refs under refs/thide/bundles/), since
// the upstream, since a commit or tag the user picks, or the whole history. A file with nothing in it
// is refused before git is asked to write one.
//
// Import: the file is read and checked before anything changes. Its header must say it is a bundle,
// every commit it builds on (its prerequisites) must already be in this repository, and
// `git bundle verify` must accept it. Then its branch is fetched into refs/thide/bundles/received/
// <branch> (never into a branch or a remote-tracking ref) and merged by SyncEngine like the upstream.

using System.Globalization;
using System.Text;

namespace Therion.Vcs;

/// <summary>What an exported file starts from: the commits it leaves out because the other side has them.</summary>
public enum BundleBasis
{
    /// <summary>Since the last file sent to or received from the other side (this branch).</summary>
    LastExchange,
    /// <summary>Since what the upstream branch has.</summary>
    Upstream,
    /// <summary>Since a commit or tag the user names.</summary>
    Revision,
    /// <summary>The whole history (the other side has nothing yet).</summary>
    Everything,
}

/// <summary>A commit a bundle builds on: the receiving repository must have it.</summary>
public sealed record BundlePrerequisite(string Oid, string Comment)
{
    public string ShortOid => Oid.Length > 7 ? Oid[..7] : Oid;
}

/// <summary>A branch or other ref a bundle carries.</summary>
public sealed record BundleRef(string Oid, string Name)
{
    /// <summary>The branch name for a <c>refs/heads/</c> ref, else the name as written.</summary>
    public string ShortName => Name.StartsWith("refs/heads/", StringComparison.Ordinal) ? Name["refs/heads/".Length..] : Name;

    /// <summary>A branch (or HEAD): something that can be merged.</summary>
    public bool IsBranch => Name.StartsWith("refs/heads/", StringComparison.Ordinal) || Name == "HEAD";
}

/// <summary>The text header of a bundle file: its version, what it builds on and what it carries.</summary>
public sealed record BundleHeader(int Version, IReadOnlyList<BundlePrerequisite> Prerequisites, IReadOnlyList<BundleRef> Refs)
{
    private const int MaxHeaderBytes = 4 * 1024 * 1024;

    /// <summary>Reads the header of a v2 or v3 bundle; null when the stream does not start with one.</summary>
    public static BundleHeader? Read(Stream stream)
    {
        // The header is text lines ending with an empty line; the pack follows.
        var bytes = new List<byte>();
        int previous = -1, b;
        while ((b = stream.ReadByte()) >= 0)
        {
            if (b == '\n' && previous == '\n') break;
            bytes.Add((byte)b);
            previous = b;
            if (bytes.Count > MaxHeaderBytes) return null;
        }
        if (b < 0) return null;   // no end of header: not a whole bundle
        var lines = Encoding.UTF8.GetString(bytes.ToArray()).Split('\n');
        int version = lines[0].TrimEnd('\r') switch
        {
            "# v2 git bundle" => 2,
            "# v3 git bundle" => 3,
            _ => 0,
        };
        if (version == 0) return null;
        var prerequisites = new List<BundlePrerequisite>();
        var refs = new List<BundleRef>();
        foreach (var raw in lines.Skip(1))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0) continue;
            if (line[0] == '@')
            {
                if (version < 3) return null;
                continue;   // a capability (object format, filter)
            }
            if (line[0] == '-')
            {
                var space = line.IndexOf(' ');
                var oid = space < 0 ? line[1..] : line[1..space];
                if (!IsOid(oid)) return null;
                prerequisites.Add(new BundlePrerequisite(oid, space < 0 ? "" : line[(space + 1)..]));
                continue;
            }
            var sep = line.IndexOf(' ');
            if (sep < 0 || !IsOid(line[..sep])) return null;
            refs.Add(new BundleRef(line[..sep], line[(sep + 1)..]));
        }
        return new BundleHeader(version, prerequisites, refs);
    }

    /// <summary>Reads the header of the file at <paramref name="path"/>; null when it is not a bundle.</summary>
    public static BundleHeader? ReadFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096);
        return Read(new BufferedStream(stream));
    }

    private static bool IsOid(string s) => s.Length is 40 or 64 && s.All(char.IsAsciiHexDigit);
}

public enum BundleExportOutcome
{
    /// <summary>The file was written.</summary>
    Written,
    /// <summary>The other side already has every commit of the branch since the basis.</summary>
    NothingNew,
    /// <summary>No file was exchanged yet for this branch.</summary>
    NoExchange,
    /// <summary>The branch has no upstream.</summary>
    NoUpstream,
    /// <summary>The commit or tag named is not a commit here.</summary>
    BadRevision,
    /// <summary>Git failed (see the message).</summary>
    Failed,
}

/// <param name="Commits">The number of commits written (when written).</param>
public sealed record BundleExportResult(BundleExportOutcome Outcome, int Commits = 0, string Message = "");

public enum BundleCheckOutcome
{
    /// <summary>The file can be brought in (see <see cref="BundleCheck.Head"/>).</summary>
    Ok,
    /// <summary>The file is not a git bundle (or not a whole one).</summary>
    NotABundle,
    /// <summary>The file builds on commits this repository does not have.</summary>
    MissingPrerequisites,
    /// <summary><c>git bundle verify</c> refused it (see the message).</summary>
    Invalid,
    /// <summary>It carries no branch.</summary>
    NoBranch,
    /// <summary>It carries several branches and none has this branch's name.</summary>
    WhichBranch,
    /// <summary>This branch already has everything in it.</summary>
    AlreadyHave,
}

/// <param name="Head">The branch to bring in (when <see cref="BundleCheckOutcome.Ok"/> or <see cref="BundleCheckOutcome.AlreadyHave"/>).</param>
/// <param name="Missing">The commits it builds on that this repository lacks.</param>
public sealed record BundleCheck(BundleCheckOutcome Outcome, BundleHeader? Header = null, BundleRef? Head = null,
    IReadOnlyList<BundlePrerequisite>? Missing = null, string Message = "");

/// <summary>What is known about earlier exchanges for a branch, and what export can start from.</summary>
/// <param name="LastSent">The commit the last file sent for this branch ended at.</param>
/// <param name="LastReceived">The commit the last file received for this branch ended at.</param>
public sealed record BundleExchangeInfo(string Branch, string? LastSent, string? LastReceived, bool HasUpstream)
{
    public bool HasExchange => LastSent is not null || LastReceived is not null;
}

public sealed class GitBundles
{
    /// <summary>Where received branches are fetched to (and kept, as the last received commit).</summary>
    public const string ReceivedPrefix = "refs/thide/bundles/received/";
    /// <summary>Where the last commit sent per branch is remembered.</summary>
    public const string SentPrefix = "refs/thide/bundles/sent/";

    /// <summary>A limit for writing or reading a bundle (a whole history on a slow stick).</summary>
    public static readonly TimeSpan FileTimeout = TimeSpan.FromMinutes(10);

    private readonly GitRunner _runner;
    private readonly GitRepository _repo;

    public GitBundles(GitRunner runner, GitRepository repo)
    {
        _runner = runner;
        _repo = repo;
    }

    private Task<GitResult> Run(IReadOnlyList<string> args, CancellationToken ct, GitRunOptions? options = null) =>
        _runner.RunAsync(_repo.Folder, args, options ?? GitRunOptions.Local, ct);

    public static string ReceivedRef(string branch) => ReceivedPrefix + branch;
    public static string SentRef(string branch) => SentPrefix + branch;

    /// <summary>
    /// A file name for a bundle: the project, the branch and the date, e.g.
    /// <c>cave-main-2026-12-15-1430.bundle</c>. Characters a file system may refuse become '-'.
    /// </summary>
    public static string SuggestedFileName(string project, string branch, DateTime when)
    {
        static string Clean(string s)
        {
            var sb = new StringBuilder();
            foreach (var c in s.Trim())
                sb.Append(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' ? c : char.IsLetterOrDigit(c) ? c : '-');
            var t = sb.ToString().Trim('-', '.');
            while (t.Contains("--", StringComparison.Ordinal)) t = t.Replace("--", "-", StringComparison.Ordinal);
            return t;
        }
        var p = Clean(project);
        var b = Clean(branch);
        return (p.Length == 0 ? "project" : p) + "-" + (b.Length == 0 ? "branch" : b) + "-"
               + when.ToString("yyyy-MM-dd-HHmm", CultureInfo.InvariantCulture) + ".bundle";
    }

    private async Task<string?> ResolveCommitAsync(string revision, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(revision) || revision.TrimStart().StartsWith('-')) return null;
        var r = await Run(["rev-parse", "--verify", "-q", "--end-of-options", revision.Trim() + "^{commit}"], ct).ConfigureAwait(false);
        return r.Succeeded ? r.OutputText.Trim() : null;
    }

    /// <summary>The last sent and received commits for <paramref name="branch"/>, and whether it has an upstream.</summary>
    public async Task<BundleExchangeInfo> ExchangeInfoAsync(string branch, CancellationToken ct = default)
    {
        var sent = await ResolveCommitAsync(SentRef(branch), ct).ConfigureAwait(false);
        var received = await ResolveCommitAsync(ReceivedRef(branch), ct).ConfigureAwait(false);
        var upstream = await ResolveCommitAsync(branch + "@{upstream}", ct).ConfigureAwait(false);
        return new BundleExchangeInfo(branch, sent, received, upstream is not null);
    }

    /// <summary>
    /// Writes the commits of <paramref name="branch"/> since <paramref name="basis"/> to
    /// <paramref name="file"/> and remembers its tip as the last one sent.
    /// </summary>
    /// <param name="revision">The commit or tag for <see cref="BundleBasis.Revision"/>.</param>
    public async Task<BundleExportResult> ExportAsync(string branch, BundleBasis basis, string? revision, string file, CancellationToken ct = default)
    {
        var tip = await ResolveCommitAsync("refs/heads/" + branch, ct).ConfigureAwait(false);
        if (tip is null) return new BundleExportResult(BundleExportOutcome.Failed, Message: "No commit on " + branch + ".");
        var exclude = new List<string>();
        switch (basis)
        {
            case BundleBasis.LastExchange:
                var info = await ExchangeInfoAsync(branch, ct).ConfigureAwait(false);
                if (!info.HasExchange) return new BundleExportResult(BundleExportOutcome.NoExchange);
                if (info.LastSent is { } s) exclude.Add(s);
                if (info.LastReceived is { } r) exclude.Add(r);
                break;
            case BundleBasis.Upstream:
                if (await ResolveCommitAsync(branch + "@{upstream}", ct).ConfigureAwait(false) is not { } up)
                    return new BundleExportResult(BundleExportOutcome.NoUpstream);
                exclude.Add(up);
                break;
            case BundleBasis.Revision:
                if (await ResolveCommitAsync(revision ?? "", ct).ConfigureAwait(false) is not { } since)
                    return new BundleExportResult(BundleExportOutcome.BadRevision);
                exclude.Add(since);
                break;
        }
        var negatives = exclude.Distinct(StringComparer.Ordinal).Select(o => "^" + o).ToList();

        // git refuses to write an empty bundle; count first, so the answer is a plain "nothing new".
        var countArgs = new List<string> { "rev-list", "--count", tip };
        countArgs.AddRange(negatives);
        var count = await Run(countArgs, ct).ConfigureAwait(false);
        if (!count.Succeeded) return new BundleExportResult(BundleExportOutcome.Failed, Message: count.Message);
        var commits = int.TryParse(count.OutputText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
        if (commits == 0) return new BundleExportResult(BundleExportOutcome.NothingNew);

        var full = Path.GetFullPath(file);
        var args = new List<string> { "bundle", "create", full, "refs/heads/" + branch };
        args.AddRange(negatives);
        var made = await Run(args, ct, new GitRunOptions { Timeout = FileTimeout, Interactive = false }).ConfigureAwait(false);
        if (!made.Succeeded) return new BundleExportResult(BundleExportOutcome.Failed, Message: made.Message);
        await Run(["update-ref", "-m", "thide: bundle sent", SentRef(branch), tip], ct).ConfigureAwait(false);
        return new BundleExportResult(BundleExportOutcome.Written, commits);
    }

    /// <summary>
    /// Reads and checks <paramref name="file"/> for bringing it into <paramref name="branch"/>: a bundle,
    /// with every commit it builds on here, accepted by <c>git bundle verify</c>, and with a branch to
    /// merge (the one named like <paramref name="branch"/>, else its only branch). Nothing changes.
    /// </summary>
    public async Task<BundleCheck> CheckAsync(string file, string branch, CancellationToken ct = default)
    {
        BundleHeader? header;
        try { header = BundleHeader.ReadFile(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new BundleCheck(BundleCheckOutcome.NotABundle, Message: ex.Message);
        }
        if (header is null) return new BundleCheck(BundleCheckOutcome.NotABundle);

        var missing = new List<BundlePrerequisite>();
        foreach (var p in header.Prerequisites)
        {
            var have = await Run(["cat-file", "-e", p.Oid + "^{commit}"], ct).ConfigureAwait(false);
            if (!have.Succeeded) missing.Add(p);
        }
        if (missing.Count > 0) return new BundleCheck(BundleCheckOutcome.MissingPrerequisites, header, Missing: missing);

        var verify = await Run(["bundle", "verify", Path.GetFullPath(file)], ct, new GitRunOptions { Timeout = FileTimeout, Interactive = false })
            .ConfigureAwait(false);
        if (!verify.Succeeded) return new BundleCheck(BundleCheckOutcome.Invalid, header, Message: verify.Message);

        var branches = header.Refs.Where(r => r.IsBranch).ToList();
        if (branches.Count == 0) return new BundleCheck(BundleCheckOutcome.NoBranch, header);
        var head = branches.FirstOrDefault(r => r.Name == "refs/heads/" + branch)
                   ?? (branches.Select(r => r.Oid).Distinct(StringComparer.Ordinal).Count() == 1 ? branches[0] : null);
        if (head is null) return new BundleCheck(BundleCheckOutcome.WhichBranch, header);

        // Its tip already in this branch: nothing to bring in.
        var ancestor = await Run(["merge-base", "--is-ancestor", head.Oid, "refs/heads/" + branch], ct).ConfigureAwait(false);
        return new BundleCheck(ancestor.Succeeded ? BundleCheckOutcome.AlreadyHave : BundleCheckOutcome.Ok, header, head);
    }

    /// <summary>
    /// Fetches <paramref name="head"/> from <paramref name="file"/> into
    /// <see cref="ReceivedRef"/>(<paramref name="branch"/>), which then names what to merge.
    /// </summary>
    public async Task<GitOpResult> FetchAsync(string file, BundleRef head, string branch, CancellationToken ct = default)
    {
        var r = await Run(["fetch", "--no-tags", "--", Path.GetFullPath(file), "+" + head.Name + ":" + ReceivedRef(branch)], ct,
            new GitRunOptions { Timeout = FileTimeout, Interactive = false }).ConfigureAwait(false);
        return GitOpResult.From(r);
    }
}
