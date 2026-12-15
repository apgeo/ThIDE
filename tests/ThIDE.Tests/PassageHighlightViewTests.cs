// New passages highlighted in the 3D viewer and the Mainline Preview (invented legs and surveys). The view
// models are tested on a UI-bound thread: the service raises its changes there.
//
//   * the shared service: the report's legs turn it on, Focus takes legs it does not hold, the legend counts;
//   * the 3D viewer: the cvSetHighlight / cvFocusLegs calls, sent once the model is up, and the status;
//   * the Mainline Preview: which drawn legs are new, where removed legs go, the switch.

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Therion.Core;
using Therion.Semantics;
using Therion.Syntax;
using Therion.Workspace.History;
using ThIDE.Editor;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.ViewModels;
using Xunit;

namespace ThIDE.Tests;

public class PassageHighlightViewTests
{
    private static HighlightLeg Leg(string from, string to, ChangeKind kind = ChangeKind.Added, string survey = "a", double length = 5, string[]? team = null) =>
        new(from, to, kind, survey, length, [.. team ?? []]);

    private static readonly HighlightLeg[] Legs =
    [
        Leg("2@a", "3@a", length: 10, team: ["Ana Example"]),
        Leg("3@a", "4@a", length: 5, team: ["Ana Example"]),
        Leg("1@a", "9@a", ChangeKind.Removed, length: 7),
    ];

    // ---- the service ----------------------------------------------------------------------------

    [Fact]
    public void Setting_legs_turns_the_highlight_on_and_clearing_turns_it_off()
    {
        var hl = new PassageHighlightService();
        int changed = 0;
        hl.Changed += (_, _) => changed++;

        hl.Set(Legs, "Since abc1234");
        Assert.True(hl.IsOn);
        Assert.Equal(3, hl.Legs.Count);
        Assert.Equal("Since abc1234", hl.Label);

        hl.Clear();
        Assert.False(hl.IsOn);
        Assert.Empty(hl.Legs);
        Assert.Equal(2, changed);
    }

    [Fact]
    public void The_legend_counts_new_legs_and_their_length_and_removed_legs_when_drawn()
    {
        var with = PassageHighlightService.LegendFor(Legs, showRemoved: true);
        Assert.StartsWith(Tr.Plural("Passages_LegendAdded", 2, 15.0.ToString("0.0", Tr.Culture)), with);
        Assert.EndsWith(Tr.Plural("Passages_LegendRemoved", 1), with);
        Assert.Equal(Tr.Plural("Passages_LegendAdded", 2, 15.0.ToString("0.0", Tr.Culture)), PassageHighlightService.LegendFor(Legs, showRemoved: false));
    }

    [Fact]
    public void Focus_shows_the_legs_it_frames_and_asks_for_the_viewer()
    {
        var hl = new PassageHighlightService();
        hl.Set(Legs, "all");
        var asked = new List<PassageFocus>();
        hl.FocusRequested += (_, f) => asked.Add(f);

        hl.Focus([Legs[0]], "a");          // already highlighted: the highlight stays as it is
        Assert.Equal(3, hl.Legs.Count);

        hl.IsOn = false;
        hl.Focus([Legs[1]], "Ana Example");   // switched off: it shows just these
        Assert.True(hl.IsOn);
        Assert.Equal([Legs[1]], hl.Legs);

        hl.Focus([], "nobody");              // nothing to frame: nothing asked
        Assert.Equal(["a", "Ana Example"], asked.Select(f => f.Label));
    }

    [Fact]
    public async Task Turning_on_with_nothing_shown_and_no_sync_says_there_is_nothing()
    {
        Assert.False(await new PassageHighlightService().TurnOnAsync());
        var hl = new PassageHighlightService();
        hl.Set(Legs, "x");
        hl.IsOn = false;
        Assert.True(await hl.TurnOnAsync());
        Assert.True(hl.IsOn);
    }

