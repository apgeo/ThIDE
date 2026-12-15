// Attributes git gives a path (from .gitattributes files, .git/info/attributes and the global
// attributes file), as git itself resolves them: `git check-attr`, never a reading of the files of our
// own. Used for the conflict marker size: a repository can make git write longer (or shorter) conflict
// markers into some files with the conflict-marker-size attribute, and the marker scanner must then look
// for markers of that size.

using System.Text;
using Therion.Core;

namespace Therion.Vcs;

public static class GitAttributes
{
    /// <summary>The attribute that sets how many characters git's conflict markers have in a file.</summary>
    public const string ConflictMarkerSize = "conflict-marker-size";

    /// <summary>The arguments that ask git for <paramref name="attribute"/> of each of <paramref name="fullPaths"/>.</summary>
    public static IReadOnlyList<string> CheckAttrArgs(string attribute, IEnumerable<string> fullPaths) =>
        ["check-attr", "-z", attribute, "--", .. fullPaths];

    /// <summary>
    /// Reads <c>check-attr -z</c> output: "path NUL attribute NUL value NUL", one triple per path and
    /// attribute, in the order the paths were given. Returns the values in that order (unspecified,
    /// unset and set are git's words for an attribute without a value).
    /// </summary>
    public static IReadOnlyList<(string Path, string Attribute, string Value)> ParseCheckAttr(byte[] output)
    {
        var parts = Encoding.UTF8.GetString(output).Split('\0');
        var list = new List<(string, string, string)>(parts.Length / 3);
        for (int i = 0; i + 2 < parts.Length; i += 3) list.Add((parts[i], parts[i + 1], parts[i + 2]));
        return list;
    }

    /// <summary>
    /// The conflict marker size git uses for each of <paramref name="repoPaths"/> (paths from the top of
    /// the repository), by path. A path without the attribute, or whose value is not a positive number,
    /// gets git's default (<see cref="ConflictMarkerScanner.MarkerSize"/>). When git cannot be asked, every
    /// path gets the default.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, int>> ConflictMarkerSizesAsync(GitRunner runner, GitRepository repo,
        IReadOnlyCollection<string> repoPaths, CancellationToken ct = default)
    {
        var sizes = new Dictionary<string, int>(StringComparer.Ordinal);
        var paths = repoPaths.Where(p => p.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (paths.Count == 0) return sizes;
        foreach (var p in paths) sizes[p] = ConflictMarkerScanner.MarkerSize;
        // Full paths: git takes them from any folder inside the working tree, and answers in the same order.
        var full = paths.Select(p => Path.Combine(repo.TopLevel, p.Replace('/', Path.DirectorySeparatorChar))).ToList();
        GitResult r;
        try
        {
            r = await runner.RunAsync(repo.Folder, CheckAttrArgs(ConflictMarkerSize, full), new GitRunOptions { Background = true }, ct)
                .ConfigureAwait(false);
        }
        catch (GitNotAllowedException) { return sizes; }
        if (!r.Succeeded) return sizes;
        var answers = ParseCheckAttr(r.Output);
        for (int i = 0; i < answers.Count && i < paths.Count; i++)
            if (answers[i].Attribute == ConflictMarkerSize)
                sizes[paths[i]] = ConflictMarkerScanner.ParseMarkerSize(answers[i].Value);
        return sizes;
    }
}
