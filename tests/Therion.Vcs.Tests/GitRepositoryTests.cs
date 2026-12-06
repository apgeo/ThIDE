namespace Therion.Vcs.Tests;

public class GitRepositoryTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "thide-vcs-repo", "area");

    [Fact]
    public void Rev_parse_output_resolves_relative_paths_from_the_folder()
    {
        var folder = Path.Combine(Root, "caves");
        var output = string.Join('\n',
            "../",
            "../.git",
            "../.git", "../.git/MERGE_HEAD", "../.git/rebase-merge", "../.git/rebase-apply",
            "../.git/CHERRY_PICK_HEAD", "../.git/REVERT_HEAD") + "\n";

        var repo = GitRepository.Parse(output, folder)!;

        Assert.Equal(Path.GetFullPath(folder), repo.Folder);
        Assert.Equal(Path.GetFullPath(Root), repo.TopLevel);
        Assert.Equal(Path.Combine(Root, ".git"), repo.GitDir);
        Assert.Equal(Path.Combine(Root, ".git"), repo.CommonDir);
        Assert.Equal(Path.Combine(Root, ".git", "MERGE_HEAD"), repo.MergeHead);
        Assert.Equal(Path.Combine(Root, ".git", "REVERT_HEAD"), repo.RevertHead);
    }

    [Fact]
    public void At_the_top_level_the_first_line_is_empty()
    {
        var output = "\n.git\n.git\n.git/MERGE_HEAD\n.git/rebase-merge\n.git/rebase-apply\n.git/CHERRY_PICK_HEAD\n.git/REVERT_HEAD\n";

        var repo = GitRepository.Parse(output, Root)!;

        Assert.Equal(Path.GetFullPath(Root), repo.TopLevel);
        Assert.Equal(Path.Combine(Root, ".git"), repo.GitDir);
    }

    [Fact]
    public void Short_output_is_no_repository()
    {
        Assert.Null(GitRepository.Parse("\n.git\n", Root));
        Assert.Null(GitRepository.Parse("", Root));
    }

    [Fact]
    public void Operation_in_progress_comes_from_marker_files()
    {
        var repo = new GitRepository(Root, Root, "g", "g", "MH", "RM", "RA", "CP", "RV");
        GitOperation With(params string[] present) =>
            repo.DetectOperation(present.Contains, present.Contains);

        Assert.Equal(GitOperation.None, With());
        Assert.Equal(GitOperation.Merge, With("MH"));
        Assert.Equal(GitOperation.Rebase, With("RM"));
        Assert.Equal(GitOperation.Rebase, With("RA", "MH"));
        Assert.Equal(GitOperation.CherryPick, With("CP"));
        Assert.Equal(GitOperation.Revert, With("RV"));
    }

    [Fact]
    public void A_dot_git_folder_or_file_above_is_found_without_running_git()
    {
        var root = Path.Combine(Path.GetTempPath(), "thide-vcs-marker-" + Guid.NewGuid().ToString("N"));
        try
        {
            var deep = Path.Combine(root, "repo", "caves", "south");
            Directory.CreateDirectory(deep);
            Assert.NotEqual(Path.Combine(root, "repo"), GitRepository.FindMarker(deep));

            Directory.CreateDirectory(Path.Combine(root, "repo", ".git"));
            Assert.Equal(Path.Combine(root, "repo"), GitRepository.FindMarker(deep));

            // A linked worktree or submodule has a .git file.
            File.WriteAllText(Path.Combine(root, "repo", "caves", ".git"), "gitdir: elsewhere");
            Assert.Equal(Path.Combine(root, "repo", "caves"), GitRepository.FindMarker(deep));
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
