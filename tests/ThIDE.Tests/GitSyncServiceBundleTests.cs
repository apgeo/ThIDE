// GitSyncService with bundle files and raw import commits, real git on throw-away repositories with no
// remote between them: export on one laptop and import on the other (the merge's messages, the "what
// changed" range), a file that builds on missing commits refused with the commits named, a conflict
// handed to the conflicts flow, the .thide automation trusted again; a received file committed alone
// as it arrived, not with the option off, not with other changes staged. Invented content only.

using System.Text.Json;
using Therion.Vcs;
using Therion.Workspace;
using ThIDE.Resources;
using ThIDE.Services;

namespace ThIDE.Tests;

public sealed partial class GitSyncServiceTests
{
    /// <summary>Two laptops with the same first commit and no remote.</summary>
    private (string A, string B) Laptops()
    {
        var a = Path.Combine(_dir, "laptop-a");
        Directory.CreateDirectory(a);
        Git(a, "init", "-q");
        Write(a, "index.th", "survey cave\nendsurvey\n");
        Git(a, "add", "-A");
        Git(a, "commit", "-q", "-m", "Start");
        var b = Path.Combine(_dir, "laptop-b");
        Git(_dir, "clone", "-q", a, b);
        Git(b, "remote", "remove", "origin");
        _trust.AllowGit(a);
        _trust.AllowGit(b);
        return (a, b);
    }

    private void CommitFile(string dir, string rel, string text, string message)
    {
        Write(dir, rel, text);
        Git(dir, "add", "-A");
        Git(dir, "commit", "-q", "-m", message);
    }

    private async Task<string> ExportAsync(string from, string name, BundleExportAnswer answer)
    {
        var file = Path.Combine(_dir, name);
        _dialogs.BundleExport = _ => answer;
        _dialogs.BundleSavePath = file;
        var (git, _) = await GitFor(from);
        await Service(git).ExportBundleAsync();
        return file;
    }

    [GitFactHere]
    public async Task Work_exported_on_one_laptop_is_imported_on_the_other_with_no_remote()
    {
        var (a, b) = Laptops();
        CommitFile(a, "south.th", "survey south\nendsurvey\n", "Add south");

        var file = await ExportAsync(a, "a.bundle", new BundleExportAnswer(BundleBasis.Revision, "HEAD~1"));
        Assert.True(File.Exists(file));
        Assert.Equal("main", _dialogs.LastBundleQuestion!.Branch);
        Assert.Null(_dialogs.LastBundleQuestion.LastExchange);
        Assert.False(_dialogs.LastBundleQuestion.HasUpstream);
        Assert.StartsWith("laptop-a-main-", _dialogs.SuggestedBundleName);
        Assert.EndsWith(".bundle", _dialogs.SuggestedBundleName);
        Assert.Contains(_dialogs.Shown, m => m.StartsWith("message:", StringComparison.Ordinal) && m.Contains(file, StringComparison.Ordinal));

        _dialogs.BundleOpenPath = file;
        var (gitB, _) = await GitFor(b);
        var notices = new Notices();
        var service = Service(gitB, notices);
        await service.ImportBundleAsync();

        Assert.True(File.Exists(Path.Combine(b, "south.th")));
        Assert.Equal(Tr.Get("Git_Done_BundleImported"), service.LastMessage);
        Assert.Equal(Tr.Get("Git_Report_FromBundle"), service.LastIncoming!.Title);
        Assert.Equal(Git(a, "rev-parse", "HEAD").Trim(), service.LastIncoming.To);

        // The next export from a starts at what b has now.
        CommitFile(a, "east.th", "survey east\nendsurvey\n", "Add east");
        await ExportAsync(a, "a2.bundle", new BundleExportAnswer(BundleBasis.LastExchange));
        Assert.NotNull(_dialogs.LastBundleQuestion!.LastExchange);
        Assert.Single(BundleHeader.ReadFile(Path.Combine(_dir, "a2.bundle"))!.Prerequisites);
    }

