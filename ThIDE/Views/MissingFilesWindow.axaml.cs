using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using ThIDE.ViewModels;

namespace ThIDE.Views;

/// <summary>The project's files that have a local history and are no longer there.</summary>
public partial class MissingFilesWindow : Window
{
    public MissingFilesWindow() => AvaloniaXamlLoader.Load(this);

    public MissingFilesWindow(MissingFilesViewModel vm) : this()
    {
        DataContext = vm;
        this.FollowLocalHistory(vm.RefreshAsync);
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MissingFilesViewModel vm && vm.ShowHistoryCommand.CanExecute(null)) vm.ShowHistoryCommand.Execute(null);
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
