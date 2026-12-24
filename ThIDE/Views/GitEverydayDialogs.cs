// The dialogs of the everyday git commands (code-built, like the other git dialogs): what to do with
// changes in the way of a merge, the message for work put aside, the list of work put aside, the list
// of tags and a new tag, the branches, a new branch, and what to do with work in the way of a switch.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Therion.Vcs;
using ThIDE.Resources;
using ThIDE.Services;

namespace ThIDE.Views;

internal static class GitListParts
{
    public static string When(DateTimeOffset when) =>
        when == DateTimeOffset.MinValue ? "" : when.LocalDateTime.ToString("g", CultureInfo.CurrentCulture);

    /// <summary>A two-line list row: a main line and a dimmed detail line.</summary>
    public static Control Row(string main, string detail, string automationName, bool mono = false)
    {
        var p = new StackPanel { Spacing = 1, Margin = new Thickness(2, 2) };
        var top = new TextBlock { Text = main, TextTrimming = TextTrimming.CharacterEllipsis };
        if (mono) top.FontFamily = GitDialogParts.Mono;
        p.Children.Add(top);
        p.Children.Add(new TextBlock { Text = detail, Foreground = Brushes.Gray, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis });
        AutomationProperties.SetName(p, automationName);
        return p;
    }

    public static ListBox List(IEnumerable<Control> rows, string automationId, double height)
    {
        var list = new ListBox { Height = height, SelectionMode = SelectionMode.Single };
        foreach (var r in rows)
        {
            // The item takes the row's name; otherwise a screen reader reads the row's type.
            var item = new ListBoxItem { Content = r };
            AutomationProperties.SetName(item, AutomationProperties.GetName(r) ?? (r as TextBlock)?.Text);
            list.Items.Add(item);
        }
        AutomationProperties.SetAutomationId(list, automationId);
        if (list.ItemCount > 0) list.SelectedIndex = 0;
        return list;
    }
}

/// <summary>A merge would overwrite uncommitted files: commit them, put them aside, or stop.</summary>
public sealed class GitOverwriteDialog : Window
{
    private OverwriteChoice _choice = OverwriteChoice.Cancel;

    public GitOverwriteDialog(IReadOnlyList<string> files)
    {
        this.Setup(Tr.Get("Git_Overwrite_Title"), 560, "Git.Overwrite");
        var list = new SelectableTextBlock { Text = string.Join("\n", files), FontFamily = GitDialogParts.Mono, FontSize = 12 };
        AutomationProperties.SetAutomationId(list, "Git.Overwrite.Files");
        var commit = GitDialogParts.Button(Tr.Get("Git_Overwrite_Confirm"), "Git.Overwrite.Ok", isDefault: true);
        var aside = GitDialogParts.Button(Tr.Get("Git_Overwrite_PutAside"), "Git.Overwrite.PutAside");
        ToolTip.SetTip(aside, Tr.Get("Git_Overwrite_PutAsideTip"));
        var cancel = GitDialogParts.Button(Tr.Get("Common_Cancel"), "Git.Overwrite.Cancel", isCancel: true);
        commit.Click += (_, _) => { _choice = OverwriteChoice.Commit; Close(); };
        aside.Click += (_, _) => { _choice = OverwriteChoice.PutAside; Close(); };
        cancel.Click += (_, _) => Close();
        Content = GitDialogParts.Body(
            GitDialogParts.Text(Tr.Get("Git_Overwrite_Message"), "Git.Overwrite.Message"),
            new ScrollViewer { Content = list, MaxHeight = 220 },
            GitDialogParts.Text(Tr.Get("Git_Overwrite_Choices"), dim: true),
            GitDialogParts.Buttons(commit, aside, cancel));
        this.CloseOnEscape(Close);
    }

    public async Task<OverwriteChoice> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _choice;
    }
}

/// <summary>Put work aside: the message to find it again by.</summary>
public sealed class GitStashMessageDialog : Window
{
    private string? _answer;

