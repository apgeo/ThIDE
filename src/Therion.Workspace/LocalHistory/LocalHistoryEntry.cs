using System.Text.Json;
using System.Text.Json.Serialization;
using Therion.Workspace.Editing;

namespace Therion.Workspace.LocalHistory;

/// <summary>One line of a project's local history: what a file held at a moment, or that it was deleted.</summary>
/// <param name="Path">Relative to the project folder with '/', or a full path for a file outside it.</param>
/// <param name="Hash">SHA-256 of the content (lowercase hex); null when the file was deleted.</param>
/// <param name="Size">The content's length in bytes.</param>
/// <param name="Stored">What the content takes in the history, compressed.</param>
/// <param name="Before">True for what was on disk before <paramref name="Cause"/> changed the file; false for what it left.</param>
public sealed record LocalHistoryEntry(
    string Id, DateTimeOffset Time, string Path, string? Hash, long Size, long Stored, FileChangeCause Cause, bool Before)
{
    [JsonIgnore] public bool IsDeletion => Hash is null;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    internal string ToLine() => JsonSerializer.Serialize(this, Json);

    /// <summary>The entry a line holds, or null when the line is damaged (cut short by a crash, or not ours).</summary>
    internal static LocalHistoryEntry? FromLine(ReadOnlySpan<byte> line)
    {
        try
        {
            var e = JsonSerializer.Deserialize<LocalHistoryEntry>(line, Json);
            return e is { Id.Length: > 0, Path.Length: > 0 } && (e.Hash is null || IsHash(e.Hash)) ? e : null;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { return null; }
    }

    // The hash becomes a file name: nothing but a digest may.
    private static bool IsHash(string s) => s.Length == 64 && s.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}

/// <summary>Content to add to a history.</summary>
/// <param name="Content">The exact bytes; null records a deletion.</param>
public sealed record LocalHistorySnapshot(string FullPath, byte[]? Content, FileChangeCause Cause, bool Before, DateTimeOffset Time);
