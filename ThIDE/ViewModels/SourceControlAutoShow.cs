// Source Control in the layout: shown on the left for projects in a git repository, left out of the
// others (see SourceControlAutoShow).
using Therion.Workspace.Editing;
using ThIDE.Services;

namespace ThIDE.ViewModels;

/// <summary>What to do with the Source Control panel after the workspace's git state changed.</summary>
public enum SourceControlPlacement
{
    /// <summary>Leave the layout as it is.</summary>
    None,
    /// <summary>Put the panel in the left area without taking focus.</summary>
    Place,
    /// <summary>Take the panel out of the layout.</summary>
    Remove,
}

/// <summary>
/// The Source Control panel belongs in the layout of projects that are in a git repository and not
/// in the others. Each project folder is decided once: a panel the user closed in a git project stays
/// closed until another project is opened, and a panel the user opened in a project with no
/// repository (to clone or to put it under git) stays open.
/// </summary>
public sealed class SourceControlAutoShow
{
    private string? _decidedRoot;
    private bool _userOpened;

    /// <summary>The user opened the panel (menu, shortcut): it is not taken away for this project.</summary>
    public void UserOpened() => _userOpened = true;

    /// <summary>The placement for <paramref name="root"/> in <paramref name="state"/>, given whether the
    /// panel is in the layout now.</summary>
    public SourceControlPlacement Next(string? root, GitRepoState state, bool inLayout)
    {
        if (string.IsNullOrEmpty(root)) return SourceControlPlacement.None;
        if (_decidedRoot is not null && FilePaths.Comparer.Equals(_decidedRoot, root)) return SourceControlPlacement.None;
        _decidedRoot = root;
        var userOpened = _userOpened;
        _userOpened = false;
        if (state != GitRepoState.None) return inLayout ? SourceControlPlacement.None : SourceControlPlacement.Place;
        return inLayout && !userOpened ? SourceControlPlacement.Remove : SourceControlPlacement.None;
    }
}
