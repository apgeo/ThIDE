// Writes the files of any commit into a folder, for building the project as it was: `git archive`, as
// the read-only copy of a tag does (GitTags), and then what an archive alone does not settle:
//  - files .gitattributes keeps out of archives (export-ignore) are written as well;
//  - a symbolic link is never created. One that points at a file of the same commit becomes a copy of
//    that file; any other is reported;
//  - a Git LFS pointer is replaced by its file when git-lfs already has it here (nothing is downloaded),
//    else reported; submodules are reported.
// The project's .thide folders are left out: a copy to build from needs no hooks, tasks or macros.

using System.Globalization;
using System.Text;

namespace Therion.Vcs;

/// <summary>Why a path of the commit is not in the written copy as its file.</summary>
public enum ExportGap { LfsPointer, Submodule, SymbolicLink }

/// <param name="Folder">The folder the files were written to.</param>
/// <param name="Oid">The commit.</param>
/// <param name="Gaps">Repository paths without their contents, with the reason.</param>
public sealed record RevisionExport(string Folder, string Oid, IReadOnlyDictionary<string, ExportGap> Gaps);

public sealed class GitRevisionExport(GitRunner runner, GitRepository repo)
{
    private const string LinkMode = "120000", SubmoduleMode = "160000";
    private static readonly byte[] LfsHeader = Encoding.ASCII.GetBytes("version https://git-lfs.github.com/spec/v1");

    /// <summary>One entry of the commit's tree.</summary>
    internal sealed record Entry(string Mode, string ObjectId, string Path);

    private Task<GitResult> Run(IReadOnlyList<string> args, CancellationToken ct, TimeSpan? timeout = null) =>
        runner.RunAsync(repo.Folder, args, new GitRunOptions { Background = true, Interactive = false, Timeout = timeout }, ct);

