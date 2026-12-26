// The HTTP side of the managed tool updates (Mapiah, Therion): GitHub API requests, and downloading a
// release file with its size and SHA-256 checked before anything uses it.

using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Therion.Build.Mapiah;

internal static class ReleaseDownload
{
    /// <param name="github">Adds the headers of GitHub's REST API (which also refuses requests without a User-Agent).</param>
    public static async Task<string> GetStringAsync(HttpClient http, string url, bool github, string userAgent, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.Add(new ProductInfoHeaderValue(userAgent, null));
        if (github)
        {
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            req.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        using var resp = await http.SendAsync(req, cts.Token).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
    }

    /// <summary>Downloads <paramref name="asset"/> into <paramref name="folder"/> and checks its size and
    /// SHA-256. Returns the file; throws <see cref="InvalidDataException"/> on a mismatch.</summary>
    /// <param name="timeout">A whole-download limit, so a stalled connection cannot hold the install open for ever.</param>
    public static async Task<string> FetchAsync(HttpClient http, MapiahReleaseAsset asset, string expectedSha256,
        string folder, string userAgent, TimeSpan timeout, IProgress<MapiahDownloadProgress>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var name = Path.GetFileName(asset.Name);   // never a path from the feed
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("The release file has no name.");
        var target = Path.Combine(folder, name);
        var partial = target + ".part";
        using var req = new HttpRequestMessage(HttpMethod.Get, asset.Url);
        req.Headers.UserAgent.Add(new ProductInfoHeaderValue(userAgent, null));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        ct = limit.Token;
        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        long total = resp.Content.Headers.ContentLength ?? asset.Size;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long received = 0;
        try
        {
            await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                var buffer = new byte[1 << 16];
                int n;
                while ((n = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    sha.AppendData(buffer, 0, n);
                    await dst.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    received += n;
                    progress?.Report(new MapiahDownloadProgress(received, total));
                }
            }
            if (asset.Size > 0 && received != asset.Size)
                throw new InvalidDataException($"{asset.Name}: downloaded {received} bytes, expected {asset.Size}.");
            var actual = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"{asset.Name}: the checksum does not match (got {actual[..12]}…, expected {expectedSha256[..12]}…). Nothing was installed.");
            File.Move(partial, target, overwrite: true);
            return target;
        }
        catch
        {
            MapiahManagedStore.TryDeleteFile(partial);
            throw;
        }
    }
}
