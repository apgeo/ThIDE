// 3D viewer: new passages. The legs the shown "what changed" report (or the last Sync) added are drawn
// over the model in the diff palette's added color, removed legs dashed in its removed color, over a dark
// halo; the viewer page draws them (cvSetHighlight) and says how many the model has, so the status can
// tell when the model is older than the change. "Show in 3D" on a report row frames those legs
// (cvFocusLegs). The page's background is always dark, so its colors are the dark (or high-contrast) ones.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using Therion.Workspace.History;
using ThIDE.Editor;
using ThIDE.Resources;
using ThIDE.Services;

namespace ThIDE.ViewModels;

public sealed partial class Model3DViewerViewModel
{
    private IPassageHighlightService? _highlight;
    private PassageFocus? _pendingFocus;    // "Show in 3D" for legs, waiting for the page and its model
    private bool _syncingHighlight;         // the toggle follows the service without asking it back
    private string? _highlightProject;      // the project the highlight belongs to (its thconfig)

    /// <summary>New passages are drawn (the toolbar toggle; shared with the Mainline Preview).</summary>
    [ObservableProperty] private bool _highlightOn;
    /// <summary>"12 new legs, 84.3 m · 2 removed"; empty with nothing to highlight.</summary>
    [ObservableProperty] private string _highlightLegend = "";
    [ObservableProperty] private bool _hasHighlight;
    [ObservableProperty] private bool _showRemovedHighlight;
    [ObservableProperty] private IBrush _highlightAddedBrush = Brushes.Transparent;
    [ObservableProperty] private IBrush _highlightRemovedBrush = Brushes.Transparent;

    /// <summary>The highlight can be offered: a service behind it (absent at design time and in some tests).</summary>
    public bool CanHighlight => _highlight is not null;

    /// <summary>Raised when the shell should show this panel (to frame new passages).</summary>
    public event EventHandler? ShowRequested;

    /// <summary>Connects the new-passage highlight; called once, from the constructor.</summary>
    private void AttachHighlight(IPassageHighlightService? highlight)
    {
        _highlight = highlight;
        if (highlight is null) return;
        highlight.Changed += (_, _) => ProjectFormat.OnUi(OnHighlightChanged);
        highlight.FocusRequested += (_, focus) => ProjectFormat.OnUi(() => FocusLegs(focus));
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
        var palette = Palette();
        HighlightAddedBrush = new ImmutableSolidColorBrush(palette.Added);
        HighlightRemovedBrush = new ImmutableSolidColorBrush(palette.Removed);
        SendHighlight();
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

    private static DiffPalette Palette() => PassageColors.For(darkBackground: true, PassageColors.HighContrast());

    private void SendHighlight()
    {
        if (_viewerReady && !_modelLoading) ScriptRequested?.Invoke(this, CurrentHighlightScript());
    }

    private string CurrentHighlightScript() =>
        _highlight is { IsOn: true } h ? HighlightScript(h.Legs, h.ShowRemoved, Palette()) : HighlightScript([], false, Palette());

    /// <summary>The <c>cvSetHighlight(spec)</c> call for <paramref name="legs"/>; <c>cvSetHighlight(null)</c> for none. Pure (unit-tested).</summary>
    internal static string HighlightScript(IReadOnlyList<HighlightLeg> legs, bool showRemoved, DiffPalette palette)
    {
        var drawn = legs.Where(l => l.IsAdded || showRemoved).ToList();
        if (drawn.Count == 0) return "cvSetHighlight(null)";
        var spec = new
        {
            added = PassageColors.Css(palette.Added),
            removed = PassageColors.Css(palette.Removed),
            halo = "#101010",
            legs = drawn.Select(l => new object[] { PassageHighlight.ModelName(l.From), PassageHighlight.ModelName(l.To), l.IsAdded ? 1 : 0 }),
        };
        return "cvSetHighlight(" + JsonSerializer.Serialize(spec) + ")";
    }

    /// <summary>The <c>cvFocusLegs(spec)</c> call that frames <paramref name="legs"/>. Pure (unit-tested).</summary>
    internal static string FocusScript(IReadOnlyList<HighlightLeg> legs) =>
        "cvFocusLegs(" + JsonSerializer.Serialize(new
        {
            legs = legs.Select(l => new[] { PassageHighlight.ModelName(l.From), PassageHighlight.ModelName(l.To) }),
        }) + ")";

    /// <summary>Frames <paramref name="focus"/>'s legs, once the page and a model are up.</summary>
    public void FocusLegs(PassageFocus focus)
    {
        if (focus.Legs.Count == 0) return;
        ShowRequested?.Invoke(this, EventArgs.Empty);
        if (_host is null) return;
        if (!_started) EnsureStarted();
        if (_viewerReady && !_modelLoading && HasModel) ScriptRequested?.Invoke(this, FocusScript(focus.Legs));
        else _pendingFocus = focus;
        Status = string.Format(CultureInfo.CurrentCulture, Tr.Get("M3D_Showing"), focus.Label);
    }

    /// <summary>Another project was opened: its new passages are not this one's.</summary>
    private void ForgetHighlightOfOtherProject()
    {
        var project = _session?.ActiveThconfig?.FullPath;
        if (_highlightProject is not null && !string.Equals(project, _highlightProject, StringComparison.Ordinal)) _highlight?.Clear();
        _highlightProject = project;
    }

    /// <summary>After 'loaded': the highlight for the new model, then a framing that waited for it.</summary>
    private void OnModelLoadedHighlight()
    {
        if (_highlight is null) return;
        ScriptRequested?.Invoke(this, CurrentHighlightScript());
        if (_pendingFocus is { } focus)
        {
            _pendingFocus = null;
            ScriptRequested?.Invoke(this, FocusScript(focus.Legs));
        }
    }

    /// <summary>The status for the page's "highlight" or "focused" report: how many legs the model has. Pure (unit-tested).</summary>
    internal static string HighlightStatus(int drawn, int missing) =>
        missing == 0
            ? Tr.Plural("Passages_Shown", drawn)
            : drawn == 0
                ? Tr.Plural("Passages_NoneInModel", missing)
                : Tr.Plural("Passages_SomeInModel", drawn, missing);

    private static int Int(System.Text.Json.JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Number ? v.GetInt32() : 0;
}
