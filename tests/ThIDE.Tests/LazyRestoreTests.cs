// Session restore opens every tab of the last session at once but loads only the one brought to the
// front: the others hold no text or parse until they are activated or shown. Until then each counts as
// open, not modified, with its file on disk as its text — for search, close prompts, change on disk
// and the session saved at exit alike.

using System.Collections.Immutable;
using System.Reflection;
using Therion.Core;
using Therion.Processing.Abstractions;
using Therion.Workspace;
using ThIDE.Services;
using ThIDE.ViewModels;
using ThIDE.ViewModels.Docking;
using ThIDE.Views;

namespace ThIDE.Tests;

public class LazyRestoreTests
{
    private sealed class StubResolver : IProjectEntryPointResolver
    {
        public ValueTask<EntryPointResolution> ResolveAsync(string pathOrFolder, CancellationToken ct = default)
            => new(new EntryPointResolution(ImmutableArray<string>.Empty, pathOrFolder, ImmutableArray<Diagnostic>.Empty));
    }

    private static DocumentService NewService(FakeSettings? settings = null, INotificationService? notifications = null)
    {
        settings ??= new FakeSettings();
        return new(new StubResolver(), new WorkspaceSessionService(new StubSniffer(), settings), settings,
            notifications: notifications);
    }

    // Invented survey text.
    internal static string Survey(string name, int shots, string? extra = null)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("survey ").Append(name).Append('\n');
        if (extra is not null) sb.Append("  # ").Append(extra).Append('\n');
        sb.Append("  centreline\n    data normal from to length compass clino\n");
        for (int i = 0; i < shots; i++)
            sb.Append("    ").Append(i).Append(' ').Append(i + 1).Append(' ')
              .Append((3 + i % 7).ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(' ')
              .Append(i * 13 % 360).Append(' ').Append(i % 30 - 15).Append('\n');
        sb.Append("  endcentreline\nendsurvey\n");
        return sb.ToString();
    }

    private static List<string> WriteFiles(TempDir dir, int count, int shots = 20) =>
        Enumerable.Range(0, count).Select(i => dir.Write($"s{i}.th", Survey($"s{i}", shots))).ToList();

    private static async Task RestoreAsync(IDocumentService svc, IEnumerable<string> paths)
    {
        using (svc.BeginBatchOpen())
            foreach (var p in paths) await svc.OpenFileDeferredAsync(p);
    }

    [Fact]
    public async Task Restoring_creates_every_tab_but_loads_only_the_active_one()
    {
        using var dir = new TempDir();
        var paths = WriteFiles(dir, 5);
        var svc = NewService();

        await RestoreAsync(svc, paths);

        Assert.Equal(paths, svc.Documents.Select(d => d.FilePath));   // same tabs, same order
        Assert.Equal(paths[^1], svc.Active?.FilePath);                // the last one is brought to the front
        Assert.Equal([false, false, false, false, true], svc.Documents.Select(d => d.IsLoaded));
        Assert.All(svc.Documents, d => Assert.False(d.IsDirty));
        Assert.Equal(File.ReadAllText(paths[^1]), svc.Active!.TextIfLoaded);
    }

    [Fact]
    public async Task Activating_a_restored_tab_loads_it_from_disk()
    {
        using var dir = new TempDir();
        var paths = WriteFiles(dir, 3);
        var svc = NewService();
        await RestoreAsync(svc, paths);
        var first = svc.Documents[0];

        svc.SetActive(first);

        Assert.True(first.IsLoaded);
        Assert.Equal(File.ReadAllText(paths[0]), first.TextIfLoaded);
        Assert.False(first.IsDirty);
        Assert.False(svc.Documents[1].IsLoaded);   // only what was activated
    }

    [Fact]
    public async Task Reading_an_unloaded_tab_reads_its_file_without_loading_it()
    {
        using var dir = new TempDir();
        var paths = WriteFiles(dir, 2);
        var svc = NewService();
        await RestoreAsync(svc, paths);
        var first = svc.Documents[0];

        Assert.Equal(File.ReadAllText(paths[0]), first.DocumentText);
        Assert.False(first.IsLoaded);
        Assert.Null(first.TextIfLoaded);
        Assert.False(first.IsDirty);
    }

