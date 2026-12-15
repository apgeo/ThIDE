using Avalonia.Controls;
using Avalonia.Input;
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
}
