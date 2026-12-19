// What a restored tab that was never shown does on the paths that write files: a file that is there
// but cannot be read is never taken for an empty or deleted one, a save through an unloaded tab writes
// the file back as it was, its encoding and byte-order mark survive, Replace in Files and a rename
// leave it clean with the new text, and tabs only passed over while closing others are not loaded.
// Invented survey text in temp folders only.

using System.Collections.Immutable;
using System.Reflection;
using System.Text;
using Avalonia.Threading;
using Therion.Core;
using Therion.Processing.Abstractions;
using Therion.Workspace;
using Therion.Workspace.Editing;
using ThIDE.Services;
using ThIDE.ViewModels;
using ThIDE.ViewModels.Docking;
using ThIDE.Views;

namespace ThIDE.Tests;

public class LazyRestoreSafetyTests
{
    private sealed class StubResolver : IProjectEntryPointResolver
    {
        public ValueTask<EntryPointResolution> ResolveAsync(string pathOrFolder, CancellationToken ct = default)
            => new(new EntryPointResolution(ImmutableArray<string>.Empty, pathOrFolder, ImmutableArray<Diagnostic>.Empty));
    }

    private static DocumentService NewService(INotificationService? notifications = null)
    {
        var settings = new FakeSettings();
        return new(new StubResolver(), new WorkspaceSessionService(new StubSniffer(), settings), settings,
            notifications: notifications);
    }

    private static List<string> WriteFiles(TempDir dir, int count, int shots = 8) =>
        Enumerable.Range(0, count).Select(i => dir.Write($"s{i}.th", LazyRestoreTests.Survey($"s{i}", shots))).ToList();

    private static async Task RestoreAsync(IDocumentService svc, IEnumerable<string> paths)
    {
        using (svc.BeginBatchOpen())
            foreach (var p in paths) await svc.OpenFileDeferredAsync(p);
    }

    // Held open without sharing, as a sync client or another editor mid-save holds it on Windows. .NET
    // takes the same lock on Unix, so the reads of the app fail the same way there.
    private static FileStream Hold(string path) => new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    private static bool CanRemoveReadPermission() => !OperatingSystem.IsWindows() && Environment.UserName != "root";

    // ----- a file that is there but cannot be read ---------------------------------------------------

    [Fact]
    public Task A_restored_tab_whose_file_is_held_stays_unloaded_takes_no_edits_and_is_never_saved() => UiThread.RunAsync(async () =>
    {
        using var dir = new TempDir();
        var paths = WriteFiles(dir, 2);
        var original = File.ReadAllBytes(paths[0]);
        var notes = new NotificationService();
        var svc = NewService(notes);
        await RestoreAsync(svc, paths);
        var held = svc.Documents[0];
        var saveAsPath = Path.Combine(dir.Path, "copy.th");

        using (Hold(paths[0]))
        {
            // A save through the tab before it is ever shown (the compare window's Save) writes nothing.
            Assert.False(await svc.SaveDocumentAsync(held));

            svc.SetActive(held);

            Assert.False(held.IsLoaded);
            Assert.False(held.HasText);
            Assert.False(held.ExternalDeleted);            // not taken for a deleted file
            Assert.False(held.ExternalChangePending);
            Assert.NotNull(held.ReadErrorText);

            held.DocumentText = "typed\n";                 // the editor pushing a keystroke
            Assert.False(held.IsDirty);
            Assert.False(held.IsLoaded);
            Assert.False(held.ApplyEdits([new TextEdit(0, 0, "", "x")]));

            // Every path that writes a tab's text refuses rather than write the empty buffer.
            Assert.False(await svc.SaveDocumentAsync(held));
            await svc.WriteCurrentTextAsync("typed\n");
            Assert.Null(await svc.SaveAsAsync(held, saveAsPath));
            held.OverwriteExternalCommand.Execute(null);   // "Keep mine (save to disk)"
            await Task.Delay(50);
            held.RevertToSaved();
            Assert.False(held.IsLoaded);
            Assert.Contains(notes.History, n => n.Message.Contains(Path.GetFileName(paths[0]), StringComparison.Ordinal));
        }

        Assert.Equal(original, File.ReadAllBytes(paths[0]));
        Assert.False(File.Exists(saveAsPath));

        // Brought to the front again once the file can be read, it loads as a normal open.
        svc.SetActive(svc.Documents[1]);
        svc.SetActive(held);
        Assert.True(held.IsLoaded);
        Assert.Null(held.ReadErrorText);
        Assert.Equal(File.ReadAllText(paths[0]), held.TextIfLoaded);
        Assert.False(held.IsDirty);
    });

