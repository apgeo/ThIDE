// Before the first push to a remote: can anyone read it without signing in? Cave locations are
// sensitive, and a public repository publishes the entrance coordinates.
//
// The check asks the remote's smart-HTTP endpoint (info/refs?service=git-upload-pack) with no
// credentials at all, the way an anonymous git clone starts. 200 with a git answer means anyone can
// read it; 401, 403 or 404 means not without signing in; anything else (no network, a proxy, an
// unknown answer) means "cannot tell", and the caller asks again next time. For an SSH remote on a
// well-known hosting service, the https address of the same repository is checked. A git:// remote is
// anonymous by design; a local path or file:// is not public. This is best effort, and the warning
// says so.

using System.Net;
using System.Text.RegularExpressions;

namespace Therion.Vcs;

public interface IPublicRemoteProbe
{
    /// <summary>True: readable without signing in; false: not; null: could not tell.</summary>
    Task<bool?> IsReadableAnonymouslyAsync(string remoteUrl, CancellationToken ct);
}

public sealed class PublicRemoteProbe : IPublicRemoteProbe, IDisposable
{
    /// <summary>Hosting services whose SSH addresses have an https twin at the same path.</summary>
    public static readonly IReadOnlyList<string> KnownHosts =
        ["github.com", "gitlab.com", "bitbucket.org", "codeberg.org", "gitea.com"];

    private readonly HttpClient _http;

    /// <param name="handler">The HTTP stack (tests pass a fake; no request ever leaves a test).</param>
    public PublicRemoteProbe(HttpMessageHandler? handler = null, TimeSpan? timeout = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = timeout ?? TimeSpan.FromSeconds(15);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("git/2.0");
    }

    public void Dispose() => _http.Dispose();

