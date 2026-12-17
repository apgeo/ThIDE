// Runs the Mapiah link's read-only git commands (`git diff -U0` and friends) through the git service,
// so they obey the same rules as every other git run in ThIDE: only where the user allowed git, with
// the git program from Settings, the safe environment and an entry in the Git log.

using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Therion.Build.Git;
using Therion.Vcs;
using Therion.Workspace.Editing;

namespace ThIDE.Services;

public static class GitServiceCommands
{
    /// <summary>
    /// A <see cref="GitCommandRunner"/> that runs in the workspace's repository and only there: no
    /// answer (null) when git isn't ready or allowed, or when the file the command is for lies outside
    /// the repository. The working directory the caller asks for is replaced by the repository's folder.
    /// </summary>
    public static GitCommandRunner Runner(IGitService git) => async (workingDirectory, args, ct) =>
    {
        var snap = git.Current;
        if (snap.State != GitRepoState.Ready || snap.Repository is not { } repo) return null;
        if (!IsWithin(workingDirectory, repo.TopLevel)) return null;
        if (await git.GetRunnerAsync().ConfigureAwait(false) is not { } runner) return null;
        GitResult result;
        try { result = await runner.RunAsync(repo.Folder, args, background: true, ct).ConfigureAwait(false); }
        catch (GitNotAllowedException) { return null; }
        if (result.TimedOut || result.Cancelled || result.StartError is not null) return null;
        return (result.ExitCode, Encoding.UTF8.GetString(result.Output));
    };

    /// <summary>A runner that never runs git (no git service): every question gets "no information".</summary>
    public static GitCommandRunner None { get; } = (_, _, _) => Task.FromResult<(int, string)?>(null);

    internal static bool IsWithin(string? folder, string root)
    {
        if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(root)) return false;
        var f = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var r = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return FilePaths.Comparer.Equals(f, r)
            || f.StartsWith(r + Path.DirectorySeparatorChar, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }
}
