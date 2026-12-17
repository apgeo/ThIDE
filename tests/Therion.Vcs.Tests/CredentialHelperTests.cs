// Credential helpers: reading which ones git's configuration names, where each keeps sign-ins, the
// safe one to suggest, and writing the user's choice — on a temporary global configuration only.

using System.Text;

namespace Therion.Vcs.Tests;

public sealed class CredentialHelperTests : IDisposable
{
    private readonly string _root = ShortTemp.Directory();
    private readonly string _global;

    public CredentialHelperTests()
    {
        _global = Path.Combine(_root, "gitconfig");
        File.WriteAllText(_global, "[user]\n\tname = T\n\temail = t@example.invalid\n");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
    }

    private GitRunner Runner() => new(RealGit.Executable!, _ => true)
    {
        ExtraEnvironment = new Dictionary<string, string> { ["GIT_CONFIG_GLOBAL"] = _global, ["GIT_CONFIG_NOSYSTEM"] = "1" },
    };

    [Theory]
    [InlineData("manager", "manager", CredentialStorage.CredentialManager)]
    [InlineData("manager-core", "manager-core", CredentialStorage.CredentialManager)]
    [InlineData("C:/Program\\ Files/Git/mingw64/bin/git-credential-manager.exe", "manager", CredentialStorage.CredentialManager)]
    [InlineData("\"C:/Program Files/Git/mingw64/bin/git-credential-manager.exe\"", "manager", CredentialStorage.CredentialManager)]
    [InlineData("wincred", "wincred", CredentialStorage.WindowsCredentialManager)]
    [InlineData("osxkeychain", "osxkeychain", CredentialStorage.MacKeychain)]
    [InlineData("/usr/share/doc/git/contrib/credential/libsecret/git-credential-libsecret", "libsecret", CredentialStorage.SecretService)]
    [InlineData("cache --timeout=3600", "cache", CredentialStorage.Memory)]
    [InlineData("store", "store", CredentialStorage.PlainTextFile)]
    [InlineData("store --file ~/.my-credentials", "store", CredentialStorage.PlainTextFile)]
    [InlineData("!/usr/bin/gh auth git-credential", "!/usr/bin/gh auth git-credential", CredentialStorage.OtherProgram)]
    [InlineData("something-else", "something-else", CredentialStorage.Unknown)]
    public void Helpers_are_named_and_their_storage_known(string value, string name, CredentialStorage storage)
    {
        Assert.Equal(name, GitCredentialHelpers.NameOf(value));
        Assert.Equal(storage, GitCredentialHelpers.StorageOf(value));
    }

    [Fact]
    public void Cache_timeout_and_store_file_are_read_from_the_options()
    {
        Assert.Equal(TimeSpan.FromSeconds(900), GitCredentialHelpers.CacheTimeout("cache"));
        Assert.Equal(TimeSpan.FromHours(1), GitCredentialHelpers.CacheTimeout("cache --timeout=3600"));
        Assert.Equal(TimeSpan.FromSeconds(60), GitCredentialHelpers.CacheTimeout("cache --timeout 60"));
        Assert.Equal(Path.Combine("/home/ana", ".git-credentials"), GitCredentialHelpers.StoreFile("store", "/home/ana"));
        Assert.Equal("/x/creds", GitCredentialHelpers.StoreFile("store --file=/x/creds", "/home/ana"));
    }

    [Fact]
    public void Config_output_is_parsed_and_the_effective_list_follows_resets_and_addresses()
    {
        var raw = "file:/etc/gitconfig\0credential.helper\nstore\0" +
                  "file:/home/ana/.gitconfig\0credential.helper\n\0" +
                  "file:/home/ana/.gitconfig\0credential.helper\ncache --timeout=600\0" +
                  "file:/home/ana/.gitconfig\0credential.https://github.com.helper\n!gh auth git-credential\0";
        var entries = GitCredentialHelpers.Parse(Encoding.UTF8.GetBytes(raw));
        Assert.Equal(4, entries.Count);
        Assert.Equal("https://github.com", entries[3].UrlPattern);

        var all = GitCredentialHelpers.Effective(entries, null);
        Assert.Equal(["cache --timeout=600"], all.Select(e => e.Value));
        var gh = GitCredentialHelpers.Effective(entries, "https://github.com/club/cave.git");
        Assert.Equal(["cache --timeout=600", "!gh auth git-credential"], gh.Select(e => e.Value));
        Assert.Single(GitCredentialHelpers.Effective(entries, "https://gitlab.com/club/cave.git"));
    }

