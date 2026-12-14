using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Therion.Vcs;
using ThIDE.ViewModels;
using ThIDE.ViewModels.Docking;

namespace ThIDE.Views.Docking;

public partial class SourceControlToolView : UserControl
{
    public SourceControlToolView() => InitializeComponent();

    private SourceControlViewModel? Vm => (DataContext as SourceControlToolViewModel)?.SourceControl;

    // Double-click a changed file: compare it with the last commit when there is a version to
    // compare with, else open it.
    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not SourceControlItem item || Vm is not { } vm) return;
        e.Handled = true;
        if (item.CanCompare) vm.CompareCommand.Execute(item);
        else vm.OpenCommand.Execute(item);
    }

    // Add to .gitignore, from a row's context menu (the menu item's data context is the row).
    private void OnIgnoreFile(object? sender, RoutedEventArgs e) => Ignore(sender, i => i.FullPath, IgnoreKind.File);
    private void OnIgnoreFolder(object? sender, RoutedEventArgs e) => Ignore(sender, i => i.FullPath, IgnoreKind.Folder);
    private void OnIgnoreContainingFolder(object? sender, RoutedEventArgs e) => Ignore(sender, i => i.ContainingFolder, IgnoreKind.Folder);
    private void OnIgnoreExtension(object? sender, RoutedEventArgs e) => Ignore(sender, i => i.FullPath, IgnoreKind.Extension);

    private void Ignore(object? sender, System.Func<SourceControlItem, string?> path, IgnoreKind kind)
    {
        if ((sender as Control)?.DataContext is not SourceControlItem item || Vm is not { } vm) return;
        var target = path(item);
        var command = kind switch
        {
            IgnoreKind.File => vm.IgnoreFileCommand,
            IgnoreKind.Folder => vm.IgnoreFolderCommand,
            _ => vm.IgnoreExtensionCommand,
        };
        command.Execute(target);
    }
}
