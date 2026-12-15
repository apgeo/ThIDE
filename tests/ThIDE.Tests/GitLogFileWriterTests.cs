// The optional Git log file: off by default, appended, never trimmed, no secrets, IO errors reported once.

using System.Collections.ObjectModel;
using System.Text;
using Therion.Vcs;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

public sealed class GitLogFileWriterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thide-gitlogfile-" + Guid.NewGuid().ToString("N"));

    public GitLogFileWriterTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private sealed class Settings(AppSettings current) : IAppSettingsService
    {
        public AppSettings Current { get; private set; } = current;
#pragma warning disable CS0067
        public event EventHandler? Changed;
#pragma warning restore CS0067
        public void Save(AppSettings settings) => Current = settings;
    }

    private sealed class Notices : INotificationService
    {
        public readonly List<string> Warnings = [];
#pragma warning disable CS0067
        public event EventHandler<AppNotification>? Posted;
        public event EventHandler? UnreadChanged;
#pragma warning restore CS0067
        public ObservableCollection<AppNotification> History { get; } = [];
        public int UnreadCount => 0;
        public void Post(AppNotification notification) { }
        public void Info(string title, string message, string? actionLabel = null, Action? action = null) { }
        public void Success(string title, string message, string? actionLabel = null, Action? action = null) { }
        public void Warning(string title, string message, string? actionLabel = null, Action? action = null) => Warnings.Add(message);
        public void Error(string title, string message, string? actionLabel = null, Action? action = null) { }
        public void MarkAllRead() { }
        public void Clear() { }
    }

    private static void Run(GitCommandLog log, string[] args, int exit = 0, string output = "", string error = "", bool background = false) =>
        log.Add(DateTimeOffset.Now, "/caves/demo", args, new GitResult(exit, Encoding.UTF8.GetBytes(output), error),
            TimeSpan.FromMilliseconds(12), background);

    [Fact]
    public async Task Nothing_is_written_while_it_is_off()
    {
        var path = Path.Combine(_dir, "git.log");
        var settings = new Settings(AppSettings.Default with { GitLogFilePath = path });
        var log = new GitCommandLog();
        using var writer = new GitLogFileWriter(log, settings);

        Assert.False(AppSettings.Default.GitLogFileEnabled);
        Run(log, ["fetch", "origin"]);
        await writer.FlushAsync();

        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Commands_are_appended_past_the_panel_size_and_survive_a_new_writer()
    {
        var path = Path.Combine(_dir, "sub", "folder", "git.log");
        var settings = new Settings(AppSettings.Default with { GitLogFileEnabled = true, GitLogFilePath = path });
        var log = new GitCommandLog(capacity: 3);
        using (var writer = new GitLogFileWriter(log, settings))
        {
            for (int i = 0; i < 10; i++) Run(log, ["log", "-n", i.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
            await writer.FlushAsync();
        }
        using (var again = new GitLogFileWriter(log, settings))
        {
            Run(log, ["push", "origin", "main"], output: "pushed");
            await again.FlushAsync();
        }

        var text = File.ReadAllText(path);
        for (int i = 0; i < 10; i++) Assert.Contains("git log -n " + i, text);
        Assert.Contains("git push origin main", text);
        Assert.Contains("pushed", text);
        Assert.Equal(2, text.Split("---- ThIDE ").Length - 1);
        Assert.True(text.IndexOf("git log -n 9", StringComparison.Ordinal) < text.IndexOf("git push", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Credentials_never_reach_the_file()
    {
        var path = Path.Combine(_dir, "git.log");
        var settings = new Settings(AppSettings.Default with { GitLogFileEnabled = true, GitLogFilePath = path });
        var log = new GitCommandLog();
        using var writer = new GitLogFileWriter(log, settings);

        Run(log, ["push", "https://caver:s3cretpass@example.org/club/cave.git"], exit: 128,
            error: "fatal: Authentication failed for token ghp_abcdefghijklmnopqrstuvwxyz0123");
        await writer.FlushAsync();

        var text = File.ReadAllText(path);
        Assert.DoesNotContain("s3cretpass", text);
        Assert.DoesNotContain("ghp_abcdefghijklmnopqrstuvwxyz0123", text);
        Assert.Contains("***", text);
    }

    [Fact]
    public void A_background_run_that_succeeded_is_written_without_its_output()
    {
        var log = new GitCommandLog();
        var ok = log.Add(DateTimeOffset.Now, "/caves/demo", ["status"], new GitResult(0, "M index.th"u8.ToArray(), ""), TimeSpan.Zero, background: true);
        var failed = log.Add(DateTimeOffset.Now, "/caves/demo", ["status"], new GitResult(128, [], "fatal: not a git repository"), TimeSpan.Zero, background: true);

        Assert.DoesNotContain("M index.th", GitLogFileWriter.Text(ok));
        Assert.Contains("not a git repository", GitLogFileWriter.Text(failed));
    }

    [Fact]
    public async Task A_path_that_cannot_be_written_is_reported_once_and_git_goes_on()
    {
        var blocker = Path.Combine(_dir, "a-file");
        File.WriteAllText(blocker, "");
        var path = Path.Combine(blocker, "git.log");   // a folder that is a file
        var settings = new Settings(AppSettings.Default with { GitLogFileEnabled = true, GitLogFilePath = path });
        var notices = new Notices();
        var log = new GitCommandLog();
        using var writer = new GitLogFileWriter(log, settings, notices);

        Run(log, ["fetch"]);
        await writer.FlushAsync();
        Run(log, ["fetch"]);
        await writer.FlushAsync();

        var warning = Assert.Single(notices.Warnings);
        Assert.Contains(path, warning);
        Assert.Equal(2, log.Snapshot().Count);
    }

    [Fact]
    public void An_empty_path_is_the_default_and_a_relative_one_is_under_the_user_data_folder()
    {
        Assert.Equal(GitLogFileWriter.DefaultPath, GitLogFileWriter.PathFor(""));
        Assert.Equal(Path.Combine(UserDataFolder.FullPath, "logs", "git.log"), GitLogFileWriter.DefaultPath);
        Assert.Equal(Path.GetFullPath(Path.Combine(UserDataFolder.FullPath, "mine.log")), GitLogFileWriter.PathFor("mine.log"));
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "logs", "git.log"),
            GitLogFileWriter.PathFor("~/logs/git.log"));
    }

    [Fact]
    public void The_preferences_keep_the_choice()
    {
        var settings = new Settings(AppSettings.Default);
        var vm = new GitPreferencesViewModel(settings);
        Assert.False(vm.LogFileEnabled);
        Assert.Equal("", vm.LogFilePath);

        vm.LogFileEnabled = true;
        vm.LogFilePath = "  " + Path.Combine(_dir, "git.log") + " ";
        vm.Apply();

        Assert.True(settings.Current.GitLogFileEnabled);
        Assert.Equal(Path.Combine(_dir, "git.log"), settings.Current.GitLogFilePath);
    }

    [Fact]
    public async Task Browse_takes_the_picked_file()
    {
        var vm = new GitPreferencesViewModel(new Settings(AppSettings.Default));
        string? startedFrom = null;
        vm.PickLogFile = current => { startedFrom = current; return Task.FromResult<string?>(Path.Combine(_dir, "picked.log")); };

        await vm.BrowseLogFileCommand.ExecuteAsync(null);

        Assert.Equal(GitLogFileWriter.DefaultPath, startedFrom);
        Assert.Equal(Path.Combine(_dir, "picked.log"), vm.LogFilePath);
    }
}
