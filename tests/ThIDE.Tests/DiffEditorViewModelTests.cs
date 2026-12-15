// The diff editor's view-model: the summary, next / previous change, and the right side that is the
// working file, whose edits go into the file's own document and come back from it.

using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.ViewModels;
using ThIDE.ViewModels.Docking;

namespace ThIDE.Tests;

[Collection(UiLanguageCollection.Name)]
public sealed class DiffEditorViewModelTests
{
    private const string Old = "survey cave\n  # one\n  # two\n  # three\nendsurvey\n";
    private const string New = "survey cave\n  # ONE\n  # two\n  # three\n  # four\nendsurvey\n";
    private static readonly string Working = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "thide-diffvm", "cave.th"));

    private static CompareRequest Request(string left, string right, string? working = null) =>
        new("cave.th", "Last commit", left, "In the editor", right, working);

    [Fact]
    public void The_summary_counts_changes_and_navigation_wraps() => UiThread.Run(() =>
    {
        using var vm = new DiffEditorViewModel(Request(Old, New));
        Assert.False(vm.IsRightEditable);
        Assert.True(vm.HasChanges);
        Assert.Equal(2, vm.Model.Blocks.Count);
        Assert.Equal(Tr.Plural("Diff_Changes", 2), vm.Summary);

        var went = new List<int>();
        vm.GoToChangeRequested += (_, k) => went.Add(k);
        vm.NextCommand.Execute(null);
        vm.NextCommand.Execute(null);
        vm.NextCommand.Execute(null);
        vm.PreviousCommand.Execute(null);
        Assert.Equal([0, 1, 0, 1], went);
        Assert.Equal(string.Format(Tr.Get("Diff_ChangeOfFmt"), 2, 2), vm.Summary);
    });

    [Fact]
    public void Same_text_and_line_endings_only_are_told_apart() => UiThread.Run(() =>
    {
        using var same = new DiffEditorViewModel(Request(Old, Old));
        Assert.False(same.HasChanges);
        Assert.Equal(Tr.Get("Diff_NoChanges"), same.Summary);

        using var crlf = new DiffEditorViewModel(Request(Old, Old.Replace("\n", "\r\n")));
        Assert.False(crlf.HasChanges);
        Assert.Equal(Tr.Get("Diff_OnlyLineEndings"), crlf.Summary);
    });

    [Fact]
    public Task Edits_on_the_right_go_into_the_working_files_document_and_back() => UiThread.RunAsync(async () =>
    {
        var docs = new NullDocumentService();
        var doc = new FileDocumentViewModel(Working, New, new MeasurementsViewModel());
        docs.Documents.Add(doc);
        using var vm = new DiffEditorViewModel(Request(Old, New, Working), docs, TimeSpan.Zero);
        Assert.True(vm.IsRightEditable);

        // Typed in the diff editor: the document has it, and the comparison follows.
        await vm.SetRightTextFromEditorAsync(Old.Replace("# one", "# ONE"));
        Assert.Equal(Old.Replace("# one", "# ONE"), doc.DocumentText);
        await vm.RecomputeAsync();
        Assert.Single(vm.Model.Blocks);

        // Typed in the file's own editor: the diff editor is told and takes it.
        var replaced = 0;
        vm.RightTextReplaced += (_, _) => replaced++;
        doc.DocumentText = Old;
        Assert.Equal(1, replaced);
        Assert.Equal(Old, vm.RightText);
        await vm.RecomputeAsync();
        Assert.False(vm.HasChanges);
    });

    [Fact]
    public void Without_a_document_service_the_right_side_is_read_only() => UiThread.Run(() =>
    {
        using var vm = new DiffEditorViewModel(Request(Old, New, Working));
        Assert.False(vm.IsRightEditable);
    });
}
