// Mainline Preview: new passages. The legs the shown "what changed" report (or the last Sync) added are
// drawn again over the sketch, thick, in the diff palette's added color; removed legs dashed in its
// removed color, where the sketch still has both of their stations. Legs are matched by station name
// (Therion.Workspace.History's PassageHighlight), so a leg drawn under another root survey is found too.
// The switch is shared with the 3D viewer.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using Therion.Workspace.History;
using ThIDE.Resources;
using ThIDE.Services;

namespace ThIDE.ViewModels;

/// <summary>A new (or removed) leg to draw over the sketch, in world coordinates.</summary>
public sealed record PassageSegment(double X1, double Y1, double X2, double Y2, bool Added);

public sealed partial class LivePreviewViewModel
{
    private IPassageHighlightService? _highlight;
    private bool _syncingHighlight;

    /// <summary>New passages drawn over the sketch; empty when the highlight is off.</summary>
    [ObservableProperty] private IReadOnlyList<PassageSegment> _passageSegments = Array.Empty<PassageSegment>();
    [ObservableProperty] private bool _highlightOn;
    [ObservableProperty] private string _highlightLegend = "";
    [ObservableProperty] private bool _hasHighlight;
    [ObservableProperty] private bool _showRemovedHighlight;
    [ObservableProperty] private IBrush _highlightAddedBrush = Brushes.Transparent;
    [ObservableProperty] private IBrush _highlightRemovedBrush = Brushes.Transparent;

    /// <summary>The highlight can be offered (a service behind it; none in dialogs' previews).</summary>
    public bool CanHighlight => _highlight is not null;

    /// <summary>Connects the new-passage highlight; called once, from the constructor.</summary>
    private void AttachHighlight(IPassageHighlightService? highlight)
    {
        _highlight = highlight;
        if (highlight is null) return;
        highlight.Changed += (_, _) => OnUi(OnHighlightChanged);
        OnHighlightChanged();
    }

    private void OnHighlightChanged()
    {
        if (_highlight is null) return;
        _syncingHighlight = true;
        try { HighlightOn = _highlight.IsOn; }
        finally { _syncingHighlight = false; }
        HasHighlight = _highlight.Legs.Count > 0;
        ShowRemovedHighlight = _highlight.ShowRemoved && _highlight.Legs.Any(l => !l.IsAdded);
        HighlightLegend = HasHighlight ? _highlight.Legend : "";
        var palette = PassageColors.For(PassageColors.DarkTheme(), PassageColors.HighContrast());
        HighlightAddedBrush = new ImmutableSolidColorBrush(palette.Added);
        HighlightRemovedBrush = new ImmutableSolidColorBrush(palette.Removed);
        RefreshPassages();
    }

    partial void OnHighlightOnChanged(bool value)
    {
        if (_syncingHighlight || _highlight is null) return;
        if (!value)
        {
            _highlight.IsOn = false;
            return;
        }
        _ = TurnHighlightOnAsync();
    }

    private async System.Threading.Tasks.Task TurnHighlightOnAsync()
    {
        if (_highlight is null) return;
        if (!await _highlight.TurnOnAsync().ConfigureAwait(true))
        {
            _syncingHighlight = true;
            try { HighlightOn = false; }
            finally { _syncingHighlight = false; }
            Status = Tr.Get("Passages_NothingToShow");
        }
    }

    partial void OnSegmentsChanged(IReadOnlyList<SketchSegment> value) => RefreshPassages();

    private void RefreshPassages() =>
        PassageSegments = _highlight is { IsOn: true } h
            ? PassagesFor(Segments, h.Legs, h.ShowRemoved)
            : Array.Empty<PassageSegment>();

    /// <summary>
    /// The new legs among the <paramref name="drawn"/> ones, and the removed legs whose two stations
    /// the sketch still has (with <paramref name="showRemoved"/>). Pure (unit-tested).
    /// </summary>
    internal static IReadOnlyList<PassageSegment> PassagesFor(IReadOnlyList<SketchSegment> drawn, IReadOnlyList<HighlightLeg> legs, bool showRemoved)
    {
        if (drawn.Count == 0 || legs.Count == 0) return Array.Empty<PassageSegment>();
        var result = new List<PassageSegment>();
        var added = legs.Where(l => l.IsAdded).ToList();
        if (added.Count > 0)
            foreach (var (i, _) in PassageHighlight.Match([.. drawn.Select(s => (s.FromName, s.ToName))], added))
                result.Add(new PassageSegment(drawn[i].X1, drawn[i].Y1, drawn[i].X2, drawn[i].Y2, true));
        if (showRemoved && legs.Any(l => !l.IsAdded))
        {
            // where each station is drawn: exact names first, then a name under another root survey
            var at = new Dictionary<string, (double X, double Y)>(StringComparer.Ordinal);
            foreach (var s in drawn)
            {
                at.TryAdd(s.FromName, (s.X1, s.Y1));
                at.TryAdd(s.ToName, (s.X2, s.Y2));
            }
            (double X, double Y)? Where(string name)
            {
                if (at.TryGetValue(name, out var p)) return p;
                foreach (var (key, value) in at)
                    if (PassageHighlight.SameStation(key, name)) return value;
                return null;
            }
            foreach (var leg in legs.Where(l => !l.IsAdded))
                if (Where(PassageHighlight.ModelName(leg.From)) is { } a && Where(PassageHighlight.ModelName(leg.To)) is { } b)
                    result.Add(new PassageSegment(a.X, a.Y, b.X, b.Y, false));
        }
        return result;
    }
}
