// document outline / symbol tree. Builds a live nested tree of the active document's
// block structure (survey → centreline → scrap → line/area, plus map/group/surface/layout) from
// its text, with click-to-navigate and a filter box. Tracks the active document via IDocumentService.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Therion.Core;
using Therion.Workspace.Editing;
using ThIDE.Editor;
using ThIDE.Services;

namespace ThIDE.ViewModels;

/// <summary>One node in the document outline tree (a block: survey, centreline, scrap, …).</summary>
public sealed partial class OutlineNode : ObservableObject
{
    [ObservableProperty] private string _title;
    public string Kind { get; }   // canonical block keyword (drives the glyph)
    /// <summary>1-based line of the opener; moves when lines are added or removed above it.</summary>
    [ObservableProperty] private int _line;
    /// <summary>Whether the row is unfolded; it starts so except where <see cref="OutlineViewModel.FoldLarge"/> folds it.</summary>
    [ObservableProperty] private bool _isExpanded = true;
    public string Glyph { get; }
    public ObservableCollection<OutlineNode> Children { get; } = new();

    public OutlineNode(string title, string kind, int line)
    {
        _title = title;
        Kind = kind;
        _line = line;
        Glyph = GlyphFor(kind);
    }

    private static string GlyphFor(string kind) => kind switch
    {
        "survey"     => "▣",
        "centreline" => "↘",
        "scrap"      => "◇",
        "map"        => "▦",
        "line"       => "／",
        "area"       => "▨",
        "surface"    => "≋",
        "group"      => "❏",
        "layout"     => "⚙",
        "station"    => "∘",
        _            => "•",
    };
}

public sealed partial class OutlineViewModel : ObservableObject
{
    private readonly IDocumentService? _documents;
    private string? _currentFile;
    private (string Filter, bool Stations) _shownWith = (string.Empty, false);

    /// <summary>How many rows a file may show unfolded when it is opened; laying out thousands takes seconds.</summary>
    internal const int MaxUnfoldedRows = 500;

    public ObservableCollection<OutlineNode> Roots { get; } = new();

    [ObservableProperty] private string _filter = string.Empty;
    [ObservableProperty] private bool _isEmpty = true;
    /// <summary>#1: also list survey stations under each centreline (off by default — verbose).</summary>
    [ObservableProperty] private bool _includeStations;

    /// <summary>Two-way bound to the tree's selection; a click reveals, a double-click navigates — selecting with the arrow keys does neither.</summary>
    [ObservableProperty] private OutlineNode? _selectedNode;

    public OutlineViewModel() { Gate = new RefreshGate(Rebuild).Named("Outline"); } // design-time

    public OutlineViewModel(IDocumentService documents)
    {
        _documents = documents;
        Gate = new RefreshGate(Rebuild).Named("Outline");
        // DocumentChanged alone is enough: SetActive always raises it right after
        // ActiveDocumentChanged, so subscribing to both rebuilt the outline twice per tab switch.
        // The tree is rebuilt only while the Outline is shown (else when it is next shown).
        _documents.DocumentChanged += (_, _) => Gate.Request();
        Gate.RefreshNow();
    }

    /// <summary>Holds rebuilds while the panel is not shown (the view reports it).</summary>
    public RefreshGate Gate { get; }

    partial void OnFilterChanged(string value) => Gate.Request();
    partial void OnIncludeStationsChanged(bool value) => Gate.Request();

    private void Rebuild()
    {
        var doc = _documents?.Active;
        bool sameFile = _currentFile is not null && doc is not null && FilePaths.Same(_currentFile, doc.FilePath);
        _currentFile = doc?.FilePath;
        if (doc is null || string.IsNullOrEmpty(doc.DocumentText)) { Roots.Clear(); IsEmpty = true; return; }

        var tree = BuildTree(doc.DocumentText, IncludeStations);
        if (!string.IsNullOrWhiteSpace(Filter)) tree = Prune(tree, Filter.Trim());
        FoldLarge(tree, MaxUnfoldedRows);
        if (!sameFile) Roots.Clear();
        // An edit keeps what the reader folded; another filter is another list, folded as if just opened.
        var with = (Filter.Trim(), IncludeStations);
        Merge(Roots, tree, refold: with != _shownWith);
        _shownWith = with;
        IsEmpty = Roots.Count == 0;
    }

