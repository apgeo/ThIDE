// Tags for editions ("Map edition 2026", "Expedition 2026 end"): create an annotated tag with a
// message, list the tags, push them to the upstream remote, delete one locally (the app asks first),
// and take a read-only copy of the project as it was at a tag.
//
// The copy is made with `git archive` into a folder of ThIDE's own under the temp folder, then marked
// read-only on disk. It has no .git, so nothing done there can reach the repository. Copies are
// removed when ThIDE leaves them, and old ones at the next start (ReadOnlySnapshot).

using System.Formats.Tar;
using System.Globalization;
using System.Text;

namespace Therion.Vcs;

/// <summary>One tag.</summary>
/// <param name="Annotated">An annotated tag (with a message, an author and a date of its own).</param>
/// <param name="CommitOid">The commit it names.</param>
/// <param name="When">The tag's date (a lightweight tag: its commit's).</param>
/// <param name="Subject">The tag message's first line (a lightweight tag: its commit's subject).</param>
public sealed record TagInfo(string Name, bool Annotated, string CommitOid, DateTimeOffset When, string Subject)
{
    public string ShortOid => CommitOid.Length > 7 ? CommitOid[..7] : CommitOid;
}

public sealed class GitTags
{
    private readonly GitRunner _runner;
    private readonly GitRepository _repo;

    public GitTags(GitRunner runner, GitRepository repo)
    {
        _runner = runner;
        _repo = repo;
    }

    private Task<GitResult> Run(IReadOnlyList<string> args, CancellationToken ct, GitRunOptions? options = null) =>
        _runner.RunAsync(_repo.Folder, args, options ?? GitRunOptions.Local, ct);

    /// <summary>The tags, newest first.</summary>
    public async Task<IReadOnlyList<TagInfo>> ListAsync(CancellationToken ct = default)
    {
        var r = await Run(["for-each-ref", "--sort=-creatordate",
            "--format=%(refname)%1f%(objecttype)%1f%(objectname)%1f%(*objectname)%1f%(creatordate:unix)%1f%(contents:subject)%00",
            "refs/tags/"], ct).ConfigureAwait(false);
        if (!r.Succeeded) throw new GitCommandException(r);
        return Parse(r.Output);
    }

    /// <summary>Reads the <c>for-each-ref</c> output of <see cref="ListAsync"/>: one NUL-ended record per tag.</summary>
    internal static IReadOnlyList<TagInfo> Parse(byte[] output)
    {
        var list = new List<TagInfo>();
        foreach (var record in Encoding.UTF8.GetString(output).Split('\0'))
        {
            var f = record.TrimStart('\n', '\r').Split('\x1f');
            if (f.Length < 6 || !f[0].StartsWith("refs/tags/", StringComparison.Ordinal)) continue;
            var annotated = f[1] == "tag";
            var commit = annotated && f[3].Length > 0 ? f[3] : f[2];
            var when = long.TryParse(f[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var t)
                ? DateTimeOffset.FromUnixTimeSeconds(t) : DateTimeOffset.MinValue;
            list.Add(new TagInfo(f[0]["refs/tags/".Length..], annotated, commit, when, f[5].TrimEnd('\n', '\r')));
        }
        return list;
    }

    /// <summary>
    /// A name git accepts for a tag (<c>check-ref-format</c>), that does not start with '-' and is
    /// not taken. Null when it is fine; otherwise why not.
    /// </summary>
    public async Task<TagNameProblem?> CheckNameAsync(string? name, CancellationToken ct = default)
    {
        var n = (name ?? "").Trim();
        if (n.Length == 0) return TagNameProblem.Empty;
        if (!LooksValid(n)) return TagNameProblem.Invalid;
        var format = await Run(["check-ref-format", "refs/tags/" + n], ct).ConfigureAwait(false);
        if (!format.Succeeded) return TagNameProblem.Invalid;
        var exists = await Run(["rev-parse", "-q", "--verify", "refs/tags/" + n], ct).ConfigureAwait(false);
        return exists.Succeeded ? TagNameProblem.Exists : null;
    }

    /// <summary>The checks that need no git: no space, control character or leading '-', and none of
    /// the characters git refuses in a ref name.</summary>
    public static bool LooksValid(string name) =>
        name.Length > 0 && name[0] != '-' && !name.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '~' or '^' or ':' or '?' or '*' or '[' or '\\')
        && !name.Contains("..", StringComparison.Ordinal) && !name.Contains("@{", StringComparison.Ordinal)
        && !name.EndsWith('.') && !name.EndsWith(".lock", StringComparison.Ordinal) && !name.StartsWith('/') && !name.EndsWith('/');

    /// <summary>An annotated tag <paramref name="name"/> on <paramref name="target"/> (default: the last commit).</summary>
    public async Task<GitOpResult> CreateAsync(string name, string message, string target = "HEAD", CancellationToken ct = default)
    {
        var n = name.Trim();
        if (!LooksValid(n)) throw new ArgumentException("Not a usable tag name.", nameof(name));
        var msg = string.IsNullOrWhiteSpace(message) ? n : message.Trim();
        return GitOpResult.From(await Run(["tag", "-a", "-m", msg, "--", n, target], ct, new GitRunOptions { Timeout = GitOperations.HookTimeout }).ConfigureAwait(false));
    }

    /// <summary>Deletes the tag here only; a copy already pushed stays on the remote.</summary>
    public async Task<GitOpResult> DeleteAsync(string name, CancellationToken ct = default) =>
        GitOpResult.From(await Run(["tag", "-d", "--", name], ct).ConfigureAwait(false));

