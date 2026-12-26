using System;
using System.Linq;
using Avalonia.Automation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using ThIDE.ViewModels;

namespace ThIDE.Views;

public partial class PreferencesWindow : Window
{
    public PreferencesWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnGesturePreviewKeyDown, RoutingStrategies.Tunnel);
        // Reset all to defaults asks first, over this window.
        DataContextChanged += (_, _) =>
        {
            if (DataContext is PreferencesViewModel { Keyboard: { } kb })
                kb.Confirm = question => new ConfirmDialog(ThIDE.Resources.Tr.Get("Pref_ResetAll"), question,
                    ThIDE.Resources.Tr.Get("Kb_ResetAllConfirmOk")).ShowAsync(this);
            if (DataContext is PreferencesViewModel { Git: { } git })
            {
                git.ConfirmNoPassphrase = question => new ConfirmDialog(ThIDE.Resources.Tr.Get("Pref_Ssh"), question,
                    ThIDE.Resources.Tr.Get("Pref_Ssh_NoPassphraseOk")).ShowAsync(this);
                git.PreviewServerMaps = plan => new ServerMapsPreviewDialog(plan).ShowAsync(this);
                git.PickLogFile = PickLogFileAsync;
                git.ConfirmRemoveServerMaps = question => new ConfirmDialog(ThIDE.Resources.Tr.Get("Pref_Git_ServerMaps_Title"), question,
                    ThIDE.Resources.Tr.Get("Pref_Git_ServerMaps_RemoveOk")).ShowAsync(this);
            }
            if (DataContext is PreferencesViewModel { LocalHistory: { } lh })
                lh.Confirm = (message, ok) => new ConfirmDialog(ThIDE.Resources.Tr.Get("Pref_LocalHistory_Delete"), message, ok).ShowAsync(this);
            // Installing an untested Mapiah warns first, over this window.
            if (DataContext is PreferencesViewModel { ExternalTools.MapiahUpdates: { } mu })
                mu.Confirm = (title, message, ok) => new ConfirmDialog(title, message, ok).ShowAsync(this);
            if (DataContext is PreferencesViewModel { ExternalTools.TherionUpdates: { } tu })
                tu.Confirm = (title, message, ok) => new ConfirmDialog(title, message, ok).ShowAsync(this);
        };
        Closed += (_, _) =>
        {
            (DataContext as PreferencesViewModel)?.Detach();
            if (DataContext is PreferencesViewModel { Keyboard: { } kb }) kb.Confirm = null;
            if (DataContext is PreferencesViewModel { Git: { } git })
            {
                git.ConfirmNoPassphrase = null;
                git.PreviewServerMaps = null;
                git.PickLogFile = null;
                git.ConfirmRemoveServerMaps = null;
            }
            if (DataContext is PreferencesViewModel { LocalHistory: { } lh }) lh.Confirm = null;
            if (DataContext is PreferencesViewModel { ExternalTools.MapiahUpdates: { } mu }) mu.Confirm = null;
            if (DataContext is PreferencesViewModel { ExternalTools.TherionUpdates: { } tu }) tu.Confirm = null;
        };
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    // The Git log file: a save picker, starting in the folder of the current file.
    private System.Threading.Tasks.Task<string?> PickLogFileAsync(string current) =>
        new AvaloniaStoragePicker(this).PickSaveFileAsync(ThIDE.Resources.Tr.Get("Pref_Git_LogFile"),
            System.IO.Path.GetFileName(current), System.IO.Path.GetDirectoryName(current));

    // Once shown, shrink the window to fit the screen it opened on (height first) so its default
    // size never runs off the monitor. The XAML default height is intentionally generous (so the
    // taller sections don't need a scrollbar); this only ever shrinks, never grows, that default.
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        this.ClampToWorkArea();
        // Opened at one setting (such as the compare program): show it and put the focus there.
        if (DataContext is PreferencesViewModel { FocusTarget: { Length: > 0 } target })
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                var control = this.GetVisualDescendants().OfType<Control>()
                    .FirstOrDefault(c => AutomationProperties.GetAutomationId(c) == target);
                if (control is null) return;
                control.BringIntoView();
                control.Focus();
            }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    // Esc closes the window (Cancel). A child that consumes Esc first — e.g. the gesture-capture
    // field, which uses it to clear a binding — marks the event Handled, so it won't close then.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !e.Handled)
        {
            Close();
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    private void OnOk(object? sender, RoutedEventArgs e)
    {
        (DataContext as PreferencesViewModel)?.Apply();
        Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();

    // SSH key helper: copy the public key; open a hosting service's page for SSH keys.
    private async void OnCopySshPublicKey(object? sender, RoutedEventArgs e)
    {
        if (DataContext is PreferencesViewModel { Git.SshPublicKey: { Length: > 0 } key } && Clipboard is { } cb)
            await cb.SetTextAsync(key);
    }

    private void OnOpenSshKeyPage(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is SshKeyPage page) OpenUrl(page.Url);
    }

    private void OnOpenForgejoKeyPage(object? sender, RoutedEventArgs e)
    {
        if (DataContext is PreferencesViewModel { Git: { } git } && git.ForgejoKeyPage() is { } url) OpenUrl(url);
    }

    private async void OpenUrl(string url)
    {
        try { if (Launcher is { } launcher) await launcher.LaunchUriAsync(new Uri(url)); }
        catch (Exception ex) when (ex is UriFormatException or InvalidOperationException) { /* nothing to open */ }
    }

    // Keyboard-shortcut capture (#11): pressing a chord in a gesture field records it as the
    // new gesture for that command, instead of forcing the user to type gesture text by hand.
    // Handled on the tunnel pass, before the DataGrid, the TextBox or the window's Esc-closes-Cancel
    // see the key: Esc in a capture field clears the field and must never close Settings.
    private void OnGesturePreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<TextBox>(includeSelf: true) is not { DataContext: KeyboardShortcutRow row } box
            || !box.Classes.Contains("gestureCapture")) return;

        // Ignore lone modifier presses — wait for the actual key in the chord.
        if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.System)
        {
            e.Handled = true;
            return;
        }

        // Escape clears the capture box; Back/Delete also clears.
        if (e.Key is Key.Escape or Key.Back or Key.Delete && e.KeyModifiers == KeyModifiers.None)
        {
            row.Capture(string.Empty);
            e.Handled = true;
            return;
        }

        row.Capture(new KeyGesture(e.Key, e.KeyModifiers).ToString());
        e.Handled = true;
    }
}
