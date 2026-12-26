// The therion.ini beside a configuration. Therion runs in the configuration's folder and reads that file
// first, so a project's own therion.ini decides which programs Therion starts (the TeX and image tools and
// their options) and which folder it empties when it ends: as much a command as a `system` line.

using System.Text;

namespace Therion.Build.Isolation;

public static class ProjectInitFile
{
    public const string FileName = "therion.ini";
    internal const string TemporaryFolder = "tmp-path";

    // Lines that name no program: everything else in a project's own ini counts as one that does.
    private static readonly HashSet<string> Harmless = new(StringComparer.Ordinal)
    {
        "cs-def", "cs-trans", "encoding-default", "encoding-sql", "language", "loop-closure", "proj-missing-grid",
        "source-path", "tex-refs-registers", "text", "units",
    };

    /// <summary>
    /// The lines of the therion.ini beside <paramref name="entryPoint"/> (a configuration or a survey file
    /// given to Therion) that name programs or their options, or the temporary folder, which Therion deletes
    /// with everything in it. Empty when there is no such file, or it cannot be read.
    /// </summary>
    public static IReadOnlyList<string> CommandsBeside(string entryPoint)
    {
        var path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(entryPoint))!, FileName);
        string text;
        try
        {
            if (!File.Exists(path)) return [];
            text = File.ReadAllText(path, Encoding.Latin1);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
        return [.. TherionCommandLines.Read(text)
            .Where(l => CommandOf(l) is var c && (c == TemporaryFolder || NamesProgram(c)))
            .Select(l => IsolatedProject.Shown(l.Text))];
    }

    internal static bool NamesProgram(string command) => command.Length > 0 && !Harmless.Contains(command);

    /// <summary>The ini is split as arguments from the first word on, so a quoted command counts too.</summary>
    internal static string CommandOf(TherionCommandLine line)
    {
        var words = TherionCommandLines.SplitArguments(line.Text.Replace(TherionCommandLines.Bom, ""));
        return words.Count > 0 ? words[0] : "";
    }
}
