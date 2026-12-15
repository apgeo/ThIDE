// The git features' dialogs (code-built, like the other small dialogs): the askpass question, the
// commit sheet, the identity question, Clone, Put project under git, Add remote, the automation
// review after a pull, a list-of-files question, and the bundle file pickers. GitDialogs shows them over the main window,
// on the UI thread, for GitSyncService.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Therion.Vcs;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Views;

/// <summary>Shows the git dialogs over the main window. Without one (headless), every question is declined.</summary>
public sealed class GitDialogs : IGitDialogs
{
    private static Window? Owner => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    private static Task<T> Show<T>(Func<Window, Task<T>> show, T none) => Dispatcher.UIThread.InvokeAsync(async () =>
        Owner is { } owner ? await show(owner) : none);

    public Task<bool> ConfirmSaveAllAsync(IReadOnlyList<string> fileNames) =>
        Show(o => new GitFileListDialog(Tr.Get("Git_Save_Title"), Tr.Get("Git_Save_Message"), fileNames, Tr.Get("Git_Save_Confirm"), "Git.SaveAll").ShowAsync(o), false);

    public Task<IdentityAnswer?> AskIdentityAsync(GitIdentity current) =>
        Show(o => new GitIdentityDialog(current).ShowAsync(o), (IdentityAnswer?)null);

    public Task<CommitAnswer?> ShowCommitSheetAsync(CommitSheetViewModel sheet) =>
        Show(o => new CommitSheetDialog(sheet).ShowAsync(o), (CommitAnswer?)null);

    public Task<bool> ConfirmPublicRemoteAsync(string url) =>
        Show(o => new ConfirmDialog(Tr.Get("Git_Public_Title"), string.Format(Tr.Get("Git_Public_MessageFmt"), url), Tr.Get("Git_Public_Confirm")).ShowAsync(o), false);

    public Task<bool> ConfirmRetrustAsync(string root, AutomationChange change) =>
        Show(o => new GitTextReviewDialog(Tr.Get("Git_Retrust_Title"),
            string.Format(Tr.Get("Git_Retrust_MessageFmt"), root, string.Join("\n", change.Paths)), change.Diff,
            Tr.Get("Git_Retrust_Confirm"), Tr.Get("Git_Retrust_Later")).ShowAsync(o), false);

    public Task<OverwriteChoice> OfferCommitForOverwriteAsync(IReadOnlyList<string> files) =>
        Show(o => new GitOverwriteDialog(files).ShowAsync(o), OverwriteChoice.Cancel);

    public Task<bool> OfferAbortMergeAsync(IReadOnlyList<string> files, string message) =>
        Show(o => new GitFileListDialog(Tr.Get("Git_Conflicts_Title"), Tr.Get("Git_Conflicts_Message"), files, Tr.Get("Git_AbortMerge"), "Git.Conflicts",
            cancelLabel: Tr.Get("Git_Conflicts_Leave")).ShowAsync(o), false);

    public Task<bool> ConfirmDiscardAsync(IReadOnlyList<string> fileNames) =>
        Show(o => new GitFileListDialog(Tr.Get("Git_Discard_Title"), Tr.Get("Git_Discard_Message"), fileNames, Tr.Get("Git_Discard"), "Git.Discard").ShowAsync(o), false);

    public Task<CloneRequest?> AskCloneAsync() => Show(o => new CloneDialog().ShowAsync(o), (CloneRequest?)null);

    public Task<PutUnderGitAnswer?> AskPutUnderGitAsync(string root, string gitIgnore, string gitAttributes) =>
        Show(o => new PutUnderGitDialog(root, gitIgnore, gitAttributes).ShowAsync(o), (PutUnderGitAnswer?)null);

    public Task<RemoteAnswer?> AskAddRemoteAsync(IReadOnlyList<string> existingNames) =>
        Show(o => new AddRemoteDialog(existingNames).ShowAsync(o), (RemoteAnswer?)null);

    public Task<bool> ConfirmAsync(string title, string message, string confirmLabel) =>
        Show(o => new ConfirmDialog(title, message, confirmLabel).ShowAsync(o), false);

    public Task ShowMessageAsync(string title, string message) =>
        Show(async o => { await new MessageDialog(title, message).ShowAsync(o); return true; }, true);

    public Task<string?> AskStashMessageAsync(string suggested) =>
        Show(o => new GitStashMessageDialog(suggested).ShowAsync(o), (string?)null);

    public Task<StashChoice?> ChooseStashAsync(IReadOnlyList<StashEntry> entries) =>
        Show(o => new GitStashListDialog(entries).ShowAsync(o), (StashChoice?)null);

    public Task<TagChoice?> ChooseTagAsync(IReadOnlyList<TagInfo> tags) =>
        Show(o => new GitTagListDialog(tags).ShowAsync(o), (TagChoice?)null);

