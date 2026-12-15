// Git started in a repository runs whatever that repository's .git/config names (fsmonitor, filters,
// hooks), so the read-only git tools (vcs_status, vcs_diff) start no git process in a folder the user
// has not allowed git in. Inside ThIDE that is the "Allow git here" answer the rest of the app uses. A
// headless server has no one to ask, so it runs git only when whoever started it said so up front
// (--allow-git).

namespace Therion.Mcp;

public interface IGitAccess
{
    /// <summary>True when git may run in <paramref name="folder"/> (a full path: the workspace root).</summary>
    bool IsGitAllowed(string folder);

    /// <summary>Why git did not run and what would let it run, in terms a model can relay.</summary>
    string DeclinedReason =>
        "The user has not allowed git in this project folder. Ask them to choose 'Allow git here' in ThIDE's Source Control panel.";
}

/// <summary>The headless default: git never runs. The refusal says how to opt in.</summary>
public sealed class RefuseGitAccess : IGitAccess
{
    public static readonly RefuseGitAccess Instance = new();

    private RefuseGitAccess() { }

    public bool IsGitAllowed(string folder) => false;

    public string DeclinedReason =>
        "This server does not run git unless it was started with " + AllowGitAccess.CommandLineFlag
        + ". Ask the user to look at the changes themselves (in ThIDE or with git), or, if they trust this "
        + "project's repository, to restart the server with " + AllowGitAccess.CommandLineFlag + ".";
}

/// <summary>The headless server started with <c>--allow-git</c>: the person who started it allowed git in the workspace.</summary>
public sealed class AllowGitAccess : IGitAccess
{
    /// <summary>The headless command-line option that registers this access.</summary>
    public const string CommandLineFlag = "--allow-git";

    public static readonly AllowGitAccess Instance = new();

    private AllowGitAccess() { }

    public bool IsGitAllowed(string folder) => true;
}
