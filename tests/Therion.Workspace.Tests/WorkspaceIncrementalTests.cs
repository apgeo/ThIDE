using Therion.Semantics;
using Therion.Syntax;
using Therion.Workspace.Editing;

namespace Therion.Workspace.Tests;

/// <summary>
/// The workspace does as little work as a change needs: a buffer overlay reuses a parse (and its
/// bind) the editor already made, only buffers whose text changed are overlaid again, and a file that
/// holds the text its snapshot was parsed from is not parsed again. Invented files in a temp folder.
/// </summary>
public sealed class WorkspaceIncrementalTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private string Write(string relative, string text)
    {
        var path = Path.Combine(_dir.Path, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static TherionWorkspace NewWorkspace(ParserOptions? options = null) =>
        new(new InMemoryParseCache(), new WorkspaceOptions { DisableDiskCache = true, ParserOptions = options });

    private static string Survey(string name, params string[] inputs) =>
        string.Concat(inputs.Select(i => $"input {i}\n"))
        + $"survey {name}\n  centreline\n    1 2 3.5 10 -5\n  endcentreline\nendsurvey\n";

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