    public Task<TagAnswer?> AskCreateTagAsync(IReadOnlyList<string> existingNames, string target) =>
        Show(o => new GitCreateTagDialog(existingNames, target).ShowAsync(o), (TagAnswer?)null);

    public Task<BranchChoice?> ChooseBranchAsync(IReadOnlyList<BranchInfo> branches) =>
        Show(o => new GitBranchListDialog(branches).ShowAsync(o), (BranchChoice?)null);

    public Task<NewBranchAnswer?> AskNewBranchAsync(IReadOnlyList<string> existingNames, string target) =>
        Show(o => new GitNewBranchDialog(existingNames, target).ShowAsync(o), (NewBranchAnswer?)null);

    public Task<bool> OfferPutAsideBeforeSwitchAsync(string branch, IReadOnlyList<string> changedFiles, IReadOnlyList<string> unsavedFiles) =>
        Show(o => new GitSwitchBlockedDialog(branch, changedFiles, unsavedFiles).ShowAsync(o), false);

    public Task<PushGuardAnswer> ConfirmPushGuardAsync(PushGuardInfo info) =>
        Show(o => new PushGuardDialog(info).ShowAsync(o), new PushGuardAnswer(false, false));

    public Task<BundleExportAnswer?> AskBundleExportAsync(BundleExportQuestion question) =>
        Show(o => new GitBundleExportDialog(question).ShowAsync(o), (BundleExportAnswer?)null);

    private static FilePickerFileType BundleFiles => new(Tr.Get("Git_Bundle_FileType")) { Patterns = ["*.bundle"] };

    public Task<string?> PickBundleToSaveAsync(string suggestedFileName) => Show(async o =>
    {
        var file = await o.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Tr.Get("Git_Bundle_SaveTitle"), SuggestedFileName = suggestedFileName, DefaultExtension = "bundle",
            FileTypeChoices = [BundleFiles, FilePickerFileTypes.All],
        });
        return file?.TryGetLocalPath();
    }, (string?)null);

    public Task<string?> PickBundleToOpenAsync() => Show(async o =>
    {
        var files = await o.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Tr.Get("Git_Bundle_OpenTitle"), AllowMultiple = false, FileTypeFilter = [BundleFiles, FilePickerFileTypes.All],
        });
        return files.Count == 0 ? null : files[0].TryGetLocalPath();
    }, (string?)null);
}

/// <summary>Layout helpers shared by the git dialogs.</summary>
internal static class GitDialogParts
{
    public static readonly FontFamily Mono = new("Consolas, Menlo, DejaVu Sans Mono, monospace");

    public static Window Setup(this Window w, string title, double width, string automationId)
    {
        w.Title = title;
        w.Width = width;
        w.SizeToContent = SizeToContent.Height;
        w.CanResize = false;
        w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        w.ShowInTaskbar = false;
        AutomationProperties.SetAutomationId(w, automationId + ".Window");
        return w;
    }

    public static Button Button(string label, string automationId, bool isDefault = false, bool isCancel = false)
    {
        var b = new Button { Content = label, IsDefault = isDefault, IsCancel = isCancel, MinWidth = 90 };
        AutomationProperties.SetAutomationId(b, automationId);
        return b;
    }

    public static StackPanel Buttons(params Control[] buttons)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var b in buttons) p.Children.Add(b);
        return p;
    }

    public static TextBlock Text(string text, string? automationId = null, bool dim = false)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        if (dim) { t.Foreground = Brushes.Gray; t.FontSize = 11; }
        if (automationId is not null) AutomationProperties.SetAutomationId(t, automationId);
        return t;
    }

    public static TextBox Box(string text, string automationId, string name, string? placeholder = null)
    {
        var b = new TextBox { Text = text, PlaceholderText = placeholder ?? "" };
        AutomationProperties.SetAutomationId(b, automationId);
        AutomationProperties.SetName(b, name);
        return b;
    }

    public static TextBox Code(string text, string automationId, string name, double height, bool readOnly = false) =>
        new TextBox
        {
            Text = text, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, FontFamily = Mono, Height = height,
            IsReadOnly = readOnly,
            [AutomationProperties.AutomationIdProperty] = automationId,
            [AutomationProperties.NameProperty] = name,
        };

    public static StackPanel Body(params Control[] children)
    {
        var p = new StackPanel { Margin = new Thickness(18), Spacing = 10 };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    /// <summary>A "?" button that opens <paramref name="help"/> in a flyout (selectable, scrollable).</summary>
    public static Button HelpButton(Func<string> help, string automationId)
    {
        var text = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 520, FontSize = 12 };
        var btn = new Button
        {
            Content = "?", Width = 26, Height = 26, Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Flyout = new Flyout { Content = new ScrollViewer { Content = text, MaxHeight = 460 } },
        };
        btn.Click += (_, _) => text.Text = help();
        ToolTip.SetTip(btn, Tr.Get("Git_Cred_HelpTip"));
        AutomationProperties.SetAutomationId(btn, automationId);
        AutomationProperties.SetName(btn, Tr.Get("Git_Cred_HelpTip"));
        return btn;
    }

    public static void CloseOnEscape(this Window w, Action cancel) =>
        w.KeyDown += (_, e) => { if (e.Key == Key.Escape) { cancel(); e.Handled = true; } };
}