    [Fact]
    public Task Try_again_loads_a_tab_whose_file_could_not_be_read_once_it_can_be() => UiThread.RunAsync(async () =>
    {
        using var dir = new TempDir();
        var paths = WriteFiles(dir, 2);
        var svc = NewService();
        await RestoreAsync(svc, paths);
        var held = svc.Documents[0];

        using (Hold(paths[0]))
        {
            svc.SetActive(held);
            held.RetryReadCommand.Execute(null);
            Assert.False(held.IsLoaded);
        }
        held.RetryReadCommand.Execute(null);

        Assert.True(held.IsLoaded);
        Assert.Null(held.ReadErrorText);
        Assert.Equal(File.ReadAllText(paths[0]), held.DocumentText);
    });

    [Fact]
    public Task A_restored_tab_whose_file_has_no_read_permission_is_not_taken_for_a_deleted_one() => UiThread.RunAsync(async () =>
    {
        if (!CanRemoveReadPermission()) return;
        using var dir = new TempDir();
        var paths = WriteFiles(dir, 2);
        var original = File.ReadAllBytes(paths[0]);
        var svc = NewService();
        await RestoreAsync(svc, paths);
        var doc = svc.Documents[0];

        var mode = File.GetUnixFileMode(paths[0]);
        File.SetUnixFileMode(paths[0], UnixFileMode.None);
        try
        {
            svc.SetActive(doc);
            Assert.False(doc.IsLoaded);
            Assert.False(doc.ExternalDeleted);
            Assert.NotNull(doc.ReadErrorText);
            Assert.False(await svc.SaveDocumentAsync(doc));
        }
        finally { File.SetUnixFileMode(paths[0], mode); }
        Assert.Equal(original, File.ReadAllBytes(paths[0]));
    });

    // ----- the watcher's thread, and changes it did not report ---------------------------------------

