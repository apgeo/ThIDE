// The questions of "build the project as it was" (code-built, like the other git dialogs): the version,
// which of its configurations, and what to do with the commands it would run.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Therion.Build.Isolation;
using ThIDE.Resources;
using ThIDE.Services;

namespace ThIDE.Views;

/// <summary>Shows them over the main window. Without one (headless), every question is declined.</summary>
public sealed class PastBuildDialogs : IPastBuildDialogs
{
    private static Task<T> Show<T>(Func<Window, Task<T>> show, T none) => Dispatcher.UIThread.InvokeAsync(async () =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is { } owner ? await show(owner) : none);

    public Task<PastVersionChoice?> PickVersionAsync(IReadOnlyList<PastVersionChoice> versions) =>
        Show(o => new PastVersionDialog(versions).ShowAsync(o), (PastVersionChoice?)null);

    public Task<string?> PickConfigurationAsync(string version, IReadOnlyList<string> configurations, string? preferred) =>
        Show(o => new PastConfigurationDialog(version, configurations, preferred).ShowAsync(o), (string?)null);

    public Task<PastCommandsAnswer> AskCommandsAsync(string version, IReadOnlyList<ProjectCommand> commands) =>
        Show(o => new PastCommandsDialog(version, commands).ShowAsync(o), PastCommandsAnswer.Cancel);
}

/// <summary>A tag or a commit from the list, or any revision typed in.</summary>
public sealed class PastVersionDialog : Window
{
    private PastVersionChoice? _choice;

    public PastVersionDialog(IReadOnlyList<PastVersionChoice> versions)
    {
        this.Setup(Tr.Get("Past_PickTitle"), 640, "PastBuild.Pick");
        var list = GitListParts.List(versions.Select(v => GitListParts.Row(
            v.IsTag ? string.Format(Tr.Culture, Tr.Get("Past_PickTagFmt"), v.Label) : v.Label, v.Detail, v.Label)), "PastBuild.Pick.Items", 320);
        Avalonia.Automation.AutomationProperties.SetName(list, Tr.Get("Past_PickIntro"));
        var typed = GitDialogParts.Box("", "PastBuild.Pick.Revision", Tr.Get("Past_PickOther"));
        var ok = GitDialogParts.Button(Tr.Get("Past_Build"), "PastBuild.Pick.Ok", isDefault: true);
        var cancel = GitDialogParts.Button(Tr.Get("Common_Cancel"), "PastBuild.Pick.Cancel", isCancel: true);
        void Accept()
        {
            var text = (typed.Text ?? "").Trim();
            _choice = text.Length > 0 ? new PastVersionChoice(text, text, "", false)
                : list.SelectedIndex is var i and >= 0 && i < versions.Count ? versions[i] : null;
            if (_choice is not null) Close();
        }
        void Enable() => ok.IsEnabled = list.SelectedIndex >= 0 || !string.IsNullOrWhiteSpace(typed.Text);
        list.SelectionChanged += (_, _) => Enable();
        typed.TextChanged += (_, _) => Enable();
        list.DoubleTapped += (_, _) => { typed.Text = ""; Accept(); };
        ok.Click += (_, _) => Accept();
        cancel.Click += (_, _) => Close();
        Enable();
        Content = GitDialogParts.Body(
            GitDialogParts.Text(Tr.Get("Past_PickIntro")), list,
            GitDialogParts.Text(Tr.Get("Past_PickOther")), typed,
            GitDialogParts.Buttons(ok, cancel));
        this.CloseOnEscape(Close);
    }

    public async Task<PastVersionChoice?> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _choice;
    }
}

/// <summary>Which of the version's configurations to build.</summary>
public sealed class PastConfigurationDialog : Window
{
    private string? _choice;

    public PastConfigurationDialog(string version, IReadOnlyList<string> configurations, string? preferred)
    {
        this.Setup(Tr.Get("Past_ConfigurationTitle"), 560, "PastBuild.Configuration");
        var list = GitListParts.List(configurations.Select(c =>
        {
            var t = GitDialogParts.Text(c);
            t.FontFamily = GitDialogParts.Mono;
            return t;
        }), "PastBuild.Configuration.Items", 220);
        Avalonia.Automation.AutomationProperties.SetName(list, Tr.Get("Past_ConfigurationTitle"));
        if (preferred is not null) list.SelectedIndex = Math.Max(0, configurations.ToList().IndexOf(preferred));
        var ok = GitDialogParts.Button(Tr.Get("Past_Build"), "PastBuild.Configuration.Ok", isDefault: true);
        var cancel = GitDialogParts.Button(Tr.Get("Common_Cancel"), "PastBuild.Configuration.Cancel", isCancel: true);
        void Accept()
        {
            if (list.SelectedIndex is not (var i and >= 0) || i >= configurations.Count) return;
            _choice = configurations[i];
            Close();
        }
        list.DoubleTapped += (_, _) => Accept();
        ok.Click += (_, _) => Accept();
        cancel.Click += (_, _) => Close();
        Content = GitDialogParts.Body(
            GitDialogParts.Text(string.Format(Tr.Culture, Tr.Get("Past_ConfigurationFmt"), version)), list,
            GitDialogParts.Buttons(ok, cancel));
        this.CloseOnEscape(Close);
    }

    public async Task<string?> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _choice;
    }
}

/// <summary>The commands an old version would run: build without them (the default), run them, or stop.</summary>
public sealed class PastCommandsDialog : Window
{
    private PastCommandsAnswer _answer = PastCommandsAnswer.Cancel;

    public PastCommandsDialog(string version, IReadOnlyList<ProjectCommand> commands)
    {
        this.Setup(Tr.Get("Past_CommandsTitle"), 620, "PastBuild.Commands");
        var list = GitDialogParts.Code(string.Join("\n", commands.Select(c => $"{c.From}:{c.Line}  {c.Text}")),
            "PastBuild.Commands.List", Tr.Get("Past_CommandsTitle"), 180, readOnly: true);
        Button Answer(string label, string id, PastCommandsAnswer answer, bool isDefault = false, bool isCancel = false)
        {
            var b = GitDialogParts.Button(label, id, isDefault, isCancel);
            b.Click += (_, _) => { _answer = answer; Close(); };
            return b;
        }
        Content = GitDialogParts.Body(
            GitDialogParts.Text(string.Format(Tr.Culture, Tr.Get("Past_CommandsFmt"), version)), list,
            GitDialogParts.Text(Tr.Get("Past_CommandsWarning"), "PastBuild.Commands.Warning"),
            GitDialogParts.Buttons(
                Answer(Tr.Get("Past_CommandsWithout"), "PastBuild.Commands.Without", PastCommandsAnswer.BuildWithout, isDefault: true),
                Answer(Tr.Get("Past_CommandsRun"), "PastBuild.Commands.Run", PastCommandsAnswer.Run),
                Answer(Tr.Get("Common_Cancel"), "PastBuild.Commands.Cancel", PastCommandsAnswer.Cancel, isCancel: true)));
        this.CloseOnEscape(Close);
    }

    public async Task<PastCommandsAnswer> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _answer;
    }
}
