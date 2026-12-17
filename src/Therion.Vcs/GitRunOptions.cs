// How one git run behaves: background or not, network or local, whether it may ask the user, and
// where its progress goes. Plus the progress lines git writes with --progress.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Therion.Vcs;

public sealed record GitRunOptions
{
    /// <summary>A run nobody waits for (status): takes no optional locks.</summary>
    public bool Background { get; init; }

    /// <summary>Talks to a remote: no time limit (it can be cancelled), and progress lines are kept
    /// out of the error text.</summary>
    public bool Network { get; init; }

    /// <summary>May ask the user (sign-in, passphrase, host key) through the askpass bridge. A run that
    /// may not fails at once where it would have asked.</summary>
    public bool Interactive { get; init; } = true;

    /// <summary>Overrides the default limit (30 s for a local command, none for a network one).</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>Receives git's progress (with <c>--progress</c>).</summary>
    public IProgress<GitProgress>? Progress { get; init; }

    public static GitRunOptions Local { get; } = new();
    public static GitRunOptions NetworkInteractive { get; } = new() { Network = true };
}

/// <summary>Where the askpass bridge is: the server, the helper program git runs, and the session that
/// keeps an operation from asking twice (null: every question is shown).</summary>
public sealed record AskpassSetup(AskpassServer Server, string HelperPath, AskpassSession? Session = null)
{
    /// <summary>The helper's file name on this platform.</summary>
    public static string HelperFileName => OperatingSystem.IsWindows() ? "thide-askpass.exe" : "thide-askpass";
}

/// <summary>One progress line of a network command, e.g. "Receiving objects: 45% (9/20)".</summary>
/// <param name="Stage">The stage as git names it (in the user's language).</param>
/// <param name="Percent">0–100.</param>
public sealed record GitProgress(string Stage, int Percent)
{
    // "Receiving objects:  45% (9/20), 1.2 MiB | 2 MiB/s" and "remote: Counting objects: 100% (3/3), done."
    private static readonly Regex Line = new(@"^\s*(?:remote:\s*)?(?<stage>[^:\r\n]{1,60}):\s+(?<pct>\d{1,3})%\s+\(\d+/\d+\)",
        RegexOptions.CultureInvariant);

    public static GitProgress? TryParse(string line)
    {
        var m = Line.Match(line);
        if (!m.Success) return null;
        var pct = int.Parse(m.Groups["pct"].Value, CultureInfo.InvariantCulture);
        return new GitProgress(m.Groups["stage"].Value.Trim(), Math.Clamp(pct, 0, 100));
    }

    /// <summary>The first line of the notice OpenSSH 10 prints when the server offers no post-quantum key
    /// exchange; the two lines after it start with "**" too.</summary>
    internal const string PostQuantumWarning = "** WARNING: connection is not using a post-quantum key exchange";

    /// <summary>
    /// Git's error text without its progress lines and without ssh's post-quantum key exchange notice
    /// (a warning about the server, not about what failed), so what is left reads as a message. For
    /// display only: nothing decides anything from this text.
    /// </summary>
    public static string StripProgress(string error)
    {
        var sb = new StringBuilder();
        int noticeLines = 0;
        foreach (var line in error.Replace("\r\n", "\n").Split('\n', '\r'))
        {
            if (line.StartsWith(PostQuantumWarning, StringComparison.Ordinal)) { noticeLines = 2; continue; }
            if (noticeLines > 0 && line.StartsWith("**", StringComparison.Ordinal)) { noticeLines--; continue; }
            if (line.Trim().Length == 0) continue;
            noticeLines = 0;
            if (TryParse(line) is null) sb.AppendLine(line);
        }
        return sb.ToString();
    }
}
