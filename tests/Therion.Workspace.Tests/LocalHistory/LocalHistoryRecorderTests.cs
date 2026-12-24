using System.Text;
using Therion.Workspace.Editing;
using Therion.Workspace.LocalHistory;

namespace Therion.Workspace.Tests.LocalHistory;

/// <summary>What is recorded of ThIDE's writes, and that a history that cannot be written never touches them.</summary>
public sealed class LocalHistoryRecorderTests : IAsyncLifetime
{
    private const long Mb = 1024 * 1024;
    private readonly TempDir _dir = new();
    private readonly string _project;
    private readonly LocalHistoryArchive _archive;
    private readonly LocalHistoryRecorder _recorder;
    private readonly List<Exception> _failures = new();
    private LocalHistoryOptions _options = new(true, TimeSpan.FromDays(30), 500 * Mb, 10 * Mb);
    private long? _free;

    public LocalHistoryRecorderTests()
    {
        _project = Path.Combine(_dir.Path, "cave");
        Directory.CreateDirectory(_project);
        _archive = new LocalHistoryArchive(Path.Combine(_dir.Path, "history"), _ => _free);
        _recorder = new LocalHistoryRecorder(_archive, () => _project, () => _options,
            // Tests running beside this one write sources too, and those would be recorded as files outside the project.
            p => !p.StartsWith(_dir.Path, StringComparison.Ordinal) || p.Contains("read-only copy", StringComparison.Ordinal), ex => { lock (_failures) _failures.Add(ex); });
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _recorder.DisposeAsync();
        _dir.Dispose();
    }

