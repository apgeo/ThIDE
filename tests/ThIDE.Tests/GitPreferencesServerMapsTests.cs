// Preferences ▸ Git: the project's "commit received files as they arrived" rule (on by default, saved in
// its project.json) and "compile the maps on the server": shown as on while ThIDE's workflow file is in
// the repository, written only after the preview says Write, turned off with an offer to remove the
// file. Invented projects only; nothing runs git.

using Therion.Workspace;
using Therion.Workspace.ServerMaps;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

[Collection(UiLanguageCollection.Name)]
public sealed class GitPreferencesServerMapsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thide-servermaps-prefs-" + Guid.NewGuid().ToString("N"));
    private readonly Settings _settings = new(AppSettings.Default);

    public GitPreferencesServerMapsTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private sealed class Settings(AppSettings current) : IAppSettingsService
    {
        public AppSettings Current { get; private set; } = current;
#pragma warning disable CS0067
        public event EventHandler? Changed;
#pragma warning restore CS0067
        public void Save(AppSettings settings) => Current = settings;
    }

    private string Project()
    {
        var root = Path.Combine(_dir, "cave");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "thconfig"), "source index.th\nexport map -output cave.pdf\n");
        return root;
    }

    private GitPreferencesViewModel Vm(string root, List<ServerMapPlan>? previews = null, bool write = true, bool remove = true)
    {
        var vm = new GitPreferencesViewModel(_settings, projectRoot: root)
        {
            PreviewServerMaps = plan => { previews?.Add(plan); return Task.FromResult(write); },
            ConfirmRemoveServerMaps = _ => Task.FromResult(remove),
        };
        vm.AttachRepository(root, [Path.Combine(root, "thconfig")]);
        return vm;
    }

    [Fact]
    public void Raw_import_commits_are_on_by_default_and_the_project_can_turn_them_off()
    {
        var root = Project();
        var vm = new GitPreferencesViewModel(_settings, projectRoot: root);
        Assert.True(vm.CommitRawImports);

        vm.CommitRawImports = false;
        vm.Apply();

        Assert.False(ProjectGitRules.CommitRawImports(root, ProjectConfigLocation.ProjectFolder));
        Assert.False(new GitPreferencesViewModel(_settings, projectRoot: root).CommitRawImports);
        Assert.True(ProjectGitRules.CommitRawImports(Path.Combine(_dir, "other"), ProjectConfigLocation.ProjectFolder));
    }

    [Fact]
    public async Task The_compile_on_the_server_is_off_until_turned_on_and_written_after_the_preview()
    {
        var root = Project();
        var previews = new List<ServerMapPlan>();
        var vm = Vm(root, previews);
        Assert.True(vm.HasRepository);
        Assert.False(vm.ServerMaps);

        vm.ServerMaps = true;
        vm.ServerMapsHostIndex = 2;   // GitHub
        await vm.WriteServerMapsAsync();

        var plan = Assert.Single(previews);
        Assert.Equal(".github/workflows/thide-maps.yml", plan.Write.Path);
        Assert.Contains("cave.pdf", plan.Write.Content);
        Assert.Equal(string.Format(Tr.Get("Pref_Git_ServerMaps_WrittenFmt"), plan.Write.Path), vm.ServerMapsNote);
        Assert.Equal(CiHost.GitHub, ServerMapFiles.Current(root)!.Host);

        // Opened again: on, with the choices it was written with.
        var again = Vm(root);
        Assert.True(again.ServerMaps);
        Assert.Equal(2, again.ServerMapsHostIndex);
    }

    [Fact]
    public async Task Cancel_in_the_preview_writes_nothing_and_a_bad_image_is_not_previewed()
    {
        var root = Project();
        var previews = new List<ServerMapPlan>();
        var vm = Vm(root, previews, write: false);
        vm.ServerMaps = true;
        await vm.WriteServerMapsAsync();
        Assert.Single(previews);
        Assert.Null(ServerMapFiles.Current(root));

        vm.ServerMapsInstallIndex = 1;
        vm.ServerMapsImage = "two words";
        await vm.WriteServerMapsAsync();
        Assert.Single(previews);
        Assert.Equal(Tr.Get("Pref_Git_ServerMaps_BadImage"), vm.ServerMapsNote);
    }

    [Fact]
    public async Task Turning_it_off_offers_to_remove_the_file_and_keeps_it_when_refused()
    {
        var root = Project();
        var vm = Vm(root, remove: false);
        vm.ServerMaps = true;
        await vm.WriteServerMapsAsync();

        vm.ServerMaps = false;
        await vm.TurnServerMapsOffAsync();
        Assert.NotNull(ServerMapFiles.Current(root));
        Assert.Equal(Tr.Get("Pref_Git_ServerMaps_Kept"), vm.ServerMapsNote);

        var yes = Vm(root, remove: true);
        Assert.True(yes.ServerMaps);
        yes.ServerMaps = false;
        await yes.TurnServerMapsOffAsync();
        Assert.Null(ServerMapFiles.Current(root));
        Assert.False(Directory.Exists(Path.Combine(root, ".forgejo")));
    }

    [Fact]
    public void Without_a_repository_the_compile_cannot_be_turned_on()
    {
        var vm = new GitPreferencesViewModel(_settings, projectRoot: Project());
        vm.AttachRepository(null, []);
        Assert.False(vm.HasRepository);
        Assert.False(vm.ServerMaps);
    }
}
