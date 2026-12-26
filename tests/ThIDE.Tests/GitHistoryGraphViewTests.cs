// The history graph in the History view, with the real GitService over throw-away repositories: rows in
// words, branch choice, filters, labels and marks that follow the repository, and stale readings that
// never reach the list. Invented content only. Skipped without git.

using Avalonia.Media;
using Therion.Vcs;
using ThIDE.Resources;
using ThIDE.ViewModels;
using ThIDE.Views;

namespace ThIDE.Tests;

public sealed partial class GitSyncServiceTests
{
    /// <summary>main and a merged branch "trip" by another caver, and a branch "idea" that is not merged.</summary>
    private async Task<(string Root, Services.GitService Git, HistoryViewModel Vm)> BranchedAsync()
    {
        var (root, git) = await RepoAsync();
        Git(root, "checkout", "-q", "-b", "main");
        Write(root, "index.th", "survey cave\nendsurvey\n");
        Commit(root, "Start");
        Git(root, "checkout", "-q", "-b", "trip");
        Write(root, "south.th", "survey south\nendsurvey\n");
        Git(root, "add", "-A");
        Git(root, "commit", "-q", "-m", "South passage", "--author", "Ștefan Ică <stefan@example.invalid>");
        Git(root, "checkout", "-q", "main");
        Write(root, "north.th", "survey north\nendsurvey\n");
        Commit(root, "North passage");
        Git(root, "merge", "-q", "--no-ff", "-m", "Merge branch 'trip' into main", "trip");
        Git(root, "checkout", "-q", "-b", "idea");
        Write(root, "idea.th", "survey idea\nendsurvey\n");
        Commit(root, "Idea");
        Git(root, "checkout", "-q", "main");
        await git.RefreshAsync();
        return (root, git, new HistoryViewModel(git, new SourceControlViewModelTests.FakeSync(), _ => { }) { FilterDelay = TimeSpan.Zero });
    }

    private static string[] Subjects(HistoryViewModel vm) => vm.Commits.Select(c => c.Subject).ToArray();

    [GitFactHere]
    public async Task Graph_rows_say_what_they_show()
    {
        var (_, git, vm) = await BranchedAsync();
        using var _g = git;
        await vm.ShowRepositoryAsync();

        Assert.Equal(4, vm.Commits.Count);
        Assert.False(vm.HasFilterStatus);
        var merge = vm.Commits[0];
        Assert.True(merge.IsHead);
        Assert.Equal([new HistoryLabel(HistoryLabelKind.CurrentBranch, "main")], merge.Labels);
        Assert.StartsWith("Merge branch 'trip' into main. ", merge.AccessibleName);
        Assert.Contains(string.Format(Tr.Get("Git_Graph_CurrentBranchFmt"), "main"), merge.AccessibleName);
        Assert.Contains(string.Format(Tr.Get("Git_Graph_MergeFmt"), "trip", "main"), merge.AccessibleName);
        Assert.Contains(string.Format(Tr.Get("Git_Graph_SplitsFmt"), 2), vm.Commits[3].GraphText);
        Assert.Contains(vm.Commits.Single(c => c.Subject == "South passage").Labels, l => l == new HistoryLabel(HistoryLabelKind.LocalBranch, "trip"));
    }

    [GitFactHere]
    public async Task All_branches_show_the_others_and_revert_stays_on_the_current_one()
    {
        var (_, git, vm) = await BranchedAsync();
        using var _g = git;
        await vm.ShowRepositoryAsync();
        vm.SelectedCommit = vm.Commits.Single(c => c.Subject == "North passage");

        vm.BranchChoice = 1;
        await vm.FilterApplied;

        Assert.Equal(5, vm.Commits.Count);
        Assert.Equal("North passage", vm.SelectedCommit?.Subject);   // the selection stays
        Assert.True(vm.CanRevert);
        var idea = vm.Commits.Single(c => c.Subject == "Idea");
        Assert.True(idea.IsElsewhere);
        Assert.Equal(1, idea.Row.Lane);   // the current branch keeps the left lane
        vm.SelectedCommit = idea;
        Assert.False(vm.CanRevert);
        Assert.True(vm.CanChange);
    }

    [GitFactHere]
    public async Task The_branch_choice_is_remembered_for_the_project_and_the_order_everywhere()
    {
        var (root, git, _) = await BranchedAsync();
        using var _g = git;
        HistoryViewModel Open() => new(git, new SourceControlViewModelTests.FakeSync(), _ => { }, _settings);
        var vm = Open();
        await vm.ShowRepositoryAsync();
        Assert.Equal((0, 0), (vm.BranchChoice, vm.OrderChoice));
        vm.BranchChoice = 1;
        await vm.FilterApplied;
        vm.OrderChoice = 1;
        await vm.FilterApplied;

        var again = Open();
        await again.ShowRepositoryAsync();
        Assert.Equal((1, 1), (again.BranchChoice, again.OrderChoice));
        Assert.Equal(5, again.Commits.Count);
        Assert.Equal(root, Assert.Single(_settings.Current.GitHistoryAllBranches));

        // Another project keeps its own.
        _settings.Save(_settings.Current with { GitHistoryAllBranches = [Path.Combine(_dir, "another")] });
        again = Open();
        await again.ShowRepositoryAsync();
        Assert.Equal((0, 1), (again.BranchChoice, again.OrderChoice));
    }

