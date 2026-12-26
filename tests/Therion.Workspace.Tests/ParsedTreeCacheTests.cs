// Parsed files kept on disk: used only for the very text they were parsed from, and never in the way.

using Therion.Syntax;

namespace Therion.Workspace.Tests;

public sealed class ParsedTreeCacheTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("thide-trees-").FullName;
    private string Project => Path.Combine(_dir, "project");
    private string Cave => Path.Combine(Project, "cave.th");
    private string Config => Path.Combine(Project, "cave.thconfig");
    private string Folder => Path.Combine(_dir, "cache");

    public ParsedTreeCacheTests()
    {
        Directory.CreateDirectory(Project);
        File.WriteAllText(Cave, "survey aaa\nendsurvey\n");
        File.WriteAllText(Config, "source cave.th\n");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string[] Entries => Directory.Exists(Folder) ? Directory.GetFiles(Folder) : [];

    private async Task<ParseResult<TherionFile>> Open(ParsedTreeCache? trees, ParserOptions? options = null)
    {
        await using var ws = new TherionWorkspace(new WorkspaceOptions { ParserOptions = options }, trees);
        await ws.LoadAsync(Config);
        if (trees is not null) await trees.WhenWritten();
        return ws.TryGetFile(Cave)!;
    }

    private static string SurveyName(ParseResult<TherionFile> parse) =>
        parse.Value!.Children.OfType<SurveyCommand>().Single().Name;

    // Puts another file's tree under the cave's name: whoever shows it took it from the cache.
    private async Task PlantMarker(ParsedTreeCache trees)
    {
        var marker = TherionWorkspace.ParseText(Cave, "survey kept\nendsurvey\n");
        var text = File.ReadAllText(Cave);
        trees.Keep([new(ParsedTreeCache.NameFor(Cave, File.ReadAllBytes(Cave), null), Cave, marker, TextFingerprint.Of(text))]);
        await trees.WhenWritten();
    }

    [Fact]
    public async Task Without_a_cache_nothing_is_written()
    {
        Assert.Equal("aaa", SurveyName(await Open(null)));
        Assert.Empty(Entries);
    }

    [Fact]
    public async Task A_second_opening_takes_the_kept_tree()
    {
        await Open(new ParsedTreeCache(Folder));
        Assert.Equal(2, Entries.Length);

        await PlantMarker(new ParsedTreeCache(Folder));
        Assert.Equal("kept", SurveyName(await Open(new ParsedTreeCache(Folder))));
    }

    [Fact]
    public async Task A_change_that_keeps_size_and_time_is_seen()
    {
        var time = File.GetLastWriteTimeUtc(Cave);
        var trees = new ParsedTreeCache(Folder);
        await Open(trees);
        File.WriteAllText(Cave, "survey bbb\nendsurvey\n");
        File.SetLastWriteTimeUtc(Cave, time);

        Assert.Equal("bbb", SurveyName(await Open(trees)));
    }

    [Fact]
    public async Task Other_parser_options_do_not_share_a_tree()
    {
        var trees = new ParsedTreeCache(Folder);
        await PlantMarker(trees);
        var noChecks = ParserOptions.Default with { Validation = Therion.Syntax.Schema.SchemaValidationOptions.Off };
        Assert.Equal("aaa", SurveyName(await Open(trees, noChecks)));
        Assert.Equal("aaa", SurveyName(await Open(trees, ParserOptions.Default with { Mode = ParserMode.Strict })));
        Assert.Equal("kept", SurveyName(await Open(trees)));
    }

    [Fact]
    public async Task A_damaged_entry_is_parsed_again_and_replaced()
    {
        var trees = new ParsedTreeCache(Folder);
        await PlantMarker(trees);
        var entry = Assert.Single(Entries);
        var good = File.ReadAllBytes(entry);
        foreach (var damaged in new[] { [], good[..10], good[..^1], [.. good[..^1], (byte)(good[^1] ^ 1)] })
        {
            File.WriteAllBytes(entry, damaged);
            Assert.Equal("aaa", SurveyName(await Open(trees)));
            Assert.True(File.ReadAllBytes(entry).Length > 24);
        }
    }

    [Fact]
    public async Task The_editor_can_take_a_kept_tree_for_the_same_text()
    {
        var trees = new ParsedTreeCache(Folder);
        await Open(trees);
        await using var ws = new TherionWorkspace(trees: trees);
        await ws.LoadAsync(Config);
        Assert.Same(ws.TryGetFile(Cave), ws.TryGetParse(Cave, File.ReadAllText(Cave), null));
    }

    [Fact]
    public async Task Switched_off_it_neither_reads_nor_writes()
    {
        var trees = new ParsedTreeCache(Folder);
        await PlantMarker(trees);
        trees.Enabled = false;
        Assert.Equal("aaa", SurveyName(await Open(trees)));
        Assert.Single(Entries);
    }

    [Fact]
    public async Task Clear_removes_the_entries_and_nothing_else()
    {
        var trees = new ParsedTreeCache(Folder);
        await Open(trees);
        var other = Path.Combine(Folder, "note.txt");
        File.WriteAllText(other, "x");
        trees.Clear();
        Assert.Equal([other], Entries);
    }

    [Fact]
    public async Task The_entries_used_longest_ago_go_first_when_there_is_too_much()
    {
        await Open(new ParsedTreeCache(Folder));
        foreach (var entry in Entries) File.SetLastWriteTimeUtc(entry, DateTime.UtcNow.AddDays(-3));
        var old = Entries;

        File.WriteAllText(Cave, "survey ccc\nendsurvey\n");
        await PlantMarker(new ParsedTreeCache(Folder, maxBytes: old.Max(e => new FileInfo(e).Length) + 1));
        var kept = Assert.Single(Entries);
        Assert.DoesNotContain(kept, old);
    }

    [Fact]
    public async Task Entries_not_used_for_long_go_and_a_used_one_is_marked()
    {
        var trees = new ParsedTreeCache(Folder);
        await Open(trees);
        var unused = Path.Combine(Folder, "0.tree");
        File.WriteAllText(unused, "x");
        foreach (var entry in Entries) File.SetLastWriteTimeUtc(entry, DateTime.UtcNow - ParsedTreeCache.MaxAge - TimeSpan.FromDays(1));

        await Open(trees);           // marks the two it uses
        File.AppendAllText(Cave, "# more\n");
        await Open(trees);           // writes one, then removes what is too old
        Assert.False(File.Exists(unused));
        Assert.Equal(3, Entries.Length);
    }

    [Fact]
    public async Task An_entry_another_program_is_reading_does_not_stop_the_others()
    {
        var trees = new ParsedTreeCache(Folder);
        await PlantMarker(trees);
        using (new FileStream(Assert.Single(Entries), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var text = File.ReadAllText(Cave);
            var parse = TherionWorkspace.ParseText(Cave, text);
            trees.Keep([
                new(ParsedTreeCache.NameFor(Cave, File.ReadAllBytes(Cave), null), Cave, parse, TextFingerprint.Of(text)),
                new("OTHER", Cave, parse, TextFingerprint.Of(text))]);
            await trees.WhenWritten();
        }
        Assert.Equal(2, Entries.Length);
    }

    [Fact]
    public async Task A_folder_that_cannot_be_written_does_not_matter()
    {
        File.WriteAllText(Folder, "a file where the folder should be");
        Assert.Equal("aaa", SurveyName(await Open(new ParsedTreeCache(Folder))));
    }
}
