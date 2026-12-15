// Dialogs for work carried in files and for the map compile on the server: what an exported bundle
// starts from (the last exchange, the upstream, a commit or tag, the whole history), and the preview of
// the workflow file before it is written (what is written and removed, and the text).

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Therion.Vcs;
using Therion.Workspace.ServerMaps;
using ThIDE.Resources;
using ThIDE.Services;

namespace ThIDE.Views;

/// <summary>Export new work to a file: what the file starts from.</summary>
public sealed class GitBundleExportDialog : Window
{
    private BundleExportAnswer? _answer;

    public GitBundleExportDialog(BundleExportQuestion q)
    {
        this.Setup(Tr.Get("Git_Bundle_ExportTitle"), 560, "Git.BundleExport");
        RadioButton Choice(string text, string id, bool enabled)
        {
            var r = new RadioButton { Content = text, GroupName = "basis", IsEnabled = enabled };
            AutomationProperties.SetAutomationId(r, id);
            return r;
        }
        var last = Choice(q.LastExchange is { } ex ? string.Format(Tr.Get("Git_Bundle_SinceLastFmt"), ex) : Tr.Get("Git_Bundle_SinceLastNone"),
            "Git.BundleExport.SinceLast", q.LastExchange is not null);
        var upstream = Choice(Tr.Get("Git_Bundle_SinceUpstream"), "Git.BundleExport.SinceUpstream", q.HasUpstream);
        var revision = Choice(Tr.Get("Git_Bundle_SinceRevision"), "Git.BundleExport.SinceRevision", true);
        var everything = Choice(Tr.Get("Git_Bundle_Everything"), "Git.BundleExport.Everything", true);
        var picked = new AutoCompleteBox
        {
            ItemsSource = q.Tags, MinimumPrefixLength = 0, FilterMode = AutoCompleteFilterMode.ContainsOrdinal,
            Watermark = Tr.Get("Git_Bundle_RevisionWm"), IsEnabled = false,
        };
        AutomationProperties.SetAutomationId(picked, "Git.BundleExport.Revision");
        AutomationProperties.SetName(picked, Tr.Get("Git_Bundle_SinceRevision"));
        (q.LastExchange is not null ? last : q.HasUpstream ? upstream : everything).IsChecked = true;

        var ok = GitDialogParts.Button(Tr.Get("Git_Bundle_ExportOk"), "Git.BundleExport.Ok", isDefault: true);
        var cancel = GitDialogParts.Button(Tr.Get("Common_Cancel"), "Git.BundleExport.Cancel", isCancel: true);
        void Update()
        {
            picked.IsEnabled = revision.IsChecked == true;
            ok.IsEnabled = revision.IsChecked != true || !string.IsNullOrWhiteSpace(picked.Text);
        }
        foreach (var r in new[] { last, upstream, revision, everything }) r.IsCheckedChanged += (_, _) => Update();
        picked.TextChanged += (_, _) => Update();
        Update();
        ok.Click += (_, _) =>
        {
            _answer = last.IsChecked == true ? new BundleExportAnswer(BundleBasis.LastExchange)
                : upstream.IsChecked == true ? new BundleExportAnswer(BundleBasis.Upstream)
                : revision.IsChecked == true ? new BundleExportAnswer(BundleBasis.Revision, (picked.Text ?? "").Trim())
                : new BundleExportAnswer(BundleBasis.Everything);
            Close();
        };
        cancel.Click += (_, _) => Close();
        Content = GitDialogParts.Body(
            GitDialogParts.Text(string.Format(Tr.Get("Git_Bundle_ExportIntroFmt"), q.Branch)),
            last, upstream, revision, picked, everything,
            GitDialogParts.Text(Tr.Get("Git_Bundle_ExportHelp"), dim: true),
            GitDialogParts.Buttons(ok, cancel));
        this.CloseOnEscape(Close);
    }

    public async Task<BundleExportAnswer?> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _answer;
    }
}

/// <summary>The map compile on the server: what writing the workflow file does, and its text. Write or Cancel.</summary>
public sealed class ServerMapsPreviewDialog : Window
{
    private bool _write;

    public ServerMapsPreviewDialog(ServerMapPlan plan)
    {
        this.Setup(Tr.Get("Pref_Git_ServerMaps_PreviewTitle"), 720, "Git.ServerMaps");
        var lines = new List<string>
        {
            string.Format(Tr.Get(plan.IsNew ? "Pref_Git_ServerMaps_WillWriteFmt" : "Pref_Git_ServerMaps_WillReplaceFmt"), plan.Write.Path),
        };
        lines.AddRange(plan.Remove.Select(p => string.Format(Tr.Get("Pref_Git_ServerMaps_WillRemoveFmt"), p)));
        var body = GitDialogParts.Body(GitDialogParts.Text(string.Join("\n", lines), "Git.ServerMaps.Plan"));
        if (plan.BlockedBy is { } blocked)
        {
            body.Children.Add(new TextBlock
            {
                Text = string.Format(Tr.Get("Pref_Git_ServerMaps_BlockedFmt"), blocked), TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkOrange,
                [AutomationProperties.AutomationIdProperty] = "Git.ServerMaps.Blocked",
            });
        }
        body.Children.Add(GitDialogParts.Code(plan.Write.Content, "Git.ServerMaps.Text", plan.Write.Path, 360, readOnly: true));
        body.Children.Add(GitDialogParts.Text(Tr.Get("Pref_Git_ServerMaps_CommitHint"), dim: true));
        var write = GitDialogParts.Button(Tr.Get("Pref_Git_ServerMaps_Write"), "Git.ServerMaps.Write", isDefault: true);
        write.IsEnabled = plan.CanWrite;
        var cancel = GitDialogParts.Button(Tr.Get("Common_Cancel"), "Git.ServerMaps.Cancel", isCancel: true);
        write.Click += (_, _) => { _write = true; Close(); };
        cancel.Click += (_, _) => Close();
        body.Children.Add(GitDialogParts.Buttons(write, cancel));
        Content = body;
        this.CloseOnEscape(Close);
    }

    /// <summary>True when the user chose Write.</summary>
    public async Task<bool> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _write;
    }
}