    public GitStashMessageDialog(string suggested)
    {
        this.Setup(Tr.Get("Git_Stash_Title"), 520, "Git.Stash");
        var message = GitDialogParts.Box(suggested, "Git.Stash.Message", Tr.Get("Git_Stash_MessageLabel"));
        var ok = GitDialogParts.Button(Tr.Get("Git_Stash_PutAside"), "Git.Stash.Ok", isDefault: true);
        var cancel = GitDialogParts.Button(Tr.Get("Common_Cancel"), "Git.Stash.Cancel", isCancel: true);
        ok.Click += (_, _) => { _answer = (message.Text ?? "").Trim(); Close(); };
        cancel.Click += (_, _) => Close();
        Content = GitDialogParts.Body(
            GitDialogParts.Text(Tr.Get("Git_Stash_Intro")),
            GitDialogParts.Text(Tr.Get("Git_Stash_MessageLabel")), message,
            GitDialogParts.Buttons(ok, cancel));
        this.CloseOnEscape(Close);
        Opened += (_, _) => { message.Focus(); message.SelectAll(); };
    }

    public async Task<string?> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _answer;
    }
}

/// <summary>The work put aside: bring it back (keeping or removing the entry), or remove it.</summary>
public sealed class GitStashListDialog : Window
{
    private StashChoice? _choice;

    public GitStashListDialog(IReadOnlyList<StashEntry> entries)
    {
        this.Setup(Tr.Get("Git_Stash_ListTitle"), 600, "Git.StashList");
        var list = GitListParts.List(entries.Select(e => GitListParts.Row(e.Message, GitListParts.When(e.When) + "  ·  " + e.Ref, e.Message)),
            "Git.StashList.Items", 240);
        StashEntry? Selected() => list.SelectedIndex is var i and >= 0 && i < entries.Count ? entries[i] : null;
        Button Act(string key, string id, StashAction action, bool isDefault = false)
        {
            var b = GitDialogParts.Button(Tr.Get(key), id, isDefault);
            ToolTip.SetTip(b, Tr.Get(key + "Tip"));
            b.Click += (_, _) => { if (Selected() is { } e) { _choice = new StashChoice(e, action); Close(); } };
            return b;
        }
        var restore = Act("Git_Stash_Restore", "Git.StashList.Restore", StashAction.Restore, isDefault: true);
        var apply = Act("Git_Stash_Apply", "Git.StashList.Apply", StashAction.Apply);
        var drop = Act("Git_Stash_Drop", "Git.StashList.Drop", StashAction.Drop);
        var close = GitDialogParts.Button(Tr.Get("Common_Close"), "Git.StashList.Close", isCancel: true);
        close.Click += (_, _) => Close();
        void Enable() => restore.IsEnabled = apply.IsEnabled = drop.IsEnabled = Selected() is not null;
        list.SelectionChanged += (_, _) => Enable();
        Enable();
        Content = GitDialogParts.Body(
            GitDialogParts.Text(Tr.Get("Git_Stash_ListIntro")),
            list,
            GitDialogParts.Buttons(restore, apply, drop, close));
        this.CloseOnEscape(Close);
    }

    public async Task<StashChoice?> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _choice;
    }
}

/// <summary>The tags: a new one, push, delete here, open the project as it was at one (read-only).</summary>
public sealed class GitTagListDialog : Window
{
    private TagChoice? _choice;

