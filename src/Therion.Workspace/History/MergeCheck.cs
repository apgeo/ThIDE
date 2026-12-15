// The last word on a survey file whose merge conflicts were combined (both sides' additions): parsed and
// bound again, it must not have more errors or warnings of any kind than the two sides bring in between
// them. Counted per diagnostic code and severity, since lines moved: a side's own findings may come along
// (mine's and theirs', less the common ancestor's), nothing more.

using System.Collections.Immutable;
using Therion.Core;
using Therion.Semantics;
using Therion.Syntax;
using Therion.Workspace.Editing;

namespace Therion.Workspace.History;

public static class MergeCheck
{
    /// <summary>
    /// The finding for a version that could not be read at all. It only makes the check refuse; it is never
    /// shown (the caller reports the refusal in its own words), so it has no message template.
    /// </summary>
    public const string ReadFailedCode = "TH_MERGE_READ";

    /// <summary>
    /// The kinds of error or warning <paramref name="combined"/> has more of than mine and theirs bring
    /// (each counted against mine + theirs − ancestor); empty when the combined file is acceptable.
    /// Texts are decoded the way the editor reads them.
    /// </summary>
    public static IReadOnlyList<Diagnostic> NewDiagnostics(string path, byte[] combined, byte[]? ancestor, byte[]? mine, byte[]? theirs)
    {
        string? Text(byte[]? bytes) => bytes is null ? null : SourceFileIo.Read(path, bytes).Text;
        return NewDiagnostics(path, Text(combined)!, Text(ancestor), Text(mine), Text(theirs));
    }

    /// <inheritdoc cref="NewDiagnostics(string, byte[], byte[], byte[], byte[])"/>
    public static IReadOnlyList<Diagnostic> NewDiagnostics(string path, string combined, string? ancestor, string? mine, string? theirs)
    {
        var after = Findings(path, combined);
        var allowed = Counts(Findings(path, mine)).ToDictionary(x => x.Key, x => x.Value);
        foreach (var (k, n) in Counts(Findings(path, theirs))) allowed[k] = allowed.GetValueOrDefault(k) + n;
        foreach (var (k, n) in Counts(Findings(path, ancestor))) allowed[k] = allowed.GetValueOrDefault(k) - n;

        var result = new List<Diagnostic>();
        foreach (var group in after.GroupBy(Key))
        {
            int extra = group.Count() - Math.Max(0, allowed.GetValueOrDefault(group.Key));
            if (extra > 0) result.AddRange(group.Take(extra));
        }
        return result;
    }

    /// <summary>Whether the combined bytes are acceptable (<see cref="NewDiagnostics(string, byte[], byte[], byte[], byte[])"/> is empty).</summary>
    public static bool Accept(string path, byte[] combined, byte[]? ancestor, byte[]? mine, byte[]? theirs) =>
        NewDiagnostics(path, combined, ancestor, mine, theirs).Count == 0;

    private static (string Code, DiagnosticSeverity Severity) Key(Diagnostic d) => (d.Code, d.Severity);

    private static Dictionary<(string, DiagnosticSeverity), int> Counts(ImmutableArray<Diagnostic> diagnostics) =>
        diagnostics.GroupBy(Key).ToDictionary(g => g.Key, g => g.Count());

    /// <summary>The errors and warnings of one version of a survey file, conflict markers included.</summary>
    private static ImmutableArray<Diagnostic> Findings(string path, string? text)
    {
        if (text is null) return [];
        try
        {
            var parsed = new ThParser().Parse(path, text);
            var all = parsed.Diagnostics;
            if (parsed.Value is not null) all = all.AddRange(new SemanticBinder().Bind(parsed.Value, buildOccurrences: false).Diagnostics);
            all = ConflictMarkerScanner.WithConflictDiagnostics(all, text, path);
            return [.. all.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)];
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return [Diagnostic.Create(ReadFailedCode, DiagnosticSeverity.Error, ex.Message, default)];
        }
    }
}