    [GitFactHere]
    public async Task A_file_that_builds_on_commits_the_laptop_lacks_is_refused_with_them_named()
    {
        var (a, b) = Laptops();
        CommitFile(a, "south.th", "survey south\nendsurvey\n", "Add south");
        CommitFile(a, "east.th", "survey east\nendsurvey\n", "Add east");
        var file = await ExportAsync(a, "gap.bundle", new BundleExportAnswer(BundleBasis.Revision, "HEAD~1"));
        _dialogs.Shown.Clear();

        _dialogs.BundleOpenPath = file;
        var (gitB, _) = await GitFor(b);
        await Service(gitB).ImportBundleAsync();

        var message = Assert.Single(_dialogs.Shown, m => m.StartsWith("message:", StringComparison.Ordinal));
        Assert.Contains("Add south", message);
        Assert.False(File.Exists(Path.Combine(b, "east.th")));
        Assert.Empty(Git(b, "for-each-ref", "refs/thide/").Trim());
    }

    [GitFactHere]
    public async Task A_conflict_from_a_file_goes_to_the_conflicts_flow()
    {
        var (a, b) = Laptops();
        CommitFile(a, "index.th", "survey cave\n# from a\nendsurvey\n", "A");
        CommitFile(b, "index.th", "survey cave\n# from b\nendsurvey\n", "B");
        var file = await ExportAsync(a, "clash.bundle", new BundleExportAnswer(BundleBasis.Revision, "HEAD~1"));
        _dialogs.BundleOpenPath = file;
        _dialogs.AbortOnConflict = false;
        var (gitB, _) = await GitFor(b);
        var service = Service(gitB);

        await service.ImportBundleAsync();

        Assert.Contains("conflicts:index.th", _dialogs.Shown);
        Assert.Equal(Tr.Get("Git_ConflictsLeft"), service.LastMessage);
        Assert.True(File.Exists(Path.Combine(b, ".git", "MERGE_HEAD")));
        Assert.Contains("<<<<<<<", File.ReadAllText(Path.Combine(b, "index.th")));
    }

    [GitFactHere]
    public async Task Automation_brought_in_from_a_file_asks_for_trust_again()
    {
        var (a, b) = Laptops();
        CommitFile(a, ".thide/tasks.json", "{ \"tasks\": [] }\n", "Tasks");
        var file = await ExportAsync(a, "tasks.bundle", new BundleExportAnswer(BundleBasis.Revision, "HEAD~1"));
        _dialogs.BundleOpenPath = file;
        _trust.Trust(b);
        _dialogs.Retrust = false;
        var (gitB, _) = await GitFor(b);

        await Service(gitB).ImportBundleAsync();

        Assert.Contains("retrust:.thide/tasks.json", _dialogs.Shown);
        Assert.Equal(TrustState.Untrusted, _trust.Get(b));
    }

    // ---- raw imports ------------------------------------------------------------------------

    [GitFactHere]
    public async Task A_received_file_is_committed_alone_before_the_import()
    {
        var (a, _) = Laptops();
        Write(a, "index.th", "survey cave\n# my own edit\nendsurvey\n");
        Write(a, "incoming/day1.th", "# 2026.02.14 created by TopoDroid v 6.2\nsurvey day1\nendsurvey\n");
        var (git, _) = await GitFor(a);
        var notices = new Notices();

        await Service(git, notices).CommitRawImportAsync([Path.Combine(a, "incoming", "day1.th")]);

        Assert.Equal("incoming/day1.th", Git(a, "show", "--name-only", "--format=", "HEAD").Trim());
        Assert.Equal("Raw import: day1.th (TopoDroid)", Git(a, "log", "-1", "--format=%s").Trim());
        Assert.Contains(" M index.th", Git(a, "status", "--porcelain"));
        Assert.Single(notices.Infos);
        Assert.Empty(notices.Warnings);
    }

    [GitFactHere]
    public async Task The_raw_import_message_follows_the_commit_message_language()
    {
        var (a, _) = Laptops();
        Write(a, "incoming/day1.svx", "*begin day1\n*end day1\n");
        _settings.Save(_settings.Current with { GitMessageLanguage = "ro" });
        var (git, _) = await GitFor(a);

        await Service(git).CommitRawImportAsync([Path.Combine(a, "incoming", "day1.svx")]);

        Assert.Equal("Import brut: day1.svx (Survex)", Git(a, "log", "-1", "--format=%s").Trim());
    }

