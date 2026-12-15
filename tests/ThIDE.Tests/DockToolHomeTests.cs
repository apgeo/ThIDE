// Where a panel that is not in the layout opens: Merge Conflicts at the bottom, Source Control on the
// left (both used to open on the right rail), and Source Control placed or taken out without taking
// the focus, as the git state of the opened project asks.

using System.Collections.Generic;
using Dock.Model.Core;
using ThIDE.Docking;
using ThIDE.Services;
using ThIDE.ViewModels;
using ThIDE.ViewModels.Docking;
using Xunit;

namespace ThIDE.Tests;

[Collection(nameof(DockDragStateCollection))]
public class DockToolHomeTests
{
    private static (DockFactory Factory, IDock Root) NewLayout()
    {
        var factory = new DockFactory(
            new WelcomeToolViewModel(), new WorkspaceExplorerToolViewModel(), new ObjectBrowserToolViewModel(),
            new DiagnosticsToolViewModel(), new CompilerOutputToolViewModel(), new GeneratedFilesToolViewModel(),
            new XviToolViewModel(), new OutlineToolViewModel(), new ProjectToolViewModel(), new LogToolViewModel(),
            new LivePreviewToolViewModel(), new MapViewerToolViewModel(), new Model3DViewerToolViewModel(),
            new StructuralGeologyToolViewModel(), new StructuralPlotToolViewModel(),
            new StructuralStereonetToolViewModel(),
            new AssistantToolViewModel(), new BlenderAnimationToolViewModel(),
            new SettingsToolViewModel(),
            layoutPath: System.IO.Path.Combine(System.IO.Path.GetTempPath(), "thide-home-" + System.Guid.NewGuid().ToString("N")));
        var root = factory.BuildFromProfile(new LayoutProfile
        {
            LeftSections = new[] { new DockSectionState { Tools = new[] { "Workspace", "Project" } } },
            RightSections = new[] { new DockSectionState { Tools = new[] { "Outline" } } },
            BottomSections = new[] { new DockSectionState { Tools = new[] { "Diagnostics", "Log" } } },
        });
        factory.InitLayout(root);
        factory.HostWindowLocator = new Dictionary<string, System.Func<IHostWindow?>>();   // model only
        return (factory, root);
    }

    private static IDockable? Find(IDockable node, string id)
    {
        if (node.Id == id && node is not IDock) return node;
        if (node is IDock dock && dock.VisibleDockables is { } list)
            foreach (var c in list)
                if (Find(c, id) is { } hit) return hit;
        return null;
    }

    private static IDock OwnerOf(IDock root, string id) => (IDock)(Find(root, id) ?? throw new System.Exception(id)).Owner!;

    [Fact]
    public void Merge_conflicts_opens_beside_the_output_panes_at_the_bottom()
    {
        var (factory, root) = NewLayout();
        Assert.True(factory.ShowToolById("Conflicts"));
        Assert.Same(OwnerOf(root, "Diagnostics"), OwnerOf(root, "Conflicts"));
        Assert.NotSame(OwnerOf(root, "Outline"), OwnerOf(root, "Conflicts"));
    }

    [Fact]
    public void Source_control_opens_beside_the_explorer_on_the_left()
    {
        var (factory, root) = NewLayout();
        Assert.True(factory.ShowToolById("SourceControl"));
        Assert.Same(OwnerOf(root, "Workspace"), OwnerOf(root, "SourceControl"));
    }

    [Fact]
    public void Placing_source_control_keeps_the_selected_tab_and_removing_takes_it_out()
    {
        var (factory, root) = NewLayout();
        var left = OwnerOf(root, "Workspace");
        var active = left.ActiveDockable;
        Assert.False(factory.IsToolInLayout("SourceControl"));

        Assert.True(factory.PlaceToolById("SourceControl"));
        Assert.True(factory.IsToolInLayout("SourceControl"));
        Assert.Same(left, OwnerOf(root, "SourceControl"));
        Assert.Same(active, left.ActiveDockable);
        Assert.False(factory.PlaceToolById("SourceControl"));   // already there

        Assert.True(factory.RemoveToolById("SourceControl"));
        Assert.False(factory.IsToolInLayout("SourceControl"));
        Assert.NotNull(Find(root, "Workspace"));
    }

    [Theory]
    [InlineData("SourceControl", "left")]
    [InlineData("Conflicts", "bottom")]
    [InlineData("Automation", "bottom")]
    [InlineData("Outline", "right")]
    public void Home_regions(string id, string region) => Assert.Equal(region, DockFactory.HomeRegionOf(id));
}

public class SourceControlAutoShowTests
{
    [Fact]
    public void A_git_project_gets_the_panel_once()
    {
        var policy = new SourceControlAutoShow();
        Assert.Equal(SourceControlPlacement.Place, policy.Next("/p/cave", GitRepoState.Ready, inLayout: false));
        // Closed by the user afterwards: not put back for the same project.
        Assert.Equal(SourceControlPlacement.None, policy.Next("/p/cave", GitRepoState.Ready, inLayout: false));
        // Another git project: placed again.
        Assert.Equal(SourceControlPlacement.Place, policy.Next("/p/other", GitRepoState.NotAllowed, inLayout: false));
    }

    [Fact]
    public void A_project_without_git_loses_the_panel_unless_the_user_opened_it()
    {
        var policy = new SourceControlAutoShow();
        Assert.Equal(SourceControlPlacement.Remove, policy.Next("/p/plain", GitRepoState.None, inLayout: true));
        Assert.Equal(SourceControlPlacement.None, policy.Next("/p/plain", GitRepoState.None, inLayout: true));

        policy.UserOpened();
        Assert.Equal(SourceControlPlacement.None, policy.Next("/p/plain2", GitRepoState.None, inLayout: true));
        Assert.Equal(SourceControlPlacement.None, policy.Next(null, GitRepoState.None, inLayout: true));
        Assert.Equal(SourceControlPlacement.None, policy.Next("/p/git", GitRepoState.Ready, inLayout: true));
    }
}