    public GitTagListDialog(IReadOnlyList<TagInfo> tags)
    {
        this.Setup(Tr.Get("Git_Tag_ListTitle"), 780, "Git.Tags");
        var list = GitListParts.List(tags.Select(t => GitListParts.Row(t.Name + "  —  " + t.Subject,
                t.ShortOid + "  ·  " + GitListParts.When(t.When), t.Name)),
            "Git.Tags.Items", 260);
        TagInfo? Selected() => list.SelectedIndex is var i and >= 0 && i < tags.Count ? tags[i] : null;
        Button Act(string key, string id, TagAction action, bool needsTag)
        {
            var b = GitDialogParts.Button(Tr.Get(key), id);
            ToolTip.SetTip(b, Tr.Get(key + "Tip"));
            b.Click += (_, _) =>
            {
                var t = Selected();
                if (needsTag && t is null) return;
                _choice = new TagChoice(action, t);
                Close();
            };
            return b;
        }
        var create = Act("Git_Tag_New", "Git.Tags.New", TagAction.Create, needsTag: false);
        var open = Act("Git_Tag_Open", "Git.Tags.Open", TagAction.OpenReadOnly, needsTag: true);
        var build = Act("Git_Tag_BuildAsItWas", "Git.Tags.BuildAsItWas", TagAction.BuildAsItWas, needsTag: true);
        var push = Act("Git_Tag_Push", "Git.Tags.Push", TagAction.Push, needsTag: true);
        var pushAll = Act("Git_Tag_PushAll", "Git.Tags.PushAll", TagAction.PushAll, needsTag: false);
        var delete = Act("Git_Tag_Delete", "Git.Tags.Delete", TagAction.Delete, needsTag: true);
        var close = GitDialogParts.Button(Tr.Get("Common_Close"), "Git.Tags.Close", isCancel: true);
        close.Click += (_, _) => Close();
        void Enable() => open.IsEnabled = build.IsEnabled = push.IsEnabled = delete.IsEnabled = Selected() is not null;
        list.SelectionChanged += (_, _) => Enable();
        Enable();
        pushAll.IsEnabled = tags.Count > 0;
        var body = GitDialogParts.Body(GitDialogParts.Text(Tr.Get("Git_Tag_ListIntro")));
        if (tags.Count == 0) body.Children.Add(GitDialogParts.Text(Tr.Get("Git_Tag_None"), "Git.Tags.None", dim: true));
        else body.Children.Add(list);
        body.Children.Add(GitDialogParts.Buttons(create, open, build, push, pushAll, delete, close));
        Content = body;
        this.CloseOnEscape(Close);
    }

    public async Task<TagChoice?> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _choice;
    }
}

/// <summary>A new annotated tag on the last commit: a name and a message.</summary>
public sealed class GitCreateTagDialog : Window
{
    private TagAnswer? _answer;

    public GitCreateTagDialog(IReadOnlyList<string> existing, string target)
    {
        this.Setup(Tr.Get("Git_Tag_CreateTitle"), 520, "Git.Tag");
        var name = GitDialogParts.Box("", "Git.Tag.Name", Tr.Get("Git_Tag_NameLabel"), "map-2026");
        var message = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60,
            [AutomationProperties.AutomationIdProperty] = "Git.Tag.Message",
            [AutomationProperties.NameProperty] = Tr.Get("Git_Tag_MessageLabel"),
        };
        message.PlaceholderText = Tr.Get("Git_Tag_MessageWm");
        var problem = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkOrange, FontSize = 12, IsVisible = false };
        AutomationProperties.SetAutomationId(problem, "Git.Tag.Problem");
        var ok = GitDialogParts.Button(Tr.Get("Git_Tag_Create"), "Git.Tag.Ok", isDefault: true);
        var cancel = GitDialogParts.Button(Tr.Get("Common_Cancel"), "Git.Tag.Cancel", isCancel: true);
        void Validate()
        {
            var n = (name.Text ?? "").Trim();
            string? why = n.Length == 0 ? null
                : !GitTags.LooksValid(n) ? Tr.Get("Git_Tag_NameInvalid")
                : existing.Contains(n) ? Tr.Get("Git_Tag_NameExists") : null;
            problem.Text = why ?? "";
            problem.IsVisible = why is not null;
            ok.IsEnabled = n.Length > 0 && why is null;
        }
        name.TextChanged += (_, _) => Validate();
        Validate();
        ok.Click += (_, _) => { _answer = new TagAnswer((name.Text ?? "").Trim(), (message.Text ?? "").Trim()); Close(); };
        cancel.Click += (_, _) => Close();
        Content = GitDialogParts.Body(
            GitDialogParts.Text(Tr.Get("Git_Tag_CreateIntro")),
            GitDialogParts.Text(string.Format(Tr.Get("Git_Tag_TargetFmt"), target), "Git.Tag.Target", dim: true),
            GitDialogParts.Text(Tr.Get("Git_Tag_NameLabel")), name,
            problem,
            GitDialogParts.Text(Tr.Get("Git_Tag_MessageLabel")), message,
            GitDialogParts.Buttons(ok, cancel));
        this.CloseOnEscape(Close);
        Opened += (_, _) => name.Focus();
    }

    public async Task<TagAnswer?> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _answer;
    }
}

