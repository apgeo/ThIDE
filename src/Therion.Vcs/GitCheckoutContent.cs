// A file of a commit or of an index stage as git would write it into the working tree, for comparing
// it with the file there: `git cat-file --filters` applies git's own checkout conversion — line endings
// (core.autocrlf, core.eol, the text and eol attributes), ident and working-tree-encoding — but no
// textconv or external diff. Without it, every file checked out with core.autocrlf=true (the Git for
// Windows default) has CRLF on disk and LF in the commit, and every comparison says the line endings
// differ.
//
// `--filters` would also run a filter driver the path has (filter=lfs, or any clean/smudge program a
// configuration names, which may reach the network). A comparison should not start programs, so git is
// asked first which filter the path has (`check-attr filter`): with one, the committed bytes are read as
// they are (no conversion at all, as before); without one, the conversion git applies is all built in.

namespace Therion.Vcs;

public static class GitCheckoutContent
{
    /// <summary>The attribute that names a clean/smudge filter driver.</summary>
    internal const string FilterAttribute = "filter";

    /// <summary>Whether a <c>check-attr filter</c> answer means the path has no filter driver.</summary>
    internal static bool HasNoFilter(GitResult checkAttr) =>
        checkAttr.Succeeded
        && GitAttributes.ParseCheckAttr(checkAttr.Output) is [{ Attribute: FilterAttribute, Value: "unspecified" or "unset" }];

    /// <summary>
    /// The bytes of <paramref name="objectName"/> (<c>HEAD:dir/a.th</c>, <c>:2:dir/a.th</c>) as checkout
    /// would write them to <paramref name="repoPath"/>. A <see cref="GitResult.Refused"/> result: there is
    /// no such file there.
    /// </summary>
    /// <param name="run">Runs git in the repository (the caller's own options).</param>
    /// <param name="topLevel">The repository's working-tree root.</param>
    /// <param name="repoPath">The file's path from the top of the repository (<c>/</c>-separated).</param>
    /// <param name="rawArgs">The command that reads the bytes as committed, used when the path has a filter driver.</param>
    public static async Task<GitResult> ReadAsync(Func<IReadOnlyList<string>, CancellationToken, Task<GitResult>> run,
        string topLevel, string objectName, string repoPath, IReadOnlyList<string> rawArgs, CancellationToken ct = default)
    {
        // A full path: git takes it from any folder inside the working tree.
        var full = Path.Combine(topLevel, repoPath.TrimEnd('/').Replace('/', Path.DirectorySeparatorChar));
        var attr = await run(GitAttributes.CheckAttrArgs(FilterAttribute, [full]), ct).ConfigureAwait(false);
        return HasNoFilter(attr)
            ? await run(["cat-file", "--filters", objectName], ct).ConfigureAwait(false)
            : await run(rawArgs, ct).ConfigureAwait(false);
    }
}