    [Fact]
    public Task A_change_on_disk_to_an_unloaded_tab_is_announced_on_the_UI_thread() => UiThread.RunAsync(async () =>
    {
        using var dir = new TempDir();
        var paths = WriteFiles(dir, 2);
        var svc = NewService();
        await RestoreAsync(svc, paths);
        var doc = svc.Documents[0];
        _ = doc.DocumentText;   // read once, as a compare window bound to it does
        var threads = new List<bool>();
        doc.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FileDocumentViewModel.DocumentText)) lock (threads) threads.Add(Dispatcher.UIThread.CheckAccess());
        };

        File.WriteAllText(paths[0], LazyRestoreTests.Survey("s0", 3, extra: "edited elsewhere"));
        await Task.Run(() => RaiseExternalChange(svc, paths[0], deleted: false));   // the watcher's own thread
        Dispatcher.UIThread.RunJobs();

        Assert.NotEmpty(threads);
        Assert.All(threads, Assert.True);
    });

    [Fact]
    public async Task Text_read_while_unloaded_is_read_again_at_load_when_the_file_changed_unreported()
    {
        using var dir = new TempDir();
        var paths = WriteFiles(dir, 2);
        var svc = NewService();
        await RestoreAsync(svc, paths);
        var doc = svc.Documents[0];
        var before = doc.DocumentText;   // read while unloaded

        // Same length, later write time, and no watcher event (a file outside the project).
        var changed = before.Replace("survey s0", "survey t0", StringComparison.Ordinal);
        Assert.Equal(before.Length, changed.Length);
        File.WriteAllText(paths[0], changed);
        File.SetLastWriteTimeUtc(paths[0], File.GetLastWriteTimeUtc(paths[0]).AddSeconds(5));
        svc.SetActive(doc);

        Assert.Equal(changed, doc.TextIfLoaded);
        Assert.False(doc.IsDirty);
    }

    // ----- closing tabs and resetting the layout -----------------------------------------------------

    [Fact]
    public Task Closing_tabs_one_after_another_does_not_load_the_ones_passed_over() => UiThread.RunAsync(async () =>
    {
        using var dir = new TempDir();
        var paths = WriteFiles(dir, 6);
        var svc = NewService();
        svc.HoldLoadsWhileClosing = true;
        await RestoreAsync(svc, paths);
        var docs = svc.Documents.ToList();
        svc.SetActive(docs[0]);
        Assert.Equal([true, false, false, false, false, true], docs.Select(d => d.IsLoaded));

        // Close the first four as Close All does, with the dock bringing each next tab to the front.
        for (int i = 0; i < 4; i++)
        {
            svc.CloseDocument(docs[i]);
            svc.SetActive(docs[i + 1]);
        }
        Assert.Same(docs[4], svc.Active);
        Assert.All(docs.Skip(1).Take(4), d => Assert.False(d.IsLoaded));

        Dispatcher.UIThread.RunJobs();   // once the UI thread is idle, the tab left in front loads

        Assert.All(docs.Skip(1).Take(3), d => Assert.False(d.IsLoaded));
        Assert.True(docs[4].IsLoaded);
        Assert.Equal(File.ReadAllText(paths[4]), docs[4].TextIfLoaded);
    });

    [Fact]
    public Task Resetting_the_layout_does_not_load_restored_tabs() => UiThread.RunAsync(async () =>
    {
        using var dir = new TempDir();
        var paths = WriteFiles(dir, 4);
        var settings = new FakeSettings(AppSettings.Default with
        {
            RestoreSessionOnStartup = true,
            LastSessionFiles = paths,
            ShowWelcomeOnStartup = false,
        });
        var session = new WorkspaceSessionService(new StubSniffer(), settings);
        var docs = new DocumentService(new StubResolver(), session, settings);
        var vm = MainWindowViewModelHost.Create(docs, session: session, settings: settings);
        await vm.SessionRestored;
        var active = docs.Active;
        Assert.Equal(1, docs.Documents.Count(d => d.IsLoaded));

        vm.ResetLayoutCommand.Execute(null);

        Assert.Same(active, docs.Active);
        Assert.Equal(1, docs.Documents.Count(d => d.IsLoaded));
    });

    [Fact]
    public Task A_tab_shown_outside_the_front_loads_once_idle_and_only_if_still_shown() => UiThread.RunAsync(async () =>
    {
        using var dir = new TempDir();
        var paths = WriteFiles(dir, 4);
        var svc = NewService();
        await RestoreAsync(svc, paths);
        var (shown, passed, closed) = (svc.Documents[0], svc.Documents[1], svc.Documents[2]);

        // What the view does when a tab is shown in a split well or a float window.
        shown.LoadWhenIdle(() => true);
        passed.LoadWhenIdle(() => false);   // the view shows another tab by the time the UI is idle
        closed.LoadWhenIdle(() => true);
        svc.CloseDocument(closed);
        Assert.False(shown.IsLoaded);

        Dispatcher.UIThread.RunJobs();

        Assert.True(shown.IsLoaded);
        Assert.Equal(File.ReadAllText(paths[0]), shown.TextIfLoaded);
        Assert.False(passed.IsLoaded);
        Assert.False(closed.IsLoaded);
    });

    // ----- writes through an unloaded tab ------------------------------------------------------------

    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    // UTF-8 with a BOM and CRLF line ends, clean for the on-save cleanup.
    private static byte[] BomCrlfFile(string name) =>
        [.. Utf8Bom, .. Encoding.UTF8.GetBytes(LazyRestoreTests.Survey(name, 4, extra: "Peșteră").Replace("\n", "\r\n", StringComparison.Ordinal))];

    // Latin-2 declared by an `encoding` line; "ă" is one byte (0xE3) in it.
    private static byte[] Latin2File(string name) =>
        Latin2.GetBytes("encoding iso8859-2\n" + LazyRestoreTests.Survey(name, 4, extra: "Peșteră Mică"));

    private static Encoding Latin2
    {
        get { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); return Encoding.GetEncoding("iso-8859-2"); }
    }

    [Fact]
    public async Task Saving_an_unloaded_tab_writes_its_file_back_as_it_was()
    {
        using var dir = new TempDir();
        var paths = WriteFiles(dir, 2);
        var bytes = BomCrlfFile("s0");
        File.WriteAllBytes(paths[0], bytes);
        var svc = NewService();
        await RestoreAsync(svc, paths);
        var doc = svc.Documents[0];

        Assert.True(await svc.SaveDocumentAsync(doc));

        Assert.Equal(bytes, File.ReadAllBytes(paths[0]));
        Assert.False(doc.IsDirty);
        Assert.False(doc.IsLoaded);
    }

    [Fact]
    public async Task Save_as_of_an_unloaded_tab_writes_the_new_file_in_the_same_format()
    {
        using var dir = new TempDir();
        var paths = WriteFiles(dir, 2);
        var bytes = Latin2File("s0");
        File.WriteAllBytes(paths[0], bytes);
        var svc = NewService();
        await RestoreAsync(svc, paths);
        var doc = svc.Documents[0];
        var copy = Path.Combine(dir.Path, "copy.th");

        var target = await svc.SaveAsAsync(doc, copy);

        Assert.NotNull(target);
        Assert.Equal(bytes, File.ReadAllBytes(copy));
        Assert.Equal(bytes, File.ReadAllBytes(paths[0]));
        Assert.DoesNotContain(doc, svc.Documents);
        Assert.False(target!.IsDirty);
    }

    public static TheoryData<string> Formats => new() { "utf8-bom-crlf", "latin2" };

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task An_unloaded_tab_activated_edited_and_saved_keeps_its_encoding_and_byte_order_mark(string format)
    {
        using var dir = new TempDir();
        var paths = WriteFiles(dir, 2);
        var bytes = format == "latin2" ? Latin2File("s0") : BomCrlfFile("s0");
        File.WriteAllBytes(paths[0], bytes);
        var svc = NewService();
        await RestoreAsync(svc, paths);
        var doc = svc.Documents[0];

        svc.SetActive(doc);
        var nl = format == "latin2" ? "\n" : "\r\n";
        doc.DocumentText = doc.DocumentText + "# Mică" + nl;
        Assert.True(doc.IsDirty);
        Assert.True(await svc.SaveDocumentAsync(doc));

        var saved = File.ReadAllBytes(paths[0]);
        if (format == "latin2")
        {
            Assert.Equal(Latin2.GetBytes(Latin2.GetString(bytes) + "# Mică\n"), saved);
        }
        else
        {
            Assert.Equal(Utf8Bom, saved[..3]);
            Assert.Equal(Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3) + "# Mică\r\n", Encoding.UTF8.GetString(saved, 3, saved.Length - 3));
        }
        Assert.False(doc.IsDirty);
    }

    [Fact]
    public async Task Replace_in_files_over_an_unloaded_tab_leaves_it_clean_with_the_new_text()
    {
        using var dir = new TempDir();
        var paths = WriteFiles(dir, 2);
        var bytes = Latin2File("s0");
        File.WriteAllBytes(paths[0], bytes);
        var svc = NewService();
        await RestoreAsync(svc, paths);
        var doc = svc.Documents[0];
        _ = doc.DocumentText;   // read once while unloaded: the replace must not leave this copy behind

        var vm = new ReplaceInFilesViewModel(svc)
        {
            Scope = ReplaceInFilesViewModel.ScopeDirectory,
            Directory = dir.Path,
            FileMask = "s0.th",
            Query = "Mică",
            Replacement = "Mare",
        };
        await vm.ReplaceAllCommand.ExecuteAsync(null);

        var expected = Latin2.GetString(bytes).Replace("Mică", "Mare", StringComparison.Ordinal);
        Assert.Equal(Latin2.GetBytes(expected), File.ReadAllBytes(paths[0]));   // still Latin-2
        Assert.False(doc.IsDirty);
        Assert.Equal(28592, doc.Format?.Encoding.CodePage);
        svc.SetActive(doc);
        Assert.Equal(expected, doc.TextIfLoaded);
        Assert.False(doc.IsDirty);
    }

    [Fact]
    public async Task A_rename_over_an_unloaded_tab_and_its_undo_leave_it_clean_with_the_file_s_text()
    {
        using var dir = new TempDir();
        var paths = WriteFiles(dir, 2);
        var bytes = Latin2File("s0");
        File.WriteAllBytes(paths[0], bytes);
        var svc = NewService();
        await RestoreAsync(svc, paths);
        var doc = svc.Documents[0];
        var history = new WorkspaceUndoService(svc);
        var text = Latin2.GetString(bytes);
        var hits = new List<(int, int)>();
        for (int i = text.IndexOf("s0", StringComparison.Ordinal); i >= 0; i = text.IndexOf("s0", i + 2, StringComparison.Ordinal))
            hits.Add((i, 2));

        var record = await RenameApplier.ApplyAsync([new RenameFileChanges(paths[0], text, hits)], "s0", "mică", svc, null, null, history);

        Assert.NotNull(record);
        var renamed = text.Replace("s0", "mică", StringComparison.Ordinal);
        Assert.Equal(Latin2.GetBytes(renamed), File.ReadAllBytes(paths[0]));
        Assert.False(doc.IsDirty);
        Assert.Equal(renamed, doc.DocumentText);

        var outcome = await history.UndoAsync();

        Assert.Equal(WorkspaceUndoStatus.Done, outcome.Status);
        Assert.Equal(bytes, File.ReadAllBytes(paths[0]));
        Assert.False(doc.IsDirty);
        svc.SetActive(doc);
        Assert.Equal(text, doc.TextIfLoaded);
        Assert.False(doc.IsDirty);
    }

    private static void RaiseExternalChange(DocumentService svc, string path, bool deleted)
    {
        var handler = typeof(DocumentService).GetMethod("OnExternalFileChanged", BindingFlags.NonPublic | BindingFlags.Instance)!;
        handler.Invoke(svc, [new ExternalFileChange(path, DateTime.UtcNow, deleted)]);
    }
}
