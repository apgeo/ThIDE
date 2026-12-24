// Git started in a repository runs whatever that repository's .git/config names (fsmonitor, filters,
// hooks), so the read-only git tools (vcs_status, vcs_diff) start no git process in a folder the user
// has not allowed git in. Inside ThIDE that is the "Allow git here" answer the rest of the app uses. A
// headless server has no one to ask: it runs git where the user gave ThIDE that same answer, or anywhere
// when whoever started it said so up front (--allow-git).

using Therion.Workspace;

namespace Therion.Mcp;

public interface IGitAccess
{
    /// <summary>True when git may run in <paramref name="folder"/> (a full path: the workspace root).</summary>
    bool IsGitAllowed(string folder);

    /// <summary>Why git did not run and what would let it run, in terms a model can relay.</summary>
    string DeclinedReason =>
        "The user has not allowed git in this project folder. Ask them to choose 'Allow git here' in ThIDE's Source Control panel.";
}

/// <summary>No git at all: what the tools fall back to when a host registers no access of its own.</summary>
public sealed class RefuseGitAccess : IGitAccess
{
    public static readonly RefuseGitAccess Instance = new();

    private RefuseGitAccess() { }

    public bool IsGitAllowed(string folder) => false;
}

/// <summary>
/// The headless default: git runs in a folder where the user chose "Allow git here" in ThIDE, read from
/// ThIDE's trust.json. The file is read again for every question, so an answer given or withdrawn while
/// the server runs counts at once, and it is never written. A file that is missing, cannot be read or
/// holds something this version does not know allows nothing. Only the git answer is looked at: that a
/// folder's automation is trusted allows no git, and an allowed folder gets nothing but git reads.
/// </summary>
/// <param name="storePath">trust.json (default: the one of the user's ThIDE profile).</param>
public sealed class TrustStoreGitAccess(string? storePath = null) : IGitAccess
{
    private readonly string _path = storePath ?? TrustStoreFile.DefaultPath;

    public bool IsGitAllowed(string folder) => Read(out _) is { } answers && TrustStoreFile.Contains(answers.GitAllowed, folder);

    public string DeclinedReason
    {
        get
        {
            Read(out var problem);
            return (problem is null
                       ? "The user has not allowed git in this project folder. "
                       : "ThIDE's list of the folders where git is allowed could not be used (" + problem + "), so git is not allowed here. ")
                   + "Ask them to open exactly this folder in ThIDE and choose 'Allow git here' in the Source Control panel, or, if they "
                   + "trust this project's repository, to start this server with " + AllowGitAccess.CommandLineFlag
                   + ". They can also look at the changes themselves, in ThIDE or with git.";
        }
    }

    private TrustAnswers? Read(out string? problem)
    {
        var read = TrustStoreFile.Read(_path);
        // Not the reader's own message: it can hold a path of this computer, and a model is told this.
        problem = read.Error is null ? null : Path.GetFileName(_path) + " cannot be read";
        if (read.Value is not { Unknown.Count: > 0 }) return read.Value;
        problem = Path.GetFileName(_path) + " was written by another version of ThIDE";
        return null;
    }
}

/// <summary>The headless server started with <c>--allow-git</c>: the person who started it allowed git in the workspace.</summary>
public sealed class AllowGitAccess : IGitAccess
{
    /// <summary>The headless command-line option that registers this access.</summary>
    public const string CommandLineFlag = "--allow-git";

    public static readonly AllowGitAccess Instance = new();

    private AllowGitAccess() { }

    public bool IsGitAllowed(string folder) => true;

    /// <summary>What a headless program lets git run in: everywhere when it was started with the flag, else
    /// where the user allowed git in ThIDE.</summary>
    public static IGitAccess ForHeadless(bool flag, string? trustStorePath = null) =>
        flag ? Instance : new TrustStoreGitAccess(trustStorePath);
}
