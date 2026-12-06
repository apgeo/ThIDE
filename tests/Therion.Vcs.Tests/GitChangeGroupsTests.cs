namespace Therion.Vcs.Tests;

public class GitChangeGroupsTests
{
    private static readonly string Top = Path.Combine(Path.GetTempPath(), "thide-vcs-groups", "area");

    private static GitFileEntry E(string path, GitFileState state) => new(path, state, '.', '.');

    [Fact]
    public void Changes_split_into_conflicts_project_and_other()
    {
        var status = new RepoStatus(GitBranchInfo.Unknown,
        [
            E("caves/south/b.th", GitFileState.Modified),
            E("caves/south/a.th", GitFileState.Untracked),
            E("caves/southern.th", GitFileState.Modified),   // shares a prefix, not the folder
            E("caves/north/x.th", GitFileState.Conflicted),
            E("README.md", GitFileState.Modified),
            E("caves/south/out/", GitFileState.Ignored),
        ]);

        var g = GitChangeGroups.Split(status, Top, Path.Combine(Top, "caves", "south"));

        Assert.Equal(["caves/north/x.th"], g.Conflicts.Select(c => c.Entry.Path));
        Assert.Equal(["caves/south/a.th", "caves/south/b.th"], g.InProject.Select(c => c.Entry.Path));
        Assert.Equal(["README.md", "caves/southern.th"], g.Other.Select(c => c.Entry.Path));
        Assert.Equal(Path.Combine(Top, "caves", "south", "a.th"), g.InProject[0].FullPath);
    }

    [Fact]
    public void When_the_project_is_the_repository_nothing_is_other()
    {
        var status = new RepoStatus(GitBranchInfo.Unknown, [E("a.th", GitFileState.Modified), E("x/y.th", GitFileState.Added)]);
        var g = GitChangeGroups.Split(status, Top, Top);
        Assert.Equal(2, g.InProject.Count);
        Assert.Empty(g.Other);
    }
}
