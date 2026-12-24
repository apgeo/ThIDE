// The Mainline Preview's scene pinned against fixed output on a tiny invented project: what it draws
// for the whole project and for an active thconfig that reaches one file, the fallback to the active
// file's model when there is no project, and the legend's hover lines per file. The other scene tests
// compare two builds with each other; these catch a change in what a build produces.

using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using Therion.Core;
using Therion.Semantics;
using Therion.Syntax;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

public sealed class LivePreviewSceneGoldenTests : IDisposable
{
    private const string A = """
        # invented cave a
        survey a -title "Invented A"
          centreline
            data normal from to length compass clino
            0 1 10 0 0
            1 2 10 90 0
            1 - 3 180 0
            station 2 "goes on" continuation
          endcentreline
        endsurvey

        """;

    private const string B = """
        # invented cave b
        survey b
          centreline
            data normal from to length compass clino
            0 1 5 0 0
          endcentreline
        endsurvey

        """;

    // Not joined to the others: a second component, which the tiled profile moves aside.
    private const string C = """
        survey c
          centreline
            data normal from to length compass clino
            0 1 10 90 -30
          endcentreline
        endsurvey

        """;

    private const string Main = """
        # joins b to the end of a
        equate 2@a 0@b

        """;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thide-golden-" + Guid.NewGuid().ToString("N"));
    private readonly string _a, _b, _c, _main, _cfg;
    private readonly WorkspaceSemanticModel _workspace;

