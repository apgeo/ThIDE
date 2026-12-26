// Local history in the app, on the real document and session services: a save is recorded, a restore can
// be undone and never loses unsaved text, a deleted file comes back, and the windows' view models.

using System.Collections.Immutable;
using System.Text;
using Therion.Core;
using Therion.Processing.Abstractions;
using Therion.Workspace.Editing;
using Therion.Workspace.LocalHistory;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.ViewModels;
using ThIDE.ViewModels.Docking;

namespace ThIDE.Tests;

public sealed class LocalHistoryServiceTests : IAsyncLifetime
{
    private sealed class StubResolver : IProjectEntryPointResolver
    {
        public ValueTask<EntryPointResolution> ResolveAsync(string pathOrFolder, CancellationToken ct = default)
            => new(new EntryPointResolution(ImmutableArray<string>.Empty, pathOrFolder, ImmutableArray<Diagnostic>.Empty));
    }

    private const string First = "survey cave\n  # first\nendsurvey\n";
    private const string Second = "survey cave\n  # second\nendsurvey\n";

    private readonly TempDir _dir = new();
    private readonly FakeSettings _settings = new();   // local history is turned on in the constructor: it is off by default
    private readonly WorkspaceSessionService _session;
    private readonly DocumentService _documents;
    private readonly LocalHistoryService _history;
    private readonly string _file;
    private long? _free;

    public LocalHistoryServiceTests()
    {
        _file = _dir.Write("cave/cave.th", First);
        _dir.Write("cave/main.thconfig", "encoding utf-8\nsource cave.th\n");
        _settings.Save(_settings.Current with { LocalHistoryEnabled = true });
        _session = new WorkspaceSessionService(new StubSniffer(), _settings);
        _documents = new DocumentService(new StubResolver(), _session, _settings);
        _history = new LocalHistoryService(_settings, _session, _documents, null, null, Path.Combine(_dir.Path, "history"), freeBytes: _ => _free);
    }

    public async Task InitializeAsync() =>
        Assert.True(await _session.SetActiveThconfigAsync(Path.Combine(_dir.Path, "cave", "main.thconfig")));

    public async Task DisposeAsync()
    {
        await _history.DisposeAsync();
        await _session.DisposeAsync();
        _dir.Dispose();
    }

    private async Task<FileDocumentViewModel> OpenAsync(string path)
    {
        await _documents.OpenFileAsync(path);
        return _documents.Documents.Single(d => FilePaths.Same(d.FilePath, path));
    }

    private async Task<FileDocumentViewModel> SaveAsync(string text)
    {
        var doc = await OpenAsync(_file);
        doc.DocumentText = text;
        await _documents.SaveDocumentAsync(doc);
        Assert.Equal(text, await File.ReadAllTextAsync(_file));
        return doc;
    }

    // Newest first: "Cause text", with '<' for what was found before it.
    private async Task<string[]> HistoryAsync() =>
        [.. (await _history.HistoryOfAsync(_file)).Select(i => i.Entry.Cause + (i.Entry.Before ? "< " : " ") + (i.Read() is { } b ? Encoding.UTF8.GetString(b) : "-"))];

    private async Task<LocalHistoryItem> VersionAsync(string text) =>
        (await _history.HistoryOfAsync(_file)).First(i => i.Read() is { } b && Encoding.UTF8.GetString(b) == text);

