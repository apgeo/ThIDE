// The Source Control panel's groups. The repository may hold more than the folder ThIDE opened (one
// repository for a whole karst area), so changes are split into those inside the opened folder and
// "other changes in this repository". Conflicts come first, wherever they are.

namespace Therion.Vcs;

/// <summary>One changed file, with its full path for opening and comparing.</summary>
public sealed record GitChange(GitFileEntry Entry, string FullPath);

public sealed record GitChangeGroups(
    IReadOnlyList<GitChange> Conflicts,
    IReadOnlyList<GitChange> InProject,
    IReadOnlyList<GitChange> Other)
{
    public static GitChangeGroups Empty { get; } = new([], [], []);

    /// <summary>
    /// Splits <paramref name="status"/>'s changes (ignored files left out) by whether they lie under
    /// <paramref name="projectRoot"/>. Each group is sorted by path.
    /// </summary>
    /// <param name="topLevel">The repository's top-level folder (full path).</param>
    /// <param name="projectRoot">The folder ThIDE opened (full path), at or below <paramref name="topLevel"/>.</param>
    public static GitChangeGroups Split(RepoStatus status, string topLevel, string projectRoot)
    {
        var prefix = GitStatusIndex.RelativePath(topLevel, projectRoot);
        var conflicts = new List<GitChange>();
        var inProject = new List<GitChange>();
        var other = new List<GitChange>();
        foreach (var e in status.Changes.OrderBy(e => e.Path, StringComparer.Ordinal))
        {
            var change = new GitChange(e, FullPath(topLevel, e.Path));
            if (e.State == GitFileState.Conflicted) conflicts.Add(change);
            else if (prefix is not null && IsUnder(e.Path, prefix)) inProject.Add(change);
            else other.Add(change);
        }
        return new GitChangeGroups(conflicts, inProject, other);
    }

    /// <summary>The full path of a repository-relative git path.</summary>
    public static string FullPath(string topLevel, string gitPath) =>
        Path.GetFullPath(Path.Combine(topLevel, gitPath.TrimEnd('/').Replace('/', Path.DirectorySeparatorChar)));

    internal static bool IsUnder(string gitPath, string prefix)
    {
        if (prefix.Length == 0) return true;
        var cmp = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return gitPath.Length > prefix.Length && gitPath[prefix.Length] == '/' && gitPath.StartsWith(prefix, cmp);
    }
}
