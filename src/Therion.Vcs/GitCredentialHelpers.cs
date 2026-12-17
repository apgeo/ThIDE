// Git's credential helpers: which ones the user's git configuration names, where each keeps what it
// remembers, which safe one this computer could use when none is set, and setting one up when the
// user asks. ThIDE itself stores no password or token; a helper does, the same way it would for git
// in a terminal.
//
//   manager (Git Credential Manager)  Windows Credential Manager / macOS keychain / on Linux the store
//                                     GCM is set to (secret service, gpg, cache, or a plain file)
//   wincred                           Windows Credential Manager
//   osxkeychain                       the macOS keychain
//   libsecret                         the Secret Service (GNOME Keyring, KWallet)
//   cache                             git's memory, for a while (15 minutes unless --timeout says)
//   store                             a plain-text file (~/.git-credentials): readable by anyone who
//                                     can read the file — never suggested here

using System.Globalization;
using System.Text;

namespace Therion.Vcs;

/// <summary>Where a credential helper keeps what it remembers.</summary>
public enum CredentialStorage
{
    /// <summary>Not a helper anyone knows: its own documentation says.</summary>
    Unknown,
    /// <summary>Git Credential Manager (its store depends on the system and its settings).</summary>
    CredentialManager,
    WindowsCredentialManager,
    MacKeychain,
    /// <summary>The Secret Service: GNOME Keyring, KWallet.</summary>
    SecretService,
    /// <summary>git's memory, for a limited time; nothing on disk.</summary>
    Memory,
    /// <summary>A plain-text file.</summary>
    PlainTextFile,
    /// <summary>A program's own store (e.g. the GitHub command line).</summary>
    OtherProgram,
}

/// <summary>One <c>credential.helper</c> line of the user's git configuration.</summary>
/// <param name="Origin">Where it is set, as git says (<c>file:/home/ana/.gitconfig</c>).</param>
/// <param name="UrlPattern">For <c>credential.&lt;url&gt;.helper</c>: the address it is for; null for all.</param>
/// <param name="Value">The helper as written (empty resets the list before it).</param>
public sealed record CredentialHelperEntry(string Origin, string? UrlPattern, string Value)
{
    public CredentialStorage Storage => GitCredentialHelpers.StorageOf(Value);
    /// <summary>The helper's name without options: <c>cache</c>, <c>manager</c>, <c>osxkeychain</c>…</summary>
    public string Name => GitCredentialHelpers.NameOf(Value);
}

/// <summary>A credential helper the user chose to set: the value, and where it is written.</summary>
/// <param name="Helper">The <c>credential.helper</c> value, e.g. <c>cache --timeout=172800</c>.</param>
/// <param name="Global">In the user's global git configuration (every repository); false: this repository only.</param>
public sealed record CredentialHelperChoice(string Helper, bool Global);

/// <summary>What git can use to remember sign-ins on this computer.</summary>
/// <param name="Configured">The helpers set now (in the order git asks them).</param>
/// <param name="Suggested">A safe helper to offer when none is set; null when nothing suitable was found.</param>
public sealed record CredentialSetup(IReadOnlyList<CredentialHelperEntry> Configured, string? Suggested)
{
    /// <summary>A helper applies to every address (not only some).</summary>
    public bool HasGeneralHelper => GitCredentialHelpers.Effective(Configured, null).Count > 0;

    /// <summary>The helpers git asks for <paramref name="url"/>, in order.</summary>
    public IReadOnlyList<CredentialHelperEntry> For(string? url) => GitCredentialHelpers.Effective(Configured, url);
}

public static class GitCredentialHelpers
{
    /// <summary>The memory helper suggested on Linux when nothing safer is installed: 48 hours after
    /// the last use, so a sign-in lasts a weekend's work; nothing is written to disk.</summary>
    public const string CacheTwoDays = "cache --timeout=172800";

    /// <summary>The helper's name without options and path: <c>/usr/lib/git-core/git-credential-libsecret</c> → <c>libsecret</c>.</summary>
    public static string NameOf(string value)
    {
        var v = value.Trim();
        if (v.Length == 0) return "";
        if (v.StartsWith('!')) return v;
        var first = FirstWord(v);
        var file = first.Replace('\\', '/');
        file = file[(file.LastIndexOf('/') + 1)..];
        if (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) file = file[..^4];
        if (file.StartsWith("git-credential-", StringComparison.OrdinalIgnoreCase)) file = file["git-credential-".Length..];
        return file;
    }

