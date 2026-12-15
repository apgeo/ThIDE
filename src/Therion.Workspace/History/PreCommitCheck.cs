// The check before a commit: ThIDE's own diagnostics over the whole project (each file's parse and
// binding findings, the cross-file references and the project analysis: loops, blunders, collisions,
// dangling references), kept to the errors and warnings that point into the files being committed.
// Findings elsewhere are only counted: they are not this commit's doing.

using System.Collections.Immutable;
using Therion.Core;
using Therion.Semantics;
using Therion.Workspace.Editing;

namespace Therion.Workspace.History;

/// <param name="Errors">Errors in the committed files, by file and line.</param>
/// <param name="Warnings">Warnings in the committed files, by file and line.</param>
/// <param name="ErrorsElsewhere">Errors in other files, or in none.</param>
/// <param name="AnalysisFailed">The cross-file analysis threw; only the per-file findings were checked.</param>
public sealed record PreCommitResult(
    ImmutableArray<Diagnostic> Errors,
    ImmutableArray<Diagnostic> Warnings,
    int ErrorsElsewhere,
    int WarningsElsewhere,
    bool AnalysisFailed = false)
{
    public bool HasErrors => !Errors.IsEmpty;

    /// <summary>Nothing to show before committing.</summary>
    public bool IsClean => Errors.IsEmpty && Warnings.IsEmpty;
}

public static class PreCommitCheck
{
    /// <summary>
    /// Runs the diagnostics over <paramref name="model"/> and keeps those in <paramref name="committedFiles"/>
    /// (full paths). <paramref name="extra"/> adds findings the caller already has, such as its own rules.
    /// </summary>
    public static PreCommitResult Run(
        WorkspaceSemanticModel model,
        IEnumerable<string> committedFiles,
        ProjectDiagnosticOptions? options = null,
        IEnumerable<Diagnostic>? extra = null,
        Func<string, bool>? fileExists = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        var all = new List<Diagnostic>(model.Diagnostics);
        foreach (var file in model.PerFile.Values) all.AddRange(model.ValidateEquateReferences(file));
        bool failed = false;
        try { all.AddRange(ProjectDiagnostics.Analyze(model, options, fileExists ?? File.Exists)); }
        catch (Exception) { failed = true; }   // as the CLI and the app: the per-file findings still stand
        if (extra is not null) all.AddRange(extra);
        return Filter(all, committedFiles) with { AnalysisFailed = failed };
    }

    /// <summary>Splits <paramref name="diagnostics"/> into the errors and warnings in <paramref name="committedFiles"/> and counts of the rest.</summary>
    public static PreCommitResult Filter(IEnumerable<Diagnostic> diagnostics, IEnumerable<string> committedFiles)
    {
        var files = new HashSet<string>(committedFiles.Select(FilePaths.Full), FilePaths.Comparer);
        var seen = new HashSet<(string, DiagnosticSeverity, string, SourceSpan)>();
        var errors = new List<Diagnostic>();
        var warnings = new List<Diagnostic>();
        int errorsElsewhere = 0, warningsElsewhere = 0;
        foreach (var d in diagnostics)
        {
            if (d.Severity is not (DiagnosticSeverity.Error or DiagnosticSeverity.Warning)) continue;
            if (!seen.Add((d.Code.Value, d.Severity, d.Message, d.Span))) continue;
            bool mine = !string.IsNullOrEmpty(d.Span.FilePath) && files.Contains(FilePaths.Full(d.Span.FilePath));
            switch (d.Severity, mine)
            {
                case (DiagnosticSeverity.Error, true): errors.Add(d); break;
                case (DiagnosticSeverity.Warning, true): warnings.Add(d); break;
                case (DiagnosticSeverity.Error, false): errorsElsewhere++; break;
                default: warningsElsewhere++; break;
            }
        }
        return new PreCommitResult(Sort(errors), Sort(warnings), errorsElsewhere, warningsElsewhere);

        static ImmutableArray<Diagnostic> Sort(List<Diagnostic> list) =>
        [
            .. list.OrderBy(d => d.Span.FilePath, StringComparer.Ordinal)
                .ThenBy(d => d.Span.Start.Line).ThenBy(d => d.Span.Start.Column)
        ];
    }
}
