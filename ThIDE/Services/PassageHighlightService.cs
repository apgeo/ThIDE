// New passages highlighted in the 3D viewer and the Mainline Preview: the legs a range of commits added
// (and those it removed, drawn dashed), from the "what changed" report (Therion.Workspace.History's
// PassageHighlight). The report shown last sets them, whether it came from a Sync ("See what changed"),
// from History or from the What changed panel; with nothing shown yet, turning the highlight on reads
// what the last Sync or Pull of this session brought in. One switch for both viewers, so they agree.
// "Show in 3D" on a report row (a survey, a team member) asks for those legs to be framed.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using Therion.Vcs;
using Therion.Workspace.History;
using ThIDE.Editor;
using ThIDE.Resources;

namespace ThIDE.Services;

/// <summary>Legs to frame in the 3D viewer, and what they are ("lower.cave", a team member's name).</summary>
public sealed record PassageFocus(IReadOnlyList<HighlightLeg> Legs, string Label);

public interface IPassageHighlightService
{
    /// <summary>The legs highlighted (added and removed); empty when none.</summary>
    IReadOnlyList<HighlightLeg> Legs { get; }
    /// <summary>What the legs are ("Brought in by the last sync", "Since 1a2b3c4").</summary>
    string Label { get; }
    /// <summary>The highlight is shown (the viewers' toggle).</summary>
    bool IsOn { get; set; }
    /// <summary>Removed legs are drawn too, dashed (a setting).</summary>
    bool ShowRemoved { get; set; }
    /// <summary>The legend: how many new legs and metres, and removed legs when they are drawn.</summary>
    string Legend { get; }
    /// <summary>Busy reading what the last sync brought in.</summary>
    bool IsLoading { get; }

    /// <summary>Raised (on the UI thread) when the legs, the switch or the colours change.</summary>
    event EventHandler? Changed;
    /// <summary>Raised to frame some legs in the 3D viewer (the shell shows it).</summary>
    event EventHandler<PassageFocus>? FocusRequested;

    /// <summary>Highlights <paramref name="legs"/>, turned on when there is something to show.</summary>
    void Set(IReadOnlyList<HighlightLeg> legs, string label);
    void Clear();
    /// <summary>Turns the highlight on; with no legs yet, reads what the last Sync or Pull brought in. False when there is nothing.</summary>
    Task<bool> TurnOnAsync();
    /// <summary>Frames <paramref name="legs"/> in the 3D viewer (and highlights them, if nothing else is).</summary>
    void Focus(IReadOnlyList<HighlightLeg> legs, string label);
}

public sealed class PassageHighlightService : IPassageHighlightService
{
    private readonly IGitSurveyService? _survey;
    private readonly IGitSyncService? _sync;
    private readonly IAppSettingsService? _settings;
    private IReadOnlyList<HighlightLeg> _legs = [];
    private bool _isOn;
    private bool _showRemoved;
    private CancellationTokenSource? _cts;

    public PassageHighlightService(IGitSurveyService? survey = null, IGitSyncService? sync = null, IAppSettingsService? settings = null)
    {
        _survey = survey;
        _sync = sync;
        _settings = settings;
        _showRemoved = settings?.Current.HighlightRemovedLegs ?? true;
        // Preferences ▸ Git can change whether removed legs are drawn
        if (settings is not null)
            settings.Changed += (_, _) =>
            {
                if (settings.Current.HighlightRemovedLegs == _showRemoved) return;
                _showRemoved = settings.Current.HighlightRemovedLegs;
                Raise();
            };
        LocProxy.Instance.PropertyChanged += (_, _) => Raise();
    }

    public IReadOnlyList<HighlightLeg> Legs => _legs;
    public string Label { get; private set; } = "";
    public bool IsLoading { get; private set; }

    public bool IsOn
    {
        get => _isOn;
        set
        {
            if (_isOn == value) return;
            _isOn = value;
            Raise();
        }
    }