    private static string FirstWord(string v)
    {
        if (v.StartsWith('"'))
        {
            var end = v.IndexOf('"', 1);
            return end > 0 ? v[1..end] : v.Trim('"');
        }
        // A space escaped with a backslash ("Program\ Files") belongs to the path.
        for (int i = 0; i < v.Length; i++)
            if (v[i] == ' ' && (i == 0 || v[i - 1] != '\\')) return v[..i].Replace("\\ ", " ");
        return v.Replace("\\ ", " ");
    }

    public static CredentialStorage StorageOf(string value)
    {
        var name = NameOf(value).ToLowerInvariant();
        if (value.TrimStart().StartsWith('!')) return CredentialStorage.OtherProgram;
        return name switch
        {
            "manager" or "manager-core" or "credential-manager" or "manager-core.exe" => CredentialStorage.CredentialManager,
            "wincred" => CredentialStorage.WindowsCredentialManager,
            "osxkeychain" => CredentialStorage.MacKeychain,
            "libsecret" or "gnome-keyring" => CredentialStorage.SecretService,
            "cache" => CredentialStorage.Memory,
            "store" => CredentialStorage.PlainTextFile,
            _ => CredentialStorage.Unknown,
        };
    }

    /// <summary>The time a <c>cache</c> helper keeps a sign-in (its --timeout, else git's 900 seconds).</summary>
    public static TimeSpan CacheTimeout(string value)
    {
        var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            string? n = null;
            if (parts[i].StartsWith("--timeout=", StringComparison.Ordinal)) n = parts[i]["--timeout=".Length..];
            else if (parts[i] == "--timeout" && i + 1 < parts.Length) n = parts[i + 1];
            if (n is not null && int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out var s)) return TimeSpan.FromSeconds(s);
        }
        return TimeSpan.FromSeconds(900);
    }

    /// <summary>The file a <c>store</c> helper writes (its --file, else ~/.git-credentials).</summary>
    public static string StoreFile(string value, string home)
    {
        var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].StartsWith("--file=", StringComparison.Ordinal)) return parts[i]["--file=".Length..];
            if (parts[i] == "--file" && i + 1 < parts.Length) return parts[i + 1];
        }
        return Path.Combine(home, ".git-credentials");
    }

    /// <summary>
    /// Reads <c>git config --show-origin -z --get-regexp</c> output for the helper keys: records of
    /// origin NUL key LF value NUL.
    /// </summary>
    public static IReadOnlyList<CredentialHelperEntry> Parse(byte[] output)
    {
        var parts = Encoding.UTF8.GetString(output).Split('\0');
        var list = new List<CredentialHelperEntry>();
        for (int i = 0; i + 1 < parts.Length; i += 2)
        {
            var origin = parts[i];
            var kv = parts[i + 1];
            var nl = kv.IndexOf('\n');
            var key = nl < 0 ? kv : kv[..nl];
            var value = nl < 0 ? "" : kv[(nl + 1)..];
            if (!key.StartsWith("credential.", StringComparison.OrdinalIgnoreCase) || !key.EndsWith(".helper", StringComparison.OrdinalIgnoreCase)) continue;
            var middle = key.Length > "credential.helper".Length ? key["credential.".Length..(key.Length - ".helper".Length)] : "";
            list.Add(new CredentialHelperEntry(origin, middle.Length == 0 ? null : middle, value));
        }
        return list;
    }

    /// <summary>
    /// The helpers git asks for <paramref name="url"/> (null: those for every address), in order: an
    /// empty value drops the ones before it.
    /// </summary>
    public static IReadOnlyList<CredentialHelperEntry> Effective(IReadOnlyList<CredentialHelperEntry> entries, string? url)
    {
        var list = new List<CredentialHelperEntry>();
        foreach (var e in entries)
        {
            if (e.UrlPattern is { } pattern && (url is null || !UrlMatches(pattern, url))) continue;
            if (e.Value.Trim().Length == 0) list.Clear();
            else list.Add(e);
        }
        return list;
    }

    /// <summary>A <c>credential.&lt;url&gt;</c> section applies to <paramref name="url"/>: same scheme and
    /// host, and its path (if any) a prefix of the address's.</summary>
    public static bool UrlMatches(string pattern, string url)
    {
        static (string Scheme, string Host, string Path)? Split(string u)
        {
            var at = u.IndexOf("://", StringComparison.Ordinal);
            if (at < 0) return null;
            var rest = u[(at + 3)..];
            var slash = rest.IndexOf('/');
            var host = slash < 0 ? rest : rest[..slash];
            var userEnd = host.LastIndexOf('@');
            if (userEnd >= 0) host = host[(userEnd + 1)..];
            return (u[..at].ToLowerInvariant(), host.ToLowerInvariant(), slash < 0 ? "" : rest[(slash + 1)..].TrimEnd('/'));
        }
        if (Split(pattern) is not { } p) return false;
        if (Split(url) is not { } u) return false;
        if (p.Scheme != u.Scheme) return false;
        if (p.Host != u.Host && !(p.Host.StartsWith("*.", StringComparison.Ordinal) && u.Host.EndsWith(p.Host[1..], StringComparison.Ordinal))) return false;
        return p.Path.Length == 0 || u.Path == p.Path || u.Path.StartsWith(p.Path + "/", StringComparison.Ordinal);
    }

    /// <summary>
    /// The safe helper to offer when none is set, most preferred first: Git Credential Manager where
    /// it is installed; then the system's own store (wincred on Windows, osxkeychain on macOS, libsecret
    /// on Linux); on Linux without libsecret, git's memory for 48 hours. Never <c>store</c>.
    /// </summary>
    /// <param name="helperInstalled">Whether <c>git-credential-&lt;name&gt;</c> is installed (git's exec-path or PATH).</param>
    public static string? Suggest(Func<string, bool> helperInstalled, bool windows, bool mac)
    {
        if (helperInstalled("manager")) return "manager";
        if (windows) return helperInstalled("wincred") ? "wincred" : null;
        if (mac) return helperInstalled("osxkeychain") ? "osxkeychain" : null;
        if (helperInstalled("libsecret")) return "libsecret";
        return helperInstalled("cache") ? CacheTwoDays : null;
    }

    /// <summary>The helper program for <paramref name="name"/> exists in one of <paramref name="folders"/>.</summary>
    public static bool InstalledIn(string name, IEnumerable<string> folders)
    {
        var file = "git-credential-" + name + (OperatingSystem.IsWindows() ? ".exe" : "");
        foreach (var dir in folders)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Path.IsPathFullyQualified(dir)) continue;
            try { if (File.Exists(Path.Combine(dir, file))) return true; }
            catch (Exception ex) when (ex is ArgumentException or IOException) { }
        }
        return false;
    }

    /// <summary>
    /// The folders a credential helper program may be in: git's exec path; the <c>bin</c> folder of the
    /// prefix it belongs to (<c>&lt;exec-path&gt;/../../bin</c>: where Git for Windows keeps Git Credential
    /// Manager, whatever its layout is called — mingw64, ucrt64, clangarm64); the folders of
    /// <paramref name="pathVariable"/>; and on Windows the mingw64 folders beside the git program (older
    /// Git for Windows and MinGit).
    /// </summary>
    public static IReadOnlyList<string> HelperFolders(string? execPath, string? pathVariable, string gitPath, bool windows)
    {
        var folders = new List<string>();
        if (!string.IsNullOrWhiteSpace(execPath) && Path.IsPathFullyQualified(execPath))
        {
            folders.Add(execPath);
            try { folders.Add(Path.GetFullPath(Path.Combine(execPath, "..", "..", "bin"))); }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { }
        }
        folders.AddRange((pathVariable ?? "").Split(Path.PathSeparator));
        if (windows && Path.GetDirectoryName(Path.GetDirectoryName(gitPath)) is { } gitRoot)
        {
            // Git for Windows: GCM lives in mingw64\bin (newer) or mingw64\libexec\git-core.
            folders.Add(Path.Combine(gitRoot, "mingw64", "bin"));
            folders.Add(Path.Combine(gitRoot, "mingw64", "libexec", "git-core"));
        }
        return folders;
    }

    // ---- running git ----------------------------------------------------------------------------

    internal static readonly string[] ReadArgs = ["config", "--show-origin", "-z", "--get-regexp", @"^credential\..*helper$"];

    /// <summary>
    /// The helpers the user's git configuration names (system, global, and — when
    /// <paramref name="repo"/> is given — that repository's), and the helper to suggest.
    /// </summary>
    public static async Task<CredentialSetup> ReadAsync(GitRunner runner, GitRepository? repo, CancellationToken ct = default)
    {
        var read = repo is null
            ? await runner.RunOutsideRepositoryAsync(ReadArgs, GitRunOptions.Local, ct).ConfigureAwait(false)
            : await runner.RunAsync(repo.Folder, ReadArgs, background: true, ct).ConfigureAwait(false);
        var entries = read.Succeeded ? Parse(read.Output) : [];   // exit 1: none set
        var execPath = await runner.RunOutsideRepositoryAsync(["--exec-path"], GitRunOptions.Local, ct).ConfigureAwait(false);
        var folders = HelperFolders(execPath.Succeeded ? execPath.OutputText.Trim() : null,
            Environment.GetEnvironmentVariable("PATH"), runner.GitPath, OperatingSystem.IsWindows());
        var suggested = Suggest(name => InstalledIn(name, folders), OperatingSystem.IsWindows(), OperatingSystem.IsMacOS());
        return new CredentialSetup(entries, suggested);
    }

    /// <summary>Sets <c>credential.helper</c> in the user's global configuration or in <paramref name="repo"/>'s.</summary>
    public static async Task<GitOpResult> ConfigureAsync(GitRunner runner, GitRepository? repo, CredentialHelperChoice choice, CancellationToken ct = default)
    {
        if (choice.Helper.Trim().Length == 0 || StorageOf(choice.Helper) == CredentialStorage.PlainTextFile)
            throw new ArgumentException("Not a helper ThIDE sets up.", nameof(choice));
        GitResult r;
        if (choice.Global || repo is null)
            r = await runner.RunOutsideRepositoryAsync(["config", "--global", "credential.helper", choice.Helper.Trim()], GitRunOptions.Local, ct).ConfigureAwait(false);
        else
            r = await runner.RunAsync(repo.Folder, ["config", "--local", "credential.helper", choice.Helper.Trim()], GitRunOptions.Local, ct).ConfigureAwait(false);
        return GitOpResult.From(r);
    }

    /// <summary>The credential description git reads on standard input (<c>git credential</c>).</summary>
    public static string Describe(string url, string? userName = null, string? password = null)
    {
        var sb = new StringBuilder();
        var at = url.IndexOf("://", StringComparison.Ordinal);
        if (at < 0) throw new ArgumentException("Not an address with a scheme.", nameof(url));
        var (plain, user) = AskpassSession.StripUser(url);
        var rest = plain[(at + 3)..];
        var slash = rest.IndexOf('/');
        sb.Append("protocol=").Append(url[..at]).Append('\n');
        sb.Append("host=").Append(slash < 0 ? rest : rest[..slash]).Append('\n');
        if (slash >= 0 && rest.Length > slash + 1) sb.Append("path=").Append(rest[(slash + 1)..]).Append('\n');
        if ((userName ?? user) is { Length: > 0 } u) sb.Append("username=").Append(u).Append('\n');
        if (password is { Length: > 0 }) sb.Append("password=").Append(password).Append('\n');
        sb.Append('\n');
        if (sb.ToString().Contains('\0')) throw new ArgumentException("A credential cannot hold NUL.");
        return sb.ToString();
    }

    /// <summary>Hands a sign-in that worked to the configured helpers (<c>git credential approve</c>),
    /// so they remember it. ThIDE keeps nothing.</summary>
    public static async Task<GitOpResult> ApproveAsync(GitRunner runner, GitRepository? repo, string url, string userName, string password, CancellationToken ct = default)
    {
        var r = await runner.RunWithInputAsync(repo?.Folder, ["credential", "approve"], Describe(url, userName, password), ct).ConfigureAwait(false);
        return GitOpResult.From(r);
    }

    /// <summary>Makes every configured helper forget the sign-in for <paramref name="url"/>
    /// (<c>git credential reject</c>).</summary>
    public static async Task<GitOpResult> ForgetAsync(GitRunner runner, GitRepository? repo, string url, CancellationToken ct = default)
    {
        var r = await runner.RunWithInputAsync(repo?.Folder, ["credential", "reject"], Describe(url), ct).ConfigureAwait(false);
        return GitOpResult.From(r);
    }
}
