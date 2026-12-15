// Whether a repository stores files with Git LFS: its top-level .gitattributes names the lfs filter
// (what `git lfs track` writes). A file check only; ThIDE never sets LFS up itself.

namespace Therion.Vcs;

public static class GitLfs
{
    /// <summary>True when <paramref name="topLevel"/>'s .gitattributes has a <c>filter=lfs</c> rule.</summary>
    public static bool UsesLfs(string topLevel)
    {
        try
        {
            var path = Path.Combine(topLevel, ".gitattributes");
            return File.Exists(path) && UsesLfsText(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    /// <summary>True when the .gitattributes text has a rule (not a comment) with <c>filter=lfs</c>.</summary>
    public static bool UsesLfsText(string gitAttributes)
    {
        foreach (var raw in gitAttributes.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            foreach (var part in line.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries).Skip(1))
                if (part.Equals("filter=lfs", StringComparison.Ordinal)) return true;
        }
        return false;
    }
}
