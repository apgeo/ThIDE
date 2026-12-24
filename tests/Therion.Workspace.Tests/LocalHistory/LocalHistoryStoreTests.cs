using System.Text;
using Therion.Workspace.Editing;
using Therion.Workspace.LocalHistory;

namespace Therion.Workspace.Tests.LocalHistory;

public sealed class LocalHistoryStoreTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);
    private const long Mb = 1024 * 1024;

    private readonly TempDir _dir = new();
    private readonly string _project;
    private readonly LocalHistoryArchive _archive;
    private readonly LocalHistoryStore _store;

    public LocalHistoryStoreTests()
    {
        _project = Path.Combine(_dir.Path, "cave");
        Directory.CreateDirectory(_project);
        _archive = new LocalHistoryArchive(Path.Combine(_dir.Path, "history"), _ => null);
        _store = _archive.ForProject(_project);
    }

    public void Dispose() => _dir.Dispose();

    private string At(string name) => Path.Combine(_project, name);
    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static LocalHistorySnapshot Snap(string path, byte[]? content, int minutes = 0, FileChangeCause cause = FileChangeCause.Save, bool before = false) =>
        new(path, content, cause, before, T0.AddMinutes(minutes));

    private string[] Objects() => Directory.Exists(Path.Combine(_store.Folder, "objects"))
        ? Directory.GetFiles(Path.Combine(_store.Folder, "objects"), "*", SearchOption.AllDirectories) : [];

    private static byte[] Noise(int seed, int size)
    {
        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    [Fact]
    public void Content_comes_back_byte_for_byte()
    {
        // Latin-2 letters, a byte order mark, mixed line endings, a NUL, no last line break.
        byte[] odd = [0xEF, 0xBB, 0xBF, (byte)'a', 0xBA, 0xFE, 13, 10, (byte)'b', 10, 0, 13, 0xFF];
        _store.Add([Snap(At("a.th"), odd), Snap(At("empty.th"), [])]);

        Assert.Equal(odd, Assert.Single(_archive.HistoryOf(At("a.th"))).Read());
        Assert.Equal([], Assert.Single(_archive.HistoryOf(At("empty.th"))).Read());
    }

    [Fact]
    public void Identical_content_is_stored_once_and_an_unchanged_save_adds_nothing()
    {
        _store.Add([Snap(At("a.th"), Bytes("one")), Snap(At("a.th"), Bytes("one"), 1), Snap(At("b.th"), Bytes("one"), 2)]);
        _store.Add([Snap(At("a.th"), Bytes("one"), 3)]);
        Assert.Single(_archive.HistoryOf(At("a.th")));
        Assert.Single(_archive.HistoryOf(At("b.th")));
        Assert.Single(Objects());

        _store.Add([Snap(At("a.th"), Bytes("two"), 4), Snap(At("a.th"), Bytes("one"), 5)]);
        Assert.Equal(["one", "two", "one"], _archive.HistoryOf(At("a.th")).Select(i => Encoding.UTF8.GetString(i.Read()!)));
        Assert.Equal(2, Objects().Length);
    }

    [Fact]
    public void Nothing_is_written_in_the_project_and_the_folder_is_the_users_own()
    {
        _store.Add([Snap(At("a.th"), Bytes("one"))]);
        Assert.Empty(Directory.GetFileSystemEntries(_project));
        if (OperatingSystem.IsWindows()) return;
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(_store.Folder));
        foreach (var file in Directory.GetFiles(_store.Folder, "*", SearchOption.AllDirectories))
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
    }

    [Fact]
    public void A_line_cut_short_by_a_crash_costs_only_itself()
    {
        _store.Add([Snap(At("a.th"), Bytes("one")), Snap(At("a.th"), Bytes("two"), 1)]);
        var index = Path.Combine(_store.Folder, "index.jsonl");
        var whole = File.ReadAllBytes(index);
        File.WriteAllBytes(index, whole[..^20]);

        Assert.Equal("one", Encoding.UTF8.GetString(Assert.Single(_archive.HistoryOf(At("a.th"))).Read()!));
        _store.Add([Snap(At("a.th"), Bytes("three"), 2)]);
        Assert.Equal(["three", "one"], _archive.HistoryOf(At("a.th")).Select(i => Encoding.UTF8.GetString(i.Read()!)));
    }

    [Fact]
    public void An_index_of_garbage_does_not_stop_the_recording()
    {
        _store.Add([Snap(At("a.th"), Bytes("one"))]);
        // The last line names a file outside the history: it must not be followed.
        File.WriteAllText(Path.Combine(_store.Folder, "index.jsonl"),
            "\0\0\0\n[]\nnull\n{\"id\":\"x\"}\n{\"id\":\"x\",\"path\":\"a.th\",\"hash\":\"../../../secret\",\"cause\":\"Save\"}\n");
        Assert.Empty(_store.Entries());
        _store.Add([Snap(At("a.th"), Bytes("two"))]);
        Assert.Equal(Bytes("two"), Assert.Single(_archive.HistoryOf(At("a.th"))).Read());
    }

    [Fact]
    public void A_damaged_or_missing_content_is_reported_not_handed_out()
    {
        _store.Add([Snap(At("a.th"), Bytes("one"))]);
        var item = Assert.Single(_archive.HistoryOf(At("a.th")));
        var file = Assert.Single(Objects());
        var good = File.ReadAllBytes(file);

        File.WriteAllBytes(file, good[..12]);
        Assert.Null(item.Read());
        File.WriteAllBytes(file, []);
        Assert.Null(item.Read());
        File.WriteAllText(file, "not gzip");
        Assert.Null(item.Read());
        File.Delete(file);
        Assert.Null(item.Read());
    }

    [Fact]
    public void Content_that_was_damaged_is_written_again_when_the_file_is_recorded_again()
    {
        _store.Add([Snap(At("a.th"), Bytes("one"))]);
        File.WriteAllText(Assert.Single(Objects()), "damaged");
        // Same content as the latest entry: no new line, but whoever asked relies on it being there.
        _store.Add([Snap(At("a.th"), Bytes("one"), 1)]);
        Assert.Equal(Bytes("one"), Assert.Single(_archive.HistoryOf(At("a.th"))).Read());
    }

    [Fact]
    public void An_almost_full_disk_stops_the_history_and_keeps_what_it_has()
    {
        long? free = null;
        var archive = new LocalHistoryArchive(_archive.Root, _ => free);
        var store = archive.ForProject(_project);
        store.Add([Snap(At("a.th"), Bytes("one"))]);
        free = LocalHistoryStore.DiskReserve;
        Assert.Throws<IOException>(() => store.Add([Snap(At("a.th"), Bytes("two"), 1)]));
        Assert.Equal(Bytes("one"), Assert.Single(archive.HistoryOf(At("a.th"))).Read());
        free = LocalHistoryStore.DiskReserve * 2;
        store.Add([Snap(At("a.th"), Bytes("two"), 1)]);
        Assert.Equal(2, archive.HistoryOf(At("a.th")).Count);
    }

    [Fact]
    public void A_history_another_program_holds_is_reported_as_busy_and_can_still_be_read()
    {
        _store.Add([Snap(At("a.th"), Bytes("one"))]);
        _store.LockTimeout = TimeSpan.FromMilliseconds(30);
        using (new FileStream(Path.Combine(_store.Folder, "lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<LocalHistoryBusyException>(() => _store.Add([Snap(At("a.th"), Bytes("two"), 1)]));
            Assert.Single(_store.Entries());   // reading does not wait for a writer
        }
        _store.Add([Snap(At("a.th"), Bytes("two"), 1)]);
        Assert.Equal(2, _store.Entries().Count);
    }

    [Fact]
    public async Task Two_windows_recording_and_pruning_at_once_lose_nothing()
    {
        const int each = 40;
        async Task Window(int n)
        {
            var archive = new LocalHistoryArchive(_archive.Root, _ => null);
            var store = archive.ForProject(_project);
            for (var i = 0; i < each; i++)
            {
                store.Add([Snap(At($"w{n}.th"), Bytes($"{n}/{i}"), i), Snap(At("shared.th"), Bytes($"shared {n}/{i}"), i)]);
                if (i % 10 == 9) archive.Prune(TimeSpan.FromDays(30), 500 * Mb, T0);
                await Task.Yield();
            }
        }
        var windows = Task.WhenAll(Task.Run(() => Window(1)), Task.Run(() => Window(2)), Task.Run(() => Window(3)));
        // The timeline open meanwhile: every read is whole, and none is refused.
        while (!windows.IsCompleted)
        {
            Assert.All(_store.Entries(), e => Assert.True(e.Path == "shared.th" || e.Path.StartsWith('w')));
            await Task.Delay(1);
        }
        await windows;

        for (var n = 1; n <= 3; n++)
            Assert.Equal(Enumerable.Range(0, each).Reverse().Select(i => $"{n}/{i}"),
                _archive.HistoryOf(At($"w{n}.th")).Select(i => Encoding.UTF8.GetString(i.Read()!)));
        Assert.Equal(3 * each, _store.Entries().Count(e => e.Path == "shared.th"));
        Assert.All(_store.Entries(), e => Assert.NotNull(_store.Read(e.Hash!)));
    }

    // ---- limits ----------------------------------------------------------------------------------

    [Fact]
    public void Old_versions_go_by_age_also_the_newest_of_a_file()
    {
        _store.Add([Snap(At("a.th"), Bytes("old")), Snap(At("a.th"), Bytes("new"), 60 * 24 * 20), Snap(At("b.th"), Bytes("only"))]);
        _archive.Prune(TimeSpan.FromDays(30), 500 * Mb, T0.AddDays(31));
        Assert.Equal(Bytes("new"), Assert.Single(_archive.HistoryOf(At("a.th"))).Read());
        Assert.Empty(_archive.HistoryOf(At("b.th")));
        Assert.Single(Objects());
    }

    [Fact]
    public void Over_the_size_the_oldest_go_first_and_the_newest_of_an_existing_file_stays()
    {
        File.WriteAllText(At("old.th"), "x");
        File.WriteAllText(At("busy.th"), "x");
        _store.Add([Snap(At("old.th"), Noise(1, 100_000))]);
        for (var i = 1; i <= 10; i++) _store.Add([Snap(At("busy.th"), Noise(100 + i, 100_000), i)]);

        _archive.Prune(TimeSpan.FromDays(30), 500_000, T0.AddDays(1));

        Assert.True(_archive.UsedBytes() <= 500_000);
        Assert.Single(_archive.HistoryOf(At("old.th")));
        var busy = _archive.HistoryOf(At("busy.th"));
        Assert.Equal(Noise(110, 100_000), busy[0].Read());
        Assert.Equal(Enumerable.Range(0, busy.Count).Select(i => T0.AddMinutes(10 - i)), busy.Select(b => b.Entry.Time));
        Assert.True(busy.Count >= 3);
    }

    [Fact]
    public void A_limit_smaller_than_the_newest_versions_still_keeps_them()
    {
        File.WriteAllText(At("a.th"), "x");
        File.WriteAllText(At("b.th"), "x");
        _store.Add([Snap(At("a.th"), Noise(1, 50_000)), Snap(At("b.th"), Noise(2, 50_000), 1), Snap(At("b.th"), Noise(3, 50_000), 2)]);
        _archive.Prune(TimeSpan.FromDays(30), 1000, T0.AddDays(1));
        Assert.NotNull(Assert.Single(_archive.HistoryOf(At("a.th"))).Read());
        Assert.Equal(Noise(3, 50_000), Assert.Single(_archive.HistoryOf(At("b.th"))).Read());
    }

    [Fact]
    public void The_last_content_of_a_deleted_file_outlives_older_versions_of_the_others()
    {
        File.WriteAllText(At("busy.th"), "x");
        _store.Add([Snap(At("gone.th"), Noise(1, 100_000)), Snap(At("gone.th"), null, 1, FileChangeCause.Delete)]);
        for (var i = 2; i <= 8; i++) _store.Add([Snap(At("busy.th"), Noise(100 + i, 100_000), i)]);
        _archive.Prune(TimeSpan.FromDays(30), 400_000, T0.AddDays(1));
        Assert.Equal(Noise(1, 100_000), Assert.Single(_archive.MissingFiles(_project)).Last.Read());
    }

    [Fact]
    public void An_unplugged_project_disk_does_not_make_its_files_deleted()
    {
        _store.Add([Snap(At("a.th"), Noise(1, 50_000))]);
        Directory.Delete(_project);
        _archive.Prune(TimeSpan.FromDays(30), 1000, T0.AddDays(1));
        Assert.NotNull(Assert.Single(_archive.HistoryOf(At("a.th"))).Read());
    }

    [Fact]
    public void Content_a_crash_left_without_an_entry_is_removed_once_it_is_old()
    {
        _store.Add([Snap(At("a.th"), Bytes("one"))]);
        var orphan = Path.Combine(_store.Folder, "objects", "zz.gz.1234.tmp");
        File.WriteAllText(orphan, "half");
        File.SetLastWriteTimeUtc(orphan, T0.UtcDateTime);
        _archive.Prune(TimeSpan.FromDays(30), 500 * Mb, T0.AddDays(29));
        Assert.True(File.Exists(orphan));
        File.SetLastWriteTimeUtc(orphan, T0.AddDays(-5).UtcDateTime);
        _archive.Prune(TimeSpan.FromDays(30), 500 * Mb, T0.AddDays(29));
        Assert.False(File.Exists(orphan));
        Assert.NotNull(Assert.Single(_archive.HistoryOf(At("a.th"))).Read());
    }

    [Fact]
    public void Deleting_a_project_leaves_the_others_and_deleting_all_leaves_none()
    {
        var other = _archive.ForProject(Path.Combine(_dir.Path, "other"));
        var file = Path.Combine(_dir.Path, "other", "b.th");
        _store.Add([Snap(At("a.th"), Bytes("one"))]);
        other.Add([Snap(file, Bytes("two"))]);

        _store.Delete();
        Assert.Empty(_archive.HistoryOf(At("a.th")));
        Assert.Empty(Objects());
        Assert.Single(_archive.HistoryOf(file));

        // One whose project.json is damaged is deleted too.
        File.WriteAllText(Path.Combine(other.Folder, "project.json"), "{");
        _archive.DeleteAll();
        Assert.DoesNotContain(Directory.GetFiles(_archive.Root, "*", SearchOption.AllDirectories), f => Path.GetFileName(f) != "lock");
        _store.Add([Snap(At("a.th"), Bytes("again"))]);
        Assert.Single(_archive.HistoryOf(At("a.th")));
    }

    // ---- finding files -----------------------------------------------------------------------------

    [Fact]
    public void A_file_is_found_from_every_folder_it_was_edited_under()
    {
        var inner = _archive.ForProject(At("north"));
        var file = Path.Combine(_project, "north", "n.th");
        inner.Add([Snap(file, Bytes("one")), Snap(file, Bytes("three"), 2)]);
        _store.Add([Snap(file, Bytes("two"), 1)]);
        Assert.Equal(["three", "two", "one"], _archive.HistoryOf(file).Select(i => Encoding.UTF8.GetString(i.Read()!)));
        Assert.All(_archive.HistoryOf(file), i => Assert.Equal(file, i.FullPath));
    }

    [Fact]
    public void Missing_files_say_when_they_went_and_where_the_same_content_is()
    {
        File.WriteAllText(At("kept.th"), "kept");
        File.WriteAllText(At("new name.th"), "moved");
        _store.Add([
            Snap(At("kept.th"), Bytes("kept")),
            Snap(At("deleted.th"), Bytes("deleted")), Snap(At("deleted.th"), null, 5, FileChangeCause.Delete),
            Snap(At("old name.th"), Bytes("moved"), 1),
        ]);
        var missing = _archive.MissingFiles(_project);
        Assert.Equal([At("deleted.th"), At("old name.th")], missing.Select(m => m.FullPath));
        Assert.Equal(T0.AddMinutes(5), missing[0].GoneSince);
        Assert.Null(missing[0].NowAt);
        Assert.Equal(Bytes("deleted"), missing[0].Last.Read());
        Assert.Null(missing[1].GoneSince);
        Assert.Equal(At("new name.th"), missing[1].NowAt);
    }

    // ---- what is kept --------------------------------------------------------------------------------

    [Theory]
    [InlineData("a.th", FileChangeCause.Edit, true)]
    [InlineData("sub/thconfig", FileChangeCause.Edit, true)]
    [InlineData("sketch.xvi", FileChangeCause.Import, true)]
    [InlineData("cave.lox", FileChangeCause.Export, false)]
    [InlineData("map.pdf", FileChangeCause.Edit, false)]
    [InlineData("query.sql", FileChangeCause.Save, true)]
    [InlineData(".git/config", FileChangeCause.Save, false)]
    [InlineData("a.th~", FileChangeCause.Save, false)]
    [InlineData("../shared/entrance.th", FileChangeCause.Save, true)]
    [InlineData("../notes.txt", FileChangeCause.Save, false)]
    public void Sources_are_kept_and_outputs_are_not(string name, FileChangeCause cause, bool kept) =>
        Assert.Equal(kept, LocalHistoryRules.IsRecordable(_project, Path.GetFullPath(At(name)), cause));
}