/// <summary>The question git or ssh asks (askpass), word for word; the answer masked for a secret.</summary>
public sealed class AskpassDialog : Window
{
    private string? _answer;

    public AskpassDialog(AskpassPrompt prompt)
    {
        this.Setup(Tr.Get("Git_Askpass_Title"), 520, "Git.Askpass");
        var text = new SelectableTextBlock { Text = prompt.Text.TrimEnd(), TextWrapping = TextWrapping.Wrap, FontFamily = GitDialogParts.Mono, FontSize = 12 };
        AutomationProperties.SetAutomationId(text, "Git.Askpass.Prompt");
        var cancel = GitDialogParts.Button(Tr.Get("Common_Cancel"), "Git.Askpass.Cancel", isCancel: true);
        cancel.Click += (_, _) => Close();
        var body = GitDialogParts.Body(GitDialogParts.Text(Tr.Get("Git_Askpass_Intro"), dim: true), text);

        if (prompt.IsConfirmation)
        {
            var yes = GitDialogParts.Button(Tr.Get("Git_Askpass_Yes"), "Git.Askpass.Yes");
            yes.Click += (_, _) => { _answer = "yes"; Close(); };
            body.Children.Add(GitDialogParts.Buttons(yes, cancel));
        }
        else
        {
            var box = GitDialogParts.Box("", "Git.Askpass.Answer", prompt.Text);
            if (prompt.IsSecret) box.PasswordChar = '●';
            var show = new CheckBox { Content = Tr.Get("Git_Askpass_Show"), IsVisible = prompt.IsSecret };
            AutomationProperties.SetAutomationId(show, "Git.Askpass.Show");
            show.IsCheckedChanged += (_, _) => box.PasswordChar = show.IsChecked == true ? '\0' : '●';
            var ok = GitDialogParts.Button(Tr.Get("Common_Ok"), "Git.Askpass.Ok", isDefault: true);
            ok.Click += (_, _) => { _answer = box.Text ?? ""; Close(); };
            box.AttachedToVisualTree += (_, _) => box.Focus();
            body.Children.Add(box);
            body.Children.Add(show);
            body.Children.Add(GitDialogParts.Text(Tr.Get("Git_Askpass_NotStored"), dim: true));
            var help = GitDialogParts.HelpButton(() => CredentialTexts.Help(null), "Git.Askpass.Help");
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
            DockPanel.SetDock(help, Avalonia.Controls.Dock.Left);
            row.Children.Add(help);
            row.Children.Add(GitDialogParts.Buttons(ok, cancel));
            body.Children.Add(row);
        }
        Content = body;
        this.CloseOnEscape(Close);
    }

    public async Task<string?> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _answer;
    }

    /// <summary>For the askpass bridge: shows the question over the main window; null when cancelled or headless.</summary>
    public static Task<string?> AskOverMainAsync(AskpassPrompt prompt, CancellationToken ct) => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        if ((Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is not { } owner) return null;
        var dialog = new AskpassDialog(prompt);
        using var reg = ct.Register(() => Dispatcher.UIThread.Post(dialog.Close));
        return await dialog.ShowAsync(owner);
    });
}

/// <summary>
/// An HTTP sign-in in one window: user name and password (or token) together, what git's credential
/// helper will do with them, the offer to remember them with a safe helper when none is set, and "?"
/// for where sign-ins are kept. Git's two questions (user name, then password) are both answered from it.
/// </summary>
public sealed class SignInDialog : Window
{
    private SignInAnswer? _answer;

