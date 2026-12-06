namespace Therion.Vcs.Tests;

public class GitStatusIndexTests
{
    private static readonly string Top = Path.Combine(Path.GetTempPath(), "thide-vcs-index", "karst");

    private static string Full(string rel) => Path.Combine(new[] { Top }.Concat(rel.Split('/')).ToArray());

    private static GitStatusIndex Index(params GitFileEntry[] entries) =>
        new(Top, new RepoStatus(GitBranchInfo.Unknown, entries));

    private static GitFileEntry E(string path, GitFileState state) => new(path, state, '.', '.');

    [Fact]
    public void Files_get_their_own_state_and_others_are_unchanged()
    {
        var index = Index(E("cave/a.th", GitFileState.Modified), E("cave/b.th", GitFileState.Untracked));

        Assert.Equal(GitFileState.Modified, index.StateOf(Full("cave/a.th")));
        Assert.Equal(GitFileState.Untracked, index.StateOf(Full("cave/b.th")));
        Assert.Equal(GitFileState.Unchanged, index.StateOf(Full("cave/c.th")));
    }

    [Fact]
    public void Paths_outside_the_repository_are_unchanged()
    {
        var index = Index(E("a.th", GitFileState.Modified));
        Assert.Equal(GitFileState.Unchanged, index.StateOf(Path.Combine(Path.GetTempPath(), "elsewhere", "a.th")));
        Assert.Equal(GitFileState.Unchanged, index.FolderStateOf(Path.GetTempPath()));
    }

    [Fact]
    public void Everything_inside_an_ignored_folder_is_ignored()
    {
        var index = Index(E("outputs/", GitFileState.Ignored));

        Assert.Equal(GitFileState.Ignored, index.FolderStateOf(Full("outputs")));
        Assert.Equal(GitFileState.Ignored, index.StateOf(Full("outputs/plan.pdf")));
        Assert.Equal(GitFileState.Ignored, index.FolderStateOf(Full("outputs/old")));
        // An ignored folder does not colour the folders above it.
        Assert.Equal(GitFileState.Unchanged, index.FolderStateOf(Top));
    }

    [Fact]
    public void A_folder_takes_its_most_urgent_child()
    {
        var index = Index(
            E("a/new.th", GitFileState.Untracked),
            E("a/b/changed.th", GitFileState.Modified),
            E("a/b/c/conflict.th", GitFileState.Conflicted),
            E("d/added.th", GitFileState.Added),
            E("d/gone.th", GitFileState.Deleted),
            E("e/new.th", GitFileState.Untracked),
            E("e/renamed.th", GitFileState.Renamed));

        Assert.Equal(GitFileState.Conflicted, index.FolderStateOf(Full("a")));
        Assert.Equal(GitFileState.Conflicted, index.FolderStateOf(Full("a/b")));
        Assert.Equal(GitFileState.Conflicted, index.FolderStateOf(Top));
        Assert.Equal(GitFileState.Modified, index.FolderStateOf(Full("d")));   // a deletion shows as a change
        Assert.Equal(GitFileState.Renamed, index.FolderStateOf(Full("e")));
        Assert.Equal(GitFileState.Unchanged, index.FolderStateOf(Full("f")));
    }

    [Fact]
    public void Relative_paths_use_forward_slashes()
    {
        Assert.Equal("a/b.th", GitStatusIndex.RelativePath(Top, Full("a/b.th")));
        Assert.Equal("", GitStatusIndex.RelativePath(Top, Top));
        Assert.Null(GitStatusIndex.RelativePath(Top, Path.GetDirectoryName(Top)!));
    }
}
