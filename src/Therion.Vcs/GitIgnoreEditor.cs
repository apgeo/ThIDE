// "Add to .gitignore": the line for a file, a folder or every file with an extension, appended to the
// .gitignore of the opened folder; and, for files git already tracks (an ignore rule does not stop
// that), `git rm --cached`, which takes them out of the repository and leaves them on disk.
//
// A file or folder line is anchored to the .gitignore's folder ("/outputs/plan.pdf", "/scans/"), so it
// means that one path; an extension line ("*.pdf") holds in every folder below. Characters .gitignore
// gives a meaning to (*, ?, [, \, a leading # or !, trailing spaces) are escaped with '\'.

using System.Text;

namespace Therion.Vcs;

public enum IgnoreKind
{
    /// <summary>This one file.</summary>
    File,
    /// <summary>This folder and everything in it.</summary>
    Folder,
    /// <summary>Every file with this file's extension, in every folder.</summary>
    Extension,
}

public static class GitIgnoreEditor
{
    /// <summary>
    /// The .gitignore line for <paramref name="relativePath"/> ('/'-separated, relative to the folder
    /// of the .gitignore). Null when there is none: an extension rule for a name without extension,
    /// or an empty path.
    /// </summary>
    public static string? PatternFor(IgnoreKind kind, string relativePath)
    {
        var rel = relativePath.Replace('\\', '/').Trim('/');
        if (rel.Length == 0 || rel == ".") return null;
        switch (kind)
        {
            case IgnoreKind.File:
                return "/" + string.Join("/", rel.Split('/').Select(Escape));
            case IgnoreKind.Folder:
                return "/" + string.Join("/", rel.Split('/').Select(Escape)) + "/";
            default:
                var name = rel[(rel.LastIndexOf('/') + 1)..];
                var dot = name.LastIndexOf('.');
                if (dot <= 0 || dot == name.Length - 1) return null;   // no extension (or a dot file like .project)
                return "*" + Escape(name[dot..]);
        }
    }

    /// <summary>Escapes one path part so .gitignore reads it literally.</summary>
    public static string Escape(string part)
    {
        var sb = new StringBuilder(part.Length + 4);
        for (var i = 0; i < part.Length; i++)
        {
            var c = part[i];
            if (c is '*' or '?' or '[' or ']' or '\\' || (i == 0 && c is '#' or '!')) sb.Append('\\');
            sb.Append(c);
        }
        // Trailing spaces are dropped by git unless escaped.
        var s = sb.ToString();
        var trimmed = s.TrimEnd(' ');
        if (trimmed.Length == s.Length) return s;
        return trimmed + string.Concat(Enumerable.Repeat("\\ ", s.Length - trimmed.Length));
    }

    /// <summary>
    /// <paramref name="existing"/> (null: no file yet) with <paramref name="pattern"/> appended on a line
    /// of its own, in the file's line endings. Unchanged when the line is already there.
    /// </summary>
    public static string Append(string? existing, string pattern, out bool added)
    {
        var text = existing ?? "";
        var eol = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
            if (line.TrimEnd('\r') == pattern)
            {
                added = false;
                return text;
            }
        added = true;
        var sb = new StringBuilder(text);
        if (text.Length > 0 && !text.EndsWith('\n')) sb.Append(eol);
        sb.Append(pattern).Append(eol);
        return sb.ToString();
    }

    /// <summary>
    /// The pathspec for <c>git ls-files</c> that lists the files a rule covers: the path literally, or
    /// every file with the extension below the .gitignore's folder. <paramref name="relativePath"/> is
    /// relative to the folder git runs in, or (<paramref name="fromTop"/>) to the repository's top,
    /// where the .gitignore then is.
    /// </summary>
    public static string PathspecFor(IgnoreKind kind, string relativePath, bool fromTop = false)
    {
        var rel = relativePath.Replace('\\', '/').Trim('/');
        var top = fromTop ? "top," : "";
        if (kind != IgnoreKind.Extension) return ":(" + top + "literal)" + rel;
        var name = rel[(rel.LastIndexOf('/') + 1)..];
        var ext = name[name.LastIndexOf('.')..];
        return ":(" + top + "glob)**/*" + GlobEscape(ext);
    }

    private static string GlobEscape(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s)
        {
            if (c is '*' or '?' or '[' or ']' or '\\') sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>The repository paths of tracked files <paramref name="pathspec"/> (from <see cref="PathspecFor"/>) covers.</summary>
    public static async Task<IReadOnlyList<string>> TrackedAsync(GitRunner runner, GitRepository repo, string pathspec, CancellationToken ct = default)
    {
        var r = await runner.RunAsync(repo.Folder, ["ls-files", "-z", "--full-name", "--", pathspec], GitRunOptions.Local, ct).ConfigureAwait(false);
        if (!r.Succeeded) throw new GitCommandException(r);
        return GitOperations.SplitZ(r.Output);
    }

    /// <summary>
    /// <c>git rm --cached</c>: the files leave the repository's index (the next commit records them as
    /// removed) and stay on disk. Paths are repository paths.
    /// </summary>
    public static async Task<GitOpResult> UntrackAsync(GitRunner runner, GitRepository repo, IReadOnlyList<string> repoPaths, CancellationToken ct = default)
    {
        // `rm` reads pathspecs from a file only from git 2.26 on (ThIDE needs 2.25): literal pathspecs on
        // the command line, a batch at a time.
        foreach (var batch in repoPaths.Distinct(StringComparer.Ordinal).Chunk(100))
        {
            var args = new List<string> { "rm", "--cached", "-r", "-q", "--ignore-unmatch", "--" };
            args.AddRange(batch.Select(GitOperations.Pathspec));
            var r = await runner.RunAsync(repo.Folder, args, GitRunOptions.Local, ct).ConfigureAwait(false);
            if (!r.Succeeded) return GitOpResult.From(r);
        }
        return GitOpResult.Ok;
    }
}
