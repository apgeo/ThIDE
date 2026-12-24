// "Build the project as it was": started from History or a tag, shown in its own tool.

using ThIDE.Services;

namespace ThIDE.ViewModels;

public partial class MainWindowViewModel
{
    public PastBuildViewModel PastBuild { get; }

    private void WirePastBuild(IWorkspaceSession? session)
    {
        PastBuild.ShowRequested += (_, _) => OnUiThread(() => _factory.ShowToolById("PastBuild"));
        PastBuild.OpenRequested += (_, path) => OnUiThread(() => Build.OpenArtifact(path));
        History.PastBuildRequested += (_, v) => OnUiThread(() => _ = PastBuild.StartAsync(v.Revision, v.Label));
        if (session is not null) session.RootChanged += (_, _) => OnUiThread(PastBuild.OnProjectChanged);
    }
}
