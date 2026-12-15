// The coordinates guard before a push to a public remote: the fixed points in real coordinates the
// push would publish and the entrances they locate; entrances without a position only in the details.
// Push anyway, Cancel, or turn on the project's rule. When the rule is already on, only Close.

using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Therion.Workspace.History;
using ThIDE.Resources;
using ThIDE.Services;

namespace ThIDE.Views;

public sealed class PushGuardDialog : Window
{
    private PushGuardAnswer _answer = new(false, false);

    public PushGuardDialog(PushGuardInfo info)
    {
        this.Setup(Tr.Get("Git_Guard_Title"), 620, "Git.Guard");
        var body = GitDialogParts.Body(GitDialogParts.Text(string.Format(Tr.Culture, Tr.Get("Git_Guard_MessageFmt"), info.Url)));

        var located = new SelectableTextBlock
        {
            Text = string.Join("\n", info.Scan.Located.Select(Line)), FontFamily = GitDialogParts.Mono, FontSize = 12, TextWrapping = TextWrapping.Wrap,
        };
        AutomationProperties.SetAutomationId(located, "Git.Guard.Items");
        body.Children.Add(new ScrollViewer { Content = located, MaxHeight = 220 });

        if (info.Scan.Unlocated.Length > 0)
        {
            var rest = new SelectableTextBlock
            {
                Text = string.Join("\n", info.Scan.Unlocated.Select(Line)), FontFamily = GitDialogParts.Mono, FontSize = 12, TextWrapping = TextWrapping.Wrap,
            };
            AutomationProperties.SetAutomationId(rest, "Git.Guard.Details");
            var details = new Expander
            {
                Header = string.Format(Tr.Culture, Tr.Get("Git_Guard_DetailsFmt"), info.Scan.Unlocated.Length),
                Content = new ScrollViewer { Content = rest, MaxHeight = 160 },
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            AutomationProperties.SetAutomationId(details, "Git.Guard.DetailsExpander");
            body.Children.Add(details);
        }

        if (info.RuleForbids)
        {
            body.Children.Add(GitDialogParts.Text(Tr.Get("Git_Guard_RuleForbids"), "Git.Guard.Rule"));
            var close = GitDialogParts.Button(Tr.Get("Common_Close"), "Git.Guard.Close", isDefault: true, isCancel: true);
            close.Click += (_, _) => Close();
            body.Children.Add(GitDialogParts.Buttons(close));
        }
        else
        {
            body.Children.Add(GitDialogParts.Text(Tr.Get("Git_Guard_Advice"), dim: true));
            var never = new CheckBox { Content = new TextBlock { Text = Tr.Get("Git_Guard_NeverAgain"), TextWrapping = TextWrapping.Wrap } };
            AutomationProperties.SetAutomationId(never, "Git.Guard.NeverAgain");
            var push = GitDialogParts.Button(Tr.Get("Git_Guard_PushAnyway"), "Git.Guard.Push");
            var cancel = GitDialogParts.Button(Tr.Get("Common_Cancel"), "Git.Guard.Cancel", isDefault: true, isCancel: true);
            never.IsCheckedChanged += (_, _) => push.IsEnabled = never.IsChecked != true;
            push.Click += (_, _) => { _answer = new PushGuardAnswer(true, false); Close(); };
            cancel.Click += (_, _) => { _answer = new PushGuardAnswer(false, never.IsChecked == true); Close(); };
            body.Children.Add(never);
            body.Children.Add(GitDialogParts.Buttons(push, cancel));
        }
        Content = body;
        this.CloseOnEscape(Close);
    }

    /// <summary>One item: what it is, where it is written.</summary>
    internal static string Line(SensitiveItem item)
    {
        var where = item.File + ":" + item.Line.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return item.Kind == SensitiveKind.FixedPoint
            ? string.Format(Tr.Culture, Tr.Get("Git_Guard_FixFmt"), item.Station, item.Cs, string.Join(" ", item.Values), where)
            : string.Format(Tr.Culture, Tr.Get(item.Georeferenced ? "Git_Guard_EntranceLocatedFmt" : "Git_Guard_EntranceFmt"), item.Station, where);
    }

    public async Task<PushGuardAnswer> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _answer;
    }
}