    [GitFactHere]
    public async Task With_the_option_off_nothing_is_committed()
    {
        var (a, _) = Laptops();
        Assert.Null(ProjectGitRules.SetCommitRawImports(a, ProjectConfigLocation.ProjectFolder, false));
        Git(a, "add", "-A");
        Git(a, "commit", "-q", "-m", "Project settings");
        Write(a, "incoming/day1.svx", "*begin day1\n*end day1\n");
        var head = Git(a, "rev-parse", "HEAD");
        var (git, _) = await GitFor(a);

        await Service(git).CommitRawImportAsync([Path.Combine(a, "incoming", "day1.svx")]);

        Assert.Equal(head, Git(a, "rev-parse", "HEAD"));
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(a, ".thide", "project.json")));
        Assert.False(json.RootElement.GetProperty("git").GetProperty("commitRawImports").GetBoolean());
    }

    [GitFactHere]
    public async Task Other_staged_changes_skip_the_raw_commit_with_a_notice()
    {
        var (a, _) = Laptops();
        Write(a, "index.th", "survey cave\n# staged\nendsurvey\n");
        Git(a, "add", "index.th");
        Write(a, "incoming/day1.svx", "*begin day1\n*end day1\n");
        var head = Git(a, "rev-parse", "HEAD");
        var (git, _) = await GitFor(a);
        var notices = new Notices();

        await Service(git, notices).CommitRawImportAsync([Path.Combine(a, "incoming", "day1.svx")]);

        Assert.Equal(head, Git(a, "rev-parse", "HEAD"));
        var warning = Assert.Single(notices.Warnings);
        Assert.Contains("day1.svx", warning);
        Assert.Contains("index.th", warning);
        Assert.Contains("M  index.th", Git(a, "status", "--porcelain"));
    }

    [GitFactHere]
    public async Task A_file_from_outside_the_repository_is_left_alone_quietly()
    {
        var (a, _) = Laptops();
        var outside = Path.Combine(_dir, "elsewhere.gpx");
        File.WriteAllText(outside, "<gpx/>");
        var head = Git(a, "rev-parse", "HEAD");
        var (git, _) = await GitFor(a);
        var notices = new Notices();

        await Service(git, notices).CommitRawImportAsync([outside]);

        Assert.Equal(head, Git(a, "rev-parse", "HEAD"));
        Assert.Empty(notices.Warnings);
        Assert.Empty(notices.Infos);
    }
    [GitFactHere]
    public async Task A_project_can_copy_a_file_from_outside_into_its_incoming_folder_and_commit_it()
    {
        var (a, _) = Laptops();
        Assert.Null(ProjectGitRules.SetCopyOutsideImports(a, ProjectConfigLocation.ProjectFolder, true));
        Git(a, "add", ".thide/project.json");
        Git(a, "commit", "-q", "-m", "Copy outside imports");
        var outside = Path.Combine(_dir, "elsewhere.svx");
        File.WriteAllText(outside, "*begin elsewhere\n*end elsewhere\n");
        var (git, _) = await GitFor(a);
        var notices = new Notices();

        await Service(git, notices).CommitRawImportAsync([outside]);

        Assert.Equal("incoming/elsewhere.svx", Git(a, "show", "--name-only", "--format=", "HEAD").Trim());
        Assert.True(File.Exists(outside));
        var info = Assert.Single(notices.Infos);
        Assert.Contains("incoming/elsewhere.svx", info.Message);
        Assert.Empty(notices.Warnings);
    }

    [Fact]
    public void A_copy_reuses_the_same_file_and_never_overwrites_another()
    {
        var folder = Path.Combine(_dir, "in");
        var src = Path.Combine(_dir, "day.gpx");
        File.WriteAllText(src, "<gpx>1</gpx>");

        var first = GitSyncService.CopyInto(folder, src);
        Assert.Equal(Path.Combine(folder, "day.gpx"), first);
        Assert.Equal(first, GitSyncService.CopyInto(folder, src));

        File.WriteAllText(src, "<gpx>2</gpx>");
        var second = GitSyncService.CopyInto(folder, src);
        Assert.Equal(Path.Combine(folder, "day-2.gpx"), second);
        Assert.Equal("<gpx>1</gpx>", File.ReadAllText(first));
        Assert.Equal("<gpx>2</gpx>", File.ReadAllText(second));
    }
}