    /// <param name="setup">The credential helpers (null: not known).</param>
    /// <param name="hasRepository">A repository is open, so "only this project" can be offered.</param>
    public SignInDialog(SignInRequest request, CredentialSetup? setup, bool hasRepository)
    {
        this.Setup(Tr.Get("Git_SignIn_Title"), 520, "Git.SignIn");
        var intro = GitDialogParts.Text(string.Format(Tr.Get("Git_SignIn_IntroFmt"), request.Url), "Git.SignIn.Intro");
        var user = GitDialogParts.Box(request.UserName ?? "", "Git.SignIn.User", Tr.Get("Git_SignIn_User"));
        user.IsReadOnly = request.UserName is not null;
        var password = GitDialogParts.Box("", "Git.SignIn.Password", Tr.Get("Git_SignIn_Password"));
        password.PasswordChar = '●';
        var show = new CheckBox { Content = Tr.Get("Git_Askpass_Show") };
        AutomationProperties.SetAutomationId(show, "Git.SignIn.Show");
        show.IsCheckedChanged += (_, _) => password.PasswordChar = show.IsChecked == true ? '\0' : '●';
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto"), RowSpacing = 6 };
        void Row(int r, string label, Control c)
        {
            var t = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(t, r);
            Grid.SetRow(c, r);
            Grid.SetColumn(c, 1);
            grid.Children.Add(t);
            grid.Children.Add(c);
        }
        Row(0, Tr.Get("Git_SignIn_User"), user);
        Row(1, Tr.Get("Git_SignIn_Password"), password);
        Grid.SetRow(show, 2);
        Grid.SetColumn(show, 1);
        grid.Children.Add(show);

        var note = GitDialogParts.Text(CredentialTexts.SignInNote(setup, request.Url), "Git.SignIn.Note", dim: true);
        var body = GitDialogParts.Body(intro, grid, note);

        CheckBox? remember = null;
        ComboBox? scope = null;
        if (CredentialTexts.RememberOffer(setup, request.Url) is { } offer && setup?.Suggested is { } suggested)
        {
            remember = new CheckBox { Content = new TextBlock { Text = offer, TextWrapping = TextWrapping.Wrap } };
            AutomationProperties.SetAutomationId(remember, "Git.SignIn.Remember");
            scope = new ComboBox { MinWidth = 220, SelectedIndex = 0, IsEnabled = false, Margin = new Thickness(24, 0, 0, 0) };
            scope.Items.Add(Tr.Get("Git_SignIn_ScopeGlobal"));
            if (hasRepository) scope.Items.Add(Tr.Get("Git_SignIn_ScopeProject"));
            AutomationProperties.SetAutomationId(scope, "Git.SignIn.RememberScope");
            AutomationProperties.SetName(scope, Tr.Get("Git_SignIn_ScopeName"));
            remember.IsCheckedChanged += (_, _) => scope.IsEnabled = remember.IsChecked == true;
            body.Children.Add(remember);
            body.Children.Add(scope);
            body.Children.Add(GitDialogParts.Text(Tr.Get("Git_SignIn_RememberNote"), dim: true));
            Tag = suggested;
        }

        var ok = GitDialogParts.Button(Tr.Get("Git_SignIn_Ok"), "Git.SignIn.Ok", isDefault: true);
        var cancel = GitDialogParts.Button(Tr.Get("Common_Cancel"), "Git.SignIn.Cancel", isCancel: true);
        ok.Click += (_, _) =>
        {
            CredentialHelperChoice? keep = remember?.IsChecked == true && Tag is string helper
                ? new CredentialHelperChoice(helper, Global: scope?.SelectedIndex != 1) : null;
            _answer = new SignInAnswer((user.Text ?? "").Trim(), password.Text ?? "", keep);
            Close();
        };
        cancel.Click += (_, _) => Close();
        var help = GitDialogParts.HelpButton(() => CredentialTexts.Help(setup, request.Url), "Git.SignIn.Help");
        var buttons = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        DockPanel.SetDock(help, Avalonia.Controls.Dock.Left);
        buttons.Children.Add(help);
        buttons.Children.Add(GitDialogParts.Buttons(ok, cancel));
        body.Children.Add(buttons);
        Content = body;
        (request.UserName is null ? user : password).AttachedToVisualTree += (s, _) => ((Control)s!).Focus();
        this.CloseOnEscape(Close);
    }

    public async Task<SignInAnswer?> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _answer;
    }

    /// <summary>For the askpass session: the sign-in window over the main window; null when cancelled or headless.</summary>
    public static async Task<SignInAnswer?> AskOverMainAsync(SignInRequest request,
        Func<CancellationToken, Task<(CredentialSetup? Setup, bool HasRepository)>>? info, CancellationToken ct)
    {
        (CredentialSetup? Setup, bool HasRepository) known = (null, false);
        if (info is not null)
        {
            try { known = await info(ct).WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is TimeoutException or GitCommandException or GitNotAllowedException or InvalidOperationException) { }
        }
        return await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if ((Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is not { } owner) return null;
            var dialog = new SignInDialog(request, known.Setup, known.HasRepository);
            using var reg = ct.Register(() => Dispatcher.UIThread.Post(dialog.Close));
            return await dialog.ShowAsync(owner);
        });
    }
}

/// <summary>
/// The commit sheet (CommitSheetViewModel): the changed files (ticked), a warning for large files, the
/// check before the commit, and the message, suggested from the survey content when it can be.
/// </summary>
public sealed class CommitSheetDialog : Window
{
    private readonly CommitSheetViewModel _vm;
    private CommitAnswer? _answer;

