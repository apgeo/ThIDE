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

    private static void RaiseExternalChange(DocumentService svc, string path, bool deleted)
    {
        var handler = typeof(DocumentService).GetMethod("OnExternalFileChanged", BindingFlags.NonPublic | BindingFlags.Instance)!;
        handler.Invoke(svc, [new ExternalFileChange(path, DateTime.UtcNow, deleted)]);
    }
}
