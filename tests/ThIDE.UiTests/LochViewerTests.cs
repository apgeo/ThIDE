using System.Text.Json;

namespace ThIDE.UiTests;

/// <summary>
/// The 3D panel with the viewer setting on LochViewer, in the real web view (WebKitGTK on Linux): the page
/// loads the vendored library from the asset host, reports 'ready' with what the viewer can do, shows the
/// model Therion built, and answers "Show in 3D". Skips itself when Therion isn't installed.
/// </summary>
[Collection(PointerCollection.Name)]
public class LochViewerTests
{
    private const string LochViewerSettings = """{ "Model3DViewerEngine": "lochviewer" }""";

    private static bool HasTherion() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Any(d => File.Exists(Path.Combine(d, OperatingSystem.IsWindows() ? "therion.exe" : "therion")));

    private static async Task<string> BuiltDemo()
    {
        var dir = ThideApp.CopyFixture("demo-cave");
        await using (var build = await ThideApp.StartAsync(dir, "demo.thconfig"))
        {
            await build.WaitAsync("role:TabItem;name:demo.thconfig;state:selected");
            await build.InvokeAsync("#Toolbar.Compile");
            for (int i = 0; i < 120 && !File.Exists(Path.Combine(dir, "demo.lox")); i++) await Task.Delay(500);
        }
        Assert.True(File.Exists(Path.Combine(dir, "demo.lox")), "Therion did not write demo.lox");
        return dir;
    }

    private static bool HasTool(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Any(d => File.Exists(Path.Combine(d, name)));

    /// <summary>Runs a tool and fails the test with its output when it does not succeed.</summary>
    private static void Run(string file, string args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(file, args)
        {
            UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true,
        };
        using var p = System.Diagnostics.Process.Start(psi)!;
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit(10_000);
        Assert.True(p.ExitCode == 0, $"{file} {args} failed ({p.ExitCode}): {err} "
            + $"DISPLAY={Environment.GetEnvironmentVariable("DISPLAY")} XAUTHORITY={Environment.GetEnvironmentVariable("XAUTHORITY")}");
    }

    private static async Task<string> Viewer(ThideApp app, string property) =>
        (await app.GetAsync("#Viewer3D.View", "DataContext.Viewer." + property)).GetProperty("properties")
            .GetProperty("DataContext.Viewer." + property).ToString();

    [UiFact]
    public async Task LochViewer_shows_the_built_model_and_greys_out_what_it_lacks()
    {
        if (!HasTherion()) return;
        var dir = await BuiltDemo();
        // A station added after the build: the source has it, the model does not.
        var th = Path.Combine(dir, "demo.th");
        File.WriteAllText(th, File.ReadAllText(th).Replace("2 5 9.0 300 -30", "2 5 9.0 300 -30\n    5 6 4.0 10 0"));

        await using var app = await ThideApp.StartWithSettingsAsync(LochViewerSettings, dir, "demo.thconfig", "demo.th");
        await app.WaitAsync("role:TabItem;name:3D Viewer");
        await app.InvokeAsync("role:TabItem;name:3D Viewer");
        // The status line names the model alone once LochViewer's page has reported it loaded over the bridge.
        await app.WaitAsync("#Viewer3D.Status;name:demo.lox", timeoutMs: 45_000);

        Assert.Equal("True", await Viewer(app, "IsLochViewer"));
        // 'ready' said what the viewer has: no directional light (no terrain in the library build), the rest on
        Assert.Equal("False", await Viewer(app, "CanToggleLight"));
        foreach (var can in new[] { "CanToggleWalls", "CanToggleSplays", "CanSetView", "CanSetProjection", "CanShadeSurvey", "CanShowSidebar" })
            Assert.True(await Viewer(app, can) == "True", can);

        async Task ShowIn3D(string station)
        {
            await app.InvokeAsync("role:TabItem;name:demo.th");
            await app.InvokeAsync("#Document.Tab.Measurements", "select");
            await app.InvokeAsync("#Document.Measurements.Tab.Stations", "select");
            await app.SetTextAsync("#Document.Stations.Filter", station);
            await app.WaitAsync($"#Document.Stations.Grid >> #CellTextBlock;name:{station}");
            await app.InvokeAsync("#Document.Stations.Grid", "focus");
            await app.KeyAsync("#Document.Stations.Grid", "Down");   // selects the one row left
            await app.InvokeAsync("#Document.Stations.Grid", "contextmenu");
            await app.InvokeAsync("#Document.Stations.Grid.ShowIn3D");
        }

        // resolveRef + focusStation found and marked it…
        await ShowIn3D("3");
        await app.WaitAsync("#Viewer3D.Status;name:Showing demo.3 in 3D.", timeoutMs: 30_000);
        // …and a name the model does not have takes ThIDE's "not in the loaded model" path.
        await ShowIn3D("6");
        await app.WaitAsync("#Viewer3D.Status;name~:demo\\.6.*not in the loaded model", timeoutMs: 30_000);

        // A real click on a station, in the web view: Show in 3D centres station 3, a click in the middle of
        // the view is reported by the page, and ThIDE opens its line in the source ("Station demo.3").
        // Needs xdotool on the virtual display (CI installs it). LochViewer up to v2.5.15-slx.6 picks only a
        // station whose square is shown, and the Stations toggle is off by default: turned on first.
        if (OperatingSystem.IsLinux() && HasTool("xdotool"))
        {
            // (In the docked panel the toggle sits in the "⋯" flyout, out of the automation tree; full screen
            // gives the toolbar its whole width.)
            await app.InvokeAsync("role:TabItem;name:3D Viewer");
            await app.InvokeAsync("#Viewer3D.FullScreen");
            await app.WaitAsync("#Viewer3D.Stations");
            if (!await app.ExistsAsync("#Viewer3D.Stations;state:checked")) await app.InvokeAsync("#Viewer3D.Stations");
            await app.WaitAsync("#Viewer3D.Stations;state:checked");
            await app.InvokeAsync("#Viewer3D.ExitFullScreen");
            await app.WaitAsync("#Viewer3D.FullScreen");
            await ShowIn3D("3");
            await app.WaitAsync("#Viewer3D.Status;name:Showing demo.3 in 3D.", timeoutMs: 30_000);
            await Task.Delay(1500);   // the flight has ended when 'shown' arrives; let the next frames draw

            var bounds = (await app.GetAsync("#Viewer3D.WebHost")).GetProperty("bounds");
            int x = bounds[0].GetInt32() + bounds[2].GetInt32() / 2, y = bounds[1].GetInt32() + bounds[3].GetInt32() / 2;
            Run("xdotool", $"mousemove {x} {y} click 1");
            await app.WaitAsync("#Viewer3D.Status;name:Station demo.3", timeoutMs: 15_000);
        }

        // The page's console reached ThIDE's log, and the viewer reported no error.
        Assert.DoesNotContain("3D viewer: webgl_unavailable", app.Output);
        Assert.DoesNotContain("3D viewer: library_missing", app.Output);
    }
}

/// <summary>
/// Tests that press the mouse at screen coordinates (xdotool). xUnit runs the other test classes in parallel, and
/// their ThIDE windows share the virtual display: one of them can lie over the point pressed. These run alone,
/// after the parallel ones.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PointerCollection
{
    public const string Name = "Pointer";
}
