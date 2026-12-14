// Preferences ▸ Git ▸ SSH key: make an ed25519 key with a passphrase (never over an existing file),
// show and copy its public key, open the page where GitHub, GitLab or a Forgejo server takes it, and
// test a connection with ssh -T. The passphrase reaches ssh-keygen through the askpass helper, never
// on a command line (see Therion.Vcs.SshKeys).

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Therion.Vcs;
using ThIDE.Resources;
using ThIDE.Services;

namespace ThIDE.ViewModels;

/// <summary>A hosting service's page for SSH keys.</summary>
public sealed record SshKeyPage(string Name, string Url);

public sealed partial class GitPreferencesViewModel
{
    private readonly IAskpassBridge? _askpass;

    [ObservableProperty] private string _sshKeyPath = "";
    [ObservableProperty] private string _sshPassphrase = "";
    [ObservableProperty] private string _sshPassphraseAgain = "";
    /// <summary>The public key of the key at <see cref="SshKeyPath"/> (empty when there is none).</summary>
    [ObservableProperty] private string _sshPublicKey = "";
    [ObservableProperty] private bool _hasSshPublicKey;
    [ObservableProperty] private string _sshKeyNote = "";
    [ObservableProperty] private bool _sshBusy;
    /// <summary>A Forgejo or Gitea server's address, for its SSH key page.</summary>
    [ObservableProperty] private string _sshForgejoServer = "";
    /// <summary>The host to test: [user@]host[:port] (the user defaults to git).</summary>
    [ObservableProperty] private string _sshTestHost = "";
    [ObservableProperty] private string _sshTestResult = "";

    public IReadOnlyList<SshKeyPage> SshKeyPages { get; } = BuildKeyPages();

    /// <summary>Asks before a key without a passphrase is made (set by the window; without it such a
    /// key is not made).</summary>
    public Func<string, Task<bool>>? ConfirmNoPassphrase { get; set; }

    /// <summary>The thide-askpass program that hands ssh-keygen the passphrase (tests point elsewhere).</summary>
    internal string AskpassHelperPath { get; set; } = Path.Combine(AppContext.BaseDirectory, AskpassSetup.HelperFileName);

    /// <summary>Finds ssh-keygen and ssh (tests point elsewhere).</summary>
    internal Func<string, string?, string?> FindTool { get; set; } = SshKeys.FindTool;

    private static List<SshKeyPage> BuildKeyPages()
    {
        var pages = new List<SshKeyPage>();
        foreach (var (name, url) in SshKeys.KeyPages) pages.Add(new SshKeyPage(name, url));
        return pages;
    }

    partial void OnSshKeyPathChanged(string value) => ReadSshKey();

    /// <summary>Reads the public key beside the private key at <see cref="SshKeyPath"/>.</summary>
    public void ReadSshKey()
    {
        string? key = null;
        try { key = string.IsNullOrWhiteSpace(SshKeyPath) ? null : SshKeys.ReadPublicKey(Path.GetFullPath(SshKeyPath.Trim())); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException) { key = null; }
        SshPublicKey = key ?? "";
        HasSshPublicKey = SshPublicKey.Length > 0;
        if (!SshBusy) SshKeyNote = Tr.Get(HasSshPublicKey ? "Pref_Ssh_KeyThere" : "Pref_Ssh_NoKey");
    }

    /// <summary>The SSH key page of the Forgejo server typed in, or null when it is not a web address.</summary>
    public string? ForgejoKeyPage()
    {
        var text = SshForgejoServer.Trim();
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" && uri.Host.Length > 0
            ? SshKeys.ForgejoKeyPage(uri.GetLeftPart(UriPartial.Path)) : null;
    }

    [RelayCommand]
    private async Task CreateSshKey()
    {
        if (SshBusy) return;
        var path = SshKeyPath.Trim();
        if (path.Length == 0) { SshKeyNote = Tr.Get("Pref_Ssh_NoPath"); return; }
        if (!string.Equals(SshPassphrase, SshPassphraseAgain, StringComparison.Ordinal))
        {
            SshKeyNote = Tr.Get("Pref_Ssh_PassphraseMismatch");
            return;
        }
        if (SshPassphrase.Length == 0
            && (ConfirmNoPassphrase is null || !await ConfirmNoPassphrase(Tr.Get("Pref_Ssh_NoPassphraseConfirm")).ConfigureAwait(true)))
            return;

        SshBusy = true;
        SshKeyNote = Tr.Get("Pref_Ssh_Creating");
        try
        {
            var keygen = FindTool("ssh-keygen", await GitPathAsync().ConfigureAwait(true));
            var comment = UserEmail.Trim().Length > 0 ? UserEmail.Trim() : Environment.UserName + "@" + Environment.MachineName;
            var result = await SshKeys.CreateAsync(keygen, AskpassHelperPath, path, SshPassphrase, comment).ConfigureAwait(true);
            SshBusy = false;
            ReadSshKey();
            SshKeyNote = result.Outcome switch
            {
                SshKeyOutcome.Created => Tr.Get("Pref_Ssh_Created"),
                SshKeyOutcome.Exists => Tr.Get("Pref_Ssh_Exists"),
                SshKeyOutcome.ToolMissing => Tr.Get("Pref_Ssh_NoKeygen"),
                SshKeyOutcome.PassphraseNotTaken => Tr.Get("Pref_Ssh_PassphraseNotTaken"),
                _ => string.Format(Tr.Get("Pref_Ssh_FailedFmt"), result.Message),
            };
            if (result.Outcome == SshKeyOutcome.Created) SshPassphrase = SshPassphraseAgain = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            SshKeyNote = string.Format(Tr.Get("Pref_Ssh_FailedFmt"), ex.Message);
        }
        finally { SshBusy = false; }
    }

    [RelayCommand]
    private async Task TestSsh()
    {
        if (SshBusy) return;
        if (SshKeys.ParseTarget(SshTestHost) is not { } target)
        {
            SshTestResult = Tr.Get("Pref_Ssh_BadHost");
            return;
        }
        var ssh = FindTool("ssh", await GitPathAsync().ConfigureAwait(true));
        if (ssh is null)
        {
            SshTestResult = Tr.Get("Pref_Ssh_NoSsh");
            return;
        }
        SshBusy = true;
        SshTestResult = string.Format(Tr.Get("Pref_Ssh_TestingFmt"), target.Target);
        try
        {
            var r = await SshKeys.TestAsync(ssh, target.Target, target.Port, _askpass?.Setup).ConfigureAwait(true);
            SshTestResult = r.SignInCancelled ? Tr.Get("Pref_Ssh_TestCancelled")
                : string.Format(Tr.Get(r.Connected ? "Pref_Ssh_TestOkFmt" : "Pref_Ssh_TestFailedFmt"), r.Output);
        }
        finally { SshBusy = false; }
    }

    private async Task<string?> GitPathAsync()
    {
        if (GitPath.Trim().Length > 0) return GitPath.Trim();
        try { return _git is null ? null : (await _git.GetRunnerAsync().ConfigureAwait(true))?.GitPath; }
        catch { return null; }
    }
}
