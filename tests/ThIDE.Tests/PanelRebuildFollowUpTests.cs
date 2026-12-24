// Panels that rebuild on a pool thread: a failed Analytics build is tried again for the same model,
// F8 reads the rows of the list last loaded even while they are still being built, and switching the
// Object Browser's entities tabs on rebuilds the rows of the same snapshot. Invented data only.

using System.Collections.Immutable;
using System.Collections.ObjectModel;
using Microsoft.Extensions.Localization;
using Therion.Core;
using Therion.Semantics;
using Therion.Syntax;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.ViewModels;
using ThIDE.ViewModels.Docking;

namespace ThIDE.Tests;

[Collection(UiLanguageCollection.Name)]   // the analytics figures are resx texts
public class PanelRebuildFollowUpTests
{
    private const string Cave = """
        survey cave
          centreline
            fix 0 0 0 0
            data normal from to length compass clino
            0 1 10 0 0
          endcentreline
        endsurvey
        """;

    private static WorkspaceSemanticModel Model(string text)
    {
        const string path = "/w/cave.th";
        return WorkspaceSemanticModel.Build(
            new Dictionary<string, ParseResult<TherionFile>> { [path] = new ThParser().Parse(path, text) },
            Array.Empty<XviFile>());
    }

    private sealed class Docs
    {
        public WorkspaceSemanticModel? Workspace;
        public readonly List<EventHandler> Changed = new();
        public IDocumentService Proxy { get; }

        public Docs()
        {
            Proxy = WorkspaceEditServiceTests.Stub<IDocumentService>.Create(
                m => m.Name switch
                {
                    "get_Workspace" => Workspace,
                    "get_Documents" => new ObservableCollection<FileDocumentViewModel>(),
                    _ => null,
                },
                (m, args) => { if (m.Name == "add_DocumentChanged") Changed.Add((EventHandler)args[0]!); });
        }

        public void RaiseChanged() { foreach (var h in Changed) h(this, EventArgs.Empty); }
    }

    [Fact]
    public void A_failed_analytics_build_is_tried_again_for_the_same_model() => UiThread.Run(() =>
    {
        var docs = new Docs();
        var vm = new DataAnalyticsViewModel(docs.Proxy, new FakeSettings());
        vm.Gate.ShowNow();
        Assert.Equal("No project open.", vm.Summary);

        bool fail = true;
        vm.BeforeCompute = () => { if (fail) throw new InvalidOperationException("invented failure"); };
        docs.Workspace = Model(Cave);
        docs.RaiseChanged();
        vm.Gate.Settle();
        Assert.Equal("No project open.", vm.Summary);   // the build failed: nothing swapped in

        fail = false;
        docs.RaiseChanged();   // a tab switch: same model, but its figures were never shown
        vm.Gate.Settle();
        Assert.Contains(vm.Statistics, s => s.Label == "Total length" && s.Value == "10.0 m");
    });

    private static Diagnostic Warning(string file, int line) =>
        Diagnostic.Create("TH_TEST", DiagnosticSeverity.Warning, "invented",
            new SourceSpan(file, new SourceLocation(line, 1), new SourceLocation(line, 1), 0, 1));

    [Fact]
    public void Next_diagnostic_uses_the_list_last_loaded_while_its_rows_are_being_built() => UiThread.Run(() =>
    {
        var vm = new DiagnosticsViewModel();
        vm.Load([Warning("/w/a.th", 1)]);
        vm.Gate.ShowNow();

        // A large list, so its rows are still being built when F8 comes.
        vm.Load(Enumerable.Range(1, 50_000).Select(i => Warning("/w/b.th", i)).ToList());
        RefreshGateTestExtensions.Pump();   // the rebuild starts on a pool thread

        vm.GoToAdjacent(forward: true);

        Assert.Equal("/w/b.th", vm.Selected?.Span.FilePath);
        vm.Gate.Settle();
    });

    private sealed class KeyLocalizer : IStringLocalizer<Strings>
    {
        public LocalizedString this[string name] => new(name, name, resourceNotFound: true);
        public LocalizedString this[string name, params object[] arguments] => new(name, name, resourceNotFound: true);
        public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => Array.Empty<LocalizedString>();
    }

    [Fact]
    public void Switching_the_entities_tabs_on_rebuilds_the_same_snapshot() => UiThread.Run(() =>
    {
        var settings = new FakeSettings(AppSettings.Default with { EnableObjectBrowserEntities = false });
        var vm = new ObjectBrowserViewModel(new KeyLocalizer(), new LanguageService(), settings);
        var ws = Model(Cave);
        vm.SetSource(ws, null);
        vm.Gate.ShowNow();
        Assert.Empty(vm.Fixes);

        settings.Save(settings.Current with { EnableObjectBrowserEntities = true });
        vm.SetSource(ws, null);   // the same snapshot
        vm.Gate.Settle();

        Assert.NotEmpty(vm.Fixes);
    });
}
