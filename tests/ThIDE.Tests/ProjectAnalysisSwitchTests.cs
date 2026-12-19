// The project-wide analysis runs off the UI thread; until it is ready for a new snapshot the
// Diagnostics panel keeps the previous snapshot's findings, but only while the same project is open:
// after switching to another thconfig, the old project's findings must not be listed for the new one.
// Invented files in a temp folder.

using Therion.Semantics;
using ThIDE.Services;

namespace ThIDE.Tests;

public class ProjectAnalysisSwitchTests
{
    [Fact]
    public Task Another_projects_findings_are_not_shown_while_the_new_one_is_analysed() => UiThread.RunAsync(async () =>
    {
        using var dir = new TempDir();
        var a = dir.Write("a/a.th", "survey a\n  input missing.th\nendsurvey\n");
        var aCfg = dir.Write("a/a.thconfig", "source a.th\n");
        dir.Write("b/b.th", "survey b\nendsurvey\n");
        var bCfg = dir.Write("b/b.thconfig", "source b.th\n");
        await using var session = new WorkspaceSessionService(new StubSniffer(), new FakeSettings());
        Assert.True(await session.SetActiveThconfigAsync(aCfg));
        var docs = new ScriptedDocumentService { Workspace = session.Model };
        var vm = MainWindowViewModelHost.Create(docs, session: session);
        vm.Diagnostics.ShowProjectScope = true;

        bool ShowsA() => vm.Diagnostics.All.Any(d => d.Span.FilePath is { } p && Therion.Workspace.Editing.FilePaths.Same(p, a)
                                                    && d.Code.Value == SemanticDiagnosticCodes.DanglingReference);
        docs.RaiseDocumentChanged();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!ShowsA())
        {
            Assert.True(DateTime.UtcNow < deadline, "project A's analysis never listed its dangling input");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        Assert.True(await session.SetActiveThconfigAsync(bCfg));
        docs.Workspace = session.Model;
        docs.RaiseDocumentChanged();   // B's analysis starts; its result is not applied before the dispatcher runs

        Assert.False(ShowsA(), "project A's findings are listed for project B");
    });
}
