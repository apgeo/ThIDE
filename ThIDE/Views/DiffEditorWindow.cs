// The diff editor window: the older text on the left, the newer one on the right, level with each other
// (blank space where one side has lines the other has not), changed lines tinted and changed words
// marked; next / previous change (F7 / Shift+F7), an inline view (one column), and, when the right side
// is the working file, editing it there and saving (Ctrl+S) through the file's own document. The two
// sides scroll together. Logic is DiffEditorViewModel's and Therion.Vcs's DiffModel; this is the view.

using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using AvaloniaEdit;
using Therion.Vcs;
using ThIDE.Editor;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Views;

public sealed class DiffEditorWindow : Window
{
    private static readonly FontFamily EditorFont = new("Cascadia Mono,Consolas,Menlo,monospace");

    private readonly DiffEditorViewModel _vm;
    private readonly TextEditor _left;
    private readonly TextEditor _right;
    private readonly TextEditor _inline;
    private readonly DiffSide _leftSide = new(isLeft: true);
    private readonly DiffSide _rightSide = new(isLeft: false);
    private readonly DiffSpacerGenerator _leftSpacers;
    private readonly DiffSpacerGenerator _rightSpacers;
    private readonly DiffInlineRenderer _inlineRenderer = new();
    private readonly DiffInlineNumberMargin _inlineNumbers = new();
    private readonly Grid _sides;
    private readonly TextBlock _summary;
    private readonly Border _hint;
    private readonly TextBlock _hintText;
    private int[] _leftRows = [0];
    private int[] _rightRows = [0];
    private bool _syncing;
    private bool _settingRight;
    private bool _metricsKnown;