    public CommitSheetDialog(CommitSheetViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        this.Setup(vm.Title, 660, "Git.Commit");
        var message = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60, MaxHeight = 220,
            [!TextBox.TextProperty] = new Binding(nameof(CommitSheetViewModel.Message)) { Mode = BindingMode.TwoWay },
            [AutomationProperties.AutomationIdProperty] = "Git.Commit.Message",
            [AutomationProperties.NameProperty] = Tr.Get("Git_Commit_MessageLabel"),
        };
        var list = new StackPanel { Spacing = 2 };
        foreach (var file in vm.Files)
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            label.Children.Add(new TextBlock { Text = file.Badge, FontWeight = FontWeight.Bold, Width = 14 });
            label.Children.Add(new TextBlock { Text = file.Path, FontFamily = GitDialogParts.Mono, FontSize = 12 });
            if (file.IsLarge) label.Children.Add(new TextBlock { Text = file.LargeText, Foreground = Brushes.DarkOrange, FontSize = 11 });
            var box = new CheckBox
            {
                Content = label, DataContext = file,
                [!ToggleButton.IsCheckedProperty] = new Binding(nameof(CommitSheetFile.IsTicked)) { Mode = BindingMode.TwoWay },
            };
            AutomationProperties.SetAutomationId(box, "Git.Commit.File");
            AutomationProperties.SetName(box, file.Path);
            list.Children.Add(box);
        }
        var commit = GitDialogParts.Button(vm.CommitLabel, "Git.Commit.Ok", isDefault: true);
        commit[!ContentControl.ContentProperty] = new Binding(nameof(CommitSheetViewModel.CommitLabel));
        commit[!IsEnabledProperty] = new Binding(nameof(CommitSheetViewModel.CanCommit));
        var cancel = GitDialogParts.Button(Tr.Get("Common_Cancel"), "Git.Commit.Cancel", isCancel: true);
        var all = new CheckBox
        {
            Content = Tr.Get("Git_Commit_All"),
            [!ToggleButton.IsCheckedProperty] = new Binding(nameof(CommitSheetViewModel.AllTicked)) { Mode = BindingMode.TwoWay },
        };
        AutomationProperties.SetAutomationId(all, "Git.Commit.All");
        commit.Click += (_, _) =>
        {
            _answer = vm.Answer();
            Close();
        };
        cancel.Click += (_, _) => Close();
        vm.CloseRequested += (_, _) => Close();
        Closed += (_, _) => vm.Close();

        var body = GitDialogParts.Body(GitDialogParts.Text(vm.Intro));
        if (vm.Files.Count > 0)
        {
            body.Children.Add(all);
            body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 240 });
        }
        if (vm.LargeWarning.Length > 0) body.Children.Add(new TextBlock
        {
            Text = vm.LargeWarning, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkOrange,
            [AutomationProperties.AutomationIdProperty] = "Git.Commit.LargeWarning",
        });
        if (vm.HasCheck) body.Children.Add(CheckPanel());
        body.Children.Add(GitDialogParts.Text(Tr.Get("Git_Commit_MessageLabel")));
        body.Children.Add(message);
        var source = new TextBlock
        {
            FontSize = 11, Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap,
            [!TextBlock.TextProperty] = new Binding(nameof(CommitSheetViewModel.MessageSource)),
            [AutomationProperties.AutomationIdProperty] = "Git.Commit.MessageSource",
        };
        body.Children.Add(source);
        body.Children.Add(GitDialogParts.Buttons(commit, cancel));
        Content = body;
        this.CloseOnEscape(Close);
    }

    /// <summary>The check before the commit: a summary line and the findings in the ticked files.</summary>
    private Control CheckPanel()
    {
        var title = new TextBlock { Text = Tr.Get("Git_Check_Title"), FontWeight = FontWeight.SemiBold };
        var summary = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            [!TextBlock.TextProperty] = new Binding(nameof(CommitSheetViewModel.CheckSummary)),
            [AutomationProperties.AutomationIdProperty] = "Git.Commit.CheckSummary",
        };
        var items = new ItemsControl
        {
            ItemsSource = _vm.CheckItems,
            ItemTemplate = new FuncDataTemplate<CommitCheckItem>((item, _) =>
            {
                var text = new SelectableTextBlock
                {
                    Text = item?.Text ?? "",
                    TextWrapping = TextWrapping.Wrap, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                    Foreground = item?.IsError == true ? Brushes.IndianRed : Brushes.DarkOrange,
                };
                AutomationProperties.SetAutomationId(text, "Git.Commit.CheckItem.Text");
                var row = new DockPanel { LastChildFill = true };
                AutomationProperties.SetAutomationId(row, "Git.Commit.CheckItem");
                AutomationProperties.SetName(row, item?.Text ?? "");
                if (item is { HasPlace: true } && _vm.CanGoTo)
                {
                    // Closes the sheet (the message is kept) and opens the file at that line (Tab reaches it; Enter or Space presses it).
                    var go = new Button { Content = Tr.Get("Git_Check_GoTo"), Padding = new Thickness(6, 0), Margin = new Thickness(0, 0, 6, 0), FontSize = 11 };
                    ToolTip.SetTip(go, Tr.Get("Git_Check_GoToTip"));
                    AutomationProperties.SetAutomationId(go, "Git.Commit.CheckItem.GoTo");
                    AutomationProperties.SetName(go, item.GoToName);
                    go.Click += (_, _) => GoTo(item);
                    DockPanel.SetDock(go, Avalonia.Controls.Dock.Left);
                    row.Children.Add(go);
                }
                row.Children.Add(text);
                return row;
            }),
            [AutomationProperties.AutomationIdProperty] = "Git.Commit.CheckItems",
        };
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(title);
        panel.Children.Add(summary);
        panel.Children.Add(new ScrollViewer { Content = items, MaxHeight = 160 });
        return new Border
        {
            BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Padding = new Thickness(8),
            Child = panel,
            [AutomationProperties.AutomationIdProperty] = "Git.Commit.Check",
        };
    }

    private void GoTo(CommitCheckItem item) => _ = _vm.GoToAsync(item);

    public async Task<CommitAnswer?> ShowAsync(Window owner)
    {
        _ = _vm.StartAsync();
        await ShowDialog(owner);
        return _answer;
    }
}

