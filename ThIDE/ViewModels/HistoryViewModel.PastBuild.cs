// "Build the project as it was" at the commit selected in History.

using System;
using CommunityToolkit.Mvvm.Input;
using ThIDE.Services;

namespace ThIDE.ViewModels;

public sealed partial class HistoryViewModel
{
    /// <summary>Raised to build the project as it was at a commit.</summary>
    public event EventHandler<PastVersionChoice>? PastBuildRequested;

    [RelayCommand]
    private void BuildAsItWas()
    {
        if (SelectedCommit is { } c)
            PastBuildRequested?.Invoke(this, new PastVersionChoice(c.Oid, c.ShortOid + "  " + c.Subject, c.Detail, false));
    }
}
