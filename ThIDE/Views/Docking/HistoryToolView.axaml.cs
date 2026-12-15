using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using ThIDE.ViewModels;
using ThIDE.ViewModels.Docking;

namespace ThIDE.Views.Docking;

public partial class HistoryToolView : UserControl
{
    private HistoryViewModel? _history;
    private ScrollViewer? _scroller;

    public HistoryToolView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach();
        Commits.TemplateApplied += (_, _) => AttachScroller();
    }

    private void Attach()
    {
        if (_history is not null) _history.ScrollToRequested -= OnScrollTo;
        _history = (DataContext as HistoryToolViewModel)?.History;
        if (_history is not null) _history.ScrollToRequested += OnScrollTo;
    }

    private void OnScrollTo(object? sender, HistoryCommitItem item) =>
        Dispatcher.UIThread.Post(() => Commits.ScrollIntoView(item), DispatcherPriority.Background);

    // Near the end of the list, the next page is read.
    private void AttachScroller()
    {
        if (_scroller is not null) _scroller.ScrollChanged -= OnScrollChanged;
        _scroller = Commits.Scroll as ScrollViewer;
        if (_scroller is not null) _scroller.ScrollChanged += OnScrollChanged;
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_scroller is null || _history is not { HasMore: true, IsLoading: false }) return;
        if (_scroller.Offset.Y + _scroller.Viewport.Height >= _scroller.Extent.Height - 3 * Math.Max(20, _scroller.Viewport.Height / 10))
            _history.LoadMoreCommand.Execute(null);
    }

    private void OnCommitDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_history?.SelectedCommit is { } c) _history.OpenCommitDiffCommand.Execute(c);
    }

    private void OnFileDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is HistoryFileItem f) _history?.OpenFileDiffCommand.Execute(f);
    }
}
