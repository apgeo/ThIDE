// The live re-check rebuilds the project graph only when a buffer changed, takes the editor's parse
// of a buffer instead of parsing it again, and writes the symbol index at most once in a while.
// Invented files in a temp folder.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Therion.Semantics;
using Therion.Syntax;
using Therion.Workspace;
using ThIDE.Services;
using Xunit;

namespace ThIDE.Tests;

public sealed class WorkspaceRecheckTests
{
    private const string Cave =
        "survey cave\n  centreline\n    1 2 10.0 90 0\n  endcentreline\nendsurvey\n";

    private sealed class CountingIndexStore : IWorkspaceSymbolIndexStore
    {
        private readonly WorkspaceSymbolIndexStore _inner = new(System.IO.Path.GetTempPath());
        public readonly List<WorkspaceSymbolIndex> Saved = new();
        public WorkspaceSymbolIndex? Load(string? root) => null;
        public void Save(WorkspaceSymbolIndex index) { lock (Saved) Saved.Add(index); }
        public WorkspaceSymbolIndex Build(string? root, WorkspaceSemanticModel model, int stationLimit = 20000)
            => _inner.Build(root, model, stationLimit);
        public int Count { get { lock (Saved) return Saved.Count; } }
    }

    private static async Task<(WorkspaceSessionService Session, string CavePath, TempDir Dir)> LoadAsync(
        IWorkspaceSymbolIndexStore? store = null)
    {
        var dir = new TempDir();
        var cave = dir.Write("cave.th", Cave);
        var cfg = dir.Write("cave.thconfig", "source cave.th\n");
        var session = new WorkspaceSessionService(new StubSniffer(), new FakeSettings(), symbolIndexStore: store);
        await session.SetRootAsync(dir.Path);
        Assert.True(await session.SetActiveThconfigAsync(cfg));
        return (session, cave, dir);
    }

    [Fact]
    public async Task A_recheck_with_no_changed_buffer_keeps_the_graph()
    {
        var (session, cave, dir) = await LoadAsync();
        try
        {
            int revalidated = 0;
            session.BuffersRevalidated += (_, _) => Interlocked.Increment(ref revalidated);
            var edited = Cave.Replace("survey cave", "survey edited", StringComparison.Ordinal);

            await session.RevalidateBuffersAsync([new BufferOverlay(cave, edited)]);
            var model = session.Model;
            Assert.Contains("edited", model!.SurveysByFullName.Keys);
            Assert.Equal(1, revalidated);

            // The same buffer again: nothing to overlay, so nothing is built or announced.
            await session.RevalidateBuffersAsync([new BufferOverlay(cave, new string(edited.ToCharArray()))]);
            Assert.Same(model, session.Model);
            Assert.Equal(1, revalidated);

            // Closing the buffer brings the file back from disk, and that is rebuilt.
            await session.RevalidateBuffersAsync([]);
            Assert.Contains("cave", session.Model!.SurveysByFullName.Keys);
            Assert.Equal(2, revalidated);
        }
        finally { await session.DisposeAsync(); dir.Dispose(); }
    }

    [Fact]
    public async Task A_recheck_takes_the_editors_parse_and_bind()
    {
        var (session, cave, dir) = await LoadAsync();
        try
        {
            var edited = Cave.Replace("10.0", "12.5", StringComparison.Ordinal);
            var parsed = DocumentParser.Parse(cave, edited, options: ParserOptions.Default);
            Assert.NotNull(parsed.Parse);

            await session.RevalidateBuffersAsync([new BufferOverlay(cave, edited, parsed.Parse, parsed.Options)]);
            Assert.Same(parsed.Semantics, session.Model!.PerFile[cave]);
        }
        finally { await session.DisposeAsync(); dir.Dispose(); }
    }

    [Fact]
    public async Task An_editor_opening_a_loaded_file_gets_the_workspace_parse_of_the_same_text()
    {
        var (session, cave, dir) = await LoadAsync();
        try
        {
            var parse = session.TryGetParse(cave, Cave, ParserOptions.Default);
            Assert.NotNull(parse);
            Assert.Null(session.TryGetParse(cave, Cave + "\n", ParserOptions.Default));
            Assert.Null(session.TryGetParse(cave, Cave, new ParserOptions(ParserMode.Strict)));

            // Bound once: the document's bind of that parse is the one the graph holds.
            var doc = DocumentParser.FromParse(cave, Cave, parse!, ParserOptions.Default);
            Assert.Same(session.Model!.PerFile[cave], doc.Semantics);
        }
        finally { await session.DisposeAsync(); dir.Dispose(); }
    }