    [Theory]
    [InlineData("https://github.com", "https://github.com/a/b.git", true)]
    [InlineData("https://github.com", "https://ana@github.com/a/b.git", true)]
    [InlineData("https://github.com", "http://github.com/a/b.git", false)]
    [InlineData("https://github.com/a", "https://github.com/a/b.git", true)]
    [InlineData("https://github.com/x", "https://github.com/a/b.git", false)]
    [InlineData("https://*.example.org", "https://git.example.org/a.git", true)]
    public void Address_sections_match_like_git(string pattern, string url, bool matches) =>
        Assert.Equal(matches, GitCredentialHelpers.UrlMatches(pattern, url));

    [Fact]
    public void The_suggestion_is_the_safest_installed_and_never_the_plain_file()
    {
        static Func<string, bool> Has(params string[] names) => n => names.Contains(n);
        Assert.Equal("manager", GitCredentialHelpers.Suggest(Has("manager", "wincred"), windows: true, mac: false));
        Assert.Equal("wincred", GitCredentialHelpers.Suggest(Has("wincred", "store"), windows: true, mac: false));
        Assert.Equal("osxkeychain", GitCredentialHelpers.Suggest(Has("osxkeychain", "cache"), windows: false, mac: true));
        Assert.Equal("manager", GitCredentialHelpers.Suggest(Has("manager", "libsecret"), windows: false, mac: false));
        Assert.Equal("libsecret", GitCredentialHelpers.Suggest(Has("libsecret", "cache"), windows: false, mac: false));
        Assert.Equal(GitCredentialHelpers.CacheTwoDays, GitCredentialHelpers.Suggest(Has("cache", "store"), windows: false, mac: false));
        Assert.Null(GitCredentialHelpers.Suggest(Has("store"), windows: false, mac: false));
    }

