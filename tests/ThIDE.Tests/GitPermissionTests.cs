// "Allow git in this folder" is its own answer, kept in trust.json beside the folder-trust answers:
// allowing git does not trust the project's automation, and trusting the automation does not allow git.

using ThIDE.Services;

namespace ThIDE.Tests;

public sealed class GitPermissionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thide-gitperm-" + Guid.NewGuid().ToString("N"));
    private string Store => Path.Combine(_dir, "trust.json");
    private string Project => Path.Combine(_dir, "project");

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Allowing_git_does_not_trust_the_folder_and_trusting_does_not_allow_git()
    {
        var store = new WorkspaceTrustService(Store);

        store.AllowGit(Project);
        Assert.True(store.IsGitAllowed(Project));
        Assert.Equal(TrustState.Untrusted, store.Get(Project));

        var other = Path.Combine(_dir, "other");
        store.Trust(other);
        Assert.Equal(TrustState.Trusted, store.Get(other));
        Assert.False(store.IsGitAllowed(other));
    }

    [Fact]
    public void The_answer_is_kept_across_restarts_and_can_be_withdrawn()
    {
        var first = new WorkspaceTrustService(Store);
        first.Trust(Project);
        first.AllowGit(Project);

        var second = new WorkspaceTrustService(Store);
        Assert.True(second.IsGitAllowed(Project));
        Assert.Equal(TrustState.Trusted, second.Get(Project));

        int changed = 0;
        second.GitPermissionChanged += (_, _) => changed++;
        second.DisallowGit(Project);
        Assert.Equal(1, changed);
        Assert.False(new WorkspaceTrustService(Store).IsGitAllowed(Project));
        Assert.Equal(TrustState.Trusted, new WorkspaceTrustService(Store).Get(Project));
    }

    [Fact]
    public void A_trust_file_from_before_git_reads_as_git_not_allowed()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Store, "{ \"trusted\": [ \"" + Project.Replace("\\", "\\\\") + "\" ] }");

        var store = new WorkspaceTrustService(Store);

        Assert.Equal(TrustState.Trusted, store.Get(Project));
        Assert.False(store.IsGitAllowed(Project));
        Assert.Empty(store.GitAllowedFolders);
    }

    [Fact]
    public void Git_is_allowed_in_the_exact_folder_only()
    {
        var store = new WorkspaceTrustService(Store);
        store.AllowGit(Project);

        Assert.False(store.IsGitAllowed(Path.Combine(Project, "sub")));
        Assert.False(store.IsGitAllowed(_dir));
        Assert.False(store.IsGitAllowed(null));
    }
}