/// <summary>The branches: switch to one, a new one, delete a merged local one.</summary>
public sealed class GitBranchListDialog : Window
{
    private BranchChoice? _choice;

    public GitBranchListDialog(IReadOnlyList<BranchInfo> branches)
    {
        this.Setup(Tr.Get("Git_Branch_Title"), 640, "Git.Branches");
        string Main(BranchInfo b) => (b.IsCurrent ? "● " : "   ") + b.Name;
        string Detail(BranchInfo b)
        {
            var parts = new List<string> { b.IsRemote ? Tr.Get("Git_Branch_Remote") : Tr.Get("Git_Branch_Local") };
            if (b.Upstream is { } up) parts.Add(string.Format(Tr.Get("Git_Branch_TracksFmt"), up));
            if (b.IsMerged && !b.IsCurrent) parts.Add(Tr.Get("Git_Branch_Merged"));
            parts.Add(b.ShortOid + "  " + b.Subject);
            parts.Add(GitListParts.When(b.When));
            return string.Join("  ·  ", parts);
        }
        var list = GitListParts.List(branches.Select(b => GitListParts.Row(Main(b), Detail(b), b.Name)), "Git.Branches.Items", 300);
        var current = branches.ToList().FindIndex(b => b.IsCurrent);
        if (current >= 0) list.SelectedIndex = current;
        BranchInfo? Selected() => list.SelectedIndex is var i and >= 0 && i < branches.Count ? branches[i] : null;
        Button Act(string key, string id, BranchAction action, bool isDefault = false)
        {
            var b = GitDialogParts.Button(Tr.Get(key), id, isDefault);
            ToolTip.SetTip(b, Tr.Get(key + "Tip"));
            b.Click += (_, _) => { _choice = new BranchChoice(action, Selected()); Close(); };
            return b;
        }
        var switchTo = Act("Git_Branch_Switch", "Git.Branches.Switch", BranchAction.Switch, isDefault: true);
        var create = Act("Git_Branch_New", "Git.Branches.New", BranchAction.Create);
        var delete = Act("Git_Branch_Delete", "Git.Branches.Delete", BranchAction.Delete);
        var close = GitDialogParts.Button(Tr.Get("Common_Close"), "Git.Branches.Close", isCancel: true);
        close.Click += (_, _) => Close();
        void Enable()
        {
            var b = Selected();
            switchTo.IsEnabled = b is not null && !b.IsCurrent;
            delete.IsEnabled = b is { IsRemote: false, IsCurrent: false, IsMerged: true };
        }
        list.SelectionChanged += (_, _) => Enable();
        list.DoubleTapped += (_, _) => { if (switchTo.IsEnabled) { _choice = new BranchChoice(BranchAction.Switch, Selected()); Close(); } };
        Enable();
        Content = GitDialogParts.Body(
            GitDialogParts.Text(Tr.Get("Git_Branch_ListIntro")),
            list,
            GitDialogParts.Buttons(switchTo, create, delete, close));
        this.CloseOnEscape(Close);
    }

    public async Task<BranchChoice?> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _choice;
    }
}

/// <summary>A new branch on a commit: its name, and whether to switch to it now.</summary>
public sealed class GitNewBranchDialog : Window
{
    private NewBranchAnswer? _answer;

