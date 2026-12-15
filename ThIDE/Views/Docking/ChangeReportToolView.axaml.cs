using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ThIDE.Resources;
using ThIDE.ViewModels.Docking;

namespace ThIDE.Views.Docking;

public partial class ChangeReportToolView : UserControl
{
    public ChangeReportToolView() => InitializeComponent();

    private ChangeReportToolViewModel? Vm => DataContext as ChangeReportToolViewModel;

    private void OnExportMarkdown(object? sender, RoutedEventArgs e)
    {
        if (Vm?.Report is not { HasReport: true } report) return;
        _ = SaveAsync(report.ExportName(".md"), report.ToMarkdown(), "md", Tr.Get("Git_Report_MarkdownFile"), "*.md");
    }

    private void OnExportCsv(object? sender, RoutedEventArgs e)
    {
        if (Vm?.Report is not { HasReport: true } report) return;
        _ = SaveAsync(report.ExportName(".csv"), report.ToCsv(), "csv", Tr.Get("Pick_CsvFile"), "*.csv");
    }

    private async Task SaveAsync(string suggestedName, string text, string extension, string typeName, string pattern)
    {
        try
        {
            if (TopLevel.GetTopLevel(this) is not { } top) return;
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Tr.Get("Git_Report_ExportTitle"),
                SuggestedFileName = suggestedName,
                DefaultExtension = extension,
                FileTypeChoices = [new FilePickerFileType(typeName) { Patterns = [pattern] }],
            });
            if (file is null) return;
            if (file.TryGetLocalPath() is { } path) await File.WriteAllTextAsync(path, text);
            else { await using var s = await file.OpenWriteAsync(); await using var w = new StreamWriter(s); await w.WriteAsync(text); }
        }
        catch (IOException) { /* best-effort export */ }
        catch (System.UnauthorizedAccessException) { }
    }
}