    public LivePreviewSceneGoldenTests()
    {
        Directory.CreateDirectory(_dir);
        _a = Write("a.th", A);
        _b = Write("b.th", B);
        _c = Write("c.th", C);
        _main = Write("main.th", Main);
        _cfg = Write("only-a.thconfig", "source a.th\n");
        var perFile = new Dictionary<string, SemanticModel>(StringComparer.OrdinalIgnoreCase)
        {
            [_a] = Bind(_a, A), [_b] = Bind(_b, B), [_c] = Bind(_c, C), [_main] = Bind(_main, Main),
        };
        _workspace = new WorkspaceSemanticModel(perFile.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase), XviIndex.Empty,
            ImmutableArray.Create(new FileGraphEdge(_cfg, _a, SourceSpan.None)), ImmutableArray<Diagnostic>.Empty);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string Write(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static SemanticModel Bind(string path, string text) => new SemanticBinder().Bind(new ThParser().Parse(path, text).Value!);

    private LivePreviewViewModel Preview(WorkspaceSemanticModel? workspace, string? thconfig, SemanticModel? current = null)
    {
        var docs = WorkspaceEditServiceTests.Stub<IDocumentService>.Create(m => m.Name switch
        {
            "get_Workspace" => workspace,
            "get_CurrentSemantics" => current,
            _ => null,
        });
        var session = WorkspaceEditServiceTests.Stub<IWorkspaceSession>.Create(m =>
            m.Name == "get_ActiveThconfig" && thconfig is not null ? new ThconfigCandidate(thconfig, Path.GetFileName(thconfig), false) : null);
        var vm = new LivePreviewViewModel(docs, session);
        vm.Gate.RefreshNow();
        return vm;
    }

    private string Dump(LivePreviewViewModel vm) =>
        LivePreviewSceneTests.Dump(vm, _dir).Replace("\r\n", "\n").Replace('\\', '/');   // the same text on every platform

    [Fact]
    public void The_whole_project_in_plan_and_in_a_tiled_profile() => UiThread.Run(() =>
    {
        var vm = Preview(_workspace, thconfig: null);
        Assert.Equal(Lf(WholePlan), Dump(vm));

        vm.ViewMode = "custom";
        vm.CustomAzimuth = 90;
        vm.SeparateComponents = true;
        vm.Gate.RefreshNow();
        Assert.Equal(Lf(WholeProfile), Dump(vm));
    });

    [Fact]
    public void An_active_thconfig_draws_only_the_files_it_reaches() => UiThread.Run(() =>
    {
        var vm = Preview(_workspace, _cfg);
        Assert.Equal(Lf(OnlyA), Dump(vm));
    });

    [Fact]
    public void Without_a_project_the_active_file_is_drawn() => UiThread.Run(() =>
    {
        var vm = Preview(workspace: null, thconfig: null, current: Bind(_b, B));
        Assert.Equal(Lf(CurrentB), Dump(vm));
    });

    [Fact]
    public void The_legend_by_file_carries_each_files_lines() => UiThread.Run(() =>
    {
        var vm = Preview(_workspace, thconfig: null);
        vm.ColorMode = "file";
        Assert.Equal(Lf(ByFile), Dump(vm));
    });

    // The expected texts are raw literals: a checkout with CRLF line endings (Windows) gives them CRLF.
    private static string Lf(string expected) => expected.ReplaceLineEndings("\n");

    private const string WholePlan = """
        L 0 -0 0 -10 a.0 a.1 a <dir>/a.th 0 5
        L 0 -10 10 -10 a.1 a.2 a <dir>/a.th 0 6
        L 10 -10 10 -15 b.0 b.1 b <dir>/b.th 0 5
        L 0 -0 8.660254 -0 c.0 c.1 c <dir>/c.th 1 4
        S 0 -10 0 -7 a.1 a 0 Splay · from a.1  (3 m, 180°/0°) · "Invented A"
        P 0 -0 a.0 Station 0 Station · a.0 · "Invented A" | a.0
        a.th
        P 0 -10 a.1 Station 0 Station · a.1 · "Invented A" | a.1
        a.th
        P 10 -10 a.2 Station 0 Station · a.2 · [continuation] — goes on · "Invented A" | a.2
        [continuation]
        a.th
        goes on
        P 10 -15 b.1 Station 0 Station · b.1 | b.1
        b.th
        P 0 -0 c.0 Station 1 Station · c.0 | c.0
        c.th
        P 8.660254 -0 c.1 Station 1 Station · c.1 | c.1
        c.th
        M 10 -10 a.2 ContinuationFlag 0
        E 10 -10 2@a = 0@b 0 Junction · 2@a = 0@b · a ↔ b | a.2 · a.th
        b.0 · b.th
        equate: main.th
        joins b to the end of a | a,b <dir>/main.th
        G a a  (2) survey Survey a · "Invented A" · invented cave a 0 -10 10 -0 True
        G b b  (1) survey Survey b · invented cave b 10 -15 10 -10 True
        G c c  (1) survey Survey c 0 -0 8.660254 -0 True
        T Plan · 4 legs · 3 surveys · 3 files · 3/3 groups · 1 junction · 1 lead (preview only — not a Therion render)
        """ + "\n";
    private const string WholeProfile = """
        L 0 0 0 0 a.0 a.1 a <dir>/a.th 0 5
        L 0 0 10 0 a.1 a.2 a <dir>/a.th 0 6
        L 10 0 10 0 b.0 b.1 b <dir>/b.th 0 5
        L 12.5 0 21.160254 5 c.0 c.1 c <dir>/c.th 1 4
        S 0 0 0 0 a.1 a 0 Splay · from a.1  (3 m, 180°/0°) · "Invented A"
        P 0 0 a.0 Station 0 Station · a.0 · "Invented A" | a.0
        a.th
        P 0 0 a.1 Station 0 Station · a.1 · "Invented A" | a.1
        a.th
        P 10 0 a.2 Station 0 Station · a.2 · [continuation] — goes on · "Invented A" | a.2
        [continuation]
        a.th
        goes on
        P 10 0 b.1 Station 0 Station · b.1 | b.1
        b.th
        P 12.5 0 c.0 Station 1 Station · c.0 | c.0
        c.th
        P 21.160254 5 c.1 Station 1 Station · c.1 | c.1
        c.th
        M 10 0 a.2 ContinuationFlag 0
        E 10 0 2@a = 0@b 0 Junction · 2@a = 0@b · a ↔ b | a.2 · a.th
        b.0 · b.th
        equate: main.th
        joins b to the end of a | a,b <dir>/main.th
        G a a  (2) survey Survey a · "Invented A" · invented cave a 0 0 10 0 True
        G b b  (1) survey Survey b · invented cave b 10 0 10 0 True
        G c c  (1) survey Survey c 12.5 0 21.160254 5 True
        T Profile 90° · 4 legs · 3 surveys · 3 files · 3/3 groups · 1 junction · 1 lead (preview only — not a Therion render)
        """ + "\n";
    private const string OnlyA = """
        L 0 -0 0 -10 a.0 a.1 a <dir>/a.th 0 5
        L 0 -10 10 -10 a.1 a.2 a <dir>/a.th 0 6
        S 0 -10 0 -7 a.1 a 0 Splay · from a.1  (3 m, 180°/0°) · "Invented A"
        P 0 -0 a.0 Station 0 Station · a.0 · "Invented A" | a.0
        a.th
        P 0 -10 a.1 Station 0 Station · a.1 · "Invented A" | a.1
        a.th
        P 10 -10 a.2 Station 0 Station · a.2 · [continuation] — goes on · "Invented A" | a.2
        [continuation]
        a.th
        goes on
        M 10 -10 a.2 ContinuationFlag 0
        G a a  (2) survey Survey a · "Invented A" · invented cave a 0 -10 10 -0 True
        T Plan · 2 legs · 1 survey · 1 file · 1 lead (preview only — not a Therion render)
        """ + "\n";
    private const string CurrentB = """
        L 0 -0 0 -5 b.0 b.1 b <dir>/b.th 0 5
        P 0 -0 b.0 Station 0 Station · b.0 | b.0
        b.th
        P 0 -5 b.1 Station 0 Station · b.1 | b.1
        b.th
        G b b  (1) survey Survey b · invented cave b 0 -5 0 -0 True
        T Plan · 1 leg · 1 survey · 1 file (preview only — not a Therion render)
        """ + "\n";
    private const string ByFile = """
        L 0 -0 0 -10 a.0 a.1 a <dir>/a.th 0 5
        L 0 -10 10 -10 a.1 a.2 a <dir>/a.th 0 6
        L 10 -10 10 -15 b.0 b.1 b <dir>/b.th 0 5
        L 0 -0 8.660254 -0 c.0 c.1 c <dir>/c.th 1 4
        S 0 -10 0 -7 a.1 a 0 Splay · from a.1  (3 m, 180°/0°) · "Invented A"
        P 0 -0 a.0 Station 0 Station · a.0 · "Invented A" | a.0
        a.th
        P 0 -10 a.1 Station 0 Station · a.1 · "Invented A" | a.1
        a.th
        P 10 -10 a.2 Station 0 Station · a.2 · [continuation] — goes on · "Invented A" | a.2
        [continuation]
        a.th
        goes on
        P 10 -15 b.1 Station 0 Station · b.1 | b.1
        b.th
        P 0 -0 c.0 Station 1 Station · c.0 | c.0
        c.th
        P 8.660254 -0 c.1 Station 1 Station · c.1 | c.1
        c.th
        M 10 -10 a.2 ContinuationFlag 0
        G <dir>/a.th a.th  (2) file File a.th · invented cave a 0 -10 10 -0 True
        G <dir>/b.th b.th  (1) file File b.th · invented cave b 10 -15 10 -10 True
        G <dir>/c.th c.th  (1) file File c.th 0 -0 8.660254 -0 True
        T Plan · 4 legs · 3 surveys · 3 files · 3/3 groups · 1 lead (preview only — not a Therion render)
        """ + "\n";
}