    [GitFactHere]
    public async Task Filters_combine_while_typing_and_closing_them_shows_everything()
    {
        var (_, git, vm) = await BranchedAsync();
        using var _g = git;
        await vm.ShowRepositoryAsync();
        vm.IsFilterOpen = true;

        vm.FilterText = "passage";
        await vm.FilterApplied;
        Assert.Equal(["North passage", "South passage"], Subjects(vm).Order());
        Assert.Equal(string.Format(Tr.Get("Git_History_FilterStatusFmt"), "2", "4"), vm.FilterStatus);

        vm.FilterAuthor = "stefan";
        await vm.FilterApplied;
        Assert.Equal(["South passage"], Subjects(vm));
        Assert.Contains(Tr.Get("Git_Graph_Hidden"), vm.Commits[0].AccessibleName);

        vm.FilterPath = "north.th";
        await vm.FilterApplied;
        Assert.Empty(vm.Commits);
        Assert.Equal(Tr.Get("Git_History_NoMatch"), vm.Message);
        Assert.True(vm.IsFiltered);

        vm.FilterPath = "../elsewhere.th";
        await vm.FilterApplied;
        Assert.Equal(string.Format(Tr.Get("Git_History_OutsideFmt"), "../elsewhere.th"), vm.Message);

        vm.IsFilterOpen = false;
        await vm.FilterApplied;
        Assert.Equal(4, vm.Commits.Count);
        Assert.Equal(("", "", ""), (vm.FilterPath, vm.FilterAuthor, vm.FilterText));
        Assert.False(vm.HasMessage);
    }

    [GitFactHere]
    public async Task A_newer_filter_wins_over_an_older_reading()
    {
        var (_, git, vm) = await BranchedAsync();
        using var _g = git;
        var readings = new List<Task> { vm.ShowRepositoryAsync() };
        foreach (var text in new[] { "n", "north", "south" })
        {
            vm.FilterText = text;
            readings.Add(vm.ApplyFiltersCommand.ExecuteAsync(null));
        }
        await Task.WhenAll(readings);
        Assert.Equal(["South passage"], Subjects(vm));
        Assert.False(vm.IsLoading);
    }

    [GitFactHere]
    public async Task Labels_and_marks_follow_a_tag_a_push_and_a_new_commit()
    {
        var (root, git, vm) = await BranchedAsync();
        using var _g = git;
        await vm.ShowRepositoryAsync();
        var before = vm.Commits.ToList();

        Git(root, "tag", "season");
        var server = Path.Combine(_dir, "server.git");
        Git(root, "init", "-q", "--bare", server);
        Git(root, "remote", "add", "origin", server);
        Git(root, "push", "-q", "-u", "origin", "trip:main");
        Git(root, "branch", "-q", "--set-upstream-to=origin/main");
        await git.RefreshAsync();
        await vm.RefsChecked;

        Assert.Equal(before, vm.Commits);   // the same rows: only what stands at them changed
        Assert.Equal(["main", "season"], vm.Commits[0].Labels.Select(l => l.Name));
        Assert.Equal("↑", vm.Commits[0].Mark);
        Assert.Contains(Tr.Get("Git_Graph_NotPushed"), vm.Commits[0].AccessibleName);
        Assert.False(vm.Commits.Single(c => c.Subject == "South passage").HasMark);

        vm.SelectedCommit = vm.Commits.Single(c => c.Subject == "Start");
        Write(root, "later.th", "survey later\nendsurvey\n");
        Commit(root, "Later");
        await git.RefreshAsync();
        await vm.RefsChecked;
        Assert.Equal("Later", vm.Commits[0].Subject);
        Assert.Equal(5, vm.Commits.Count);
        Assert.Equal("Start", vm.SelectedCommit?.Subject);
    }

    [Fact]
    public void Lane_colours_are_readable_and_neighbours_differ_in_shape()
    {
        Assert.All(HistoryGraphCell.Light, c => Assert.True(Contrast(c, Colors.White) >= 4.5, c.ToString()));
        Assert.All(HistoryGraphCell.Dark, c => Assert.True(Contrast(c, Color.Parse("#1E1E1E")) >= 4.5, c.ToString()));
        for (int lane = 0; lane < HistoryGraphCell.MaxLanes; lane++)
            Assert.NotEqual(HistoryGraphCell.ShapeOf(lane), HistoryGraphCell.ShapeOf(lane + 1));

        static double Contrast(Color a, Color b)
        {
            double la = Luminance(a), lb = Luminance(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }
        static double Luminance(Color c) => 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
        static double Part(byte v) => v / 255.0 is var x && x <= 0.03928 ? x / 12.92 : Math.Pow((v / 255.0 + 0.055) / 1.055, 2.4);
    }
}
