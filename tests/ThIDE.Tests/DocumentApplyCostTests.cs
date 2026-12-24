// After a parse the document view model does as little as it can on the UI thread: the Measurements
// rows are computed apart from the grid (and only while the Measurements tab is shown), the
// completion terms come with the parse, and a superseded parse stops between its phases. All text is
// synthetic.

using Avalonia.Threading;
using ThIDE.Services;
using ThIDE.ViewModels;
using ThIDE.ViewModels.Docking;

namespace ThIDE.Tests;

public sealed class DocumentApplyCostTests
{
    private const string Cave =
        "survey cave\n  centreline\n    data normal from to length compass clino\n" +
        "    0 1 5 0 0\n    1 2 4 90 -10\n    2 3 3 180 5\n  endcentreline\nendsurvey\n";

    [Fact]
    public void Measurement_rows_are_computed_apart_from_the_grid()
    {
        var parsed = DocumentParser.Parse("/synthetic/cave.th", Cave);
        var rows = MeasurementsViewModel.ComputeRows(parsed.Semantics!, showFullNames: false);
        Assert.Equal(3, rows.Shots.Count);
        Assert.Equal(4, rows.Stations.Count);

        var grid = new MeasurementsViewModel { ShowFullStationName = true };
        grid.Apply(rows);
        Assert.Equal(3, grid.TotalCount);
        Assert.Equal(4, grid.StationsTotalCount);
        Assert.True(grid.HasAnyData);
        // The toggle changed while the rows were being built: they follow the grid.
        Assert.All(rows.Shots, r => Assert.True(r.ShowFullName));

        var loaded = new MeasurementsViewModel();
        loaded.Load(parsed.Semantics!);
        Assert.Equal(3, loaded.TotalCount);
    }

    [Fact]
    public void A_cancelled_parse_stops()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            DocumentParser.Parse("/synthetic/cave.th", Cave, cancel: cts.Token));
    }

    private static async Task WaitFor(Func<bool> done, string what)
    {
        for (int i = 0; i < 200; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (done()) return;
            await Task.Delay(25);
        }
        Dispatcher.UIThread.RunJobs();
        Assert.True(done(), what);
    }

    [Fact]
    public Task The_measurements_grid_is_built_only_once_its_tab_is_shown() => UiThread.RunAsync(async () =>
    {
        using var doc = new FileDocumentViewModel("/synthetic/cave.th", Cave, new MeasurementsViewModel());
        await WaitFor(() => doc.IsParsed, "the document is parsed");
        Assert.Contains("cave", doc.CompletionTerms);   // the survey name, built with the parse
        // Let any stray posted work run: the hidden tab must stay unbuilt.
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, doc.Measurements.TotalCount);

        doc.ViewTabIndex = 2;   // Measurements
        await WaitFor(() => doc.Measurements.TotalCount == 3, "the grid is built when shown");
    });

    private sealed class Limits(AppSettings current) : IAppSettingsService
    {
        public AppSettings Current { get; private set; } = current;
#pragma warning disable CS0067
        public event EventHandler? Changed;
#pragma warning restore CS0067
        public void Save(AppSettings settings) => Current = settings;
    }

    // Lets posted work run for a while: a parse that should not land has had every chance to.
    private static async Task Linger()
    {
        for (int i = 0; i < 8; i++) { await Task.Delay(25); Dispatcher.UIThread.RunJobs(); }
    }

    [Fact]
    public Task A_parse_still_running_when_the_file_grows_past_the_parse_limit_does_not_land() => UiThread.RunAsync(async () =>
    {
        var settings = new Limits(new AppSettings { MaxParseLines = 20 });
        using var doc = new FileDocumentViewModel("/synthetic/cave.th", Cave, new MeasurementsViewModel(), settings: settings);
        // The parse of the small text runs on a pool thread; before it is applied the text grows.
        doc.SetText(Cave + string.Concat(Enumerable.Repeat("# padding\n", 40)), reparse: true);
        Assert.True(doc.ParsingSuppressed);
        await Linger();
        Assert.True(doc.ParsingSuppressed);
        Assert.False(doc.IsParsed);
        Assert.Null(doc.Semantics);
    });

    [Fact]
    public Task A_second_reparse_supersedes_one_still_running() => UiThread.RunAsync(async () =>
    {
        using var doc = new FileDocumentViewModel("/synthetic/cave.th", Cave, new MeasurementsViewModel());
        var renamed = Cave.Replace("survey cave", "survey grotto");
        doc.SetText(renamed, reparse: true);
        await WaitFor(() => doc.IsParsed, "the document is parsed");
        await Linger();
        Assert.Same(renamed, doc.LastParse?.Text);
        Assert.Contains("grotto", doc.CompletionTerms);
        Assert.DoesNotContain("cave.0", doc.CompletionTerms);
    });
}
