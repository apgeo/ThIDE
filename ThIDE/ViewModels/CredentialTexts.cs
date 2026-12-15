// The words about where git keeps sign-ins: one line per credential helper (what it is, where it keeps
// passwords and tokens), the help behind the "?" buttons of the sign-in window and Settings ▸ Git (which
// helper is set, where it stores, how to remove a sign-in, where SSH keys are), and what the sign-in
// window offers to remember with. The facts come from Therion.Vcs.GitCredentialHelpers.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Therion.Vcs;
using ThIDE.Resources;

namespace ThIDE.ViewModels;

public static class CredentialTexts
{
    /// <summary>Where one helper keeps sign-ins, in a sentence part: "the macOS keychain (Keychain Access)".</summary>
    public static string Storage(CredentialHelperEntry entry) => Storage(entry.Value);

    public static string Storage(string helper)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return GitCredentialHelpers.StorageOf(helper) switch
        {
            CredentialStorage.CredentialManager => Tr.Get(OperatingSystem.IsWindows() ? "Git_Cred_Store_GcmWindows"
                : OperatingSystem.IsMacOS() ? "Git_Cred_Store_GcmMac" : "Git_Cred_Store_GcmLinux"),
            CredentialStorage.WindowsCredentialManager => Tr.Get("Git_Cred_Store_Wincred"),
            CredentialStorage.MacKeychain => Tr.Get("Git_Cred_Store_Keychain"),
            CredentialStorage.SecretService => Tr.Get("Git_Cred_Store_Libsecret"),
            CredentialStorage.Memory => CacheText(GitCredentialHelpers.CacheTimeout(helper)),
            CredentialStorage.PlainTextFile => string.Format(Tr.Get("Git_Cred_Store_PlainFmt"), GitCredentialHelpers.StoreFile(helper, home)),
            CredentialStorage.OtherProgram => string.Format(Tr.Get("Git_Cred_Store_ProgramFmt"), helper.TrimStart('!').Trim()),
            _ => string.Format(Tr.Get("Git_Cred_Store_UnknownFmt"), GitCredentialHelpers.NameOf(helper)),
        };
    }

    /// <summary>git's memory, for how long: in minutes up to two hours, in hours beyond.</summary>
    internal static string CacheText(TimeSpan timeout) => timeout.TotalMinutes < 120
        ? string.Format(Tr.Get("Git_Cred_Store_CacheFmt"), Math.Max(1, (int)Math.Round(timeout.TotalMinutes)))
        : string.Format(Tr.Get("Git_Cred_Store_CacheHoursFmt"), (int)Math.Round(timeout.TotalHours));

    /// <summary>How to remove a sign-in kept by one helper.</summary>
    public static string Removal(string helper) => GitCredentialHelpers.StorageOf(helper) switch
    {
        CredentialStorage.CredentialManager => Tr.Get(OperatingSystem.IsWindows() ? "Git_Cred_Remove_Wincred" : OperatingSystem.IsMacOS() ? "Git_Cred_Remove_Keychain" : "Git_Cred_Remove_Gcm"),
        CredentialStorage.WindowsCredentialManager => Tr.Get("Git_Cred_Remove_Wincred"),
        CredentialStorage.MacKeychain => Tr.Get("Git_Cred_Remove_Keychain"),
        CredentialStorage.SecretService => Tr.Get("Git_Cred_Remove_Libsecret"),
        CredentialStorage.Memory => Tr.Get("Git_Cred_Remove_Cache"),
        CredentialStorage.PlainTextFile => Tr.Get("Git_Cred_Remove_Plain"),
        _ => Tr.Get("Git_Cred_Remove_Other"),
    };

    /// <summary>One line per helper git asks, in order ("cache: git's memory only, for 60 minutes…"), or the
    /// sentence that none is set.</summary>
    public static string Summary(IReadOnlyList<CredentialHelperEntry> helpers)
    {
        if (helpers.Count == 0) return Tr.Get("Git_Cred_None");
        var sb = new StringBuilder();
        foreach (var h in helpers)
        {
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(string.Format(Tr.Get("Git_Cred_HelperLineFmt"), h.Name, Storage(h)));
            if (h.UrlPattern is { } url) sb.Append(' ').Append(string.Format(Tr.Get("Git_Cred_OnlyForFmt"), url));
            if (Origin(h.Origin) is { Length: > 0 } where) sb.Append(' ').Append(string.Format(Tr.Get("Git_Cred_SetInFmt"), where));
        }
        return sb.ToString();
    }

    /// <summary>git's "file:/home/ana/.gitconfig" as a path.</summary>
    private static string Origin(string origin) => origin.StartsWith("file:", StringComparison.Ordinal) ? origin["file:".Length..] : origin;

    /// <summary>
    /// The help behind the "?" buttons: ThIDE stores nothing; which helper is set and where it keeps
    /// sign-ins; the warning for a plain-text file; how to remove a sign-in; SSH keys and the agent.
    /// </summary>
    public static string Help(CredentialSetup? setup, string? url = null)
    {
        var sb = new StringBuilder();
        sb.Append(Tr.Get("Git_Cred_Help_Intro")).Append("\n\n");
        var helpers = setup is null ? [] : url is null ? GitCredentialHelpers.Effective(setup.Configured, null) : setup.For(url);
        if (setup is not null) sb.Append(Tr.Get("Git_Cred_Help_Now")).Append('\n').Append(Summary(helpers)).Append("\n\n");
        if (helpers.Any(h => h.Storage == CredentialStorage.PlainTextFile)) sb.Append(Tr.Get("Git_Cred_Help_PlainWarning")).Append("\n\n");
        sb.Append(Tr.Get("Git_Cred_Help_Kinds")).Append('\n');
        foreach (var kind in new[] { "manager", OperatingSystem.IsWindows() ? "wincred" : OperatingSystem.IsMacOS() ? "osxkeychain" : "libsecret", "cache", "store" })
            sb.Append("• ").Append(string.Format(Tr.Get("Git_Cred_HelperLineFmt"), kind, Storage(kind))).Append('\n');
        sb.Append('\n').Append(Tr.Get("Git_Cred_Help_Remove")).Append('\n');
        foreach (var h in helpers.Select(h => h.Value).DefaultIfEmpty(""))
            if (h.Length > 0) sb.Append("• ").Append(GitCredentialHelpers.NameOf(h)).Append(": ").Append(Removal(h)).Append('\n');
        sb.Append("• ").Append(Tr.Get("Git_Cred_Remove_Any")).Append("\n\n");
        var ssh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
        sb.Append(string.Format(Tr.Get("Git_Cred_Help_SshFmt"), ssh));
        return sb.ToString();
    }

    /// <summary>The line under the password in the sign-in window: what happens to the answer.</summary>
    public static string SignInNote(CredentialSetup? setup, string url)
    {
        if (setup is null) return Tr.Get("Git_Askpass_NotStored");
        var helpers = setup.For(url);
        if (helpers.Count == 0) return Tr.Get("Git_SignIn_NoHelper");
        return string.Format(Tr.Get("Git_SignIn_HelperFmt"), Summary(helpers));
    }

    /// <summary>The "remember" choice offered in the sign-in window: the suggested helper, or null when
    /// a helper already applies or none is suitable.</summary>
    public static string? RememberOffer(CredentialSetup? setup, string url) =>
        setup is { Suggested: { } suggested } && setup.For(url).Count == 0
            ? string.Format(Tr.Get("Git_SignIn_RememberFmt"), GitCredentialHelpers.NameOf(suggested), Storage(suggested))
            : null;
}
