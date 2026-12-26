// What the History view draws: the commits of the current branch or of every branch, as lanes and
// lines (CommitGraph), narrowed to a file or folder, an author and a text, read a page at a time.
//
// First git lists the whole history as commit ids and parents only (rev-list), which is quick even for
// long histories; the lanes come from that list. The commits' texts are read a page at a time. All
// reading starts from the commits the branches were at when they were read, so a fetch or a commit
// in between never shifts a page: the ids go to git on standard input.
//
// Author and text are matched here and not by git: that way a filter ignores case and diacritics the
// same on every system ("stefan" finds "Ștefan"), and what the user types never reaches git's command
// line. A path goes to git after "--", as a literal pathspec.
//
// Read-only, and every run is a background one (no optional locks).

using System.Globalization;
using System.Text;

namespace Therion.Vcs;

public enum GitRefKind { LocalBranch, RemoteBranch, Tag }

/// <summary>A branch or tag and the commit it is at (an annotated tag: the commit it names).</summary>
/// <param name="FullName"><c>refs/heads/main</c>.</param>
/// <param name="IsCurrent">The branch that is checked out.</param>
public sealed record GitRef(string FullName, GitRefKind Kind, string Oid, bool IsCurrent = false)
{
    /// <summary><c>main</c>, <c>origin/main</c>, <c>v1</c>.</summary>
    public string Name => FullName[(Kind switch
    {
        GitRefKind.LocalBranch => "refs/heads/",
        GitRefKind.RemoteBranch => "refs/remotes/",
        _ => "refs/tags/",
    }).Length..];
}

/// <summary>Where every branch and tag, and the current position, are at one moment.</summary>
/// <param name="Head">The commit that is checked out; null before the first commit.</param>
/// <param name="Upstream">The current branch's upstream by full name, or null.</param>
public sealed record GitRefSnapshot(string? Head, IReadOnlyList<GitRef> Refs, string? Upstream)
{
    public GitRef? CurrentBranch => Refs.FirstOrDefault(r => r.IsCurrent);
    public string? UpstreamOid => Upstream is null ? null : Refs.FirstOrDefault(r => r.FullName == Upstream)?.Oid;

    /// <summary>The same branches and tags at the same commits.</summary>
    public bool SameAs(GitRefSnapshot? other) =>
        other is not null && Head == other.Head && Upstream == other.Upstream && Refs.SequenceEqual(other.Refs);

    /// <summary>The commit the current branch's counterpart on the remote is at; null without one.</summary>
    internal string? RemoteUpstreamOid => Upstream?.StartsWith("refs/remotes/", StringComparison.Ordinal) == true ? UpstreamOid : null;

    /// <summary>The commits a history starts from. The current branch includes what waits for it on the remote.</summary>
    public IReadOnlyList<string> Tips(bool allBranches)
    {
        var tips = new List<string>();
        if (Head is not null) tips.Add(Head);
        if (Head is not null && RemoteUpstreamOid is { } waiting) tips.Add(waiting);
        if (allBranches) tips.AddRange(Refs.Select(r => r.Oid));
        return tips.Distinct(StringComparer.Ordinal).ToList();
    }
}

/// <summary>The order of a history. In both, no commit comes before one that builds on it.</summary>
public enum HistoryOrder
{
    /// <summary>The commits of one line of work stay together.</summary>
    ByBranch,
    /// <summary>Newest first, whatever branch a commit is on.</summary>
    ByDate,
}

/// <summary>What a history shows. The parts combine: a commit is shown when it meets all of them.</summary>
public sealed record HistoryQuery(HistoryScope Scope)
{
    public static HistoryQuery Everything { get; } = new(HistoryScope.Repository);

    /// <summary>Every branch and tag, not only the current branch and what waits for it on the remote.</summary>
    public bool AllBranches { get; init; }

    public HistoryOrder Order { get; init; }

    /// <summary>Part of the author's name or e-mail address; case and diacritics do not count.</summary>
    public string? Author { get; init; }

    /// <summary>Part of the commit message; case and diacritics do not count.</summary>
    public string? Text { get; init; }

    public bool HasText => !string.IsNullOrWhiteSpace(Author) || !string.IsNullOrWhiteSpace(Text);
    public bool IsFiltered => HasText || Scope.Path is not null;
}