    public DiffEditorWindow(DiffEditorViewModel vm)
    {
        _vm = vm;
        Title = vm.Title;
        Width = 1100;
        Height = 700;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        AutomationProperties.SetAutomationId(this, "Diff.Window");

        _left = MakeEditor("Diff.Left", readOnly: true);
        _right = MakeEditor("Diff.Right", readOnly: !vm.IsRightEditable);
        _inline = MakeEditor("Diff.Inline", readOnly: true);
        _left.Text = vm.LeftText;
        _right.Text = vm.RightText;

        _leftSpacers = Decorate(_left, _leftSide);
        _rightSpacers = Decorate(_right, _rightSide);
        _inline.TextArea.TextView.BackgroundRenderers.Add(_inlineRenderer);
        _inlineNumbers.FontFamily = EditorFont;
        _inline.ShowLineNumbers = false;
        _inline.TextArea.LeftMargins.Insert(0, _inlineNumbers);

        // ---- toolbar ----
        _summary = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0) };
        AutomationProperties.SetAutomationId(_summary, "Diff.Summary");
        var previous = ToolButton("▲", "Diff_PreviousTip", "Diff.Previous", () => _vm.PreviousCommand.Execute(null));
        var next = ToolButton("▼", "Diff_NextTip", "Diff.Next", () => _vm.NextCommand.Execute(null));
        var inline = new ToggleButton { Content = Tr.Get("Diff_Inline"), Padding = new Thickness(8, 2), Margin = new Thickness(4, 0) };
        ToolTip.SetTip(inline, Tr.Get("Diff_InlineTip"));
        AutomationProperties.SetAutomationId(inline, "Diff.InlineToggle");
        inline.IsCheckedChanged += (_, _) => _vm.IsInline = inline.IsChecked == true;
        var save = new Button { Content = Tr.Get("Diff_Save"), Padding = new Thickness(8, 2), Margin = new Thickness(4, 0), IsVisible = vm.IsRightEditable };
        ToolTip.SetTip(save, Tr.Get("Diff_SaveTip"));
        AutomationProperties.SetAutomationId(save, "Diff.Save");
        save.Click += (_, _) => _vm.SaveCommand.Execute(null);
        var external = new Button { Content = Tr.Get("Git_Compare_External"), Padding = new Thickness(8, 2), Margin = new Thickness(4, 0) };
        ToolTip.SetTip(external, Tr.Get("Diff_ExternalTip"));
        AutomationProperties.SetAutomationId(external, "Diff.External");
        external.Click += (_, _) => _ = MainWindow.OpenExternalCompareAsync(this, _vm.Request);
        // Which program "Open in external compare" uses, always at hand.
        var program = new Button { Content = Tr.Get("Diff_CompareProgram"), Padding = new Thickness(8, 2), Margin = new Thickness(4, 0) };
        ToolTip.SetTip(program, Tr.Get("Diff_CompareProgramTip"));
        AutomationProperties.SetAutomationId(program, "Diff.CompareProgram");
        program.Click += (_, _) => _ = MainWindow.OpenPreferencesAsync(this, CompareProgramHint.PreferencesTarget);
        var close = new Button { Content = Tr.Get("Common_Close"), Padding = new Thickness(8, 2), Margin = new Thickness(4, 0) };
        AutomationProperties.SetAutomationId(close, "Diff.Close");
        close.Click += (_, _) => Close();
        var toolbar = new DockPanel { Margin = new Thickness(6, 4) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { previous, next, inline, external, program, save, close } };
        DockPanel.SetDock(buttons, Avalonia.Controls.Dock.Right);
        toolbar.Children.Add(buttons);
        toolbar.Children.Add(_summary);

        // ---- labels and editors ----
        var leftLabel = Label(vm.LeftLabel, "Diff.LeftLabel");
        var rightLabel = Label(vm.RightLabel + (vm.IsRightEditable ? "  " + Tr.Get("Diff_Editable") : ""), "Diff.RightLabel");
        _sides = new Grid { ColumnDefinitions = new ColumnDefinitions("*,4,*"), RowDefinitions = new RowDefinitions("Auto,*") };
        Place(_sides, leftLabel, 0, 0);
        Place(_sides, rightLabel, 0, 2);
        Place(_sides, _left, 1, 0);
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Background = Brushes.Gray, Opacity = 0.3 };
        Place(_sides, splitter, 1, 1);
        Place(_sides, _right, 1, 2);
        var inlinePanel = new DockPanel { IsVisible = false };
        var inlineLabel = Label(vm.LeftLabel + "  →  " + vm.RightLabel, "Diff.InlineLabel");
        DockPanel.SetDock(inlineLabel, Avalonia.Controls.Dock.Top);
        inlinePanel.Children.Add(inlineLabel);
        inlinePanel.Children.Add(_inline);

        var body = new Grid();
        body.Children.Add(_sides);
        body.Children.Add(inlinePanel);
        // ---- the one-time hint naming the other compare programs ----
        _hintText = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(_hintText, "Diff.HintText");
        var hintOpen = new Button { Content = Tr.Get("Diff_CompareProgram"), Padding = new Thickness(8, 2), Margin = new Thickness(6, 0, 0, 0) };
        AutomationProperties.SetAutomationId(hintOpen, "Diff.HintOpen");
        hintOpen.Click += (_, _) =>
        {
            _hint!.IsVisible = false;
            _ = MainWindow.OpenPreferencesAsync(this, CompareProgramHint.PreferencesTarget);
        };
        var hintClose = new Button { Content = "✕", Padding = new Thickness(6, 2), Margin = new Thickness(4, 0, 0, 0) };
        ToolTip.SetTip(hintClose, Tr.Get("Diff_HintDismissTip"));
        AutomationProperties.SetAutomationId(hintClose, "Diff.HintClose");
        AutomationProperties.SetName(hintClose, Tr.Get("Diff_HintDismissTip"));
        hintClose.Click += (_, _) => _hint!.IsVisible = false;
        var hintButtons = new StackPanel { Orientation = Orientation.Horizontal, Children = { hintOpen, hintClose } };
        DockPanel.SetDock(hintButtons, Avalonia.Controls.Dock.Right);
        _hint = new Border
        {
            IsVisible = false,
            Padding = new Thickness(8, 4),
            Margin = new Thickness(6, 0, 6, 4),
            CornerRadius = new CornerRadius(3),
            Background = new SolidColorBrush(Color.FromArgb(0x30, 0x3D, 0x8B, 0xFD)),
            Child = new DockPanel { Children = { hintButtons, _hintText } },
        };
        AutomationProperties.SetAutomationId(_hint, "Diff.Hint");

        var root = new DockPanel();
        DockPanel.SetDock(toolbar, Avalonia.Controls.Dock.Top);
        root.Children.Add(toolbar);
        DockPanel.SetDock(_hint, Avalonia.Controls.Dock.Top);
        root.Children.Add(_hint);
        root.Children.Add(body);
        Content = root;

        // ---- behaviour ----
        _left.TextArea.TextView.ScrollOffsetChanged += (_, _) => Sync(fromLeft: true);
        _right.TextArea.TextView.ScrollOffsetChanged += (_, _) => Sync(fromLeft: false);
        _right.TextArea.TextView.VisualLinesChanged += (_, _) => LearnMetrics();
        _right.TextChanged += (_, _) =>
        {
            if (!_settingRight) _ = _vm.SetRightTextFromEditorAsync(_right.Text);
        };
        _right.TextArea.Caret.PositionChanged += (_, _) => _vm.CurrentLine = _right.TextArea.Caret.Line - 1;
        _vm.RightTextReplaced += (_, _) => Dispatcher.UIThread.Post(ReplaceRightText);
        _vm.GoToChangeRequested += (_, k) => GoTo(k);
        _vm.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(DiffEditorViewModel.Model): ApplyModel(); break;
                case nameof(DiffEditorViewModel.Summary): _summary.Text = _vm.Summary; break;
                case nameof(DiffEditorViewModel.IsDirty): Title = (_vm.IsDirty ? "● " : "") + _vm.Title; save.IsEnabled = _vm.IsDirty; break;
                case nameof(DiffEditorViewModel.HasChanges): previous.IsEnabled = next.IsEnabled = _vm.HasChanges; break;
                case nameof(DiffEditorViewModel.IsInline):
                    inlinePanel.IsVisible = _vm.IsInline;
                    _sides.IsVisible = !_vm.IsInline;
                    if (_vm.IsInline) ApplyInline();
                    break;
            }
        };
        _summary.Text = _vm.Summary;
        save.IsEnabled = _vm.IsDirty;
        previous.IsEnabled = next.IsEnabled = _vm.HasChanges;
        if (_vm.IsDirty) Title = "● " + _vm.Title;
        ActualThemeVariantChanged += (_, _) => ApplyVariant();
        // The system's high-contrast setting can change while the window is open: follow it at once.
        var platform = Application.Current?.PlatformSettings;
        if (platform is not null) platform.ColorValuesChanged += OnColorValuesChanged;
        ApplyModel();

        KeyDown += OnKeyDown;
        Opened += (_, _) =>
        {
            ApplyVariant();
            // Start at the first change.
            if (_vm.HasChanges) Dispatcher.UIThread.Post(() => _vm.NextChange(-1), DispatcherPriority.Background);
            _ = ShowCompareHintAsync();
        };
        Closed += (_, _) =>
        {
            if (platform is not null) platform.ColorValuesChanged -= OnColorValuesChanged;
            _vm.Dispose();
        };
    }

    private async System.Threading.Tasks.Task ShowCompareHintAsync()
    {
        try
        {
            if (AppServices.Provider.GetService<IAppSettingsService>() is not { } settings
                || AppServices.Provider.GetService<IExternalCompareService>() is not { } compare) return;
            if (await CompareProgramHint.TakeAsync(settings, compare) is not { } text) return;
            _hintText.Text = text;
            _hint.IsVisible = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A hint is never worth a failure: the window works without it.
            AppServices.Provider.GetService<ILogService>()?.Warning("Compare program hint: " + ex.Message);
        }
    }

    private void OnColorValuesChanged(object? sender, Avalonia.Platform.PlatformColorValues e)
    {
        if (Dispatcher.UIThread.CheckAccess()) ApplyVariant();
        else Dispatcher.UIThread.Post(ApplyVariant);
    }

    private TherionColorizer? _leftColors, _rightColors, _inlineColors;

    private TextEditor MakeEditor(string automationId, bool readOnly)
    {
        var s = Settings()?.Current ?? AppSettings.Default;
        var e = new TextEditor
        {
            FontFamily = EditorFont,
            FontSize = s.EditorFontSize,
            ShowLineNumbers = true,
            WordWrap = false,
            IsReadOnly = readOnly,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        e.Options.EnableHyperlinks = false;
        e.Options.EnableEmailHyperlinks = false;
        e.Options.HighlightCurrentLine = !readOnly;
        AutomationProperties.SetAutomationId(e, automationId);
        var colors = new TherionColorizer();
        e.TextArea.TextView.LineTransformers.Add(colors);
        if (automationId == "Diff.Left") _leftColors = colors;
        else if (automationId == "Diff.Right") _rightColors = colors;
        else _inlineColors = colors;
        return e;
    }

    private static IAppSettingsService? Settings()
    {
        try { return AppServices.Provider.GetService<IAppSettingsService>(); }
        catch { return null; } // no container (tests)
    }

    private void ApplyVariant()
    {
        var variant = ActualThemeVariant == ThemeVariant.Dark ? TherionColorizer.Variant.Dark : TherionColorizer.Variant.Light;
        foreach (var (c, e) in new[] { (_leftColors, _left), (_rightColors, _right), (_inlineColors, _inline) })
        {
            c?.SetVariant(variant);
            e.TextArea.SelectionBrush = TherionColorizer.SelectionBrush(variant);
        }
        var palette = DiffPalette.For(Theme());
        _leftSide.Palette = _rightSide.Palette = _inlineRenderer.Palette = _inlineNumbers.Palette = palette;
        Redraw();
        _inlineNumbers.InvalidateVisual();
        _inline.TextArea.TextView.Redraw();
    }

    /// <summary>The diff's theme: high contrast when the system asks for it, else the app's light or dark.</summary>
    private DiffTheme Theme() => DiffPalette.ThemeFor(
        Application.Current?.PlatformSettings?.GetColorValues().ContrastPreference == Avalonia.Platform.ColorContrastPreference.High,
        ActualThemeVariant == ThemeVariant.Dark);

    private static DiffSpacerGenerator Decorate(TextEditor editor, DiffSide side)
    {
        var spacers = new DiffSpacerGenerator(side);
        editor.TextArea.TextView.ElementGenerators.Add(spacers);
        editor.TextArea.TextView.BackgroundRenderers.Add(new DiffSideRenderer(side));
        editor.TextArea.LeftMargins.Insert(0, new DiffChangeMargin(side) { FontFamily = EditorFont });
        return spacers;
    }

    private static TextBlock Label(string text, string automationId)
    {
        var t = new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(6, 2, 6, 4), TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTip.SetTip(t, text);
        AutomationProperties.SetAutomationId(t, automationId);
        return t;
    }

    private static void Place(Grid grid, Control c, int row, int column)
    {
        Grid.SetRow(c, row);
        Grid.SetColumn(c, column);
        grid.Children.Add(c);
    }

    private static Button ToolButton(string glyph, string tipKey, string automationId, Action click)
    {
        var b = new Button { Content = glyph, Padding = new Thickness(8, 2), Margin = new Thickness(2, 0) };
        ToolTip.SetTip(b, Tr.Get(tipKey));
        AutomationProperties.SetAutomationId(b, automationId);
        AutomationProperties.SetName(b, Tr.Get(tipKey));
        b.Click += (_, _) => click();
        return b;
    }

    // ---- model ---------------------------------------------------------------------------------

    private void ApplyModel()
    {
        var model = _vm.Model;
        _leftSide.Model = model;
        _rightSide.Model = model;
        _leftSide.CurrentBlock = _rightSide.CurrentBlock = _vm.CurrentChange;
        _leftSpacers.Refresh();
        _rightSpacers.Refresh();
        _leftRows = model.RowStarts(left: true);
        _rightRows = model.RowStarts(left: false);
        Redraw();
        if (_vm.IsInline) ApplyInline();
        Dispatcher.UIThread.Post(() => Sync(fromLeft: false), DispatcherPriority.Render);
    }

    private void Redraw()
    {
        foreach (var e in new[] { _left, _right })
        {
            e.TextArea.TextView.Redraw();
            foreach (var m in e.TextArea.LeftMargins) m.InvalidateVisual();
        }
    }

    private void ApplyInline()
    {
        var rows = _vm.Model.Unified();
        _inlineRenderer.Rows = rows;
        _inlineNumbers.Rows = rows;
        _inlineNumbers.FontSize = _inline.FontSize;
        _inline.Text = string.Join("\n", rows.Select(r => r.Text));
        _inlineNumbers.InvalidateMeasure();
        _inline.TextArea.TextView.Redraw();
    }

    /// <summary>The font's real line metrics, learnt from a line without space, so the space is exact.</summary>
    private void LearnMetrics()
    {
        if (_metricsKnown) return;
        var tv = _right.TextArea.TextView;
        if (!tv.VisualLinesValid) return;
        foreach (var visual in tv.VisualLines)
        {
            if (visual.Elements.Any(e => e is AvaloniaEdit.Rendering.InlineObjectElement) || visual.TextLines.Count == 0) continue;
            var line = visual.TextLines[0];
            _metricsKnown = true;
            foreach (var g in new[] { _leftSpacers, _rightSpacers })
            {
                g.LineHeight = tv.DefaultLineHeight;
                g.Ascent = line.Baseline;
                g.Descent = line.Height - line.Baseline;
            }
            Dispatcher.UIThread.Post(Redraw, DispatcherPriority.Render);
            return;
        }
    }

    private void ReplaceRightText()
    {
        var text = _vm.RightText;
        if (_right.Text == text) return;
        _settingRight = true;
        try
        {
            var part = BufferSync.ChangedPart(_right.Text, text);
            _right.Document.Replace(part.Offset, part.Length, part.Text);
        }
        finally { _settingRight = false; }
    }

    // ---- scrolling together ------------------------------------------------------------------

    private void Sync(bool fromLeft)
    {
        if (_syncing || _vm.IsInline) return;
        var (from, to) = fromLeft ? (_left, _right) : (_right, _left);
        var (fromRows, toRows) = fromLeft ? (_leftRows, _rightRows) : (_rightRows, _leftRows);
        _syncing = true;
        try
        {
            var row = RowAtTop(from, fromRows);
            ScrollToRow(to, toRows, row);
            to.ScrollToHorizontalOffset(from.TextArea.TextView.ScrollOffset.X);
        }
        finally { _syncing = false; }
    }

    private static double RowAtTop(TextEditor editor, int[] rows)
    {
        var tv = editor.TextArea.TextView;
        var y = tv.ScrollOffset.Y;
        var h = Math.Max(1, tv.DefaultLineHeight);
        if (tv.Document is null || rows.Length < 2) return y / h;
        var line = tv.GetDocumentLineByVisualTop(y);
        var n = Math.Clamp(line.LineNumber - 1, 0, rows.Length - 2);
        var top = tv.GetVisualTopByDocumentLine(line.LineNumber);
        return rows[n] + (y - top) / h;
    }

    private static void ScrollToRow(TextEditor editor, int[] rows, double row)
    {
        var tv = editor.TextArea.TextView;
        var h = Math.Max(1, tv.DefaultLineHeight);
        if (tv.Document is null || rows.Length < 2) { editor.ScrollToVerticalOffset(row * h); return; }
        var n = DiffModel.LineAtRow(rows, row);
        var top = tv.GetVisualTopByDocumentLine(Math.Min(n + 1, tv.Document.LineCount));
        editor.ScrollToVerticalOffset(Math.Max(0, top + (row - rows[n]) * h));
    }

    private void GoTo(int k)
    {
        var model = _vm.Model;
        if (k < 0 || k >= model.Blocks.Count) return;
        _leftSide.CurrentBlock = _rightSide.CurrentBlock = k;
        var b = model.Blocks[k];
        if (_vm.IsInline)
        {
            var rows = _vm.Model.Unified();
            var at = Math.Max(0, rows.ToList().FindIndex(r => r.Kind != DiffLineKind.Same && (r.LeftLine == b.LeftStart || r.RightLine == b.RightStart)));
            _inline.ScrollTo(at + 1, 1);
            _inline.TextArea.Caret.Line = at + 1;
            return;
        }
        var line = Math.Min(b.RightStart + 1, _right.Document.LineCount);
        // Put the change a few rows below the top of the view, on both sides.
        var row = Math.Max(0, _rightRows[Math.Min(b.RightStart, _rightRows.Length - 1)] - 3);
        ScrollToRow(_right, _rightRows, row);
        _right.TextArea.Caret.Line = line;
        _right.TextArea.Caret.Column = 1;
        Redraw();
        // Off-screen space is measured only once drawn: settle both sides after this layout.
        Dispatcher.UIThread.Post(() => { ScrollToRow(_right, _rightRows, row); Sync(fromLeft: false); }, DispatcherPriority.Background);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F7)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) _vm.PreviousCommand.Execute(null);
            else _vm.NextCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.S && e.KeyModifiers.HasFlag(KeyModifiers.Control) && _vm.IsRightEditable)
        {
            _vm.SaveCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && !_vm.IsDirty)
        {
            Close();
            e.Handled = true;
        }
    }
}