    /// <summary>
    /// Unfolds the tree level by level for as long as at most <paramref name="maxRows"/> rows show, and
    /// folds the levels below. A smaller tree is unfolded whole.
    /// </summary>
    internal static void FoldLarge(IReadOnlyList<OutlineNode> tree, int maxRows)
    {
        int rows = tree.Count;
        bool unfold = true;
        for (var level = tree.ToList(); level.Count > 0; level = level.SelectMany(n => n.Children).ToList())
        {
            rows += level.Sum(n => n.Children.Count);
            unfold &= rows <= maxRows;
            foreach (var node in level) node.IsExpanded = unfold;
        }
    }

    /// <summary>
    /// Makes <paramref name="shown"/> equal to <paramref name="wanted"/>, keeping the nodes that are still
    /// there. The tree view lays out a row for every unfolded node, so replacing them all after each edit
    /// or save froze the window for seconds on a sketch of thousands of lines. Kept nodes stay folded or
    /// unfolded as they are, unless <paramref name="refold"/> asks for the folding of the wanted tree.
    /// </summary>
    internal static void Merge(ObservableCollection<OutlineNode> shown, IReadOnlyList<OutlineNode> wanted, bool refold = false)
    {
        static bool Same(OutlineNode a, OutlineNode b) => a.Kind == b.Kind && a.Title == b.Title;
        void Update(OutlineNode kept, OutlineNode now)
        {
            kept.Title = now.Title;
            kept.Line = now.Line;
            // Folded before its rows come and unfolded after, so rows are not laid out only to be hidden.
            if (refold && !now.IsExpanded) kept.IsExpanded = false;
            Merge(kept.Children, now.Children, refold);
            if (refold && now.IsExpanded) kept.IsExpanded = true;
        }

        int head = 0;
        while (head < shown.Count && head < wanted.Count && Same(shown[head], wanted[head])) { Update(shown[head], wanted[head]); head++; }
        int tail = 0;
        while (tail < shown.Count - head && tail < wanted.Count - head && Same(shown[^(tail + 1)], wanted[^(tail + 1)]))
        {
            Update(shown[^(tail + 1)], wanted[^(tail + 1)]);
            tail++;
        }
        // As many blocks of the same kinds as before: they were renamed, and stay folded as they are.
        int middle = wanted.Count - tail - head;
        if (shown.Count - tail - head == middle
            && Enumerable.Range(head, middle).All(i => shown[i].Kind == wanted[i].Kind))
        {
            for (int i = head; i < head + middle; i++) Update(shown[i], wanted[i]);
            return;
        }
        for (int i = shown.Count - tail - 1; i >= head; i--) shown.RemoveAt(i);
        for (int i = head; i < wanted.Count - tail; i++) shown.Insert(i, wanted[i]);
    }