    [Fact]
    public void Removed_legs_follow_the_setting()
    {
        var settings = new FakeSettings();
        var hl = new PassageHighlightService(settings: settings);
        Assert.True(hl.ShowRemoved);   // on by default
        int changed = 0;
        hl.Changed += (_, _) => changed++;

        settings.Save(settings.Current with { HighlightRemovedLegs = false });   // Settings ▸ Git
        Assert.False(hl.ShowRemoved);
        Assert.Equal(1, changed);

        hl.ShowRemoved = true;
        Assert.True(settings.Current.HighlightRemovedLegs);
    }

    // ---- the 3D viewer --------------------------------------------------------------------------

    [Fact]
    public void HighlightScript_names_stations_as_the_model_does_and_marks_removed_legs()
    {
        var js = Model3DViewerViewModel.HighlightScript(Legs, showRemoved: true, DiffPalette.Dark);
        Assert.StartsWith("cvSetHighlight(", js);
        var spec = JsonDocument.Parse(js["cvSetHighlight(".Length..^1]).RootElement;
        Assert.Equal("#2bc48a", spec.GetProperty("added").GetString());
        Assert.Equal("#f07a3a", spec.GetProperty("removed").GetString());
        var legs = spec.GetProperty("legs").EnumerateArray().Select(l => (l[0].GetString(), l[1].GetString(), l[2].GetInt32())).ToList();
        Assert.Equal([("a.2", "a.3", 1), ("a.3", "a.4", 1), ("a.1", "a.9", 0)], legs);

        var addedOnly = JsonDocument.Parse(Model3DViewerViewModel.HighlightScript(Legs, false, DiffPalette.Dark)["cvSetHighlight(".Length..^1]).RootElement;
        Assert.Equal(2, addedOnly.GetProperty("legs").GetArrayLength());

        Assert.Equal("cvSetHighlight(null)", Model3DViewerViewModel.HighlightScript([], true, DiffPalette.Dark));
        Assert.Equal("cvSetHighlight(null)", Model3DViewerViewModel.HighlightScript([Legs[2]], false, DiffPalette.Dark));
    }

    [Fact]
    public void FocusScript_lists_the_legs_by_model_name()
    {
        var js = Model3DViewerViewModel.FocusScript([Leg("1@inner.outer", "2@inner.outer")]);
        Assert.Equal("cvFocusLegs({\"legs\":[[\"outer.inner.1\",\"outer.inner.2\"]]})", js);
    }

    [Fact]
    public void The_viewer_sends_the_highlight_with_each_model_and_frames_once_the_model_is_up() => UiThread.Run(() =>
    {
        var model = System.IO.Path.GetTempFileName() + ".lox";
        System.IO.File.WriteAllText(model, "x");
        try
        {
            var hl = new PassageHighlightService();
            var vm = new Model3DViewerViewModel(new FakeHost(), new StationSourceResolver(), new NullDocumentService(), new FakeShell(), highlight: hl);
            var scripts = new List<string>();
            vm.ScriptRequested += (_, js) => scripts.Add(js);
            int shown = 0;
            vm.ShowRequested += (_, _) => shown++;
            Assert.True(vm.CanHighlight);
            Assert.False(vm.HighlightOn);

            vm.LoadModel(model);
            hl.Set(Legs, "x");
            Assert.True(vm.HighlightOn);
            Assert.True(vm.HasHighlight);
            Assert.True(vm.ShowRemovedHighlight);
            Assert.Equal(hl.Legend, vm.HighlightLegend);
            hl.Focus([Legs[0]], "a");
            Assert.Equal(1, shown);
            Assert.DoesNotContain(scripts, s => s.StartsWith("cvSetHighlight(", System.StringComparison.Ordinal));   // no page yet

            vm.OnWebMessage("{\"type\":\"ready\"}");
            vm.OnWebMessage("{\"type\":\"loaded\"}");
            Assert.StartsWith("cvSetHighlight({", scripts[^2]);
            Assert.StartsWith("cvFocusLegs(", scripts[^1]);

            // the switch off clears the drawing; legs missing from the model are said in the status
            scripts.Clear();
            vm.HighlightOn = false;
            Assert.False(hl.IsOn);
            Assert.Equal("cvSetHighlight(null)", scripts[^1]);
            vm.OnWebMessage("{\"type\":\"highlight\",\"drawn\":1,\"missing\":2}");
            Assert.Equal(Tr.Plural("Passages_SomeInModel", 1, 2), vm.Status);
            vm.OnWebMessage("{\"type\":\"focused\",\"found\":0,\"missing\":1}");
            Assert.Equal(Tr.Plural("Passages_NoneInModel", 1), vm.Status);
        }
        finally { System.IO.File.Delete(model); }
    });