/// <summary>Commits that stand out: not shared yet, not received into this branch yet, on other branches only.</summary>
/// <param name="NotPushed">On a local branch and on no remote branch (empty without remote branches).</param>
/// <param name="NotPulled">On the upstream branch and not on the current one.</param>
/// <param name="Elsewhere">Shown, but not part of the current branch.</param>
public sealed record HistoryMarks(IReadOnlySet<string> NotPushed, IReadOnlySet<string> NotPulled, IReadOnlySet<string> Elsewhere)
{
    public static HistoryMarks None { get; } = new(new HashSet<string>(), new HashSet<string>(), new HashSet<string>());
}

/// <summary>The list of a history: which commits, in which order, and how they are linked.</summary>
public sealed class HistoryIndex
{
    private readonly IReadOnlyList<GraphCommit> _commits;
    private readonly CommitGraphLayout _layout;
    private readonly List<GraphRow> _rows = [];
    private readonly IReadOnlyDictionary<string, HistoryEntry>? _file;

    internal HistoryIndex(HistoryQuery query, IReadOnlyList<GraphCommit> commits, int total, string? firstLane,
        IReadOnlyDictionary<string, HistoryEntry>? file)
    {
        Query = query;
        _commits = commits;
        Total = total;
        _layout = new CommitGraphLayout(firstLane);
        _file = file;
    }

    public HistoryQuery Query { get; }

    /// <summary>Commits shown.</summary>
    public int Count => _commits.Count;

    /// <summary>Commits there are without the filters.</summary>
    public int Total { get; }