    public bool ShowRemoved
    {
        get => _showRemoved;
        set
        {
            if (_showRemoved == value) return;
            _showRemoved = value;
            if (_settings is not null && _settings.Current.HighlightRemovedLegs != value)
                _settings.Update(s => s with { HighlightRemovedLegs = value });
            Raise();
        }
    }

    public string Legend => LegendFor(_legs, ShowRemoved);

    /// <summary>"12 new legs, 84.3 m · 2 removed (dashed)", in the app's language. Pure (tested).</summary>
    public static string LegendFor(IReadOnlyList<HighlightLeg> legs, bool showRemoved)
    {
        var added = legs.Where(l => l.IsAdded).ToList();
        var removed = legs.Count - added.Count;
        var text = Tr.Plural("Passages_LegendAdded", added.Count, added.Sum(l => l.Length).ToString("0.0", Tr.Culture));
        if (showRemoved && removed > 0) text += " · " + Tr.Plural("Passages_LegendRemoved", removed);
        return text;
    }

    public event EventHandler? Changed;
    public event EventHandler<PassageFocus>? FocusRequested;

    public void Set(IReadOnlyList<HighlightLeg> legs, string label)
    {
        _cts?.Cancel();
        _legs = legs ?? [];
        Label = label ?? "";
        _isOn = _legs.Count > 0;
        Raise();
    }

    public void Clear() => Set([], "");

    public async Task<bool> TurnOnAsync()
    {
        if (_legs.Count > 0)
        {
            IsOn = true;
            return true;
        }
        if (_survey is null || _sync?.LastIncoming is not { } range) return false;
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        IsLoading = true;
        Raise();
        using var logged = GitCommandLog.BeginOperation(GitOperationNames.HighlightChanges);
        try
        {
            if (await _survey.ContextAsync().ConfigureAwait(true) is not { } ctx) return false;
            var report = await _survey.BuildReportAsync(ctx, range.From, range.To, cts.Token).ConfigureAwait(true);
            if (cts.IsCancellationRequested) return false;
            Set(report.Legs, range.Title);
            return report.Legs.Length > 0;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex) when (ex is GitCommandException or GitNotAllowedException) { return false; }
        finally
        {
            if (ReferenceEquals(cts, _cts))
            {
                IsLoading = false;
                Raise();
            }
        }
    }

    public void Focus(IReadOnlyList<HighlightLeg> legs, string label)
    {
        if (legs.Count == 0) return;
        // The framed legs must show: when the highlight is off or holds other legs, it takes these.
        if (!_isOn || !legs.All(l => _legs.Contains(l))) Set(legs, label);
        FocusRequested?.Invoke(this, new PassageFocus(legs, label));
    }

    private void Raise()
    {
        if (Avalonia.Application.Current is null || Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) Changed?.Invoke(this, EventArgs.Empty);
        else Avalonia.Threading.Dispatcher.UIThread.Post(() => Changed?.Invoke(this, EventArgs.Empty));
    }
}

/// <summary>
/// The colours of highlighted passages: the diff palette's added (bluish green) and removed (vermilion)
/// hues, so a new leg reads like an added line, over a halo that sets it apart from the legs around it.
/// Never colour alone: new legs are thicker than the rest, removed ones dashed.
/// </summary>
internal static class PassageColors
{
    /// <summary>The palette for a background: the 3D viewer's is always dark.</summary>
    public static DiffPalette For(bool darkBackground, bool highContrast) =>
        highContrast ? DiffPalette.HighContrast : darkBackground ? DiffPalette.Dark : DiffPalette.Light;

    public static bool HighContrast() =>
        Avalonia.Application.Current?.PlatformSettings?.GetColorValues().ContrastPreference == Avalonia.Platform.ColorContrastPreference.High;

    public static bool DarkTheme() => Avalonia.Application.Current?.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;

    /// <summary>A colour as CSS (<c>#rrggbb</c>).</summary>
    public static string Css(Color c) => "#" + c.R.ToString("x2", CultureInfo.InvariantCulture) + c.G.ToString("x2", CultureInfo.InvariantCulture) + c.B.ToString("x2", CultureInfo.InvariantCulture);
}