    [Fact]
    public void A_helper_is_found_in_gits_folders_or_on_PATH()
    {
        var bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(bin, "git-credential-libsecret" + (OperatingSystem.IsWindows() ? ".exe" : "")), "");
        Assert.True(GitCredentialHelpers.InstalledIn("libsecret", ["relative/dir", bin]));
        Assert.False(GitCredentialHelpers.InstalledIn("manager", [bin]));
        Assert.False(GitCredentialHelpers.InstalledIn("libsecret", ["bin"]));   // relative entries are never searched
    }

    private static string Exe(string name) => name + (OperatingSystem.IsWindows() ? ".exe" : "");

    /// <summary>A Git for Windows install under a fake folder: git.exe in cmd, git's programs in
    /// <c>&lt;layout&gt;\libexec\git-core</c>, and (when <paramref name="gcmIn"/> is set) GCM in that folder.</summary>
    private (string GitPath, string ExecPath) FakeGitForWindows(string layout, string? gcmIn)
    {
        var git = Path.Combine(_root, "Git " + layout);
        var execPath = Path.Combine(git, layout, "libexec", "git-core");
        Directory.CreateDirectory(execPath);
        Directory.CreateDirectory(Path.Combine(git, "cmd"));
        File.WriteAllText(Path.Combine(git, "cmd", "git.exe"), "");
        File.WriteAllText(Path.Combine(execPath, Exe("git-credential-wincred")), "");
        if (gcmIn is not null)
        {
            var dir = Path.Combine(git, gcmIn);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, Exe("git-credential-manager")), "");
        }
        return (Path.Combine(git, "cmd", "git.exe"), execPath);
    }

    [Theory]
    [InlineData("ucrt64", "ucrt64/bin")]                   // Git for Windows 2.50 and later
    [InlineData("mingw64", "mingw64/bin")]                 // earlier Git for Windows
    [InlineData("clangarm64", "clangarm64/bin")]           // Windows on Arm
    [InlineData("ucrt64", "ucrt64/libexec/git-core")]      // GCM beside git's own programs
    [InlineData("mingw64", "mingw64/libexec/git-core")]
    public void Credential_manager_is_found_in_the_bin_folder_beside_gits_exec_path(string layout, string gcmIn)
    {
        var (gitPath, execPath) = FakeGitForWindows(layout, gcmIn.Replace('/', Path.DirectorySeparatorChar));

        var folders = GitCredentialHelpers.HelperFolders(execPath, "", gitPath, windows: true);

        Assert.True(GitCredentialHelpers.InstalledIn("manager", folders));
        Assert.Equal("manager", GitCredentialHelpers.Suggest(n => GitCredentialHelpers.InstalledIn(n, folders), windows: true, mac: false));
    }

    [Fact]
    public void Without_credential_manager_Windows_gets_wincred()
    {
        var (gitPath, execPath) = FakeGitForWindows("ucrt64", gcmIn: null);

        var folders = GitCredentialHelpers.HelperFolders(execPath, "", gitPath, windows: true);

        Assert.False(GitCredentialHelpers.InstalledIn("manager", folders));
        Assert.Equal("wincred", GitCredentialHelpers.Suggest(n => GitCredentialHelpers.InstalledIn(n, folders), windows: true, mac: false));
    }

    [Fact]
    public void Helper_folders_keep_PATH_and_the_mingw64_probes_and_ignore_a_missing_exec_path()
    {
        var gitPath = Path.Combine(_root, "Git", "cmd", "git.exe");
        var onPath = Path.Combine(_root, "tools");

        var folders = GitCredentialHelpers.HelperFolders(null, onPath, gitPath, windows: true);

        Assert.Contains(onPath, folders);
        Assert.Contains(Path.Combine(_root, "Git", "mingw64", "bin"), folders);
        Assert.Contains(Path.Combine(_root, "Git", "mingw64", "libexec", "git-core"), folders);
        Assert.DoesNotContain(Path.Combine(_root, "Git", "mingw64", "bin"),
            GitCredentialHelpers.HelperFolders(null, onPath, gitPath, windows: false));
    }

    [Fact]
    public void The_credential_description_carries_scheme_host_path_and_user()
    {
        Assert.Equal("protocol=https\nhost=example.invalid:8443\npath=club/cave.git\nusername=ana\npassword=pw\n\n",
            GitCredentialHelpers.Describe("https://ana@example.invalid:8443/club/cave.git", password: "pw"));
        Assert.Equal("protocol=http\nhost=127.0.0.1:3300\n\n", GitCredentialHelpers.Describe("http://127.0.0.1:3300"));
    }

    [GitFact]
    public async Task Reading_and_writing_the_helper_uses_the_chosen_configuration()
    {
        var runner = Runner();
        var before = await GitCredentialHelpers.ReadAsync(runner, null);
        Assert.Empty(before.Configured);
        Assert.False(before.HasGeneralHelper);

        var written = await GitCredentialHelpers.ConfigureAsync(runner, null, new CredentialHelperChoice(GitCredentialHelpers.CacheTwoDays, Global: true));
        Assert.True(written.Succeeded, written.Message);
        Assert.Contains("helper = cache --timeout=172800", File.ReadAllText(_global));

        var after = await GitCredentialHelpers.ReadAsync(runner, null);
        var entry = Assert.Single(after.Configured);
        Assert.Equal(CredentialStorage.Memory, entry.Storage);
        Assert.StartsWith("file:", entry.Origin);
        Assert.True(after.HasGeneralHelper);
    }

    [GitFact]
    public async Task Only_this_project_writes_the_repositorys_own_configuration()
    {
        var runner = Runner();
        var repoDir = Path.Combine(_root, "repo");
        Directory.CreateDirectory(repoDir);
        Assert.True((await GitRepositorySetup.InitAsync(runner, repoDir)).Succeeded);
        var (repo, _) = await runner.DiscoverAsync(repoDir);

        var written = await GitCredentialHelpers.ConfigureAsync(runner, repo, new CredentialHelperChoice("cache", Global: false));
        Assert.True(written.Succeeded, written.Message);
        Assert.DoesNotContain("credential", File.ReadAllText(_global));
        Assert.Contains("helper = cache", File.ReadAllText(Path.Combine(repoDir, ".git", "config")));
        Assert.Single((await GitCredentialHelpers.ReadAsync(runner, repo)).Configured);
        Assert.Empty((await GitCredentialHelpers.ReadAsync(runner, null)).Configured);
    }

    [GitFact]
    public async Task The_plain_text_store_is_never_set_up_by_ThIDE()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            GitCredentialHelpers.ConfigureAsync(Runner(), null, new CredentialHelperChoice("store", Global: true)));
        Assert.DoesNotContain("credential", File.ReadAllText(_global));
    }
}