    [Fact]
    public async Task Editing_an_unloaded_tab_loads_it_and_marks_it_modified()
    {
        using var dir = new TempDir();
        var paths = WriteFiles(dir, 2);
        var svc = NewService();
        await RestoreAsync(svc, paths);
        var first = svc.Documents[0];

        first.DocumentText = first.DocumentText + "# more\n";

        Assert.True(first.IsLoaded);
        Assert.True(first.IsDirty);
    }

    [Fact]
    public async Task Open_files_search_sees_an_unloaded_tab_s_file()
    {
        using var dir = new TempDir();
        var paths = WriteFiles(dir, 3);
        File.WriteAllText(paths[0], Survey("s0", 5, extra: "needle-xyz"));
        var svc = NewService();
        await RestoreAsync(svc, paths);

        var search = new SearchViewModel(svc) { Scope = SearchViewModel.ScopeOpenFiles, Query = "needle-xyz" };
        await search.SearchCommand.ExecuteAsync(null);

        var hit = Assert.Single(search.Results);
        Assert.Equal(paths[0], hit.FilePath);
        Assert.False(svc.Documents[0].IsLoaded);   // searched on disk, not loaded for it
    }

    [Fact]
    public async Task Closing_with_unsaved_changes_ignores_unloaded_tabs()
    {
        using var dir = new TempDir();
        var paths = WriteFiles(dir, 4);
        var svc = NewService();
        await RestoreAsync(svc, paths);

        bool asked = false;
        var mayClose = await SaveBeforeClose.ConfirmAsync(svc.Documents.ToList(),
            _ => { asked = true; return Task.FromResult(SaveBeforeBuildChoice.Cancel); }, svc);

        Assert.True(mayClose);
        Assert.False(asked);
        Assert.Empty(svc.DirtyBuffers());   // nothing to overlay on the workspace either
        Assert.Equal(3, svc.Documents.Count(d => !d.IsLoaded));
    }

    [Fact]
    public async Task A_change_on_disk_to_an_unloaded_tab_raises_nothing_and_is_read_when_it_loads()
    {
        using var dir = new TempDir();
        var paths = WriteFiles(dir, 2);
        var notes = new NotificationService();
        var svc = NewService(notifications: notes);
        await RestoreAsync(svc, paths);
        var first = svc.Documents[0];
        _ = first.DocumentText;   // read once, as a search would

        var changed = Survey("s0", 3, extra: "edited elsewhere");
        File.WriteAllText(paths[0], changed);
        RaiseExternalChange(svc, paths[0], deleted: false);

        Assert.Empty(notes.History);
        Assert.False(first.ExternalChangePending);
        Assert.False(first.IsLoaded);
        svc.SetActive(first);
        Assert.Equal(changed, first.TextIfLoaded);
        Assert.False(first.IsDirty);
    }

    [Fact]
    public Task An_unloaded_tab_whose_file_is_gone_loads_empty_with_the_deleted_banner() => UiThread.RunAsync(async () =>
    {
        using var dir = new TempDir();
        var paths = WriteFiles(dir, 2);
        var svc = NewService();
        await RestoreAsync(svc, paths);
        var first = svc.Documents[0];

        File.Delete(paths[0]);
        svc.SetActive(first);

        Assert.True(first.IsLoaded);
        Assert.Equal(string.Empty, first.DocumentText);
        Assert.False(first.IsDirty);
        Assert.True(first.ExternalChangePending);
        Assert.True(first.ExternalDeleted);
    });

    [Fact]
    public Task Session_restore_opens_all_tabs_loads_one_and_saves_them_all_again() => UiThread.RunAsync(async () =>
    {
        using var dir = new TempDir();
        var paths = WriteFiles(dir, 6);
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

        Assert.Equal(paths, docs.Documents.Select(d => d.FilePath));
        Assert.Equal(paths[^1], docs.Active?.FilePath);
        Assert.Equal(1, docs.Documents.Count(d => d.IsLoaded));

        settings.Save(settings.Current with { LastSessionFiles = [] });
        vm.PersistSession();
        Assert.Equal(paths, settings.Current.LastSessionFiles);   // unloaded tabs are kept, in order
    });

    private static void RaiseExternalChange(DocumentService svc, string path, bool deleted)
    {
        var handler = typeof(DocumentService).GetMethod("OnExternalFileChanged", BindingFlags.NonPublic | BindingFlags.Instance)!;
        handler.Invoke(svc, [new ExternalFileChange(path, DateTime.UtcNow, deleted)]);
    }
}