    /// <summary>The commit <paramref name="revision"/> names (a branch, a tag, an abbreviated id); null when there is none.</summary>
    public async Task<string?> ResolveAsync(string revision, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(revision) || revision.TrimStart().StartsWith('-')) return null;
        var r = await Run(["rev-parse", "-q", "--verify", revision.Trim() + "^{commit}"], ct).ConfigureAwait(false);
        return r.Succeeded && r.OutputText.Trim() is { Length: >= 40 } oid ? oid : null;
    }

    /// <summary>The paths of the commit's files (no links or submodules).</summary>
    public async Task<IReadOnlyList<string>> FilesAsync(string oid, CancellationToken ct = default) =>
        [.. (await TreeAsync(oid, ct).ConfigureAwait(false)).Where(e => e.Mode is not (LinkMode or SubmoduleMode)).Select(e => e.Path)];

    /// <summary>Writes the commit's files into <paramref name="folder"/>, which must be empty or not exist.</summary>
    /// <exception cref="GitCommandException">git could not write the archive.</exception>
    public async Task<RevisionExport> WriteAsync(string oid, string folder, CancellationToken ct = default)
    {
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) throw new IOException($"'{folder}' is not empty.");
        Directory.CreateDirectory(folder);
        var root = Path.GetFullPath(folder);
        var tree = await TreeAsync(oid, ct).ConfigureAwait(false);

        var archive = Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(root))!, Path.GetFileName(root) + ".tar");
        try
        {
            // Git LFS off: archiving would download, and stop at the first file it cannot get. The git folder
            // is named because git archives only the folder it runs in when that is below the top.
            var r = await Run(["--git-dir=" + repo.GitDir, "--work-tree=.", "-c", "filter.lfs.smudge=", "-c", "filter.lfs.process=", "-c", "filter.lfs.required=false",
                "archive", "--format=tar", "-o", archive, oid], ct, TimeSpan.FromMinutes(10)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (!r.Succeeded) throw new GitCommandException(r);
            await Task.Run(() => ReadOnlySnapshot.ExtractTar(archive, root), ct).ConfigureAwait(false);
        }
        finally
        {
            try { File.Delete(archive); } catch (IOException) { /* removed with the folder around it */ }
        }

        var gaps = new Dictionary<string, ExportGap>(StringComparer.Ordinal);
        foreach (var e in tree)
        {
            ct.ThrowIfCancellationRequested();
            if (Target(root, e.Path) is not { } target) continue;
            if (e.Mode == SubmoduleMode) { gaps[e.Path] = ExportGap.Submodule; continue; }
            if (e.Mode == LinkMode || IsAutomation(e.Path)) continue;
            if (!File.Exists(target)) await WriteBlobAsync(e.ObjectId, target, ct).ConfigureAwait(false);   // export-ignore
            if (LfsObject(target) is { } id && !TakeLocalLfs(id, target)) gaps[e.Path] = ExportGap.LfsPointer;
        }
        await CopyLinksAsync(root, tree.Where(e => e.Mode == LinkMode).ToList(), gaps, ct).ConfigureAwait(false);
        foreach (var e in tree.Where(e => IsAutomation(e.Path)))
            if (Target(root, e.Path) is { } target && File.Exists(target)) File.Delete(target);
        return new RevisionExport(root, oid, gaps);
    }

    private async Task<IReadOnlyList<Entry>> TreeAsync(string oid, CancellationToken ct)
    {
        var r = await Run(["ls-tree", "-r", "-z", "--full-tree", oid], ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!r.Succeeded) throw new GitCommandException(r);
        return Parse(r.Output);
    }

    /// <summary>Reads <c>ls-tree -r -z</c>: <c>&lt;mode&gt; &lt;type&gt; &lt;id&gt;\t&lt;path&gt;\0</c>.</summary>
    internal static IReadOnlyList<Entry> Parse(byte[] output)
    {
        var list = new List<Entry>();
        foreach (var record in Encoding.UTF8.GetString(output).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            int tab = record.IndexOf('\t');
            if (tab < 0) continue;
            var meta = record[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (meta.Length >= 3) list.Add(new Entry(meta[0], meta[2], record[(tab + 1)..]));
        }
        return list;
    }

    private static bool IsAutomation(string path) =>
        path.StartsWith(".thide/", StringComparison.OrdinalIgnoreCase) || path.Contains("/.thide/", StringComparison.OrdinalIgnoreCase);

    /// <summary>The path in the copy; null when it would be outside it (or a .git folder).</summary>
    private static string? Target(string root, string path)
    {
        var target = Path.GetFullPath(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)));
        return target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? target : null;
    }

    private async Task WriteBlobAsync(string id, string target, CancellationToken ct)
    {
        var r = await Run(["cat-file", "blob", id], ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!r.Succeeded) throw new GitCommandException(r);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await File.WriteAllBytesAsync(target, r.Output, ct).ConfigureAwait(false);
    }

    /// <summary>The links that name a file of the same commit, as copies of it (a link to a link too).</summary>
    private async Task CopyLinksAsync(string root, List<Entry> links, Dictionary<string, ExportGap> gaps, CancellationToken ct)
    {
        var open = new List<(Entry Link, string Target, string Source)>();
        foreach (var link in links)
        {
            if (Target(root, link.Path) is not { } target) continue;
            gaps[link.Path] = ExportGap.SymbolicLink;
            var r = await Run(["cat-file", "blob", link.ObjectId], ct).ConfigureAwait(false);
            if (!r.Succeeded || r.OutputText is not { Length: > 0 } to || to[0] == '/' || Path.IsPathRooted(to)) continue;
            var source = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(target)!, to.Replace('/', Path.DirectorySeparatorChar)));
            if (source.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) open.Add((link, target, source));
        }
        for (bool progress = true; progress;)
        {
            progress = false;
            foreach (var item in open.ToList())
            {
                if (!File.Exists(item.Source) || File.Exists(item.Target)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(item.Target)!);
                File.Copy(item.Source, item.Target);
                open.Remove(item);
                var source = Path.GetRelativePath(root, item.Source).Replace(Path.DirectorySeparatorChar, '/');
                if (gaps.TryGetValue(source, out var gap)) gaps[item.Link.Path] = gap;   // an LFS pointer, say
                else gaps.Remove(item.Link.Path);
                progress = true;
            }
        }
    }

    // ---- Git LFS ------------------------------------------------------------------------------

    /// <summary>The object id when <paramref name="file"/> is a Git LFS pointer; else null.</summary>
    internal static string? LfsObject(string file)
    {
        var info = new FileInfo(file);
        if (!info.Exists || info.Length is 0 or > 1024) return null;
        var bytes = File.ReadAllBytes(file);
        if (!bytes.AsSpan().StartsWith(LfsHeader)) return null;
        foreach (var line in Encoding.ASCII.GetString(bytes).Split('\n'))
            if (line.TrimEnd('\r') is var l && l.StartsWith("oid sha256:", StringComparison.Ordinal)
                && l["oid sha256:".Length..] is { Length: 64 } id && id.All(char.IsAsciiHexDigitLower)) return id;
        return "";
    }

    private bool TakeLocalLfs(string id, string target)
    {
        if (id.Length == 0) return false;
        var stored = Path.Combine(repo.CommonDir, "lfs", "objects", id[..2], id[2..4], id);
        if (!File.Exists(stored)) return false;
        File.Copy(stored, target, overwrite: true);
        return true;
    }
}