    public async Task<bool?> IsReadableAnonymouslyAsync(string remoteUrl, CancellationToken ct)
    {
        switch (GitUrl.Classify(remoteUrl))
        {
            case GitUrlKind.Local: return false;
            case GitUrlKind.GitDaemon: return true;
        }
        if (ProbeUri(remoteUrl) is not { } uri) return null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            return response.StatusCode switch
            {
                HttpStatusCode.OK => LooksLikeGit(response),
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound => false,
                _ => null,
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>A git answer (smart or dumb HTTP), not a sign-in page someone redirected to.</summary>
    private static bool? LooksLikeGit(HttpResponseMessage response)
    {
        var type = response.Content.Headers.ContentType?.MediaType;
        if (type == "application/x-git-upload-pack-advertisement") return true;
        if (type == "text/plain") return true;   // dumb HTTP: the refs as text
        return null;
    }

    /// <summary>
    /// The address to ask: the remote's own for http(s), the https twin for SSH on a known host,
    /// null otherwise. User names and passwords written into the address are left out.
    /// </summary>
    public static Uri? ProbeUri(string remoteUrl)
    {
        string? https = null;
        switch (GitUrl.Classify(remoteUrl))
        {
            case GitUrlKind.Http:
                https = remoteUrl.Trim();
                break;
            case GitUrlKind.Ssh:
                if (GitUrl.SshHostAndPath(remoteUrl) is { } hp && KnownHosts.Contains(hp.Host, StringComparer.OrdinalIgnoreCase))
                    https = "https://" + hp.Host.ToLowerInvariant() + "/" + hp.Path.TrimStart('/');
                break;
        }
        if (https is null || !Uri.TryCreate(https, UriKind.Absolute, out var uri)) return null;
        var b = new UriBuilder(uri) { UserName = "", Password = "", Query = "service=git-upload-pack", Fragment = "" };
        b.Path = b.Path.TrimEnd('/') + "/info/refs";
        return b.Uri;
    }
}

public enum GitUrlKind { Invalid, Local, Http, Ssh, GitDaemon }

/// <summary>What ThIDE accepts as a clone source or remote address, and what kind each is.</summary>
public static class GitUrl
{
    // scp-like "user@host:path" (no scheme); a single letter before ':' is a Windows drive.
    private static readonly Regex ScpLike = new(@"^(?:[^@/\s]+@)?(?<host>[^:/\s]{2,}):(?<path>.*)$", RegexOptions.CultureInvariant);

    public static GitUrlKind Classify(string url)
    {
        if (Validate(url) is not null) return GitUrlKind.Invalid;
        var u = url.Trim();
        if (u.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || u.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return GitUrlKind.Http;
        if (u.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase) || u.StartsWith("git+ssh://", StringComparison.OrdinalIgnoreCase)
            || u.StartsWith("ssh+git://", StringComparison.OrdinalIgnoreCase)) return GitUrlKind.Ssh;
        if (u.StartsWith("git://", StringComparison.OrdinalIgnoreCase)) return GitUrlKind.GitDaemon;
        if (u.StartsWith("file://", StringComparison.OrdinalIgnoreCase)) return GitUrlKind.Local;
        if (!u.Contains("://", StringComparison.Ordinal) && ScpLike.IsMatch(u) && !LooksLikeLocalPath(u)) return GitUrlKind.Ssh;
        return GitUrlKind.Local;
    }

    private static bool LooksLikeLocalPath(string u) =>
        u.StartsWith('/') || u.StartsWith('.') || u.StartsWith('~') || u.StartsWith(@"\\", StringComparison.Ordinal)
        || (u.Length >= 2 && char.IsLetter(u[0]) && u[1] == ':')
        // git itself reads "a/b:c" (a slash before the first colon) as a path.
        || (u.IndexOf('/') is var slash and >= 0 && slash < u.IndexOf(':'));

    /// <summary>Why <paramref name="url"/> cannot be used, or null when it can.</summary>
    public static GitUrlProblem? Validate(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return GitUrlProblem.Empty;
        var u = url.Trim();
        if (u.StartsWith('-')) return GitUrlProblem.LooksLikeOption;
        if (u.Any(char.IsControl)) return GitUrlProblem.ControlCharacters;
        // "<transport>::<address>" runs a remote helper: ext:: runs any command, fd:: uses inherited
        // file descriptors. Refused here as well as by GIT_ALLOW_PROTOCOL.
        var colons = u.IndexOf("::", StringComparison.Ordinal);
        if (colons > 0 && !u[..colons].Contains('/') && !u[..colons].Contains('\\')) return GitUrlProblem.TransportNotAllowed;
        return null;
    }

    /// <summary>Plain http: passwords and tokens travel unencrypted.</summary>
    public static bool IsPlainHttp(string url) => url.Trim().StartsWith("http://", StringComparison.OrdinalIgnoreCase);

    /// <summary>The host and path of an SSH address (ssh:// or scp-like), or null.</summary>
    public static (string Host, string Path)? SshHostAndPath(string url)
    {
        var u = url.Trim();
        var scheme = u.IndexOf("://", StringComparison.Ordinal);
        if (scheme > 0)
        {
            if (!Uri.TryCreate("ssh" + u[scheme..], UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host)) return null;
            return (uri.Host, uri.AbsolutePath);
        }
        var m = ScpLike.Match(u);
        return m.Success ? (m.Groups["host"].Value, m.Groups["path"].Value) : null;
    }

    /// <summary>The folder name a clone of <paramref name="url"/> gets by default ("cave" for ".../cave.git").</summary>
    public static string DefaultFolderName(string url)
    {
        var u = url.Trim().TrimEnd('/', '\\');
        if (u.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) u = u[..^4];
        var cut = u.LastIndexOfAny(['/', '\\', ':']);
        var name = cut >= 0 ? u[(cut + 1)..] : u;
        foreach (var bad in Path.GetInvalidFileNameChars()) name = name.Replace(bad, '_');
        return string.IsNullOrWhiteSpace(name) || name is "." or ".." ? "project" : name;
    }
}

public enum GitUrlProblem
{
    Empty,
    /// <summary>Starts with "-": git would read it as an option.</summary>
    LooksLikeOption,
    ControlCharacters,
    /// <summary>A "transport::address" form (ext::, fd:: …).</summary>
    TransportNotAllowed,
}
