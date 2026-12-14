// The files of one commit as bytes, for comparing two versions of a project: the tree is listed once
// (`ls-tree -r -l -z`, which gives each file's blob id and size), and the blobs are read in batches —
// `git show` of several blob ids prints them back to back with nothing between, so the sizes from the
// listing cut them apart. Blobs are kept by id, so the second revision of a comparison reads only the
// files that differ from the first. Nothing here knows about Therion: the caller says which paths it
// wants.

using System.Globalization;
using System.Text;

namespace Therion.Vcs;

/// <summary>A file in a commit's tree: its repository path (<c>/</c>-separated, from the top), blob id and size in bytes.</summary>
public sealed record GitTreeFile(string Path, string ObjectId, long Size);

/// <summary>A file git sees as moved between two versions (<c>diff -M</c>), with its similarity in percent.</summary>
public sealed record GitRename(string OldPath, string NewPath, int Similarity);

public sealed class GitRevisionFiles
{
    /// <summary>Blob ids per <c>git show</c> run (keeps the command line short on every platform).</summary>
    internal const int BatchSize = 100;

    private readonly GitRunner _runner;
    private readonly GitRepository _repo;
    private readonly Dictionary<string, byte[]> _blobs = new(StringComparer.Ordinal);

    public GitRevisionFiles(GitRunner runner, GitRepository repo)
    {
        _runner = runner;
        _repo = repo;
    }

    private Task<GitResult> Run(IReadOnlyList<string> args, CancellationToken ct) =>
        _runner.RunAsync(_repo.Folder, args, new GitRunOptions { Background = true }, ct);

    /// <summary>
    /// The files of <paramref name="revision"/> (a commit id, branch, tag or <c>HEAD~2</c>), from the top
    /// of the repository; null when there is no such revision (no commit yet, a mistyped name).
    /// Submodules are left out.
    /// </summary>
    public async Task<IReadOnlyList<GitTreeFile>?> ListAsync(string revision, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(revision);
        // "<rev>^{tree}" makes a name that is not a commit fail here, rather than be taken for a path.
        var r = await Run(["ls-tree", "-r", "-l", "-z", "--full-tree", revision + "^{tree}"], ct).ConfigureAwait(false);
        if (r.Refused) return null;
        if (!r.Succeeded) throw new GitCommandException(r);
        return ParseTree(r.Output);
    }

    /// <summary>
    /// The bytes of every file of <paramref name="revision"/> that <paramref name="include"/> accepts,
    /// keyed by repository path; null when there is no such revision.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, byte[]>?> ReadAsync(string revision, Func<string, bool> include, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(include);
        var tree = await ListAsync(revision, ct).ConfigureAwait(false);
        if (tree is null) return null;
        var wanted = tree.Where(f => include(f.Path)).ToList();
        await LoadBlobsAsync(wanted, ct).ConfigureAwait(false);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var f in wanted) files[f.Path] = _blobs[f.ObjectId];
        return files;
    }

    /// <summary>
    /// The files git sees as renamed between <paramref name="from"/> and <paramref name="to"/> (null: the
    /// working tree, tracked files only). Exact and near renames, as <c>git diff -M</c> finds them.
    /// </summary>
    public async Task<IReadOnlyList<GitRename>> RenamesAsync(string from, string? to, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(from);
        var args = new List<string> { "diff", "--name-status", "-z", "-M", "--no-ext-diff", "--no-textconv", from };
        if (to is not null) args.Add(to);
        var r = await Run(args, ct).ConfigureAwait(false);
        if (!r.Succeeded) throw new GitCommandException(r);
        return ParseRenames(r.Output);
    }

    private async Task LoadBlobsAsync(IReadOnlyList<GitTreeFile> files, CancellationToken ct)
    {
        var missing = files.Where(f => !_blobs.ContainsKey(f.ObjectId))
            .GroupBy(f => f.ObjectId, StringComparer.Ordinal)
            .Select(g => g.First())
            .ToList();
        for (int i = 0; i < missing.Count; i += BatchSize)
        {
            var batch = missing.Skip(i).Take(BatchSize).ToList();
            var args = new List<string> { "show", "--no-textconv" };
            args.AddRange(batch.Select(f => f.ObjectId));
            args.Add("--");
            var r = await Run(args, ct).ConfigureAwait(false);
            if (r.Succeeded && Split(r.Output, batch.Select(f => f.Size).ToList()) is { } parts)
            {
                for (int k = 0; k < batch.Count; k++) _blobs[batch[k].ObjectId] = parts[k];
                continue;
            }
            // The sizes did not add up (or the batch failed): one file at a time, which needs no cutting.
            foreach (var f in batch)
            {
                var one = await Run(["cat-file", "blob", f.ObjectId], ct).ConfigureAwait(false);
                if (!one.Succeeded) throw new GitCommandException(one);
                _blobs[f.ObjectId] = one.Output;
            }
        }
    }

    /// <summary>Cuts <paramref name="output"/> into pieces of the given sizes; null when they do not add up to it.</summary>
    internal static byte[][]? Split(byte[] output, IReadOnlyList<long> sizes)
    {
        if (sizes.Sum() != output.LongLength) return null;
        var parts = new byte[sizes.Count][];
        long at = 0;
        for (int i = 0; i < sizes.Count; i++)
        {
            parts[i] = output.AsSpan((int)at, (int)sizes[i]).ToArray();
            at += sizes[i];
        }
        return parts;
    }

    /// <summary>Reads <c>ls-tree -r -l -z</c>: <c>&lt;mode&gt; blob &lt;id&gt; &lt;size&gt;\t&lt;path&gt;\0</c> per file.</summary>
    internal static IReadOnlyList<GitTreeFile> ParseTree(byte[] output)
    {
        var files = new List<GitTreeFile>();
        foreach (var entry in Encoding.UTF8.GetString(output).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            int tab = entry.IndexOf('\t');
            if (tab < 0) continue;
            var meta = entry[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (meta.Length < 4 || meta[1] != "blob") continue;     // submodules ("commit") have no bytes here
            if (!long.TryParse(meta[3], NumberStyles.None, CultureInfo.InvariantCulture, out var size)) continue;
            files.Add(new GitTreeFile(entry[(tab + 1)..], meta[2], size));
        }
        return files;
    }

    /// <summary>Reads <c>diff --name-status -z -M</c>, keeping the renames (<c>R&lt;score&gt;\0old\0new\0</c>).</summary>
    internal static IReadOnlyList<GitRename> ParseRenames(byte[] output)
    {
        var renames = new List<GitRename>();
        var fields = Encoding.UTF8.GetString(output).Split('\0');
        for (int i = 0; i < fields.Length; i++)
        {
            var status = fields[i];
            if (status.Length == 0) continue;
            bool twoPaths = status[0] is 'R' or 'C';
            if (twoPaths && i + 2 < fields.Length)
            {
                if (status[0] == 'R')
                {
                    int.TryParse(status.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var score);
                    renames.Add(new GitRename(fields[i + 1], fields[i + 2], score));
                }
                i += 2;
            }
            else i += 1;
        }
        return renames;
    }
}