    /// <summary>
    /// Pushes tags to <paramref name="remote"/>: the ones named, or every tag (null). A tag the remote
    /// already has with another value is rejected, never forced.
    /// </summary>
    public async Task<PushResult> PushAsync(string remote, IReadOnlyList<string>? names, IProgress<GitProgress>? progress, CancellationToken ct = default)
    {
        var args = new List<string> { "push", "--porcelain", "--progress" };
        if (names is null) args.Add("--tags");
        args.Add("--");
        args.Add(remote);
        if (names is not null) args.AddRange(names.Select(n => "refs/tags/" + n + ":refs/tags/" + n));
        var r = await Run(args, ct, new GitRunOptions { Network = true, Progress = progress }).ConfigureAwait(false);
        return PushParser.Read(r);
    }

    /// <summary>
    /// Writes the files of tag <paramref name="name"/> (the whole repository) into
    /// <paramref name="destination"/>, which must not exist, and marks them read-only.
    /// </summary>
    public async Task<GitResult> ExportAsync(string name, string destination, CancellationToken ct = default)
    {
        if (Directory.Exists(destination) || File.Exists(destination)) throw new IOException($"'{destination}' already exists.");
        Directory.CreateDirectory(destination);
        var archive = Path.Combine(destination, ".thide-archive.tar");
        var r = await Run(["archive", "--format=tar", "-o", archive, "refs/tags/" + name + "^{tree}"], ct,
            new GitRunOptions { Timeout = TimeSpan.FromMinutes(5) }).ConfigureAwait(false);
        try
        {
            if (!r.Succeeded) return r;
            ReadOnlySnapshot.ExtractTar(archive, destination);
        }
        finally
        {
            try { File.Delete(archive); } catch (IOException) { /* removed with the folder */ }
        }
        ReadOnlySnapshot.MarkReadOnly(destination);
        return r;
    }
}

public enum TagNameProblem { Empty, Invalid, Exists }

/// <summary>
/// The read-only copies of a project at a tag: where they go, extracting one, marking it read-only,
/// and removing it again (old copies too).
/// </summary>
public static class ReadOnlySnapshot
{
    /// <summary>The folder all copies go under: ThIDE's own, in the temp folder.</summary>
    public static string Root => Path.Combine(Path.GetTempPath(), "thide-snapshots");

    /// <summary>A new, unused folder for a copy of <paramref name="project"/> at <paramref name="tag"/>.</summary>
    public static string NewFolder(string project, string tag)
    {
        var safe = new string($"{project}@{tag}".Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or '@' ? c : '_').ToArray());
        return Path.Combine(Root, Guid.NewGuid().ToString("N")[..8], safe);
    }

    /// <summary>Whether <paramref name="path"/> is inside a read-only copy.</summary>
    public static bool IsSnapshot(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        var rel = Path.GetRelativePath(Root, Path.GetFullPath(path));
        return rel != "." && !rel.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(rel);
    }

    /// <summary>
    /// Extracts a tar archive git wrote: folders and regular files only (no links), each checked to
    /// stay inside <paramref name="destination"/>.
    /// </summary>
    public static void ExtractTar(string archive, string destination)
    {
        var root = Path.GetFullPath(destination);
        var rootWithSep = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        using var stream = File.OpenRead(archive);
        using var reader = new TarReader(stream);
        while (reader.GetNextEntry() is { } entry)
        {
            if (entry.EntryType is not (TarEntryType.Directory or TarEntryType.RegularFile or TarEntryType.V7RegularFile)) continue;
            var target = Path.GetFullPath(Path.Combine(root, entry.Name.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(rootWithSep, StringComparison.Ordinal) && target != root) continue;
            if (entry.EntryType == TarEntryType.Directory) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: false);
        }
    }

    /// <summary>Marks every file under <paramref name="folder"/> read-only (and, off Windows, the folders too).</summary>
    public static void MarkReadOnly(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            if (OperatingSystem.IsWindows()) File.SetAttributes(file, File.GetAttributes(file) | FileAttributes.ReadOnly);
            else File.SetUnixFileMode(file, File.GetUnixFileMode(file) & ~(UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite));
        }
        if (OperatingSystem.IsWindows()) return;
        foreach (var dir in Directory.EnumerateDirectories(folder, "*", SearchOption.AllDirectories).Prepend(folder))
            File.SetUnixFileMode(dir, File.GetUnixFileMode(dir) & ~(UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite));
    }

    /// <summary>Removes the copy that holds <paramref name="path"/> (writable again first). Only folders
    /// under <see cref="Root"/> are touched.</summary>
    public static bool Remove(string path)
    {
        if (!IsSnapshot(path)) return false;
        // The copy's own folder: the first level under Root.
        var rel = Path.GetRelativePath(Root, Path.GetFullPath(path));
        var first = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        return DeleteTree(Path.Combine(Root, first));
    }

    /// <summary>Removes copies older than <paramref name="age"/> (left by a run that ended without
    /// cleaning up). Returns how many were removed.</summary>
    public static int RemoveOld(TimeSpan age)
    {
        if (!Directory.Exists(Root)) return 0;
        var removed = 0;
        foreach (var dir in Directory.EnumerateDirectories(Root))
        {
            try
            {
                if (DateTime.UtcNow - Directory.GetCreationTimeUtc(dir) < age) continue;
                if (DeleteTree(dir)) removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* next time */ }
        }
        return removed;
    }

    private static bool DeleteTree(string dir)
    {
        if (!Directory.Exists(dir)) return false;
        try
        {
            if (!OperatingSystem.IsWindows())
                foreach (var d in Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories).Prepend(dir))
                    File.SetUnixFileMode(d, File.GetUnixFileMode(d) | UnixFileMode.UserWrite | UnixFileMode.UserRead | UnixFileMode.UserExecute);
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                if (OperatingSystem.IsWindows()) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(dir, recursive: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