    public GitNewBranchDialog(IReadOnlyList<string> existing, string target)
    {
        this.Setup(Tr.Get("Git_Branch_NewTitle"), 520, "Git.NewBranch");
        var name = GitDialogParts.Box("", "Git.NewBranch.Name", Tr.Get("Git_Branch_NameLabel"), "expedition-2026");
        var switchNow = new CheckBox { Content = Tr.Get("Git_Branch_SwitchNow"), IsChecked = true };
        AutomationProperties.SetAutomationId(switchNow, "Git.NewBranch.SwitchNow");
        var problem = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkOrange, FontSize = 12, IsVisible = false };
        AutomationProperties.SetAutomationId(problem, "Git.NewBranch.Problem");
        var ok = GitDialogParts.Button(Tr.Get("Git_Branch_Create"), "Git.NewBranch.Ok", isDefault: true);
        var cancel = GitDialogParts.Button(Tr.Get("Common_Cancel"), "Git.NewBranch.Cancel", isCancel: true);
        void Validate()
        {
            var n = (name.Text ?? "").Trim();
            string? why = n.Length == 0 ? null
                : !GitBranches.LooksValid(n) ? Tr.Get("Git_Branch_NameInvalid")
                : existing.Contains(n) ? Tr.Get("Git_Branch_NameExists") : null;
            problem.Text = why ?? "";
            problem.IsVisible = why is not null;
            ok.IsEnabled = n.Length > 0 && why is null;
        }
        name.TextChanged += (_, _) => Validate();
        Validate();
        ok.Click += (_, _) => { _answer = new NewBranchAnswer((name.Text ?? "").Trim(), switchNow.IsChecked == true); Close(); };
        cancel.Click += (_, _) => Close();
        Content = GitDialogParts.Body(
            GitDialogParts.Text(Tr.Get("Git_Branch_NewIntro")),
            GitDialogParts.Text(string.Format(Tr.Get("Git_Branch_TargetFmt"), target), "Git.NewBranch.Target", dim: true),
            GitDialogParts.Text(Tr.Get("Git_Branch_NameLabel")), name,
            problem,
            switchNow,
            GitDialogParts.Buttons(ok, cancel));
        this.CloseOnEscape(Close);
        Opened += (_, _) => name.Focus();
    }

    public async Task<NewBranchAnswer?> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _answer;
    }
}

/// <summary>Unsaved or uncommitted work is in the way of a switch: put it aside first, or stop.</summary>
public sealed class GitSwitchBlockedDialog : Window
{
    private bool _putAside;

    public GitSwitchBlockedDialog(string branch, IReadOnlyList<string> changed, IReadOnlyList<string> unsaved)
    {
        this.Setup(Tr.Get("Git_Branch_SwitchTitle"), 560, "Git.SwitchBlocked");
        var lines = new List<string>();
        lines.AddRange(unsaved.Select(f => string.Format(Tr.Get("Git_Branch_UnsavedFmt"), f)));
        lines.AddRange(changed.Take(20));
        if (changed.Count > 20) lines.Add(Tr.Plural("Git_AndMore", changed.Count - 20));
        var files = new SelectableTextBlock { Text = string.Join("\n", lines), FontFamily = GitDialogParts.Mono, FontSize = 12 };
        AutomationProperties.SetAutomationId(files, "Git.SwitchBlocked.Files");
        var aside = GitDialogParts.Button(Tr.Get("Git_Branch_PutAsideAndSwitch"), "Git.SwitchBlocked.PutAside", isDefault: true);
        ToolTip.SetTip(aside, Tr.Get("Git_Branch_PutAsideAndSwitchTip"));
        var cancel = GitDialogParts.Button(Tr.Get("Common_Cancel"), "Git.SwitchBlocked.Cancel", isCancel: true);
        aside.Click += (_, _) => { _putAside = true; Close(); };
        cancel.Click += (_, _) => Close();
        Content = GitDialogParts.Body(
            GitDialogParts.Text(string.Format(Tr.Get("Git_Branch_BlockedFmt"), branch)),
            new ScrollViewer { Content = files, MaxHeight = 220 },
            GitDialogParts.Buttons(aside, cancel));
        this.CloseOnEscape(Close);
    }

    public async Task<bool> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _putAside;
    }
}
