// trust.json: the user's answers about folders, kept in app data. Two separate answers live in it: the
// folders whose .thide automation may run, and the folders where git may run. ThIDE asks the questions
// and is the only one that writes the file; reading it and deciding whether a folder is in a list is
// here, so that every program that honours an answer matches folders the same way.

using System.Text.Json;
using System.Text.Json.Serialization;
using Therion.Workspace.Editing;

namespace Therion.Workspace;

/// <summary>What trust.json holds.</summary>
public sealed class TrustAnswers
{
    /// <summary>Folders whose project automation (hooks, tasks, macros) may run.</summary>
    public List<string> Trusted { get; set; } = [];

    /// <summary>Folders where git may run (kept beside the trust answers, but a separate answer).</summary>
    public List<string> GitAllowed { get; set; } = [];

    /// <summary>Anything else found in the file: another version of ThIDE wrote it.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; set; }
}

public static class TrustStoreFile
{
    /// <summary>The file in the user's ThIDE profile.</summary>
    public static string DefaultPath => Path.Combine(Path.GetDirectoryName(ProjectSidecar.DirectoryFor("x"))!, "trust.json");

    /// <summary>The answers in the file; no value (and no error) when there is no file. Never throws, never writes.</summary>
    public static ConfigRead<TrustAnswers> Read(string path)
    {
        var read = ProjectLocalConfig.TryReadJson<TrustAnswers>(path);
        if (read.Value is not { } answers) return read;
        answers.Trusted = Clean(answers.Trusted);
        answers.GitAllowed = Clean(answers.GitAllowed);
        return read;

        static List<string> Clean(List<string>? list) => list?.Where(t => !string.IsNullOrWhiteSpace(t)).ToList() ?? [];
    }

    /// <summary>
    /// True when <paramref name="folder"/> is one of <paramref name="folders"/>: exactly that folder, not
    /// one above or below it. The path is made absolute and compared as the file system does; a symbolic
    /// link is another path than the folder it leads to.
    /// </summary>
    public static bool Contains(IEnumerable<string> folders, string? folder)
    {
        if (string.IsNullOrEmpty(folder)) return false;
        var full = FilePaths.Full(folder);
        return folders.Any(t => FilePaths.Comparer.Equals(t, full));
    }
}