    [Fact]
    public async Task A_save_records_what_was_there_and_the_new_text()
    {
        await SaveAsync(Second);
        Assert.Equal(["Save " + Second, "Save< " + First], await HistoryAsync());
        Assert.Equal(["cave.th", "main.thconfig"], Directory.GetFiles(Path.GetDirectoryName(_file)!).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task A_restore_reaches_the_open_editor_and_can_be_undone()
    {
        var doc = await SaveAsync(Second);
        var outcome = await _history.RestoreAsync(await VersionAsync(First));
        Assert.Equal(LocalRestoreStatus.Done, outcome.Status);
        Assert.Equal(First, await File.ReadAllTextAsync(_file));
        Assert.Equal(First, doc.DocumentText);
        Assert.False(doc.IsDirty);

        Assert.Equal(LocalRestoreStatus.Done, (await _history.RestoreAsync(await VersionAsync(Second))).Status);
        Assert.Equal(Second, await File.ReadAllTextAsync(_file));
        Assert.Equal(Second, doc.DocumentText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_restore_is_not_an_outside_change_and_the_next_one_is(bool link)
    {
        if (link && OperatingSystem.IsWindows()) return;   // a link needs a right there that a test may not have
        var written = _file;
        if (link)
        {
            written = Path.Combine(_dir.Path, "real.th");
            File.Move(_file, written);
            File.CreateSymbolicLink(_file, written);
        }
        await SaveAsync(Second);
        var reported = new List<string>();
        _session.ExternalFileChanged += (_, e) => { lock (reported) reported.Add(File.ReadAllText(e.Path)); };

        Assert.Equal(LocalRestoreStatus.Done, (await _history.RestoreAsync((await _history.HistoryOfAsync(link ? written : _file)).First(i => i.Read() is { } b && Encoding.UTF8.GetString(b) == First))).Status);
        Assert.Equal(First, await File.ReadAllTextAsync(written));
        _session.FileEventForTests(_file);
        lock (reported) Assert.Empty(reported);

        await File.WriteAllTextAsync(written, "survey cave\n  # theirs\nendsurvey\n");
        _session.FileEventForTests(_file);
        lock (reported) Assert.Equal("survey cave\n  # theirs\nendsurvey\n", Assert.Single(reported));
    }

    [Fact]
    public async Task Unsaved_text_is_kept_before_a_restore_replaces_it()
    {
        var doc = await SaveAsync(Second);
        doc.DocumentText = "typed, not saved\n";
        Assert.True(doc.IsDirty);
        Assert.Equal(LocalRestoreStatus.Done, (await _history.RestoreAsync(await VersionAsync(First))).Status);
        Assert.Equal(First, doc.DocumentText);
        Assert.False(doc.IsDirty);
        Assert.Equal(["Restore " + First, "Restore< " + Second, "Unsaved< typed, not saved\n", "Save " + Second, "Save< " + First], await HistoryAsync());
    }

    [Fact]
    public async Task When_the_present_text_cannot_be_kept_nothing_is_restored()
    {
        var doc = await SaveAsync(Second);
        var first = await VersionAsync(First);
        doc.DocumentText = "typed\n";
        _free = 0;
        var outcome = await _history.RestoreAsync(first);
        Assert.Equal(LocalRestoreStatus.NotKept, outcome.Status);
        Assert.Equal(Second, await File.ReadAllTextAsync(_file));
        Assert.Equal("typed\n", doc.DocumentText);
        Assert.NotEmpty(_history.LastProblem);
    }

    [Fact]
    public async Task A_full_disk_does_not_fail_a_save()
    {
        _free = 0;
        var doc = await SaveAsync(Second);
        Assert.False(doc.IsDirty);
        Assert.Empty(await HistoryAsync());
    }

    [Fact]
    public async Task A_damaged_version_changes_nothing()
    {
        await SaveAsync(Second);
        var first = await VersionAsync(First);
        foreach (var o in Directory.GetFiles(first.Store.Folder, "*.gz", SearchOption.AllDirectories)) File.Delete(o);
        Assert.Equal(LocalRestoreStatus.Unreadable, (await _history.RestoreAsync(first)).Status);
        Assert.Equal(Second, await File.ReadAllTextAsync(_file));
    }

    [Fact]
    public async Task A_restore_puts_back_the_exact_bytes_of_an_old_encoding()
    {
        byte[] latin = [.. "encoding iso8859-2\r\nsurvey p"u8, 0xBA, .. "\r\nendsurvey"u8];
        await File.WriteAllBytesAsync(_file, latin);
        using (FileChanges.Because(FileChangeCause.Edit)) SourceFileIo.WriteOver(_file, Encoding.UTF8.GetBytes(Second));
        var oldest = (await _history.HistoryOfAsync(_file))[^1];
        Assert.Equal(LocalRestoreStatus.Done, (await _history.RestoreAsync(oldest)).Status);
        Assert.Equal(latin, await File.ReadAllBytesAsync(_file));
    }

    [Fact]
    public async Task A_file_deleted_in_the_explorer_is_brought_back()
    {
        var ops = new DeletingOps();
        Assert.True(await ExplorerDelete.RunAsync(_file, ops, (_, _) => Task.FromResult(true), _history));
        Assert.False(File.Exists(_file));

        var vm = new MissingFilesViewModel(_history, _documents);
        await vm.RefreshAsync();
        var row = Assert.Single(vm.Rows);
        Assert.Equal("cave.th", row.PathText);
        Assert.DoesNotContain(Tr.Get("LocalHistory_GoneUnknown"), row.DetailText);

        vm.Selected = row;
        await vm.BringBackCommand.ExecuteAsync(null);
        Assert.Equal(First, await File.ReadAllTextAsync(_file));
        Assert.Empty(vm.Rows);
        Assert.Contains("cave.th", vm.Status);
        Assert.Equal(First, _documents.Documents.Single().DocumentText);
    }

    [Fact]
    public async Task A_delete_that_was_refused_leaves_no_deletion_in_the_history()
    {
        Assert.False(await ExplorerDelete.RunAsync(_file, new DeletingOps { Refuse = true }, (_, _) => Task.FromResult(true), _history));
        Assert.DoesNotContain(await _history.HistoryOfAsync(_file), i => i.Entry.IsDeletion);
        Assert.Empty(await _history.MissingFilesAsync());
    }

    private sealed class DeletingOps : IFileOperations
    {
        public bool Refuse;
        public bool DeleteIsUndoable => false;
        public string DeleteActionLabel => "Delete";
        public bool Delete(string path) { if (!Refuse) File.Delete(path); return !Refuse; }
        public bool DeletePermanently(string path) => Delete(path);
    }

    [Fact]
    public async Task Turned_off_it_records_nothing_and_still_shows_what_there_is()
    {
        await SaveAsync(Second);
        _settings.Save(_settings.Current with { LocalHistoryEnabled = false });
        await SaveAsync("survey cave\nendsurvey\n");
        Assert.Equal(2, (await HistoryAsync()).Length);
    }

    [Fact]
    public async Task A_project_can_have_it_on_or_off_whatever_the_others_have()
    {
        _settings.Save(_settings.Current with { LocalHistoryEnabled = false });
        await SaveAsync(Second);
        Assert.Empty(await HistoryAsync());
        Assert.False(_history.IsOn);

        var window = new LocalHistoryViewModel(_history, _file);
        await window.RefreshAsync();
        Assert.True(window.IsOff);
        window.TurnOnCommand.Execute(null);
        Assert.False(window.IsOff);
        Assert.True(_history.IsOn);
        Assert.False(_settings.Current.LocalHistoryEnabled);
        await SaveAsync(First);
        Assert.Equal(["Save " + First, "Save< " + Second], await HistoryAsync());

        // In Preferences: off for this project while the others have it, then back to what they have.
        var vm = new LocalHistoryPreferencesViewModel(_settings, _history);
        Assert.Equal((false, 1), (vm.Enabled, vm.ProjectChoice));
        (vm.Enabled, vm.ProjectChoice) = (true, 2);
        vm.Apply();
        Assert.False(_history.IsOn);
        vm.ProjectChoice = 0;
        vm.Apply();
        Assert.True(_history.IsOn);
        Assert.Empty(_settings.Current.LocalHistoryByProject);
    }

    [Fact]
    public async Task Sketches_edited_in_another_program_are_recorded_each_time()
    {
        var sketch = _dir.Write("cave/plan.th2", "encoding utf-8\nscrap a\nendscrap\n");
        await File.WriteAllTextAsync(_file, "survey cave\n  input plan.th2\nendsurvey\n");
        Assert.True(await _session.SetActiveThconfigAsync(Path.Combine(_dir.Path, "cave", "main.thconfig")));
        await _history.KeepBeforeOutsideEditAsync(sketch);
        foreach (var name in new[] { "b", "c" })
        {
            await File.WriteAllTextAsync(sketch, $"encoding utf-8\nscrap {name}\nendscrap\n");
            _session.FileEventForTests(sketch);
            _session.FileEventForTests(sketch);   // the same change told twice
        }
        // Being written: nothing in it yet.
        await File.WriteAllTextAsync(sketch, "");
        _session.FileEventForTests(sketch);
        // Other files are not recorded until ThIDE or git changes them.
        await File.WriteAllTextAsync(_file, "survey cave\n  # elsewhere\n  input plan.th2\nendsurvey\n");
        _session.FileEventForTests(_file);

        Assert.Equal(["Outside scrap c", "Outside scrap b", "Outside< scrap a"], (await _history.HistoryOfAsync(sketch))
            .Select(i => i.Entry.Cause + (i.Entry.Before ? "< " : " ") + Encoding.UTF8.GetString(i.Read()!).Split('\n')[1]));
        Assert.Empty(await HistoryAsync());
    }

    // ---- restored tabs that are not loaded yet -----------------------------------------------------

    private async Task<FileDocumentViewModel> UnloadedTabAsync()
    {
        var other = _dir.Write("cave/other.th", "survey other\nendsurvey\n");
        using (_documents.BeginBatchOpen())
        {
            await _documents.OpenFileDeferredAsync(_file);
            await _documents.OpenFileDeferredAsync(other);   // the last one is brought to the front
        }
        var tab = _documents.Documents.Single(d => FilePaths.Same(d.FilePath, _file));
        Assert.False(tab.IsLoaded);
        return tab;
    }

    [Fact]
    public async Task Writes_through_an_unloaded_tab_are_recorded()
    {
        var tab = await UnloadedTabAsync();
        await File.WriteAllTextAsync(_file, First + "   ");   // the save's clean-up changes it
        Assert.True(await _documents.SaveDocumentAsync(tab));
        Assert.False(tab.IsLoaded);
        var saved = await File.ReadAllTextAsync(_file);
        Assert.NotEqual(First + "   ", saved);
        Assert.Equal(["Save " + saved, "Save< " + First + "   "], await HistoryAsync());

        // A tool that edits files (Replace in Files, a rename, a fix).
        var at = saved.IndexOf("first", StringComparison.Ordinal);
        var editor = new WorkspaceEditService(_documents, _session);
        var outcome = await editor.ApplyAsync(new EditBatch([new FileTextEdits(_file, [new TextEdit(at, 5, "first", "third")])], [], []));
        Assert.Null(outcome.Error);
        var edited = saved.Replace("first", "third", StringComparison.Ordinal);
        Assert.Equal(edited, await File.ReadAllTextAsync(_file));
        Assert.Equal("Edit " + edited, (await HistoryAsync())[0]);
    }

    [Fact]
    public async Task A_restore_into_an_unloaded_tab_is_what_the_tab_shows_when_it_loads()
    {
        using (FileChanges.Because(FileChangeCause.Save)) SourceFileIo.WriteOver(_file, Encoding.UTF8.GetBytes(Second));
        var tab = await UnloadedTabAsync();
        _ = tab.DocumentText;   // read once, not loaded

        Assert.Equal(LocalRestoreStatus.Done, (await _history.RestoreAsync(await VersionAsync(First))).Status);
        Assert.False(tab.IsLoaded);
        Assert.False(tab.IsDirty);
        Assert.Equal(["Restore " + First, "Save " + Second, "Save< " + First], await HistoryAsync());

        _documents.SetActive(tab);
        Assert.True(tab.IsLoaded);
        Assert.Equal(First, tab.DocumentText);
        Assert.Equal(First, await File.ReadAllTextAsync(_file));
    }

    [Fact]
    public Task A_file_that_cannot_be_read_is_not_restored_over_nor_compared_as_empty() => UiThread.RunAsync(async () =>
    {
        using (FileChanges.Because(FileChangeCause.Save)) SourceFileIo.WriteOver(_file, Encoding.UTF8.GetBytes(Second));
        var tab = await UnloadedTabAsync();
        var first = await VersionAsync(First);
        var vm = new LocalHistoryViewModel(_history, _file, _documents);
        vm.CompareRequested += (_, _) => Assert.Fail("an unreadable file was compared");
        await vm.RefreshAsync();
        vm.Selected = [vm.Rows[^1]];
        using (new FileStream(_file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            _documents.SetActive(tab);
            Assert.NotNull(tab.ReadErrorText);
            await vm.CompareWithCurrentCommand.ExecuteAsync(null);
            Assert.NotEmpty(vm.Status);
            Assert.Equal(LocalRestoreStatus.Failed, (await _history.RestoreAsync(first)).Status);
        }
        Assert.Equal(Second, await File.ReadAllTextAsync(_file));

        // Readable again: the restore also gives the tab its text.
        Assert.Equal(LocalRestoreStatus.Done, (await _history.RestoreAsync(first)).Status);
        Assert.True(tab.IsLoaded);
        Assert.Equal(First, tab.DocumentText);
    });

    // ---- the timeline ----------------------------------------------------------------------------

    [Fact]
    public async Task The_timeline_marks_the_file_now_compares_and_restores()
    {
        await SaveAsync(Second);
        var vm = new LocalHistoryViewModel(_history, _file, _documents);
        var shown = new List<CompareRequest>();
        vm.CompareRequested += (_, r) => shown.Add(r);
        await vm.RefreshAsync();

        Assert.Equal([Tr.Get("LocalHistory_Cause_Save"), Tr.Get("LocalHistory_Before_Save")], vm.Rows.Select(r => r.CauseText));
        Assert.Equal([Tr.Get("LocalHistory_IsCurrent"), ""], vm.Rows.Select(r => r.StateText));
        Assert.False(vm.CompareWithCurrentCommand.CanExecute(null));

        vm.Selected = [vm.Rows[1]];
        Assert.False(vm.ComparePairCommand.CanExecute(null));
        await vm.CompareWithCurrentCommand.ExecuteAsync(null);
        Assert.Equal((First, Second, _file), (shown[0].LeftText, shown[0].RightText, shown[0].WorkingFile));

        vm.Selected = [vm.Rows[0], vm.Rows[1]];
        Assert.False(vm.RestoreCommand.CanExecute(null));
        await vm.ComparePairCommand.ExecuteAsync(null);
        Assert.Equal((First, Second, null), (shown[1].LeftText, shown[1].RightText, shown[1].WorkingFile));

        var older = vm.Rows[1];
        vm.Selected = [older];
        await vm.RestoreCommand.ExecuteAsync(null);
        Assert.Equal(First, await File.ReadAllTextAsync(_file));
        Assert.Equal(3, vm.Rows.Count);
        Assert.Same(older, vm.Rows[2]);
        Assert.Equal([Tr.Get("LocalHistory_IsCurrent"), "", ""], vm.Rows.Select(r => r.StateText));
        Assert.Contains("cave.th", vm.Status);
    }

    [Fact]
    public async Task Restoring_over_unsaved_text_asks_first()
    {
        var doc = await SaveAsync(Second);
        doc.DocumentText = "typed\n";
        var vm = new LocalHistoryViewModel(_history, _file, _documents);
        await vm.RefreshAsync();
        vm.Selected = [vm.Rows[1]];
        var answer = false;
        vm.Confirm = (_, _) => Task.FromResult(answer);

        await vm.RestoreCommand.ExecuteAsync(null);
        Assert.Equal("typed\n", doc.DocumentText);
        Assert.Equal(Second, await File.ReadAllTextAsync(_file));

        answer = true;
        await vm.RestoreCommand.ExecuteAsync(null);
        Assert.Equal(First, doc.DocumentText);
    }

    [Fact]
    public async Task A_file_without_versions_says_why_and_a_binary_one_is_not_compared()
    {
        var vm = new LocalHistoryViewModel(_history, _file, _documents);
        await vm.RefreshAsync();
        Assert.Equal(Tr.Get("LocalHistory_Empty"), vm.Status);

        var sketch = _dir.Write("cave/sketch.png", "x");
        SourceFileIo.WriteOver(sketch, [0x89, 0, 0, 1, 2]);
        SourceFileIo.WriteOver(sketch, [0x89, 0, 0, 1, 3]);
        var binary = new LocalHistoryViewModel(_history, sketch, _documents);
        binary.CompareRequested += (_, _) => Assert.Fail("binary content was compared as text");
        await binary.RefreshAsync();
        binary.Selected = [binary.Rows[0]];
        await binary.CompareWithCurrentCommand.ExecuteAsync(null);
        Assert.Equal(Tr.Get("LocalHistory_Binary"), binary.Status);
    }

    [Fact]
    public void Every_cause_has_a_text()
    {
        foreach (var cause in Enum.GetValues<FileChangeCause>())
        {
            Assert.NotNull(Tr.Find("LocalHistory_Cause_" + cause));
            Assert.NotNull(Tr.Find("LocalHistory_Before_" + cause));
        }
    }

    // ---- preferences -----------------------------------------------------------------------------

    [Fact]
    public async Task Preferences_apply_the_limits_and_delete_only_after_a_yes()
    {
        await SaveAsync(Second);
        await HistoryAsync();
        var vm = new LocalHistoryPreferencesViewModel(_settings, _history) { Days = 0, MaxMb = 200, MaxFileMb = 5 };
        vm.Apply();
        Assert.Equal((true, 1, 200, 5), (_settings.Current.LocalHistoryEnabled, _settings.Current.LocalHistoryDays,
            _settings.Current.LocalHistoryMaxMb, _settings.Current.LocalHistoryMaxFileMb));

        await vm.RefreshAsync();
        Assert.NotEmpty(vm.UsedText);
        await vm.DeleteProjectCommand.ExecuteAsync(null);
        vm.Confirm = (_, _) => Task.FromResult(false);
        await vm.DeleteAllCommand.ExecuteAsync(null);
        Assert.Equal(2, (await HistoryAsync()).Length);

        vm.Confirm = (message, _) => { Assert.Contains(_history.ProjectRoot!, message); return Task.FromResult(true); };
        await vm.DeleteProjectCommand.ExecuteAsync(null);
        Assert.Empty(await HistoryAsync());
        Assert.Equal(Second, await File.ReadAllTextAsync(_file));
        Assert.Empty(vm.Problem);
    }

    [Fact]
    public void The_defaults_are_the_documented_ones()
    {
        var o = LocalHistoryService.Options(AppSettings.Default);
        Assert.Equal(new LocalHistoryOptions(false, TimeSpan.FromDays(30), 500L << 20, 10L << 20), o);
    }
}
