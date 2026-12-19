using Therion.Semantics;
using Therion.Syntax;
using Therion.Workspace.Editing;

namespace Therion.Workspace.Tests;

/// <summary>
/// The workspace does as little work as a change needs: the loader parses each level of the include
/// graph in parallel, .xvi files are re-read only when they change, a buffer overlay reuses a parse
/// (and its bind) the editor already made, and only buffers whose text changed are overlaid again.
/// Invented files in a temp folder.
/// </summary>
public sealed class WorkspaceIncrementalTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private string Write(string relative, string text)
    {
        var path = Path.GetFullPath(Path.Combine(_dir.Path, relative));   // native separators, as the workspace keys files
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static TherionWorkspace NewWorkspace(ParserOptions? options = null) =>
        new(new InMemoryParseCache(), new WorkspaceOptions { DisableDiskCache = true, ParserOptions = options });

    private static string Survey(string name, params string[] inputs) =>
        string.Concat(inputs.Select(i => $"input {i}\n"))
        + $"survey {name}\n  centreline\n    1 2 3.5 10 -5\n  endcentreline\nendsurvey\n";

    // ---- parallel loader -------------------------------------------------------------------

    // Three levels, a file reached from two parents, a cycle, a missing target, files in sub-folders,
    // an extensionless input and a .th2: enough to tell a level-parallel walk from a serial one.
    private string WriteProject()
    {
        var level2 = Enumerable.Range(0, 24).Select(i => $"deep/d{i}.th").ToArray();
        foreach (var (file, i) in level2.Select((f, i) => (f, i)))
            Write(file, Survey($"d{i}", i % 5 == 0 ? "../shared.th" : "../a.th"));   // back-edges form cycles
        Write("shared.th", Survey("shared", "missing.th"));
        Write("a.th", Survey("a", level2.Take(12).ToArray()));
        Write("b.th", Survey("b", level2.Skip(12).Append("shared").ToArray()));
        Write("plan.th2", "encoding utf-8\nscrap s1 -projection plan\nendscrap\n");
        return Write("thconfig", "source a.th\nsource b.th\nsource plan.th2\n");
    }

    // The loader as it was: a FIFO walk, one file at a time.
    private static List<string> SerialWalk(string entry)
    {
        var order = new List<string>();
        var visited = new HashSet<string>(FilePaths.Comparer);
        var queue = new Queue<string>();
        queue.Enqueue(Path.GetFullPath(entry));
        while (queue.Count > 0)
        {
            var path = queue.Dequeue();
            if (!visited.Add(path) || !File.Exists(path)) continue;
            order.Add(path);
            var parsed = TherionWorkspace.ParseText(path, EncodingResolver.ReadAllText(path));
            if (parsed.Value is { } file)
                foreach (var dep in SourceGraph.Dependencies(file, path, File.Exists)) queue.Enqueue(dep);
        }
        return order;
    }

    [Fact]
    public async Task The_parallel_loader_loads_the_files_of_a_serial_walk_in_its_order()
    {
        var config = WriteProject();
        await using var ws = NewWorkspace();
        await ws.LoadAsync(config);

        var expected = SerialWalk(config);
        Assert.Equal(29, expected.Count);   // thconfig, a, b, plan.th2, 24 deep files, shared
        Assert.Equal(expected, ws.LoadedFiles);

        // Each snapshot is the parse of its file, as a serial load made it.
        foreach (var path in expected)
        {
            var serial = TherionWorkspace.ParseText(path, EncodingResolver.ReadAllText(path));
            var loaded = ws.TryGetFile(path)!;
            Assert.Equal(serial.Diagnostics.Select(d => (d.Code, d.Span)), loaded.Diagnostics.Select(d => (d.Code, d.Span)));
            Assert.Equal(serial.Value!.Children.Length, loaded.Value!.Children.Length);
        }
        var model = ws.BuildSemanticModel();
        Assert.Equal(27, model.SurveysByFullName.Count);
    }

    [Fact]
    public async Task A_cancelled_load_throws()
    {
        var config = WriteProject();
        await using var ws = NewWorkspace();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await ws.LoadAsync(config, cts.Token));
    }

    // ---- .xvi cache ------------------------------------------------------------------------

    private const string Xvi = "set XVIgrids {1.0 m}\nset XVIstations {\n  {0.0 0.0 1}\n  {10.0 0.0 2}\n}\nset XVIshots {\n  {0.0 0.0 10.0 0.0}\n}\n";

    [Fact]
    public async Task An_xvi_file_is_parsed_again_only_when_its_length_or_write_time_changes()
    {
        Write("sketch/one.th2", "scrap s1 -projection plan -sketch a.xvi 0 0\nendscrap\n");
        Write("sketch/two.th2", "scrap s2 -projection plan -sketch b.xvi 0 0\nendscrap\n");
        var a = Write("sketch/a.xvi", Xvi);
        var b = Write("sketch/b.xvi", Xvi);
        var config = Write("thconfig", "source sketch/one.th2\nsource sketch/two.th2\n");
        await using var ws = NewWorkspace();
        await ws.LoadAsync(config);

        var first = ws.BuildSemanticModel().Xvi.ByPath;
        Assert.Equal(2, first.Count);

        var second = ws.BuildSemanticModel().Xvi.ByPath;
        Assert.Same(first[a].File, second[a].File);
        Assert.Same(first[b].File, second[b].File);

        // A longer file is read again; the other one is not.
        File.AppendAllText(a, "set XVIshots {\n  {0.0 0.0 0.0 10.0}\n}\n");
        var third = ws.BuildSemanticModel().Xvi.ByPath;
        Assert.NotSame(second[a].File, third[a].File);
        Assert.Same(second[b].File, third[b].File);

        // Same length, new write time: read again too.
        File.SetLastWriteTimeUtc(b, File.GetLastWriteTimeUtc(b).AddMinutes(-5));
        var fourth = ws.BuildSemanticModel().Xvi.ByPath;
        Assert.NotSame(third[b].File, fourth[b].File);
        Assert.Same(third[a].File, fourth[a].File);

        // A deleted file leaves the index.
        File.Delete(a);
        Assert.False(ws.BuildSemanticModel().Xvi.ByPath.ContainsKey(a));
    }

    [Fact]
    public async Task Writing_an_xvi_beside_a_loaded_scrap_is_a_change()
    {
        Write("sketch/one.th2", "scrap s1 -projection plan -sketch a.xvi 0 0\nendscrap\n");
        var config = Write("thconfig", "source sketch/one.th2\n");
        await using var ws = NewWorkspace();
        await ws.LoadAsync(config);
        Assert.Empty(ws.BuildSemanticModel().Xvi.ByPath);
        long version = ws.Version;

        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ws.WorkspaceChanged += (_, _) => changed.TrySetResult();
        var a = Write("sketch/a.xvi", Xvi);
        Assert.True(await Task.WhenAny(changed.Task, Task.Delay(TimeSpan.FromSeconds(15))) == changed.Task,
            "the new .xvi was not announced");

        Assert.NotEqual(version, ws.Version);   // so a model built for the old version is not kept
        Assert.True(ws.BuildSemanticModel().Xvi.ByPath.ContainsKey(a));
    }

    [Fact]
    public async Task Extra_xvi_files_are_still_taken()
    {
        Write("plan.th2", "scrap s1 -projection plan\nendscrap\n");
        var config = Write("thconfig", "source plan.th2\n");
        await using var ws = NewWorkspace();
        await ws.LoadAsync(config);
        var extraPath = Path.Combine(_dir.Path, "elsewhere", "x.xvi");
        var extra = new XviParser().Parse(extraPath, Xvi).Value!;
        Assert.Same(extra, ws.BuildSemanticModel([extra]).Xvi.ByPath[extraPath].File);
    }

    // ---- reusing the editor's parse --------------------------------------------------------

    [Fact]
    public async Task An_overlay_with_the_editors_parse_reuses_that_parse_and_its_bind()
    {
        var cave = Write("cave.th", Survey("cave"));
        var config = Write("thconfig", "source cave.th\n");
        await using var ws = NewWorkspace();
        await ws.LoadAsync(config);

        var text = Survey("edited");
        var parse = TherionWorkspace.ParseText(cave, text);
        var bound = WorkspaceSemanticModel.Bind(parse);   // what the editor does with its parse
        ws.UpdateFileFromParse(cave, text, parse, ParserOptions.Default);

        Assert.Same(parse, ws.TryGetFile(cave));
        Assert.True(ws.IsOverlaid(cave));
        var model = ws.BuildSemanticModel();
        Assert.Same(bound, model.PerFile[cave]);
        Assert.Contains("edited", model.SurveysByFullName.Keys);
    }

    [Fact]
    public async Task A_parse_made_with_other_options_is_not_reused()
    {
        var cave = Write("cave.th", Survey("cave"));
        var config = Write("thconfig", "source cave.th\n");
        var strict = new ParserOptions(ParserMode.Strict);
        await using var ws = NewWorkspace(strict);
        await ws.LoadAsync(config);

        var text = Survey("edited");
        var lenient = TherionWorkspace.ParseText(cave, text);
        ws.UpdateFileFromParse(cave, text, lenient, ParserOptions.Default);
        Assert.NotSame(lenient, ws.TryGetFile(cave));

        ws.OverlayBuffers([new BufferOverlay(cave, text + "\n", lenient, null)]);
        Assert.NotSame(lenient, ws.TryGetFile(cave));

        var strictParse = TherionWorkspace.ParseText(cave, text + "\n\n", strict);
        ws.OverlayBuffers([new BufferOverlay(cave, text + "\n\n", strictParse, strict)]);
        Assert.Same(strictParse, ws.TryGetFile(cave));
    }

    [Fact]
    public async Task TryGetParse_returns_the_snapshot_only_for_the_text_and_options_it_was_parsed_with()
    {
        var text = Survey("cave");
        var cave = Write("cave.th", text);
        var config = Write("thconfig", "source cave.th\n");
        await using var ws = NewWorkspace();
        await ws.LoadAsync(config);

        Assert.Same(ws.TryGetFile(cave), ws.TryGetParse(cave, new string(text.ToCharArray()), null));
        Assert.Null(ws.TryGetParse(cave, text + " ", null));
        Assert.Null(ws.TryGetParse(cave, text, new ParserOptions(ParserMode.Strict)));
        Assert.Null(ws.TryGetParse(Path.Combine(_dir.Path, "other.th"), text, null));
    }

    // ---- overlaying only what changed ------------------------------------------------------

    [Fact]
    public async Task Only_buffers_whose_text_changed_are_overlaid_again()
    {
        var cave = Write("cave.th", Survey("cave"));
        var side = Write("side.th", Survey("side"));
        var config = Write("thconfig", "source cave.th\nsource side.th\n");
        await using var ws = NewWorkspace();
        await ws.LoadAsync(config);
        var diskSide = ws.TryGetFile(side);

        var edited = Survey("edited");
        Assert.True(ws.OverlayBuffers([new BufferOverlay(cave, edited)]));
        var overlaid = ws.TryGetFile(cave);
        long version = ws.Version;

        // The same text again (another string instance): nothing is parsed, nothing changes.
        Assert.False(ws.OverlayBuffers([new BufferOverlay(cave, new string(edited.ToCharArray()))]));
        Assert.Equal(version, ws.Version);
        Assert.Same(overlaid, ws.TryGetFile(cave));

        // A second buffer is overlaid without touching the first.
        Assert.True(ws.OverlayBuffers([new BufferOverlay(cave, edited), new BufferOverlay(side, Survey("side2"))]));
        Assert.Same(overlaid, ws.TryGetFile(cave));
        Assert.NotSame(diskSide, ws.TryGetFile(side));

        // A file not loaded is never overlaid.
        var stranger = Path.Combine(_dir.Path, "stranger.th");
        Assert.False(ws.OverlayBuffers([new BufferOverlay(cave, edited), new BufferOverlay(side, Survey("side2")),
            new BufferOverlay(stranger, Survey("x"))]));
        Assert.DoesNotContain(stranger, ws.LoadedFiles);

        // A buffer no longer supplied goes back to the file on disk.
        Assert.True(ws.OverlayBuffers([new BufferOverlay(side, Survey("side2"))]));
        Assert.False(ws.IsOverlaid(cave));
        Assert.True(ws.IsOverlaid(side));
        Assert.Contains("cave", ws.BuildSemanticModel().SurveysByFullName.Keys);

        Assert.True(ws.OverlayBuffers([]));
        Assert.False(ws.HasOverlays);
        Assert.Contains("side", ws.BuildSemanticModel().SurveysByFullName.Keys);
    }

    [Fact]
    public async Task A_dropped_buffer_whose_text_is_on_disk_keeps_its_parse()
    {
        var cave = Write("cave.th", Survey("cave"));
        var config = Write("thconfig", "source cave.th\n");
        await using var ws = NewWorkspace();
        await ws.LoadAsync(config);

        var edited = Survey("edited");
        ws.OverlayBuffers([new BufferOverlay(cave, edited)]);
        var overlaid = ws.TryGetFile(cave);
        long version = ws.Version;

        File.WriteAllText(cave, edited);   // the buffer is saved
        Assert.False(ws.OverlayBuffers([]));
        Assert.Equal(version, ws.Version);
        Assert.Same(overlaid, ws.TryGetFile(cave));
        Assert.False(ws.IsOverlaid(cave));
    }

    [Fact]
    public async Task Saving_an_overlaid_buffer_is_announced_once_without_a_new_parse()
    {
        var cave = Write("cave.th", Survey("cave"));
        var config = Write("thconfig", "source cave.th\n");
        await using var ws = NewWorkspace();
        await ws.LoadAsync(config);

        var edited = Survey("edited");
        ws.OverlayBuffers([new BufferOverlay(cave, edited)]);
        var overlaid = ws.TryGetFile(cave);
        long version = ws.Version;

        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ws.WorkspaceChanged += (_, _) => changed.TrySetResult();
        File.WriteAllText(cave, edited);
        Assert.True(await Task.WhenAny(changed.Task, Task.Delay(TimeSpan.FromSeconds(15))) == changed.Task,
            "the save was not announced");

        Assert.Equal(version, ws.Version);
        Assert.Same(overlaid, ws.TryGetFile(cave));
        Assert.False(ws.IsOverlaid(cave));
    }

    [Fact]
    public async Task Saving_an_overlaid_buffer_follows_the_inputs_it_added_and_removed()
    {
        var cave = Write("cave.th", Survey("cave", "old.th"));
        var old = Write("old.th", Survey("old"));
        var side = Write("side.th", Survey("side"));
        var config = Write("thconfig", "source cave.th\n");
        await using var ws = NewWorkspace();
        await ws.LoadAsync(config);
        Assert.Contains(old, ws.LoadedFiles);

        // The buffer swaps one input for another; an overlay does not walk the include graph.
        var edited = Survey("cave", "side.th");
        ws.OverlayBuffers([new BufferOverlay(cave, edited)]);
        Assert.DoesNotContain(side, ws.LoadedFiles);

        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ws.WorkspaceChanged += (_, _) => changed.TrySetResult();
        File.WriteAllText(cave, edited);   // saved
        Assert.True(await Task.WhenAny(changed.Task, Task.Delay(TimeSpan.FromSeconds(15))) == changed.Task,
            "the save was not announced");

        Assert.Contains(side, ws.LoadedFiles);
        Assert.DoesNotContain(old, ws.LoadedFiles);
        Assert.Contains("side", ws.BuildSemanticModel().SurveysByFullName.Keys);
    }

    [Fact]
    public async Task Touching_a_file_without_changing_its_text_changes_nothing()
    {
        var cave = Write("cave.th", Survey("cave"));
        var config = Write("thconfig", "source cave.th\n");
        await using var ws = NewWorkspace();
        await ws.LoadAsync(config);
        var loaded = ws.TryGetFile(cave);
        long version = ws.Version;

        int raised = 0;
        ws.WorkspaceChanged += (_, _) => Interlocked.Increment(ref raised);
        File.WriteAllText(cave, Survey("cave"));
        File.SetLastWriteTimeUtc(cave, DateTime.UtcNow.AddMinutes(1));
        await Task.Delay(TimeSpan.FromSeconds(1.5));

        Assert.Equal(0, Volatile.Read(ref raised));
        Assert.Equal(version, ws.Version);
        Assert.Same(loaded, ws.TryGetFile(cave));

        // A real change is still parsed and announced.
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ws.WorkspaceChanged += (_, _) => changed.TrySetResult();
        File.WriteAllText(cave, Survey("renamed"));
        Assert.True(await Task.WhenAny(changed.Task, Task.Delay(TimeSpan.FromSeconds(15))) == changed.Task);
        Assert.NotEqual(version, ws.Version);
        Assert.Contains("renamed", ws.BuildSemanticModel().SurveysByFullName.Keys);
    }
}
