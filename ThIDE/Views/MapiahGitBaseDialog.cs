// What the Mapiah git layer compares with: a local or remote branch from the list, or any branch, tag
// or commit typed in. The typed ref is checked with git before the dialog accepts it.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Therion.Vcs;
using ThIDE.Resources;

namespace ThIDE.Views;

public sealed class MapiahGitBaseDialog : Window
{
    private string? _answer;

    /// <param name="validate">Whether git knows the ref as a commit (<c>rev-parse --verify ref^{commit}</c>).</param>
    public MapiahGitBaseDialog(IReadOnlyList<BranchInfo> branches, string start, Func<string, Task<bool>> validate)
    {
        this.Setup(Tr.Get("MapiahLink_GitBaseRefTitle"), 520, "MapiahGitBase");
        var list = GitListParts.List(branches.Select(b => GitListParts.Row((b.IsCurrent ? "● " : "   ") + b.Name,
            (b.IsRemote ? Tr.Get("Git_Branch_Remote") : Tr.Get("Git_Branch_Local")) + "  ·  " + b.ShortOid + "  " + b.Subject, b.Name)),
            "MapiahGitBase.Items", 220);
        list.SelectedIndex = -1;
        var box = GitDialogParts.Box(start, "MapiahGitBase.Ref", Tr.Get("MapiahLink_GitBaseRefField"), Tr.Get("MapiahLink_GitBaseRefPlaceholder"));
        var error = GitDialogParts.Text("", "MapiahGitBase.Error");
        error.Foreground = Avalonia.Media.Brushes.Firebrick;
        var ok = GitDialogParts.Button(Tr.Get("Common_Ok"), "MapiahGitBase.Ok", isDefault: true);
        var cancel = GitDialogParts.Button(Tr.Get("Common_Cancel"), "MapiahGitBase.Cancel", isCancel: true);
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex is var i and >= 0 && i < branches.Count) { box.Text = branches[i].Name; error.Text = ""; }
        };
        ok.Click += async (_, _) =>
        {
            var text = box.Text?.Trim() ?? "";
            ok.IsEnabled = false;
            try
            {
                if (text.Length > 0 && await validate(text)) { _answer = text; Close(); }
                else error.Text = string.Format(Tr.Get("MapiahLink_GitBaseRefInvalid"), text);
            }
            finally { ok.IsEnabled = true; }
        };
        cancel.Click += (_, _) => Close();
        Content = GitDialogParts.Body(GitDialogParts.Text(Tr.Get("MapiahLink_GitBaseRefIntro")), list, box, error,
            GitDialogParts.Buttons(cancel, ok));
        this.CloseOnEscape(Close);
        Opened += (_, _) => { box.Focus(); box.SelectAll(); };
    }

    /// <summary>The ref git accepted, or null when cancelled.</summary>
    public async Task<string?> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _answer;
    }
}