/// <summary>Name and email for commits: saved in the global git configuration, or for this project only.</summary>
public sealed class GitIdentityDialog : Window
{
    private IdentityAnswer? _answer;

    public GitIdentityDialog(GitIdentity current)
    {
        this.Setup(Tr.Get("Git_Identity_Title"), 460, "Git.Identity");
        var name = GitDialogParts.Box(current.Name ?? "", "Git.Identity.Name", Tr.Get("Git_Identity_Name"));
        var email = GitDialogParts.Box(current.Email ?? "", "Git.Identity.Email", Tr.Get("Git_Identity_Email"));
        var local = new CheckBox { Content = Tr.Get("Git_Identity_OnlyProject") };
        AutomationProperties.SetAutomationId(local, "Git.Identity.OnlyProject");
        var ok = GitDialogParts.Button(Tr.Get("Common_Ok"), "Git.Identity.Ok", isDefault: true);
        var cancel = GitDialogParts.Button(Tr.Get("Common_Cancel"), "Git.Identity.Cancel", isCancel: true);
        void Validate() => ok.IsEnabled = !string.IsNullOrWhiteSpace(name.Text) && (email.Text ?? "").Contains('@');
        name.TextChanged += (_, _) => Validate();
        email.TextChanged += (_, _) => Validate();
        Validate();
        ok.Click += (_, _) =>
        {
            _answer = new IdentityAnswer(new GitIdentity(name.Text!.Trim(), email.Text!.Trim()), local.IsChecked == true);
            Close();
        };
        cancel.Click += (_, _) => Close();
        Content = GitDialogParts.Body(
            GitDialogParts.Text(Tr.Get("Git_Identity_Intro")),
            GitDialogParts.Text(Tr.Get("Git_Identity_Name")), name,
            GitDialogParts.Text(Tr.Get("Git_Identity_Email")), email,
            local,
            GitDialogParts.Buttons(ok, cancel));
        this.CloseOnEscape(Close);
    }

    public async Task<IdentityAnswer?> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _answer;
    }
}

/// <summary>Clone: an address or a folder (USB stick, share), and where to put the copy.</summary>
public sealed class CloneDialog : Window
{
    private CloneRequest? _answer;

