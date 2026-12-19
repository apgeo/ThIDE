// The Explorer's file view is re-listed on file-system events, coalesced. A file just created (Save As)
// is asked to be shown before that event arrives, or when the folder watcher is silent: revealing it
// must still find it. Invented files in a temp folder.

using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

public class ExplorerRevealNewFileTests
{
    [Fact]
    public Task A_file_created_after_the_last_listing_is_revealed() => UiThread.RunAsync(async () =>
    {
        using var dir = new TempDir();
        dir.Write("cave/a.th", "survey a\nendsurvey\n");
        await using var session = new WorkspaceSessionService(new StubSniffer(), new FakeSettings());
        await session.SetRootAsync(dir.Path);
        var vm = new WorkspaceExplorerViewModel(new ScriptedDocumentService(), session: session)
        {
            ViewMode = WorkspaceViewMode.FileExplorer,
        };
        vm.Refresh();
        vm.RevealFile(Path.Combine(dir.Path, "cave", "a.th"));
        Assert.Equal("a.th", vm.Selected?.Name);

        var created = dir.Write("cave/b.th", "survey b\nendsurvey\n");   // no listing since
        vm.RevealFile(created);

        Assert.Equal(created, vm.Selected?.FullPath);
    });
}