    // Centreline sub-commands that are NOT survey-data rows (so the rest are treated as shots).
    private static readonly HashSet<string> CentrelineKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "data", "units", "calibrate", "sd", "grade", "declination", "instrument", "infer", "team",
        "date", "explo-date", "explo-team", "flags", "shotattr", "station", "fix", "equate", "extend", "break",
        "group", "endgroup", "mark", "walls", "vthreshold", "cs", "copyright", "attr", "count",
        "station-names", "centreline", "centerline", "endcentreline", "endcenterline",
    };
    private static readonly string[] DefaultDataCols = { "from", "to", "length", "compass", "clino" };

    internal static List<OutlineNode> BuildTree(string text, bool includeStations)
    {
        var roots = new List<OutlineNode>();
        var stack = new Stack<OutlineNode>();

        // Station context for the innermost centreline (centrelines are not normally nested).
        OutlineNode? centreline = null;
        string[] cols = DefaultDataCols;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        int lineNo = 0;
        foreach (var line in SplitLines(text))
        {
            lineNo++;
            var fw = TherionBlocks.FirstWord(line);
            if (fw.Length == 0) continue;

            if (TherionBlocks.IsBlockOpenerLine(line, out var type))
            {
                var node = new OutlineNode(LabelFor(type, line), type, lineNo);
                if (stack.Count > 0) stack.Peek().Children.Add(node);
                else roots.Add(node);
                stack.Push(node);
                if (type == "centreline") { centreline = node; cols = DefaultDataCols; seen.Clear(); }
            }
            else if (TherionBlocks.CloserType(fw) is { } ctype)
            {
                while (stack.Count > 0 && stack.Peek().Kind != ctype) stack.Pop();
                if (stack.Count > 0) stack.Pop();
                if (ctype == "centreline") centreline = null;
            }
            else if (includeStations && centreline is not null && !fw.StartsWith('#'))
            {
                AddStationsFromLine(line, fw, lineNo, centreline, seen, ref cols);
            }
        }
        return roots;
    }

    /// <summary>Extracts station names from a centreline line (data row, or station/fix/equate) (#1).</summary>
    private static void AddStationsFromLine(string line, string firstWord, int lineNo,
        OutlineNode centreline, HashSet<string> seen, ref string[] cols)
    {
        var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var fw = firstWord.ToLowerInvariant();

        if (fw == "data")
        {
            // "data <style> col1 col2 …" — record the column order (stations are from/to/station).
            if (tokens.Length >= 3) cols = tokens[2..].Select(t => t.ToLowerInvariant()).ToArray();
            return;
        }
        if (fw is "station" or "fix") { if (tokens.Length >= 2) Add(tokens[1]); return; }
        if (fw == "equate") { for (int i = 1; i < tokens.Length; i++) Add(tokens[i]); return; }
        if (CentrelineKeywords.Contains(fw)) return;   // another sub-command, not a shot

        // A survey-data row: pick the tokens at the station columns of the active data format.
        for (int i = 0; i < cols.Length && i < tokens.Length; i++)
            if (cols[i] is "from" or "to" or "station") Add(tokens[i]);

        void Add(string raw)
        {
            var name = raw.Trim();
            if (name.Length == 0 || name == "-" || name == "." || !IsStationToken(name)) return;
            if (seen.Add(name)) centreline.Children.Add(new OutlineNode(name, "station", lineNo));
        }
    }

    private static bool IsStationToken(string s)
    {
        foreach (var c in s)
            if (!(char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or '@')) return false;
        return true;
    }

    /// <summary>Navigates the editor to the node's source line and focuses it (double-click from the tree, #1).</summary>
    public void NavigateToNode(OutlineNode? node)
    {
        if (node is null || _documents is null || NodeSpan(node) is not { } span) return;
        _ = _documents.NavigateToSpanAsync(span);
    }

    /// <summary>
    /// Single click: shows the node's line in the editor without taking focus from the tree, so the
    /// outline can be browsed with the keyboard. The outline always describes the active document,
    /// so the reveal goes straight to it; a stale tree falls back to an ordinary navigation.
    /// </summary>
    public void RevealNode(OutlineNode? node)
    {
        if (node is null || _documents is null || NodeSpan(node) is not { } span) return;
        if (_documents.Active is { } doc && FilePaths.Same(doc.FilePath, span.FilePath))
            doc.RequestScrollTo(span, focus: false);
        else
            _ = _documents.NavigateToSpanAsync(span);
    }

    private SourceSpan? NodeSpan(OutlineNode node)
    {
        if (string.IsNullOrEmpty(_currentFile)) return null;
        var loc = new SourceLocation(node.Line, 1);
        // Length must be > 0: NavigateToSpanAsync and ScrollTo both ignore IsEmpty (zero-length)
        // spans, which is why the double-click previously did nothing. Start.Line drives the jump.
        return new SourceSpan(_currentFile!, loc, loc, 0, 1);
    }

    private static List<OutlineNode> Prune(List<OutlineNode> nodes, string filter)
    {
        var result = new List<OutlineNode>();
        foreach (var n in nodes)
        {
            var keptChildren = Prune(n.Children.ToList(), filter);
            bool selfMatch = n.Title.Contains(filter, StringComparison.OrdinalIgnoreCase);
            if (selfMatch || keptChildren.Count > 0)
            {
                var clone = new OutlineNode(n.Title, n.Kind, n.Line);
                foreach (var c in keptChildren) clone.Children.Add(c);
                result.Add(clone);
            }
        }
        return result;
    }

    private static string LabelFor(string type, string line)
    {
        var parts = line.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && !parts[1].StartsWith('-')
            ? $"{type} {parts[1]}"
            : type;
    }

    private static IEnumerable<string> SplitLines(string text)
    {
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n') { yield return text.Substring(start, i - start); start = i + 1; }
        }
        yield return text.Substring(start);
    }
}
