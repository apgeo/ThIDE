// Tests that run the real git: skipped, with a message, on a machine without git.

namespace Therion.Vcs.Tests;

public sealed class GitFactAttribute : FactAttribute
{
    public GitFactAttribute()
    {
        if (RealGit.Executable is null) Skip = "git was not found on PATH; the tests that run real git are skipped.";
    }
}

internal static class RealGit
{
    private static readonly Lazy<string?> Found = new(() =>
    {
        var name = OperatingSystem.IsWindows() ? "git.exe" : "git";
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir) || !System.IO.Path.IsPathFullyQualified(dir)) continue;
            var full = System.IO.Path.Combine(dir, name);
            if (File.Exists(full)) return full;
        }
        return null;
    });

    public static string? Executable => Found.Value;
}
