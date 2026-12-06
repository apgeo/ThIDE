// The oldest git ThIDE works with. Porcelain v2 status needs 2.11 and --no-optional-locks 2.15; 2.25
// (January 2020) is what ThIDE is tested against, and what every supported OS ships or offers.

using System.Globalization;
using System.Text.RegularExpressions;

namespace Therion.Vcs;

public static class GitVersion
{
    public static Version Minimum { get; } = new(2, 25);

    /// <summary>The version in a <c>git --version</c> line or a bare version ("2.45.1.windows.1" reads as 2.45.1).</summary>
    public static Version? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = Regex.Match(text, @"(\d+)\.(\d+)(?:\.(\d+))?");
        if (!m.Success) return null;
        int Part(int i) => m.Groups[i].Success ? int.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture) : 0;
        try { return new Version(Part(1), Part(2), Part(3)); }
        catch (OverflowException) { return null; }
    }

    /// <summary>False only when the version is known and older than <see cref="Minimum"/>: a git
    /// whose version could not be read is given the benefit of the doubt.</summary>
    public static bool IsSupported(string? text) => TryParse(text) is not { } v || v >= Minimum;
}
