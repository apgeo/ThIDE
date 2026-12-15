// The Git log panel: rows follow the command log (added, dropped with the ring buffer's oldest,
// cleared), the filters (operation, only failed, background runs), and copying.

using System.Text;
using Therion.Vcs;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

public sealed class GitLogViewModelTests
{
    private static GitCommandRecord Add(GitCommandLog log, string? operation, string[] args, int exit = 0, bool background = false, string error = "")
    {
        using var scope = operation is null ? null : GitCommandLog.BeginOperation(operation);
        return log.Add(DateTimeOffset.Now, "/work/cave", args, new GitResult(exit, Encoding.UTF8.GetBytes("out\n"), error), TimeSpan.FromMilliseconds(42), background);
    }

    private static GitLogViewModel Vm(GitCommandLog log) => new(log, a => a());

    [Fact]
    public void Rows_follow_the_log_and_hide_background_runs_until_asked()
    {
        var log = new GitCommandLog();
        Add(log, null, ["status", "--porcelain=v2"], background: true);
        var vm = Vm(log);
        Add(log, "Sync", ["fetch", "origin"]);
        Add(log, "Sync", ["push", "origin", "main"], exit: 1, error: "rejected");

        Assert.Equal(["fetch origin", "push origin main"], vm.Entries.Select(e => e.CommandLine[4..]));
        Assert.Equal("1", vm.Entries[1].Exit);
        Assert.True(vm.Entries[1].Failed);
        Assert.Contains("rejected", vm.Entries[1].Details);
        Assert.Contains("42 ms", vm.Entries[0].Duration);

        vm.ShowBackground = true;
        Assert.Equal(3, vm.Entries.Count);
    }

    [Fact]
    public void A_failed_background_run_shows_even_with_background_hidden()
    {
        var log = new GitCommandLog();
        var vm = Vm(log);
        Add(log, null, ["status"], exit: 128, background: true, error: "fatal: not a git repository");
        Assert.Single(vm.Entries);
    }

    [Fact]
    public void Filters_by_operation_and_by_failure()
    {
        var log = new GitCommandLog();
        var vm = Vm(log);
        Add(log, "Fetch", ["fetch", "origin"]);
        Add(log, "Commit", ["commit", "-F", "-"]);
        Add(log, "Commit", ["commit", "-F", "-"], exit: 1);

        var commit = Assert.Single(vm.Operations, o => o == GitLogEntry.DisplayName("Commit"));
        Assert.Equal(3, vm.Operations.Count);   // all, Fetch, Commit
        vm.Operation = commit;
        Assert.Equal(2, vm.Entries.Count);
        vm.OnlyFailed = true;
        Assert.Single(vm.Entries);
        vm.Operation = GitLogViewModel.AllOperations;
        vm.OnlyFailed = false;
        Assert.Equal(3, vm.Entries.Count);
    }

    [Fact]
    public void Rows_go_with_the_oldest_records_of_the_ring_buffer()
    {
        var log = new GitCommandLog(capacity: 3);
        var vm = Vm(log);
        for (int i = 0; i < 5; i++) Add(log, "Fetch", ["fetch", "r" + i]);
        Assert.Equal(["fetch r2", "fetch r3", "fetch r4"], vm.Entries.Select(e => e.CommandLine[4..]));
        Assert.Equal(3, log.Snapshot().Count);
    }

    [Fact]
    public void Clear_empties_the_log_and_the_panel()
    {
        var log = new GitCommandLog();
        var vm = Vm(log);
        Add(log, "Push", ["push"]);
        vm.ClearCommand.Execute(null);
        Assert.Empty(vm.Entries);
        Assert.Empty(log.Snapshot());
        Assert.True(vm.IsEmpty);
        Assert.Equal([GitLogViewModel.AllOperations], vm.Operations);
    }

    [Fact]
    public void Copy_takes_the_selected_rows_or_everything_shown()
    {
        var log = new GitCommandLog();
        var vm = Vm(log);
        Add(log, "Fetch", ["fetch", "origin"]);
        Add(log, "Push", ["push", "origin"], exit: 1, error: "denied");

        var all = vm.TextOf(null);
        Assert.Contains("git fetch origin", all);
        Assert.Contains("git push origin", all);
        Assert.Contains("denied", all);

        var one = vm.TextOf([vm.Entries[1]]);
        Assert.DoesNotContain("git fetch", one);
        Assert.Contains("git push origin", one);
    }

    [Fact]
    public void A_password_in_a_url_never_reaches_the_panel()
    {
        var log = new GitCommandLog();
        var vm = Vm(log);
        Add(log, "Clone", ["clone", "https://ana:s3cret-pw@git.example.invalid/cave.git", "cave"], exit: 128,
            error: "fatal: Authentication failed for 'https://ana:s3cret-pw@git.example.invalid/cave.git/'");
        var text = vm.TextOf(null);
        Assert.DoesNotContain("s3cret-pw", text);
        Assert.Contains("ana:***@", text);
    }
}
