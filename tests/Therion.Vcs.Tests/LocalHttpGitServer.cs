// A git server over HTTP on 127.0.0.1 for tests: `git http-backend` behind a tiny CGI bridge, with
// HTTP Basic sign-in required for every request (as a private repository on a hosting service).
// Nothing leaves the machine; the repositories are bare folders the test made.

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Therion.Vcs.Tests;

internal sealed class LocalHttpGitServer : IDisposable
{
    private HttpListener _listener = new();
    private readonly string _projectRoot;
    private readonly string _git;
    private readonly string _user;
    private readonly string _password;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private int _unauthorized;
    private int _authorized;

    public LocalHttpGitServer(string git, string projectRoot, string user, string password)
    {
        _git = git;
        _projectRoot = projectRoot;
        _user = user;
        _password = password;
        // A free port can be taken by a parallel test between finding it and listening on it: try again.
        for (int attempt = 0; ; attempt++)
        {
            Port = FreePort();
            _listener.Prefixes.Clear();
            _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
            try
            {
                _listener.Start();
                break;
            }
            catch (HttpListenerException) when (attempt < 20)
            {
                _listener.Close();
                _listener = new HttpListener();
            }
        }
        _loop = Task.Run(LoopAsync);
    }

    public int Port { get; private set; }
    public string Url(string repo) => $"http://127.0.0.1:{Port}/{repo}";
    /// <summary>Requests answered 401 (no or wrong sign-in).</summary>
    public int Unauthorized => Volatile.Read(ref _unauthorized);
    public int Authorized => Volatile.Read(ref _authorized);

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
            catch (Exception) { return; }
            _ = Task.Run(() => ServeAsync(ctx));
        }
    }

    private bool SignedIn(HttpListenerRequest request)
    {
        var header = request.Headers["Authorization"];
        if (header is null || !header.StartsWith("Basic ", StringComparison.Ordinal)) return false;
        string decoded;
        try { decoded = Encoding.UTF8.GetString(Convert.FromBase64String(header[6..].Trim())); }
        catch (FormatException) { return false; }
        return decoded == _user + ":" + _password;
    }

    private async Task ServeAsync(HttpListenerContext ctx)
    {
        try
        {
            if (!SignedIn(ctx.Request))
            {
                Interlocked.Increment(ref _unauthorized);
                ctx.Response.StatusCode = 401;
                ctx.Response.AddHeader("WWW-Authenticate", "Basic realm=\"test\"");
                ctx.Response.Close();
                return;
            }
            Interlocked.Increment(ref _authorized);
            var psi = new ProcessStartInfo(_git)
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                UseShellExecute = false, CreateNoWindow = true,
            };
            psi.ArgumentList.Add("http-backend");
            psi.Environment["GIT_PROJECT_ROOT"] = _projectRoot;
            psi.Environment["GIT_HTTP_EXPORT_ALL"] = "1";
            psi.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            psi.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            psi.Environment["REQUEST_METHOD"] = ctx.Request.HttpMethod;
            psi.Environment["PATH_INFO"] = Uri.UnescapeDataString(ctx.Request.Url!.AbsolutePath);
            psi.Environment["QUERY_STRING"] = ctx.Request.Url.Query.TrimStart('?');
            psi.Environment["CONTENT_TYPE"] = ctx.Request.ContentType ?? "";
            psi.Environment["REMOTE_USER"] = _user;
            psi.Environment["REMOTE_ADDR"] = "127.0.0.1";
            if (ctx.Request.Headers["Content-Encoding"] is { } enc) psi.Environment["HTTP_CONTENT_ENCODING"] = enc;
            if (ctx.Request.Headers["Git-Protocol"] is { } proto) psi.Environment["GIT_PROTOCOL"] = proto;
            using var p = Process.Start(psi)!;
            var stderr = p.StandardError.ReadToEndAsync();
            await ctx.Request.InputStream.CopyToAsync(p.StandardInput.BaseStream).ConfigureAwait(false);
            p.StandardInput.Close();
            using var output = new MemoryStream();
            await p.StandardOutput.BaseStream.CopyToAsync(output).ConfigureAwait(false);
            await p.WaitForExitAsync().ConfigureAwait(false);
            _ = await stderr.ConfigureAwait(false);
            WriteCgi(ctx.Response, output.ToArray());
        }
        catch (Exception)
        {
            try { ctx.Response.StatusCode = 500; ctx.Response.Close(); } catch { /* gone */ }
        }
    }

    private static void WriteCgi(HttpListenerResponse response, byte[] cgi)
    {
        int end = -1, skip = 0;
        for (int i = 0; i + 1 < cgi.Length; i++)
        {
            if (cgi[i] == '\n' && cgi[i + 1] == '\n') { end = i; skip = 2; break; }
            if (i + 3 < cgi.Length && cgi[i] == '\r' && cgi[i + 1] == '\n' && cgi[i + 2] == '\r' && cgi[i + 3] == '\n') { end = i; skip = 4; break; }
        }
        if (end < 0) { response.StatusCode = 500; response.Close(); return; }
        foreach (var line in Encoding.ASCII.GetString(cgi, 0, end).Replace("\r", "").Split('\n'))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var name = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (name.Equals("Status", StringComparison.OrdinalIgnoreCase)) response.StatusCode = int.Parse(value.Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture);
            else if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) response.ContentType = value;
            else if (!name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) response.AddHeader(name, value);
        }
        var body = cgi.AsSpan(end + skip).ToArray();
        response.ContentLength64 = body.Length;
        response.OutputStream.Write(body);
        response.Close();
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener.Stop(); _listener.Close(); } catch { /* stopping */ }
        try { _loop.Wait(TimeSpan.FromSeconds(2)); } catch { /* stopping */ }
    }
}
