// LochViewer (dankez-caveview) as the 3D panel's second viewer:
//   * the vendored library is the release folder unchanged (its lib.SHA256SUMS, as embedded and on disk);
//   * the asset host routes lochviewer.html, its script and stylesheet, and the library folder, with the
//     release's MIME types and policy, over the real loopback listener;
//   * the view model opens the page the setting names, follows a change of the setting, greys out what the
//     page's 'ready' says the viewer lacks and never sends it, and words LochViewer's error codes.
// The page itself is checked in browsers by tests/lochviewer-page, and in the real web view by the UI tests.

using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

[Collection(UiLanguageCollection.Name)]
public sealed class LochViewerHostTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ThIDE.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("ThIDE.sln not found above the test output");
    }

    /// <summary>The release's checksums: relative path → SHA-256 hex.</summary>
    private static Dictionary<string, string> Checksums(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split("  ", 2))
            .ToDictionary(p => p[1].StartsWith("./", StringComparison.Ordinal) ? p[1][2..] : p[1], p => p[0], StringComparer.Ordinal);

    private static string Sha(Stream s) => Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();

    // ---- the vendored library ----

    [Fact]
    public void The_embedded_library_is_the_release_folder_unchanged()
    {
        var sums = Checksums(LochViewerLibrary.ReadChecksums() ?? throw new InvalidOperationException("no lib.SHA256SUMS resource"));
        Assert.Equal(31, sums.Count);
        Assert.Equal(sums.Keys.OrderBy(k => k, StringComparer.Ordinal), LochViewerLibrary.Files);   // nothing missing, nothing extra
        foreach (var (path, sha) in sums)
        {
            using var s = LochViewerLibrary.Open(path)!;
            Assert.True(sha == Sha(s), path + " differs from the release");
        }
        Assert.True(LochViewerLibrary.IsAvailable);
        Assert.Contains("licenses/THIRD-PARTY-NOTICES.txt", LochViewerLibrary.Files);
        Assert.Contains("licenses/LICENSE-Apache-2.0.txt", LochViewerLibrary.Files);
    }

    [Fact]
    public void The_vendored_folder_on_disk_passes_its_checksums()
    {
        // what a checkout holds (.gitattributes keeps git from converting line endings in it)
        var root = Path.Combine(RepoRoot(), "ThIDE", "Vendor", "lochviewer");
        var sums = Checksums(File.ReadAllText(Path.Combine(root, "lib.SHA256SUMS")));
        var lib = Path.Combine(root, "lib");
        var onDisk = Directory.EnumerateFiles(lib, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(lib, f).Replace(Path.DirectorySeparatorChar, '/'))
            .OrderBy(f => f, StringComparer.Ordinal).ToList();
        Assert.Equal(sums.Keys.OrderBy(k => k, StringComparer.Ordinal), onDisk);
        foreach (var (path, sha) in sums)
        {
            using var s = File.OpenRead(Path.Combine(lib, path));
            Assert.True(sha == Sha(s), path + " differs from the release (line endings converted?)");
        }
        Assert.Contains("ThIDE/Vendor/lochviewer/** -text", File.ReadAllText(Path.Combine(RepoRoot(), ".gitattributes")));
    }

    // ---- the asset host ----

    [Theory]
    [InlineData("assets/InterVariable-Drms9lcZ.woff2", "font/woff2")]
    [InlineData("lochviewer.js", "text/javascript; charset=utf-8")]
    [InlineData("assets/parser.worker-Et-IncjT.js", "text/javascript; charset=utf-8")]
    [InlineData("assets/cave_limestone.webp", "image/webp")]
    [InlineData("assets/terrainShading.worker-DQ0WYgkF.js", "text/javascript; charset=utf-8")]
    [InlineData("licenses/THIRD-PARTY-NOTICES.txt", "text/plain; charset=utf-8")]
    [InlineData("lochviewer-host.css", "text/css; charset=utf-8")]
    public void Library_files_get_the_release_MIME_types(string path, string expected) =>
        Assert.Equal(expected, Caveview3DAssetHost.MimeTypeFor(path));

    [Theory]
    [InlineData("/lochviewer.html", "LochViewerPage", "lochviewer.html")]
    [InlineData("/lochviewer-host.js", "LochViewerPage", "lochviewer-host.js")]
    [InlineData("/lochviewer-host.css", "LochViewerPage", "lochviewer-host.css")]
    [InlineData("/lochviewer-full.html", "LochViewerPage", "lochviewer-full.html")]
    [InlineData("/lochviewer-full.js", "LochViewerPage", "lochviewer-full.js")]
    [InlineData("/lochviewer/lib/lochviewer.js", "LochViewerLib", "lochviewer.js")]
    [InlineData("/lochviewer/lib/assets/speleo.worker-C4u0HtrA.js", "LochViewerLib", "assets/speleo.worker-C4u0HtrA.js")]
    public void LochViewer_paths_map_to_their_files(string path, string kind, string expected)
    {
        var asset = Caveview3DAssetHost.MapRequestToAsset(path);
        Assert.NotNull(asset);
        Assert.Equal(kind, asset!.Value.Kind.ToString());
        Assert.Equal(expected, asset.Value.Path);
    }

    [Theory]
    [InlineData("/lochviewer/lib/")]
    [InlineData("/lochviewer/lib/../../secrets")]
    [InlineData("/lochviewer/other.js")]
    [InlineData("/lochviewer.js")]
    public void Other_LochViewer_paths_are_refused(string path) => Assert.Null(Caveview3DAssetHost.MapRequestToAsset(path));

    [Fact]
    public void Every_file_lochviewer_html_loads_is_served()
    {
        var dir = Path.Combine(RepoRoot(), "ThIDE", "Assets", "lochviewer");
        var html = File.ReadAllText(Path.Combine(dir, "lochviewer.html"));
        var refs = System.Text.RegularExpressions.Regex.Matches(html, "(?:src|href)=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(new[] { "lochviewer-host.css", "lochviewer-host.js" }, refs.Order());
        foreach (var r in refs)
        {
            Assert.Equal(Caveview3DAssetHost.AssetKind.LochViewerPage, Caveview3DAssetHost.MapRequestToAsset("/" + r)?.Kind);
            Assert.True(File.Exists(Path.Combine(dir, r)), r);
        }
        // the library the script imports by address
        var script = File.ReadAllText(Path.Combine(dir, "lochviewer-host.js"));
        var lib = System.Text.RegularExpressions.Regex.Match(script, "LIBRARY = \"([^\"]+)\"").Groups[1].Value;
        var asset = Caveview3DAssetHost.MapRequestToAsset("/" + lib);
        Assert.Equal(Caveview3DAssetHost.AssetKind.LochViewerLib, asset?.Kind);
        using var s = LochViewerLibrary.Open(asset!.Value.Path);
        Assert.NotNull(s);
        // no inline script or style: the page runs under the release's policy
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("<style", html);
        Assert.DoesNotContain("style=", html);
        Assert.Contains(Caveview3DAssetHost.LochViewerContentSecurityPolicy, html);
    }

    [Fact]
    public void Every_file_lochviewer_full_html_loads_is_served()
    {
        var dir = Path.Combine(RepoRoot(), "ThIDE", "Assets", "lochviewer");
        var html = File.ReadAllText(Path.Combine(dir, "lochviewer-full.html"));
        var refs = System.Text.RegularExpressions.Regex.Matches(html, "(?:src|href)=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(new[] { "lochviewer-full.js", "lochviewer-host.css" }, refs.Order());
        foreach (var r in refs) Assert.Equal(Caveview3DAssetHost.AssetKind.LochViewerPage, Caveview3DAssetHost.MapRequestToAsset("/" + r)?.Kind);
        var script = File.ReadAllText(Path.Combine(dir, "lochviewer-full.js"));
        var lib = System.Text.RegularExpressions.Regex.Match(script, "LIBRARY = \"([^\"]+)\"").Groups[1].Value;
        Assert.Equal(Caveview3DAssetHost.AssetKind.LochViewerLib, Caveview3DAssetHost.MapRequestToAsset("/" + lib)?.Kind);
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("<style", html);
        Assert.Contains(Caveview3DAssetHost.LochViewerContentSecurityPolicy, html);
    }

    [Fact]
    public async Task The_listener_serves_the_page_and_the_library_unchanged()
    {
        var assets = Path.Combine(RepoRoot(), "ThIDE", "Assets");
        string Local(Uri u) => Path.Combine(assets, u.AbsolutePath.TrimStart('/')["Assets/".Length..].Replace('/', Path.DirectorySeparatorChar));
        var modelDir = Path.Combine(Path.GetTempPath(), "ThIDE-test", Guid.NewGuid().ToString("N"));
        using var host = new Caveview3DAssetHost(null, modelDir, u => File.Exists(Local(u)), u => File.OpenRead(Local(u)));
        Assert.True(host.IsLochViewerAvailable);
        Assert.True(host.IsEngineAvailable(Model3DEngines.LochViewer));
        Assert.True(host.TryStart());
        var url = host.ViewerUrlFor(Model3DEngines.LochViewer)!;
        Assert.EndsWith("/lochviewer.html", url);
        Assert.EndsWith("/viewer.html", host.ViewerUrlFor(Model3DEngines.CaveView));
        var origin = url[..url.LastIndexOf('/')];

        using var http = new HttpClient();
        using (var page = await http.GetAsync(url))
        {
            Assert.True(page.IsSuccessStatusCode);
            Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
            Assert.Equal(Caveview3DAssetHost.LochViewerContentSecurityPolicy, string.Join("", page.Headers.GetValues("Content-Security-Policy")));
        }

        var sums = Checksums(LochViewerLibrary.ReadChecksums()!);
        foreach (var (path, sha) in sums)
        {
            using var res = await http.GetAsync(origin + "/lochviewer/lib/" + path);
            Assert.True(res.IsSuccessStatusCode, path);
            Assert.Equal(Caveview3DAssetHost.MimeTypeFor(path).Split(';')[0], res.Content.Headers.ContentType?.MediaType);
            // under nosniff a file the viewer fetches must have its real type (the .webp texture since slx.13);
            // only the type declarations, which no page loads, may go out untyped
            if (path != "lochviewer.d.ts")
                Assert.True(res.Content.Headers.ContentType?.MediaType != "application/octet-stream", path + " is served untyped");
            Assert.Equal("nosniff", string.Join("", res.Headers.GetValues("X-Content-Type-Options")));
            Assert.True(sha == Sha(await res.Content.ReadAsStreamAsync()), path + " is not served byte for byte");
        }
        using (var missing = await http.GetAsync(origin + "/lochviewer/lib/assets/nothing.js"))
            Assert.Equal(System.Net.HttpStatusCode.NotFound, missing.StatusCode);
    }

    // ---- the view model ----

    private sealed class FakeHost : ICaveview3DAssetHost
    {
        public bool LochViewerPresent { get; init; } = true;
        public bool IsAvailable => true;
        public bool IsListening => true;
        public bool TryStart() => true;
        public string? ViewerUrl => "http://127.0.0.1:1/viewer.html";
        public bool IsEngineAvailable(string engine) => engine != Model3DEngines.LochViewer || LochViewerPresent;
        public string? ViewerUrlFor(string engine) =>
            engine == Model3DEngines.LochViewer ? "http://127.0.0.1:1/lochviewer.html" : ViewerUrl;
        public string? StageModel(string modelPath) => "m1.lox";
        public void Dispose() { }
    }

    private sealed class FakeShell : Therion.Build.IShellOpener
    {
        public bool Open(string path) => true;
        public bool RevealInFileManager(string path) => true;
    }

    private static AppSettingsService Settings(string engine)
    {
        var s = new AppSettingsService(Path.Combine(Path.GetTempPath(), "ThIDE-test", Guid.NewGuid().ToString("N"), "settings.json"));
        s.Update(st => st with { Model3DViewerEngine = engine });
        return s;
    }

    private static Model3DViewerViewModel Vm(AppSettingsService settings, FakeHost? host = null) =>
        new(host ?? new FakeHost(), new StationSourceResolver(), new NullDocumentService(), new FakeShell(), settings: settings);

    private static void English(Action body) => UiLanguageCollection.In(CultureInfo.InvariantCulture, () => UiThread.Run(body));

    private const string LochReady = """
        {"type":"ready","engine":"lochviewer","version":"2.5.28+d4fa6e04",
         "capabilities":["open","chrome.full","chrome.none","language","stationPick","close","options","views","camera","focus","mark","resolveRef"],
         "shadings":["single","height","depth","survey","length","inclination"],
         "options":["legs","splays","surfaceLegs","stations","stationLabels","entrances","walls","scraps","box","grid","hud","shading","projection","autoRotate"]}
        """;

    [Fact]
    public void The_setting_chooses_the_page_and_a_missing_library_falls_back_to_CaveView()
    {
        Assert.Equal(Model3DEngines.CaveView, Model3DViewerViewModel.EffectiveEngine(null, _ => true));
        Assert.Equal(Model3DEngines.CaveView, Model3DViewerViewModel.EffectiveEngine("something", _ => true));
        Assert.Equal(Model3DEngines.LochViewer, Model3DViewerViewModel.EffectiveEngine("lochviewer", _ => true));
        Assert.Equal(Model3DEngines.LochViewer, Model3DViewerViewModel.EffectiveEngine("LochViewer", _ => true));
        Assert.Equal(Model3DEngines.CaveView, Model3DViewerViewModel.EffectiveEngine("lochviewer", e => e != Model3DEngines.LochViewer));
        Assert.Equal(Model3DEngines.CaveView, AppSettings.Default.Model3DViewerEngine);   // CaveView stays the default

        English(() =>
        {
            Tr.Culture = CultureInfo.InvariantCulture;
            Assert.Equal("http://127.0.0.1:1/lochviewer.html", Vm(Settings("lochviewer")).EnsureStarted());
            Assert.Equal("http://127.0.0.1:1/viewer.html", Vm(Settings("caveview")).EnsureStarted());
            var fallback = Vm(Settings("lochviewer"), new FakeHost { LochViewerPresent = false });
            Assert.Equal("http://127.0.0.1:1/viewer.html", fallback.EnsureStarted());
            Assert.False(fallback.IsLochViewer);
        });
    }

    [Fact]
    public void LochViewer_is_given_any_interface_language_and_CaveView_only_those_it_has()
    {
        var de = new CultureInfo("de-DE");
        Assert.Equal("?lang=de", Model3DViewerViewModel.ViewerLanguageQuery(de, Model3DEngines.LochViewer));
        Assert.Equal(string.Empty, Model3DViewerViewModel.ViewerLanguageQuery(de, Model3DEngines.CaveView));
        Assert.Equal("?lang=ro", Model3DViewerViewModel.ViewerLanguageQuery(new CultureInfo("ro-RO"), Model3DEngines.LochViewer));
        Assert.Equal(string.Empty, Model3DViewerViewModel.ViewerLanguageQuery(new CultureInfo("en-GB"), Model3DEngines.LochViewer));
    }

    [Fact]
    public void Switching_the_setting_loads_the_other_page_once_the_panel_is_open() => English(() =>
    {
        Tr.Culture = CultureInfo.InvariantCulture;
        var settings = Settings("caveview");
        var vm = Vm(settings);
        var navigations = new List<string>();
        vm.NavigateRequested += (_, url) => navigations.Add(url);

        settings.Update(st => st with { Model3DViewerEngine = "lochviewer" });   // panel not open yet: nothing to reload
        Assert.Empty(navigations);
        Assert.True(vm.IsLochViewer);
        Assert.Equal("http://127.0.0.1:1/lochviewer.html", vm.EnsureStarted());

        settings.Update(st => st with { Model3DShadingMode = "survey" });          // another setting: the page stays
        Assert.Empty(navigations);
        settings.Update(st => st with { Model3DViewerEngine = "caveview" });
        Assert.Equal(new[] { "http://127.0.0.1:1/viewer.html" }, navigations);
        Assert.False(vm.IsLochViewer);
    });

    [Fact]
    public void What_LochViewer_lacks_is_greyed_out_and_never_sent() => English(() =>
    {
        var vm = Vm(Settings("lochviewer"));
        var scripts = new List<string>();
        vm.ScriptRequested += (_, js) => scripts.Add(js);
        vm.EnsureStarted();
        // before 'ready' nothing is known, and nothing is greyed out
        Assert.True(vm.CanToggleLight);

        vm.DirectionalLightOn = true;
        vm.OnWebMessage(LochReady);
        Assert.False(vm.CanToggleLight);                 // no terrain in the library build
        Assert.True(vm.CanToggleWalls && vm.CanToggleSplays && vm.CanToggleSurface && vm.CanToggleStations && vm.CanToggleLabels
                    && vm.CanToggleNames && vm.CanToggleBox && vm.CanToggleAutoRotate && vm.CanToggleHud);
        Assert.True(vm.CanSetView && vm.CanResetView && vm.CanSetProjection && vm.CanShowSidebar);
        Assert.True(vm.CanShadeHeight && vm.CanShadeSurvey && vm.CanShadeLength && vm.CanShadeInclination && vm.CanShadeSingle);
        Assert.Contains(scripts, s => s.StartsWith("cvToggle(\"walls\"", StringComparison.Ordinal));
        Assert.DoesNotContain(scripts, s => s.Contains("\"light\"", StringComparison.Ordinal));

        // a viewer that reports less: those controls grey out and their calls are not made
        scripts.Clear();
        vm.OnWebMessage("""{"type":"ready","capabilities":["open","chrome.none"],"shadings":["single","height"],"options":["walls"]}""");
        Assert.False(vm.CanSetView || vm.CanResetView || vm.CanSetProjection || vm.CanShowSidebar || vm.CanToggleSplays);
        Assert.False(vm.CanShadeSurvey);
        // its 'ready' re-sends the state: only what the viewer has
        Assert.Contains("cvToggle(\"walls\",true)", scripts);
        Assert.DoesNotContain(scripts, s => s.StartsWith("cvSetCamera", StringComparison.Ordinal) || s.StartsWith("cvSetSidebar", StringComparison.Ordinal)
                                         || s.Contains("\"splays\"", StringComparison.Ordinal));
        scripts.Clear();
        vm.SetShadingCommand.Execute("survey");
        vm.SetViewCommand.Execute("plan");
        vm.SetCameraCommand.Execute("orthographic");
        vm.ResetViewCommand.Execute(null);
        vm.SidebarOn = true;
        vm.SplaysOn = true;
        Assert.Empty(scripts);

        // CaveView's page reports nothing: everything is enabled again
        vm.OnWebMessage("""{"type":"ready"}""");
        Assert.True(vm.CanToggleLight && vm.CanSetView && vm.CanShadeSurvey && vm.CanShowSidebar);
    });

    [Fact]
    public void LochViewer_codes_become_ThIDE_sentences() => English(() =>
    {
        Tr.Culture = CultureInfo.InvariantCulture;
        var model = Path.Combine(Path.GetTempPath(), "ThIDE-test", Guid.NewGuid().ToString("N"), "cave.lox");
        Directory.CreateDirectory(Path.GetDirectoryName(model)!);
        File.WriteAllText(model, "x");
        var vm = Vm(Settings("lochviewer"));
        vm.EnsureStarted();
        vm.OnWebMessage(LochReady);

        vm.LoadModel(model);
        vm.OnWebMessage("""{"type":"alert","code":"unreadable","message":"unreadable","detail":"bad header"}""");
        Assert.Equal(string.Format(Tr.Get("M3D_LoadFailed"), "cave.lox", Tr.Get("M3D_FailUnreadable")), vm.Status);

        vm.LoadModel(model);
        vm.OnWebMessage("""{"type":"alert","code":"unsupported_format","message":"unsupported_format"}""");
        Assert.Contains(Tr.Get("M3D_FailFormat"), vm.Status);

        vm.OnWebMessage("""{"type":"error","code":"webgl_unavailable","message":"no context"}""");
        Assert.Equal(Tr.Get("M3D_FailWebGl"), vm.Status);
        vm.OnWebMessage("""{"type":"error","code":"library_missing","message":"404"}""");
        Assert.Equal(Tr.Get("M3D_FailLibrary"), vm.Status);

        // the end of a splay (Q18): the station is shown, and the status line says the splay end is not marked
        vm.OnWebMessage("""{"type":"shown","target":"cave.1","kind":"station","name":"cave.1","splay":"unsupported","angle":null}""");
        Assert.Equal(string.Format(Tr.Get("M3D_ShownSplayUnsupported"), "cave.1"), vm.Status);
        Assert.NotEqual("M3D_ShownSplayUnsupported", Tr.Get("M3D_ShownSplayUnsupported"));

        // the full interface's own full-screen control asks; ThIDE does it, once
        var requests = new List<bool>();
        vm.FullscreenRequested += (_, on) => requests.Add(on);
        vm.OnWebMessage("""{"type":"fullscreen","on":true}""");
        vm.OnWebMessage("""{"type":"fullscreen","on":true}""");
        vm.OnWebMessage("""{"type":"fullscreen","on":false}""");
        Assert.Equal(new[] { true, false }, requests);
    });

    // ---- the full viewer window ----

    [Fact]
    public void The_full_viewer_address_carries_the_model_the_language_and_the_state()
    {
        var url = Model3DViewerViewModel.FullViewerUrl("http://127.0.0.1:1/lochviewer.html", "m 2.lox", "?lang=ro", "{\"mark\":\"a.b c\"}");
        Assert.StartsWith("http://127.0.0.1:1/lochviewer-full.html?model=m%202.lox&lang=ro#", url);
        Assert.Equal("{\"mark\":\"a.b c\"}", Uri.UnescapeDataString(url[(url.IndexOf('#') + 1)..]));
        Assert.Equal("http://127.0.0.1:1/lochviewer-full.html?model=m1.lox#%7B%7D",
            Model3DViewerViewModel.FullViewerUrl("http://127.0.0.1:1/lochviewer.html", "m1.lox", "", "{}"));
    }

    [Fact]
    public void Full_viewer_opens_from_the_panels_state_and_its_clicks_reach_the_source() => English(() =>
    {
        Tr.Culture = CultureInfo.InvariantCulture;
        var model = Path.Combine(Path.GetTempPath(), "ThIDE-test", Guid.NewGuid().ToString("N"), "cave.lox");
        Directory.CreateDirectory(Path.GetDirectoryName(model)!);
        File.WriteAllText(model, "x");
        var vm = Vm(Settings("lochviewer"));
        var scripts = new List<string>();
        var windows = new List<FullViewerRequest>();
        vm.ScriptRequested += (_, js) => scripts.Add(js);
        vm.FullViewerRequested += (_, r) => windows.Add(r);
        vm.EnsureStarted();
        Assert.False(vm.CanOpenFullViewer);              // no page yet
        vm.OnWebMessage(LochReady);
        vm.LoadModel(model);
        Assert.False(vm.CanOpenFullViewer);              // still loading
        vm.OnWebMessage("""{"type":"loaded","format":".lox","stations":4,"stationRefs":true}""");
        Assert.True(vm.CanOpenFullViewer);

        vm.OpenFullViewerCommand.Execute(null);
        Assert.Equal("cvRequestFullViewer()", scripts[^1]);
        vm.OnWebMessage("""{"type":"fullViewer","camera":{"azimuth":1,"polar":0.5,"zoom":2,"target":{"x":1,"y":2,"z":3},"projection":"perspective"},"mark":"cave.1","options":{"stations":false},"shading":"height"}""");
        var w = Assert.Single(windows);
        Assert.StartsWith("http://127.0.0.1:1/lochviewer-full.html?model=m1.lox#", w.Url);
        var state = JsonDocument.Parse(Uri.UnescapeDataString(w.Url[(w.Url.IndexOf('#') + 1)..])).RootElement;
        Assert.Equal("cave.1", state.GetProperty("mark").GetString());
        Assert.Equal(2, state.GetProperty("camera").GetProperty("zoom").GetDouble());
        Assert.False(state.GetProperty("options").GetProperty("stations").GetBoolean());
        Assert.Equal("cave.lox — LochViewer", w.Title);
        Assert.Equal("cave.lox", w.ModelName);

        // the window's page: shown, failed, and a station clicked there goes to the source resolver like the panel's
        Assert.Equal(string.Empty, vm.OnFullViewerMessage("""{"type":"fullLoaded","name":"m1.lox"}"""));
        Assert.Equal(Tr.Get("M3D_FailWebGl"), vm.OnFullViewerMessage("""{"type":"fullFailed","code":"webgl_unavailable"}"""));
        Assert.Equal(Tr.Get("M3D_FailViewer"), vm.OnFullViewerMessage("""{"type":"fullFailed","code":"unreadable"}"""));
        vm.Status = "before";
        Assert.Null(vm.OnFullViewerMessage("""{"type":"station","station":"cave.1","x":0,"y":0,"z":0}"""));
        Assert.NotEqual("before", vm.Status);
        Assert.Null(vm.OnFullViewerMessage("not json"));
        // a 'ready' or 'loaded' from the window never touches the panel's state
        Assert.Null(vm.OnFullViewerMessage("""{"type":"ready","capabilities":[]}"""));
        Assert.True(vm.CanToggleWalls);

        // CaveView has no full viewer
        var cave = Vm(Settings("caveview"));
        cave.EnsureStarted();
        cave.OnWebMessage("""{"type":"ready"}""");
        cave.LoadModel(model);
        cave.OnWebMessage("""{"type":"loaded"}""");
        Assert.False(cave.CanOpenFullViewer);
    });
}