    [Fact]
    public async Task The_symbol_index_is_written_once_then_held_until_flushed()
    {
        var store = new CountingIndexStore();
        var (session, cave, dir) = await LoadAsync(store);
        try
        {
            session.SymbolIndexSaveInterval = TimeSpan.FromHours(1);
            // The first index of the session is written straight away (on a timer thread).
            for (int i = 0; i < 200 && store.Count == 0; i++) await Task.Delay(25);
            Assert.Equal(1, store.Count);

            for (int i = 0; i < 3; i++)
                await session.RevalidateBuffersAsync([new BufferOverlay(cave, Cave.Replace("cave", "cave" + i, StringComparison.Ordinal))]);
            await Task.Delay(200);
            Assert.Equal(1, store.Count);
            Assert.Contains(session.SymbolIndex!.Symbols, s => s.Name == "cave2");

            session.FlushSymbolIndex();
            Assert.Equal(2, store.Count);
            Assert.Contains(store.Saved[1].Symbols, s => s.Name == "cave2");

            session.FlushSymbolIndex();   // nothing new to write
            Assert.Equal(2, store.Count);
        }
        finally { await session.DisposeAsync(); dir.Dispose(); }
    }

    [Fact]
    public async Task A_recheck_with_no_changed_buffer_still_rebuilds_for_a_file_changed_on_disk_meanwhile()
    {
        var dir = new TempDir();
        var cave = dir.Write("cave.th", Cave);
        const string Side = "survey side\n  centreline\n    1 2 4.0 10 0\n  endcentreline\nendsurvey\n";
        var side = dir.Write("side.th", Side);
        var cfg = dir.Write("cave.thconfig", "source cave.th\nsource side.th\n");
        var session = new WorkspaceSessionService(new StubSniffer(), new FakeSettings());
        try
        {
            await session.SetRootAsync(dir.Path);
            Assert.True(await session.SetActiveThconfigAsync(cfg));
            var edited = Cave.Replace("survey cave", "survey edited", StringComparison.Ordinal);
            await session.RevalidateBuffersAsync([new BufferOverlay(cave, edited)]);

            // side.th changes on disk; the watcher re-parses it, but the rebuild it asks for is held back.
            session.RebuildQuietPeriod = TimeSpan.FromMinutes(10);
            var renamed = Side.Replace("survey side", "survey renamed", StringComparison.Ordinal);
            System.IO.File.WriteAllText(side, renamed);
            for (int i = 0; i < 600 && session.TryGetParse(side, renamed, ParserOptions.Default) is null; i++) await Task.Delay(25);
            Assert.NotNull(session.TryGetParse(side, renamed, ParserOptions.Default));

            // The same buffer again: nothing to overlay, but the graph is behind the files.
            await session.RevalidateBuffersAsync([new BufferOverlay(cave, edited)]);
            Assert.Contains("renamed", session.Model!.SurveysByFullName.Keys);
            Assert.Contains("edited", session.Model!.SurveysByFullName.Keys);
        }
        finally { await session.DisposeAsync(); dir.Dispose(); }
    }

    [Fact]
    public async Task An_index_waiting_to_be_saved_goes_to_its_own_root_on_a_root_change()
    {
        var store = new CountingIndexStore();
        var (session, cave, dir) = await LoadAsync(store);
        using var other = new TempDir();
        other.Write("bee.th", "survey bee\n  centreline\n    1 2 4.0 10 0\n  endcentreline\nendsurvey\n");
        other.Write("bee.thconfig", "source bee.th\n");
        try
        {
            session.SymbolIndexSaveInterval = TimeSpan.FromHours(1);
            for (int i = 0; i < 200 && store.Count == 0; i++) await Task.Delay(25);
            await session.RevalidateBuffersAsync([new BufferOverlay(cave, Cave.Replace("survey cave", "survey edited", StringComparison.Ordinal))]);
            Assert.Equal(1, store.Count);   // held

            await session.SetRootAsync(other.Path);

            var a = System.IO.Path.GetFullPath(dir.Path);
            var b = System.IO.Path.GetFullPath(other.Path);
            List<WorkspaceSymbolIndex> saved;
            lock (store.Saved) saved = store.Saved.ToList();
            Assert.Contains(saved, x => x.Root == a && x.Symbols.Any(s => s.Name == "edited"));
            Assert.DoesNotContain(saved, x => x.Root == b && x.Symbols.Any(s => s.Name is "edited" or "cave"));
            Assert.Equal(b, session.SymbolIndex?.Root);
            Assert.Contains(session.SymbolIndex!.Symbols, s => s.Name == "bee");
        }
        finally { await session.DisposeAsync(); dir.Dispose(); }
    }
}