    [Fact]
    public void Without_the_service_the_viewer_offers_no_highlight()
    {
        var vm = new Model3DViewerViewModel(new FakeHost(), new StationSourceResolver(), new NullDocumentService(), new FakeShell());
        Assert.False(vm.CanHighlight);
    }

    // ---- the Mainline Preview -------------------------------------------------------------------

    private static SketchSegment Seg(string from, string to, double x1, double y1, double x2, double y2) =>
        new(x1, y1, x2, y2, default, from, to, "a", "a.th", 0);

    [Fact]
    public void The_preview_draws_new_legs_found_by_name_and_removed_legs_between_drawn_stations()
    {
        var drawn = new[]
        {
            Seg("top.a.1", "top.a.2", 0, 0, 1, 0),
            Seg("top.a.3", "top.a.2", 2, 0, 1, 0),   // drawn the other way round, under another root survey
            Seg("top.a.3", "top.a.4", 2, 0, 3, 0),
            Seg("top.a.8", "top.a.9", 5, 5, 6, 6),
        };
        var legs = new[] { Leg("2@a", "3@a"), Leg("1@a", "9@a", ChangeKind.Removed), Leg("1@a", "7@a", ChangeKind.Removed) };

        var all = LivePreviewViewModel.PassagesFor(drawn, legs, showRemoved: true);
        Assert.Equal(
            [new PassageSegment(2, 0, 1, 0, true), new PassageSegment(0, 0, 6, 6, false)],   // 7 is not drawn: its removed leg is not
            all);
        Assert.Equal([new PassageSegment(2, 0, 1, 0, true)], LivePreviewViewModel.PassagesFor(drawn, legs, showRemoved: false));
        Assert.Empty(LivePreviewViewModel.PassagesFor([], legs, true));
    }

    private static SemanticModel Model(string path) =>
        new SemanticBinder().Bind(new ThParser().Parse(path,
            "survey a\n  centreline\n    data normal from to length compass clino\n    1 2 10 90 0\n    2 3 10 0 0\n  endcentreline\nendsurvey\n").Value!);

    [Fact]
    public void The_preview_follows_the_switch() => UiThread.Run(() =>
    {
        var hl = new PassageHighlightService();
        var vm = new LivePreviewViewModel(new NullDocumentService(), null, hl);
        vm.SetModels([Model("a.th")]);
        Assert.True(vm.CanHighlight);
        Assert.Empty(vm.PassageSegments);

        hl.Set([Leg("2@a", "3@a")], "x");
        Assert.True(vm.HighlightOn);
        Assert.True(Assert.Single(vm.PassageSegments).Added);

        vm.HighlightOn = false;
        Assert.False(hl.IsOn);
        Assert.Empty(vm.PassageSegments);
        Assert.False(LivePreviewViewModel.CreateStandalone().CanHighlight);
    });

    private sealed class FakeHost : ICaveview3DAssetHost
    {
        public bool IsAvailable => true;
        public bool IsListening => true;
        public bool TryStart() => true;
        public string? ViewerUrl => "http://127.0.0.1:1/viewer.html";
        public string? StageModel(string modelPath) => "m1.lox";
        public void Dispose() { }
    }

    private sealed class FakeShell : Therion.Build.IShellOpener
    {
        public bool Open(string path) => true;
        public bool RevealInFileManager(string path) => true;
    }
}
