using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Views;

/// <summary>A file's local history. Not modal: it follows the saves made while it is open.</summary>
public partial class LocalHistoryWindow : Window
{
    public LocalHistoryWindow() => AvaloniaXamlLoader.Load(this);

    public LocalHistoryWindow(LocalHistoryViewModel vm) : this()
    {
        DataContext = vm;
        vm.Confirm = (message, ok) => new ConfirmDialog(Tr.Get("LocalHistory_Title"), message, ok).ShowAsync(this);
        this.FollowLocalHistory(vm.RefreshAsync);
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is LocalHistoryViewModel vm && sender is ListBox list)
            vm.Selected = [.. (list.SelectedItems ?? Array.Empty<object>()).OfType<LocalHistoryRow>()];
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is LocalHistoryViewModel vm && vm.CompareWithCurrentCommand.CanExecute(null)) vm.CompareWithCurrentCommand.Execute(null);
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}

internal static class LocalHistoryWindowExtensions
{
    /// <summary>Runs <paramref name="refresh"/> when the window opens and after the history changed, once for a burst of saves.</summary>
    public static void FollowLocalHistory(this Window window, Func<System.Threading.Tasks.Task> refresh)
    {
        var history = AppServices.Provider.GetService<ILocalHistoryService>();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) => { timer.Stop(); _ = refresh(); };
        void Changed(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() => { if (window.IsVisible) timer.Start(); });
        window.Opened += (_, _) =>
        {
            if (history is not null) history.Changed += Changed;
            _ = refresh();
        };
        window.Closed += (_, _) =>
        {
            timer.Stop();
            if (history is not null) history.Changed -= Changed;
        };
    }
}