    public CloneDialog()
    {
        this.Setup(Tr.Get("Git_Clone_Title"), 600, "Git.Clone");
        var source = GitDialogParts.Box("", "Git.Clone.Source", Tr.Get("Git_Clone_Source"), "https://… · git@host:club/cave.git · /media/usb/cave.git");
        var sourceFolder = GitDialogParts.Button(Tr.Get("Git_Clone_SourceFolder"), "Git.Clone.SourceFolder");
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrEmpty(documents) || !Directory.Exists(documents)) documents = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var parent = GitDialogParts.Box(documents, "Git.Clone.Parent", Tr.Get("Git_Clone_Parent"));
        var browse = GitDialogParts.Button(Tr.Get("Git_Clone_Browse"), "Git.Clone.Browse");
        var name = GitDialogParts.Box("", "Git.Clone.Name", Tr.Get("Git_Clone_Name"));
        var problem = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkOrange, FontSize = 12 };
        AutomationProperties.SetAutomationId(problem, "Git.Clone.Problem");
        var target = GitDialogParts.Text("", "Git.Clone.Target", dim: true);
        var ok = GitDialogParts.Button(Tr.Get("Git_Clone_Confirm"), "Git.Clone.Ok", isDefault: true);
        var cancel = GitDialogParts.Button(Tr.Get("Common_Cancel"), "Git.Clone.Cancel", isCancel: true);
        var autoName = "";   // the name last filled in from the source; a different one was typed

        string Destination() => Path.Combine((parent.Text ?? "").Trim(), (name.Text ?? "").Trim());
        void Validate()
        {
            var src = source.Text ?? "";
            string? why = null;
            if (GitUrl.Validate(src) is { } p) why = p == GitUrlProblem.Empty ? null : Tr.Get("Git_Clone_BadSource");
            else if (GitUrl.IsPlainHttp(src)) why = Tr.Get("Git_Clone_PlainHttp");
            var dest = Destination();
            var destOk = !string.IsNullOrWhiteSpace(parent.Text) && !string.IsNullOrWhiteSpace(name.Text) && Path.IsPathFullyQualified(dest);
            if (destOk && Directory.Exists(dest) && Directory.EnumerateFileSystemEntries(dest).Any()) { why = Tr.Get("Git_Clone_NotEmpty"); destOk = false; }
            problem.Text = why ?? "";
            problem.IsVisible = why is not null;
            target.Text = destOk ? string.Format(Tr.Get("Git_Clone_TargetFmt"), dest) : "";
            ok.IsEnabled = GitUrl.Validate(src) is null && destOk;
        }
        source.TextChanged += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(source.Text) && (string.IsNullOrEmpty(name.Text) || name.Text == autoName))
                name.Text = autoName = GitUrl.DefaultFolderName(source.Text);
            Validate();
        };
        name.TextChanged += (_, _) => Validate();
        parent.TextChanged += (_, _) => Validate();
        sourceFolder.Click += async (_, _) => { if (await PickFolder(Tr.Get("Git_Clone_SourceFolder")) is { } f) source.Text = f; };
        browse.Click += async (_, _) => { if (await PickFolder(Tr.Get("Git_Clone_Parent")) is { } f) parent.Text = f; };
        ok.Click += (_, _) => { _answer = new CloneRequest(source.Text!.Trim(), Destination()); Close(); };
        cancel.Click += (_, _) => Close();
        Validate();

        Grid Row(Control box, Control button)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
            g.Children.Add(box);
            Grid.SetColumn(button, 1);
            g.Children.Add(button);
            return g;
        }
        Content = GitDialogParts.Body(
            GitDialogParts.Text(Tr.Get("Git_Clone_Intro")),
            GitDialogParts.Text(Tr.Get("Git_Clone_Source")), Row(source, sourceFolder),
            GitDialogParts.Text(Tr.Get("Git_Clone_Parent")), Row(parent, browse),
            GitDialogParts.Text(Tr.Get("Git_Clone_Name")), name,
            target, problem,
            GitDialogParts.Buttons(ok, cancel));
        this.CloseOnEscape(Close);
    }

    private async Task<string?> PickFolder(string title)
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
    }

    public async Task<CloneRequest?> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _answer;
    }
}

/// <summary>Put project under git: the .gitignore and .gitattributes to write, editable before anything is written.</summary>
public sealed class PutUnderGitDialog : Window
{
    private PutUnderGitAnswer? _answer;

    public PutUnderGitDialog(string root, string gitIgnore, string gitAttributes)
    {
        this.Setup(Tr.Get("Git_Init_Title"), 640, "Git.Init");
        var ignore = GitDialogParts.Code(gitIgnore, "Git.Init.GitIgnore", ".gitignore", 170);
        var attributes = GitDialogParts.Code(gitAttributes, "Git.Init.GitAttributes", ".gitattributes", 150);
        var ok = GitDialogParts.Button(Tr.Get("Git_Init_Confirm"), "Git.Init.Ok", isDefault: true);
        var cancel = GitDialogParts.Button(Tr.Get("Common_Cancel"), "Git.Init.Cancel", isCancel: true);
        ok.Click += (_, _) => { _answer = new PutUnderGitAnswer(ignore.Text ?? "", attributes.Text ?? ""); Close(); };
        cancel.Click += (_, _) => Close();
        Content = GitDialogParts.Body(
            GitDialogParts.Text(string.Format(Tr.Get("Git_Init_IntroFmt"), root)),
            GitDialogParts.Text(".gitignore"), ignore,
            GitDialogParts.Text(Tr.Get("Git_Init_IgnoreHelp"), dim: true),
            GitDialogParts.Text(".gitattributes"), attributes,
            GitDialogParts.Text(Tr.Get("Git_Init_AttributesHelp"), dim: true),
            GitDialogParts.Buttons(ok, cancel));
        this.CloseOnEscape(Close);
    }

    public async Task<PutUnderGitAnswer?> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _answer;
    }
}

/// <summary>Add remote: a name (origin by default) and an address.</summary>
public sealed class AddRemoteDialog : Window
{
    private RemoteAnswer? _answer;

