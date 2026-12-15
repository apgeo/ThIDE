using System.Linq;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using ThIDE.ViewModels;
using ThIDE.ViewModels.Docking;

namespace ThIDE.Views.Docking;

public partial class GitLogToolView : UserControl
{
    public GitLogToolView() => InitializeComponent();

    private GitLogViewModel? Vm => (DataContext as GitLogToolViewModel)?.GitLog;

    // Copy: the selected rows (or every row shown when none is selected), with what git wrote.
    private void OnCopy(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var rows = this.FindControl<ListBox>("Rows")?.SelectedItems?.OfType<GitLogEntry>();
        SetClipboard(vm.TextOf(rows));
    }

    private void OnCopyAll(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) SetClipboard(vm.ShownText());
    }

    private void SetClipboard(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null) _ = clipboard.SetTextAsync(text);
    }
}
