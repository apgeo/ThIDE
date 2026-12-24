// The editor's whole-document passes (folds, block structure, layout regions, missing-file warnings)
// as one pure function of a text snapshot. The editor runs it on a pool thread once typing pauses and
// applies the result on the UI thread only while it still describes the text on screen.

using System;
using System.Collections.Generic;
using System.Threading;
using AvaloniaEdit.Folding;
using Therion.Core;
using Therion.Syntax;

namespace ThIDE.Editor;

internal sealed record EditorAnalysisResult(
    List<NewFolding> Folds,
    BlockStructure Blocks,
    IReadOnlyDictionary<int, EmbeddedRegion>? LayoutRegions,
    List<Diagnostic> MissingFiles);

internal static class EditorAnalysis
{
    /// <summary>
    /// Analyses <paramref name="text"/>. <paramref name="layoutRegions"/>: the file can hold a layout
    /// block (its embedded-language lines are classified). <paramref name="filePath"/>: the file the
    /// text belongs to; when null or empty the missing-file check is skipped. Throws
    /// <see cref="OperationCanceledException"/> between passes once <paramref name="cancel"/> is set.
    /// </summary>
    public static EditorAnalysisResult Compute(string text, bool layoutRegions, string? filePath,
        Func<string, bool> exists, CancellationToken cancel = default)
    {
        var lines = TextLines.Split(text);
        cancel.ThrowIfCancellationRequested();
        var folds = TherionFoldingStrategy.CreateFoldings(lines);
        cancel.ThrowIfCancellationRequested();
        var blocks = BlockStructure.Build(lines);
        cancel.ThrowIfCancellationRequested();
        var regions = layoutRegions ? LayoutRegionScanner.Scan(lines) : null;
        cancel.ThrowIfCancellationRequested();
        var missing = string.IsNullOrEmpty(filePath)
            ? new List<Diagnostic>()
            : MissingFileScan.Scan(lines, filePath, exists);
        return new EditorAnalysisResult(folds, blocks, regions, missing);
    }

    /// <summary>
    /// <see cref="Compute"/> for a pool thread: a cancelled run gives (null, null); a pass that throws
    /// gives (null, the error) instead of faulting the task unseen.
    /// </summary>
    public static (EditorAnalysisResult? Result, string? Failure) TryCompute(string text, bool layoutRegions,
        string? filePath, Func<string, bool> exists, CancellationToken cancel = default)
    {
        try { return (Compute(text, layoutRegions, filePath, exists, cancel), null); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return (null, null); }
        catch (Exception ex) { return (null, ex.GetType().Name + ": " + ex.Message); }
    }

    /// <summary>True when two layout-region maps classify the same lines the same way.</summary>
    public static bool SameRegions(IReadOnlyDictionary<int, EmbeddedRegion>? a, IReadOnlyDictionary<int, EmbeddedRegion>? b)
    {
        int ca = a?.Count ?? 0, cb = b?.Count ?? 0;
        if (ca != cb) return false;
        if (ca == 0) return true;
        foreach (var (line, region) in a!)
            if (!b!.TryGetValue(line, out var other) || other != region) return false;
        return true;
    }
}

/// <summary>
/// Decides whether a background result may still be applied: only the latest request, and only while
/// the text has not changed since the request captured it.
/// </summary>
internal sealed class StaleResultGuard
{
    private int _textVersion;
    private int _request;

    /// <summary>Bumped on every text change.</summary>
    public int TextVersion => _textVersion;

    public void TextChanged() => _textVersion++;

    /// <summary>Starts a request for the current text; any earlier request becomes stale.</summary>
    public (int Request, int TextVersion) Begin() => (++_request, _textVersion);

    /// <summary>Makes every request started so far stale (the results are no longer wanted).</summary>
    public void Invalidate() => _request++;

    public bool IsCurrent((int Request, int TextVersion) ticket) =>
        ticket.Request == _request && ticket.TextVersion == _textVersion;
}