    public AddRemoteDialog(IReadOnlyList<string> existing)
    {
        this.Setup(Tr.Get("Git_AddRemote"), 520, "Git.Remote");
        var name = GitDialogParts.Box(existing.Contains("origin") ? "" : "origin", "Git.Remote.Name", Tr.Get("Git_Remote_Name"));
        var url = GitDialogParts.Box("", "Git.Remote.Url", Tr.Get("Git_Remote_Url"), "https://… · git@host:club/cave.git · /media/usb/cave.git");
        var problem = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkOrange, FontSize = 12 };
        AutomationProperties.SetAutomationId(problem, "Git.Remote.Problem");
        var ok = GitDialogParts.Button(Tr.Get("Git_Remote_Confirm"), "Git.Remote.Ok", isDefault: true);
        var cancel = GitDialogParts.Button(Tr.Get("Common_Cancel"), "Git.Remote.Cancel", isCancel: true);
        void Validate()
        {
            var n = (name.Text ?? "").Trim();
            string? why = null;
            if (n.Length > 0 && !GitRepositorySetup.IsValidRemoteName(n)) why = Tr.Get("Git_Remote_BadName");
            else if (existing.Contains(n)) why = Tr.Get("Git_Remote_Exists");
            else if (GitUrl.Validate(url.Text) is { } p && p != GitUrlProblem.Empty) why = Tr.Get("Git_Clone_BadSource");
            else if (GitUrl.IsPlainHttp(url.Text ?? "")) why = Tr.Get("Git_Clone_PlainHttp");
            problem.Text = why ?? "";
            problem.IsVisible = why is not null;
            ok.IsEnabled = GitRepositorySetup.IsValidRemoteName(n) && !existing.Contains(n) && GitUrl.Validate(url.Text) is null;
        }
        name.TextChanged += (_, _) => Validate();
        url.TextChanged += (_, _) => Validate();
        Validate();
        ok.Click += (_, _) => { _answer = new RemoteAnswer(name.Text!.Trim(), url.Text!.Trim()); Close(); };
        cancel.Click += (_, _) => Close();
        Content = GitDialogParts.Body(
            GitDialogParts.Text(Tr.Get("Git_Remote_Intro")),
            GitDialogParts.Text(Tr.Get("Git_Remote_Name")), name,
            GitDialogParts.Text(Tr.Get("Git_Remote_Url")), url,
            problem,
            GitDialogParts.Buttons(ok, cancel));
        this.CloseOnEscape(Close);
    }

    public async Task<RemoteAnswer?> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _answer;
    }
}

/// <summary>A message and a long read-only text (a diff) with two answers.</summary>
public sealed class GitTextReviewDialog : Window
{
    private bool _confirmed;

    public GitTextReviewDialog(string title, string message, string text, string confirmLabel, string cancelLabel)
    {
        this.Setup(title, 720, "Git.Review");
        CanResize = true;
        var code = GitDialogParts.Code(text, "Git.Review.Text", title, 320, readOnly: true);
        var ok = GitDialogParts.Button(confirmLabel, "Git.Review.Ok");
        var cancel = GitDialogParts.Button(cancelLabel, "Git.Review.Cancel", isDefault: true, isCancel: true);
        ok.Click += (_, _) => { _confirmed = true; Close(); };
        cancel.Click += (_, _) => Close();
        Content = GitDialogParts.Body(GitDialogParts.Text(message, "Git.Review.Message"), code, GitDialogParts.Buttons(ok, cancel));
        this.CloseOnEscape(Close);
    }

    public async Task<bool> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _confirmed;
    }
}

/// <summary>A message, a list of files, and a yes/no answer.</summary>
public sealed class GitFileListDialog : Window
{
    private bool _confirmed;

    public GitFileListDialog(string title, string message, IReadOnlyList<string> files, string confirmLabel, string automationId, string? cancelLabel = null)
    {
        this.Setup(title, 540, automationId);
        var list = new SelectableTextBlock { Text = string.Join("\n", files), FontFamily = GitDialogParts.Mono, FontSize = 12 };
        AutomationProperties.SetAutomationId(list, automationId + ".Files");
        var ok = GitDialogParts.Button(confirmLabel, automationId + ".Ok", isDefault: true);
        var cancel = GitDialogParts.Button(cancelLabel ?? Tr.Get("Common_Cancel"), automationId + ".Cancel", isCancel: true);
        ok.Click += (_, _) => { _confirmed = true; Close(); };
        cancel.Click += (_, _) => Close();
        Content = GitDialogParts.Body(
            GitDialogParts.Text(message, automationId + ".Message"),
            new ScrollViewer { Content = list, MaxHeight = 220 },
            GitDialogParts.Buttons(ok, cancel));
        this.CloseOnEscape(Close);
    }

    public async Task<bool> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _confirmed;
    }
}