    /// <summary>The place of the commit whose id starts with <paramref name="oid"/>, or -1.</summary>
    public int IndexOf(string oid)
    {
        for (int i = 0; i < _commits.Count; i++)
            if (_commits[i].Oid.StartsWith(oid, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    /// <summary>The graph's rows from <paramref name="start"/>, at most <paramref name="count"/>.</summary>
    public IReadOnlyList<GraphRow> Rows(int start, int count)
    {
        var end = Math.Min(_commits.Count, start + count);
        lock (_rows)
        {
            if (_rows.Count < end) _rows.AddRange(_layout.Append(_commits.Skip(_rows.Count).Take(end - _rows.Count)));
            return start >= end ? [] : _rows.GetRange(start, end - start);
        }
    }

    /// <summary>In a file's history: the entry that knows the file's path at this commit.</summary>
    internal HistoryEntry? FileEntry(string oid) => _file is not null && _file.TryGetValue(oid, out var e) ? e : null;
}

/// <summary>Reads histories of one repository. Keeps the last list of commits, so changing a filter is quick.</summary>
public sealed class HistoryGraph
{
    /// <summary>The limit for listing a whole history.</summary>
    private static readonly TimeSpan ListTimeout = TimeSpan.FromMinutes(2);

    private readonly GitRunner _runner;
    private readonly GitRepository _repo;
    private volatile Listing? _listing;

    private sealed record Listing(IReadOnlyList<string> Tips, HistoryOrder Order, IReadOnlyList<GraphCommit> Commits)
    {
        /// <summary>Author and message of every commit, read when a filter first needs them.</summary>
        public volatile IReadOnlyDictionary<string, (string Author, string Message)>? Texts;
    }

    public HistoryGraph(GitRunner runner, GitRepository repo)
    {
        _runner = runner;
        _repo = repo;
    }

    public GitRepository Repository => _repo;

    // ---- where the branches are --------------------------------------------------------------

    internal static readonly string[] RefsArgs =
    [
        "for-each-ref",
        "--format=%(refname)%00%(objecttype)%00%(objectname)%00%(*objecttype)%00%(*objectname)%00%(symref)%00%(HEAD)%00%(upstream)",
        "refs/heads/", "refs/remotes/", "refs/tags/",
    ];

    public async Task<GitRefSnapshot> RefsAsync(CancellationToken ct = default)
    {
        var refs = await RunAsync(RefsArgs, null, ct).ConfigureAwait(false);
        if (!refs.Succeeded) throw new GitCommandException(refs);
        var head = await RunAsync(["rev-parse", "-q", "--verify", "HEAD^{commit}"], null, ct).ConfigureAwait(false);
        return ParseRefs(refs.Output, head.Succeeded ? head.OutputText.Trim() : null);
    }

    internal static GitRefSnapshot ParseRefs(byte[] output, string? head)
    {
        var list = new List<GitRef>();
        string? upstream = null;
        foreach (var line in Encoding.UTF8.GetString(output).Split('\n'))
        {
            var f = line.Split('\0');
            if (f.Length < 8) continue;
            var name = f[0];
            // A tag can name anything; only what leads to a commit has a place in the history. A remote's
            // HEAD (origin/HEAD) only repeats another branch.
            var oid = f[1] == "commit" ? f[2] : f[3] == "commit" ? f[4] : null;
            if (oid is null) continue;
            GitRefKind kind;
            if (name.StartsWith("refs/heads/", StringComparison.Ordinal)) kind = GitRefKind.LocalBranch;
            else if (name.StartsWith("refs/tags/", StringComparison.Ordinal)) kind = GitRefKind.Tag;
            else if (name.StartsWith("refs/remotes/", StringComparison.Ordinal) && f[5].Length == 0) kind = GitRefKind.RemoteBranch;
            else continue;
            var current = kind == GitRefKind.LocalBranch && f[6] == "*";
            if (current && f[7].Length > 0) upstream = f[7];
            list.Add(new GitRef(name, kind, oid, current));
        }
        return new GitRefSnapshot(head, list, upstream);
    }

    // ---- the list ----------------------------------------------------------------------------

    /// <summary>Lists the commits <paramref name="query"/> shows, as of <paramref name="refs"/>.</summary>
    public async Task<HistoryIndex> IndexAsync(HistoryQuery query, GitRefSnapshot refs, CancellationToken ct = default)
    {
        var tips = refs.Tips(query.AllBranches);
        if (tips.Count == 0) return new HistoryIndex(query, [], 0, null, null);
        var listing = _listing;
        if (listing is null || listing.Order != query.Order || !listing.Tips.SequenceEqual(tips))
        {
            // Both orders never put a commit before one that builds on it.
            var order = query.Order == HistoryOrder.ByDate ? "--date-order" : "--topo-order";
            var r = await RunAsync(["rev-list", "--parents", order, "--stdin", "--"], Lines(tips), ct).ConfigureAwait(false);
            if (!r.Succeeded) throw new GitCommandException(r);
            _listing = listing = new Listing(tips, query.Order, ParseRevList(r.Output));
        }

        HashSet<string>? onPath = null;
        Dictionary<string, HistoryEntry>? file = null;
        if (query.Scope is { IsFile: true, Path: { } path })
        {
            file = await FileAsync(path, refs, query.AllBranches, ct).ConfigureAwait(false);
            onPath = [.. file.Keys];
        }
        else if (query.Scope.Path is { } folder)
        {
            // Without --parents git leaves out the merges that changed nothing by themselves.
            var r = await RunAsync(["rev-list", "--stdin", "--", GitOperations.Pathspec(folder)], Lines(tips), ct).ConfigureAwait(false);
            if (!r.Succeeded) throw new GitCommandException(r);
            onPath = [.. ParseRevList(r.Output).Select(c => c.Oid)];
        }
        HashSet<string>? byText = null;
        if (query.HasText)
        {
            var texts = listing.Texts ??= await TextsAsync(tips, ct).ConfigureAwait(false);
            byText = [];
            foreach (var (oid, t) in texts)
                if (Contains(t.Author, query.Author) && Contains(t.Message, query.Text)) byText.Add(oid);
        }
        ct.ThrowIfCancellationRequested();

        var first = tips.Count > 1 ? refs.Head : null;
        if (onPath is null && byText is null) return new HistoryIndex(query, listing.Commits, listing.Commits.Count, first, null);
        var (shown, anchor) = CommitGraphFold.Apply(listing.Commits,
            oid => (onPath is null || onPath.Contains(oid)) && (byText is null || byText.Contains(oid)), first);
        return new HistoryIndex(query, shown, listing.Commits.Count, anchor, file);
    }

    /// <summary>Reads <c>rev-list [--parents]</c>: one commit per line, its id and then its parents'.</summary>
    internal static IReadOnlyList<GraphCommit> ParseRevList(byte[] output)
    {
        var list = new List<GraphCommit>();
        foreach (var line in Encoding.ASCII.GetString(output).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var ids = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (ids.Length == 0) continue;
            var links = ids.Length == 1 ? [] : new GraphLink[ids.Length - 1];
            for (int i = 1; i < ids.Length; i++) links[i - 1] = new GraphLink(ids[i]);
            list.Add(new GraphCommit(ids[0], links));
        }
        return list;
    }

    /// <summary>Whether <paramref name="part"/> (null or blank: always) is in <paramref name="text"/>, whatever
    /// the case and the diacritics.</summary>
    internal static bool Contains(string text, string? part) =>
        string.IsNullOrWhiteSpace(part) || CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, part.Trim(),
            CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;

    private async Task<IReadOnlyDictionary<string, (string, string)>> TextsAsync(IReadOnlyList<string> tips, CancellationToken ct)
    {
        var r = await RunAsync(["log", "-z", "--no-show-signature", "--no-color", "--encoding=UTF-8",
            "--format=%H%x1f%an <%ae>%x1f%B", "--stdin", "--"], Lines(tips), ct).ConfigureAwait(false);
        if (!r.Succeeded) throw new GitCommandException(r);
        var texts = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        foreach (var record in Encoding.UTF8.GetString(r.Output).Split('\0'))
        {
            var f = record.TrimStart('\n').Split('\x1f', 3);
            if (f.Length == 3) texts[f[0]] = (f[1], f[2]);
        }
        return texts;
    }

    /// <summary>
    /// The commits that changed a file: on the current branch following it across renames, and elsewhere
    /// (its remote counterpart, the other branches) those that changed it under any of the names found.
    /// </summary>
    private async Task<Dictionary<string, HistoryEntry>> FileAsync(string path, GitRefSnapshot refs, bool allBranches, CancellationToken ct)
    {
        var found = new Dictionary<string, HistoryEntry>(StringComparer.Ordinal);
        string[] log = ["log", "-z", "--no-show-signature", "--no-color", "--encoding=UTF-8", GitLog.Format, "--name-status", "-M", "--stdin"];
        var names = new List<string> { path };
        if (refs.Head is { } head)
        {
            var r = await RunAsync([.. log, "--follow", "--", GitOperations.Pathspec(path)], Lines([head]), ct).ConfigureAwait(false);
            if (!r.Succeeded) throw new GitCommandException(r);
            foreach (var e in GitLogParser.TrackPath(GitLogParser.Parse(r.Output), path).Entries)
            {
                found[e.Oid] = e;
                foreach (var name in new[] { e.Path, e.OldPath })
                    if (name is not null && !names.Contains(name)) names.Add(name);
            }
        }
        var others = refs.Tips(allBranches).Where(t => t != refs.Head).ToList();
        if (others.Count == 0) return found;
        if (refs.Head is not null) others.Add("^" + refs.Head);
        var o = await RunAsync([.. log, "--no-merges", "--", .. names.Select(GitOperations.Pathspec)], Lines(others), ct).ConfigureAwait(false);
        if (!o.Succeeded) throw new GitCommandException(o);
        foreach (var e in GitLogParser.Parse(o.Output)) found.TryAdd(e.Oid, e.Path is null ? e with { Path = path } : e);
        return found;
    }

    // ---- pages -------------------------------------------------------------------------------

    /// <summary>The commits of <paramref name="index"/> from <paramref name="start"/>, at most
    /// <paramref name="count"/>, each with its row of the graph.</summary>
    public async Task<IReadOnlyList<(HistoryEntry Entry, GraphRow Row)>> PageAsync(HistoryIndex index, int start, int count, CancellationToken ct = default)
    {
        var rows = index.Rows(start, count);
        if (rows.Count == 0) return [];
        var r = await RunAsync(["log", "-z", "--no-show-signature", "--no-color", "--encoding=UTF-8", "--decorate=short", GitLog.Format,
            "--no-walk=unsorted", "--stdin", "--"], Lines(rows.Select(x => x.Oid)), ct).ConfigureAwait(false);
        if (!r.Succeeded) throw new GitCommandException(r);
        var entries = GitLogParser.Parse(r.Output).ToDictionary(e => e.Oid, StringComparer.Ordinal);
        var page = new List<(HistoryEntry, GraphRow)>(rows.Count);
        foreach (var row in rows)
        {
            if (!entries.TryGetValue(row.Oid, out var e)) continue;
            if (index.FileEntry(row.Oid) is { } file) e = e with { Path = file.Path, OldPath = file.OldPath, Status = file.Status };
            page.Add((e, row));
        }
        return page;
    }

    // ---- marks -------------------------------------------------------------------------------

    /// <summary>What is not pushed, not pulled, and not on the current branch.</summary>
    public async Task<HistoryMarks> MarksAsync(GitRefSnapshot refs, bool allBranches, CancellationToken ct = default)
    {
        var remotes = refs.Refs.Where(r => r.Kind == GitRefKind.RemoteBranch).Select(r => r.Oid).Distinct(StringComparer.Ordinal).ToList();
        var locals = refs.Refs.Where(r => allBranches && r.Kind == GitRefKind.LocalBranch).Select(r => r.Oid);
        if (refs.Head is not null) locals = locals.Append(refs.Head);
        var notPushed = remotes.Count == 0 ? [] : await SetAsync(locals, remotes, ct).ConfigureAwait(false);
        var notPulled = refs is { Head: not null, RemoteUpstreamOid: { } upstream }
            ? await SetAsync([upstream], [refs.Head], ct).ConfigureAwait(false) : [];
        IReadOnlySet<string> elsewhere = !allBranches ? notPulled : refs.Head is not null
            ? await SetAsync(refs.Tips(true), [refs.Head], ct).ConfigureAwait(false) : new HashSet<string>();
        return new HistoryMarks(notPushed, notPulled, elsewhere);
    }

    /// <summary>The commits <paramref name="from"/> have and <paramref name="not"/> do not.</summary>
    private async Task<HashSet<string>> SetAsync(IEnumerable<string> from, IReadOnlyCollection<string> not, CancellationToken ct)
    {
        var start = from.Distinct(StringComparer.Ordinal).Except(not, StringComparer.Ordinal).ToList();
        if (start.Count == 0) return [];
        var r = await RunAsync(["rev-list", "--stdin", "--"], Lines(start.Concat(not.Select(o => "^" + o))), ct).ConfigureAwait(false);
        if (!r.Succeeded) throw new GitCommandException(r);
        return [.. ParseRevList(r.Output).Select(c => c.Oid)];
    }

    // ---- running -----------------------------------------------------------------------------

    private static string Lines(IEnumerable<string> revs) => string.Concat(revs.Select(r => r + "\n"));

    private async Task<GitResult> RunAsync(IReadOnlyList<string> args, string? input, CancellationToken ct)
    {
        var options = new GitRunOptions { Background = true, Interactive = false, Timeout = ListTimeout };
        var r = input is null
            ? await _runner.RunAsync(_repo.Folder, args, options, ct).ConfigureAwait(false)
            : await _runner.RunWithInputAsync(_repo.Folder, args, input, options, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();   // a run that was stopped is no answer
        return r;
    }
}

/// <summary>Reads the subject git (and ThIDE) gives a merge commit.</summary>
public static class MergeSubject
{
    /// <summary>
    /// The branch merged and the one it was merged into (null: the subject does not say, which git leaves
    /// out for some main branches): "Merge branch 'x' into y", "Merge remote-tracking branch 'origin/x'",
    /// "Merge tag 'v1'", "Merge pull request #5 from club/x". Null for any other subject.
    /// </summary>
    public static (string From, string? Into)? TryParse(string subject)
    {
        const string PullRequest = "Merge pull request ";
        if (subject.StartsWith(PullRequest, StringComparison.Ordinal))
        {
            var at = subject.IndexOf(" from ", StringComparison.Ordinal);
            var name = at < 0 ? "" : subject[(at + 6)..].Trim();
            return name.Length == 0 || name.Contains(' ') ? null : (name, null);
        }
        foreach (var start in new[] { "Merge branch '", "Merge remote-tracking branch '", "Merge tag '", "Merge commit '" })
        {
            if (!subject.StartsWith(start, StringComparison.Ordinal)) continue;
            var end = subject.IndexOf('\'', start.Length);
            if (end <= start.Length) return null;
            var into = subject.IndexOf(" into ", end, StringComparison.Ordinal);
            var target = into < 0 ? "" : subject[(into + 6)..].Trim().Trim('\'');
            return (subject[start.Length..end], target.Length == 0 ? null : target);
        }
        return null;
    }
}