    private string At(string name) => Path.Combine(_project, name);
    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private string Put(string name, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(name))!);
        File.WriteAllText(At(name), text);
        return At(name);
    }

    // Newest first: "text" for what a write left, "(text)" for what it found, "-" for a deletion.
    private async Task<string[]> History(string path)
    {
        await _recorder.FlushAsync();
        return [.. _archive.HistoryOf(path).Select(i => i.Entry.IsDeletion ? "-"
            : i.Entry.Before ? $"({Encoding.UTF8.GetString(i.Read()!)})" : Encoding.UTF8.GetString(i.Read()!))];
    }

    [Fact]
    public async Task A_save_keeps_what_was_there_and_what_is_there_now()
    {
        var file = Put("a.th", "found");
        using (FileChanges.Because(FileChangeCause.Save))
        {
            SourceFileIo.WriteOver(file, Bytes("one"));
            SourceFileIo.WriteOver(file, Bytes("two"));
        }
        Assert.Equal(["two", "one", "(found)"], await History(file));
        Assert.All(_archive.HistoryOf(file), i => Assert.Equal(FileChangeCause.Save, i.Entry.Cause));
    }

    [Fact]
    public async Task What_another_program_wrote_is_kept_before_it_is_written_over()
    {
        var file = Put("a.th", "found");
        SourceFileIo.WriteOver(file, Bytes("one"));
        File.WriteAllText(file, "by another program");
        SourceFileIo.WriteOver(file, Bytes("two"));
        Assert.Equal(["two", "(by another program)", "one", "(found)"], await History(file));
    }

    [Fact]
    public async Task A_new_file_and_a_tracked_delete_are_recorded()
    {
        SourceFileIo.CreateBytes(At("a.th"), Bytes("new"));
        using (FileChanges.Track(At("a.th"), FileChangeCause.Delete)) File.Delete(At("a.th"));
        Assert.Equal(["-", "new"], await History(At("a.th")));
        Assert.NotNull(Assert.Single(_archive.MissingFiles(_project)).GoneSince);
    }

    [Fact]
    public async Task An_export_keeps_only_what_it_wrote_over()
    {
        var file = Put("table.csv", "by hand");
        using (FileChanges.Track(file, FileChangeCause.Export)) File.WriteAllText(file, "generated");
        Assert.Equal(["(by hand)"], await History(file));
    }

    [Fact]
    public async Task Off_large_and_excluded_files_are_not_recorded()
    {
        _options = _options with { MaxFileBytes = 10 };
        SourceFileIo.WriteOver(Put("large.th", "small"), Bytes("larger than ten bytes"));
        Assert.Equal(["(small)"], await History(At("large.th")));
        SourceFileIo.WriteOver(Put("read-only copy/a.th", "1"), Bytes("2"));
        Assert.Empty(await History(At("read-only copy/a.th")));

        _options = _options with { Enabled = false };
        SourceFileIo.WriteOver(Put("off.th", "1"), Bytes("2"));
        Assert.Empty(await History(At("off.th")));
        // What a restore replaces is kept all the same.
        Assert.True(await _recorder.KeepAsync(At("off.th"), Bytes("kept although larger"), FileChangeCause.Restore));
        Assert.Equal(["(kept although larger)"], await History(At("off.th")));
    }

    [Fact]
    public async Task A_link_is_recorded_as_the_file_it_stands_for()
    {
        if (OperatingSystem.IsWindows()) return;   // links need a privilege there
        var target = Put("real.th", "one");
        File.CreateSymbolicLink(At("link.th"), target);
        SourceFileIo.WriteOver(LocalHistoryRecorder.Real(At("link.th")), Bytes("two"));
        Assert.Equal(["two", "(one)"], await History(target));
    }

    // ---- the write comes first -------------------------------------------------------------------

    [Fact]
    public async Task A_full_disk_costs_the_version_not_the_save()
    {
        _free = 0;
        var file = Put("a.th", "one");
        SourceFileIo.WriteOver(file, Bytes("two"));
        Assert.Empty(await History(file));
        Assert.Equal("two", File.ReadAllText(file));
        Assert.NotEmpty(_failures);
        Assert.False(await _recorder.KeepAsync(file, Bytes("two"), FileChangeCause.Restore));

        _free = null;
        SourceFileIo.WriteOver(file, Bytes("three"));
        Assert.Equal(["three", "(two)"], await History(file));
    }

    [Fact]
    public async Task A_history_folder_that_cannot_be_made_costs_the_version_not_the_save()
    {
        File.WriteAllText(_archive.Root, "a file where the folder should be");
        var file = Put("a.th", "one");
        SourceFileIo.WriteOver(file, Bytes("two"));
        await _recorder.FlushAsync();
        Assert.Equal("two", File.ReadAllText(file));
        Assert.NotEmpty(_failures);
    }

    [Fact]
    public async Task A_save_does_not_wait_for_a_history_that_is_locked()
    {
        var file = Put("a.th", "one");
        SourceFileIo.WriteOver(file, Bytes("two"));
        await _recorder.FlushAsync();
        var folder = _archive.ForProject(_project).Folder;
        Task flushed;
        using (new FileStream(Path.Combine(folder, "lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            SourceFileIo.WriteOver(file, Bytes("three"));
            flushed = _recorder.FlushAsync();
            Assert.Equal("three", File.ReadAllText(file));
            Assert.False(flushed.IsCompleted);
        }
        await flushed;
        Assert.Equal(["three", "two", "(one)"], await History(file));
    }

    [Fact]
    public async Task A_corrupt_index_costs_the_old_versions_not_the_save()
    {
        var file = Put("a.th", "one");
        SourceFileIo.WriteOver(file, Bytes("two"));
        await _recorder.FlushAsync();
        File.WriteAllBytes(Path.Combine(_archive.ForProject(_project).Folder, "index.jsonl"), [0xFF, 0, 1, 2]);
        SourceFileIo.WriteOver(file, Bytes("three"));
        Assert.Equal("three", File.ReadAllText(file));
        Assert.Equal(["three", "(two)"], await History(file));
        Assert.Empty(_failures);
    }

    [Fact]
    public void An_observer_that_throws_does_not_stop_the_write()
    {
        var file = Put("a.th", "one");
        using (FileChanges.Observe(new Broken(file))) SourceFileIo.WriteOver(file, Bytes("two"));
        Assert.Equal("two", File.ReadAllText(file));
    }

    private sealed class Broken(string file) : IFileChangeObserver
    {
        public void Changing(string path, FileChangeCause cause) { if (path == file) throw new InvalidOperationException(); }
        public void Changed(string path, byte[]? content, FileChangeCause cause) { if (path == file) throw new InvalidOperationException(); }
    }

    [Fact]
    public async Task What_waits_is_written_when_the_recorder_is_disposed()
    {
        var file = Put("a.th", "0");
        for (var i = 1; i <= 50; i++) SourceFileIo.WriteOver(file, Bytes(i.ToString()));
        await _recorder.DisposeAsync();
        Assert.Equal(51, _archive.HistoryOf(file).Count);
    }

    // ---- git and deletes ---------------------------------------------------------------------------

    [Fact]
    public async Task Another_programs_changes_to_the_folder_are_recorded_and_the_rest_is_not()
    {
        var changed = Put("changed.th", "1");
        var removed = Put("sub/removed.th", "gone");
        var same = Put("same.th", "same");
        var edited = Put("notes.txt", "not in git yet");
        await using (await _recorder.WatchFolderAsync([edited], FileChangeCause.Git))
        {
            File.WriteAllText(changed, "2");
            File.Delete(removed);
            File.WriteAllText(edited, "overwritten");
            Put("added.th", "new");
        }
        Assert.Equal(["2", "(1)"], await History(changed));
        Assert.Equal(["-", "(gone)"], await History(removed));
        Assert.Equal(["(not in git yet)"], await History(edited));
        Assert.Equal(["new"], await History(At("added.th")));
        Assert.Empty(await History(same));
        Assert.All(_archive.HistoryOf(changed), i => Assert.Equal(FileChangeCause.Git, i.Entry.Cause));
    }

    [Fact]
    public async Task A_save_while_git_runs_stays_in_order()
    {
        var file = Put("a.th", "1");
        await using (await _recorder.WatchFolderAsync([], FileChangeCause.Git))
        {
            SourceFileIo.WriteOver(file, Bytes("saved"));
            File.WriteAllText(file, "pulled");
        }
        Assert.Equal(["pulled", "saved", "(1)"], await History(file));
    }

    [Fact]
    public async Task A_folder_is_kept_before_it_is_deleted()
    {
        for (var i = 0; i < 40; i++) Put($"old/s{i}.th", $"survey {i}");
        Put("old/cave.lox", "generated");
        var kept = await _recorder.KeepFilesAsync([At("old")], FileChangeCause.Delete);
        Assert.Equal(40, kept.Count);
        Directory.Delete(At("old"), recursive: true);
        _recorder.Deleted(kept);
        await _recorder.FlushAsync();
        var missing = _archive.MissingFiles(_project);
        Assert.Equal(40, missing.Count);
        Assert.All(missing, m => Assert.NotNull(m.GoneSince));
        Assert.Equal(["-", "(survey 7)"], await History(At("old/s7.th")));
    }

    [Fact]
    public async Task The_limits_are_applied_while_recording()
    {
        _options = _options with { MaxBytes = 1 * Mb };
        var file = Put("a.th", "0");
        for (var i = 0; i < 30; i++)
        {
            var noise = new byte[200_000];
            new Random(i).NextBytes(noise);
            SourceFileIo.WriteOver(file, noise);
            await _recorder.FlushAsync();
        }
        await _recorder.FlushAsync();
        Assert.InRange(_archive.UsedBytes(), 1, 2 * Mb);
        Assert.Equal(File.ReadAllBytes(file), _archive.HistoryOf(file)[0].Read());
    }
}
