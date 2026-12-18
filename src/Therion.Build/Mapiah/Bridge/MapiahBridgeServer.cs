// Live link between ThIDE and Mapiah ("IDE bridge") — the ThIDE end.
//
// A loopback TCP listener (127.0.0.1, port chosen by the OS) that accepts one Mapiah at a time. The
// first message on a connection must be an `initialize` request carrying the session token; a wrong
// token, a different first message or silence past the handshake timeout closes the socket without an
// answer. While a Mapiah is connected (or still handshaking) any further connection is closed at once:
// a newcomer never replaces the linked Mapiah. Events are raised on the connection's reader thread.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Therion.Build.Mapiah.Bridge;

/// <summary>Who is on the other end, from its <c>initialize</c>.</summary>
public sealed record BridgePeer(string Name, string? Version, IReadOnlyList<string>? Capabilities)
{
    /// <summary>True when the peer listed <paramref name="capability"/>, or listed nothing at all.</summary>
    public bool Supports(string capability) =>
        Capabilities is null || Capabilities.Contains(capability, StringComparer.Ordinal);

    /// <summary>
    /// True only when the peer listed <see cref="BridgeProtocol.CapabilityOverlayShapes"/>: a peer without it
    /// ignores ghost-only items and the newer styles, so a peer that listed nothing does not count.
    /// </summary>
    public bool SupportsOverlayShapes =>
        Capabilities?.Contains(BridgeProtocol.CapabilityOverlayShapes, StringComparer.Ordinal) == true;
}

public sealed class MapiahBridgeServer : IAsyncDisposable
{
    private readonly BridgePeerInfo _server;
    private readonly TimeSpan _handshakeTimeout;
    private readonly TimeSpan _requestTimeout;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private TcpListener? _listener;
    private Connection? _current;
    private long _seq;

    public MapiahBridgeServer(string token, string serverName, string? serverVersion,
        TimeSpan? handshakeTimeout = null, TimeSpan? requestTimeout = null)
    {
        Token = token;
        _server = new BridgePeerInfo(serverName, serverVersion);
        _handshakeTimeout = handshakeTimeout ?? TimeSpan.FromSeconds(10);
        _requestTimeout = requestTimeout ?? TimeSpan.FromSeconds(10);
    }

    /// <summary>The secret Mapiah must present (pass it in <see cref="BridgeProtocol.TokenEnvironmentVariable"/>).</summary>
    public string Token { get; }

    /// <summary>The listening port, or 0 before <see cref="Start"/>.</summary>
    public int Port { get; private set; }

    public bool IsListening => _listener is not null;

    /// <summary>True between the peer's <c>initialized</c> and the end of its connection.</summary>
    public bool IsConnected => _current is { IsLinked: true, IsClosed: false };

    /// <summary>The linked peer, or null.</summary>
    public BridgePeer? Peer => _current is { IsLinked: true, IsClosed: false } c ? c.Peer : null;

    /// <summary>Raised when a Mapiah becomes linked or its connection ends.</summary>
    public event EventHandler? ConnectionChanged;
    public event EventHandler<SelectionChangedParams>? SelectionChanged;
    public event EventHandler<DocumentParams>? DocumentOpened;
    public event EventHandler<DocumentParams>? DocumentClosed;
    public event EventHandler<DocumentParams>? DocumentSaved;
    public event EventHandler<DocumentDirtyParams>? DocumentDirtyChanged;

    /// <summary>Starts listening (idempotent) and returns the port.</summary>
    public int Start()
    {
        lock (_gate)
        {
            if (_listener is not null) return Port;
            ObjectDisposedException.ThrowIf(_stop.IsCancellationRequested, this);
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            _listener = listener;
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        _ = AcceptLoopAsync(_listener, _stop.Token);
        return Port;
    }

    // ---------------------------------------------------------------- ThIDE → Mapiah

    /// <summary>
    /// Asks the linked Mapiah to open (or switch to) <paramref name="file"/>. Null when no Mapiah is
    /// linked, it did not answer in time, or it answered with an error.
    /// </summary>
    public async Task<DocumentOpenResult?> OpenDocumentAsync(string file, bool focus = true, CancellationToken ct = default)
    {
        if (LinkedConnection() is not { } c) return null;
        var result = await c.RequestAsync(BridgeProtocol.DocumentOpen, new DocumentOpenParams(file, focus), _requestTimeout, ct).ConfigureAwait(false);
        if (result is null) return null;
        try { return result.Value.Deserialize<DocumentOpenResult>(BridgeProtocol.Json); }
        catch (JsonException) { return null; }
    }

    /// <summary>Sends <c>reveal</c>; returns its <c>seq</c>, or null when no Mapiah is linked.</summary>
    public async Task<long?> RevealAsync(IReadOnlyList<RevealTarget> targets, bool open = false, bool focus = false)
    {
        if (LinkedConnection() is not { } c) return null;
        var seq = Interlocked.Increment(ref _seq);
        return await c.NotifyAsync(BridgeProtocol.Reveal, new RevealParams(seq, targets, open, focus)).ConfigureAwait(false) ? seq : null;
    }

    public Task<bool> SetOverlayAsync(string file, string layer, IReadOnlyList<OverlayItem> items) =>
        Notify(BridgeProtocol.OverlaySet, new OverlaySetParams(file, layer, items));

    public Task<bool> ClearOverlayAsync(string layer, string? file = null) =>
        Notify(BridgeProtocol.OverlayClear, new OverlayClearParams(layer, file));

    public Task<bool> ReloadDocumentAsync(string file) =>
        Notify(BridgeProtocol.DocumentReload, new DocumentParams(file));

    public Task<bool> FocusWindowAsync() => Notify(BridgeProtocol.WindowFocus, new { });

    /// <summary>Round trip to the linked Mapiah; false when none is linked or it did not answer.</summary>
    public async Task<bool> PingAsync(CancellationToken ct = default)
    {
        if (LinkedConnection() is not { } c) return false;
        return await c.RequestAsync(BridgeProtocol.Ping, new { }, _requestTimeout, ct).ConfigureAwait(false) is not null;
    }

    /// <summary>Sends <c>shutdown</c> to the linked Mapiah (if any) and closes its connection.</summary>
    public async Task DisconnectAsync()
    {
        var c = _current;
        if (c is null) return;
        if (c.IsLinked) await c.NotifyAsync(BridgeProtocol.Shutdown, new { }).ConfigureAwait(false);
        c.Close();
    }

    private Task<bool> Notify(string method, object @params) =>
        LinkedConnection() is { } c ? c.NotifyAsync(method, @params) : Task.FromResult(false);

    private Connection? LinkedConnection() => _current is { IsLinked: true, IsClosed: false } c ? c : null;

    // ---------------------------------------------------------------- accept + handshake

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { if (ct.IsCancellationRequested) return; continue; }

            Connection conn;
            lock (_gate)
            {
                if (_current is { IsClosed: false })
                {
                    // One Mapiah per ThIDE: a second connection replaces nothing.
                    client.Dispose();
                    continue;
                }
                conn = new Connection(client);
                _current = conn;
            }
            _ = RunAsync(conn, ct);
        }
    }

    private async Task RunAsync(Connection conn, CancellationToken ct)
    {
        bool wasLinked = false;
        try
        {
            if (!await HandshakeAsync(conn, ct).ConfigureAwait(false)) return;
            while (!ct.IsCancellationRequested && !conn.IsClosed)
            {
                var body = await BridgeFraming.ReadAsync(conn.Stream, ct).ConfigureAwait(false);
                if (body is null) break;
                await DispatchAsync(conn, body).ConfigureAwait(false);
                if (!wasLinked && conn.IsLinked) { wasLinked = true; RaiseConnectionChanged(); }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or SocketException
                                       or ObjectDisposedException or OperationCanceledException) { }
        finally
        {
            conn.Close();
            lock (_gate) if (ReferenceEquals(_current, conn)) _current = null;
            if (wasLinked || conn.IsLinked) RaiseConnectionChanged();
        }
    }

    /// <summary>Waits for <c>initialize</c> with the right token and answers it; false closes the socket.</summary>
    private async Task<bool> HandshakeAsync(Connection conn, CancellationToken ct)
    {
        byte[]? body;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeout.CancelAfter(_handshakeTimeout);
            try { body = await BridgeFraming.ReadAsync(conn.Stream, timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return false; }
        }
        if (body is null) return false;

        JsonNode? message;
        try { message = JsonNode.Parse(body); }
        catch (JsonException) { return false; }
        if (message is not JsonObject obj
            || !(obj["method"] is JsonValue m && m.TryGetValue<string>(out var method) && method == BridgeProtocol.Initialize)
            || obj["id"] is not { } id)
            return false;

        InitializeParams? init;
        try { init = obj["params"]?.Deserialize<InitializeParams>(BridgeProtocol.Json); }
        catch (JsonException) { return false; }
        if (init is null || !BridgeToken.Matches(Token, init.Token)) return false;   // wrong token: no answer
        // The highest version both speak: Mapiah offers the highest it speaks, ThIDE speaks only 1. An offer
        // below 1 (or none) is a version ThIDE doesn't speak: close.
        if (init.ProtocolVersion < BridgeProtocol.Version) return false;

        conn.Peer = new BridgePeer(init.Client?.Name ?? "Mapiah", init.Client?.Version, init.Capabilities);
        await conn.RespondAsync(id.DeepClone(),
            JsonSerializer.SerializeToNode(new InitializeResult(BridgeProtocol.Version, _server, BridgeProtocol.ServerCapabilities), BridgeProtocol.Json))
            .ConfigureAwait(false);
        return true;
    }

    // ---------------------------------------------------------------- incoming messages

    private async Task DispatchAsync(Connection conn, byte[] body)
    {
        JsonObject? obj;
        try { obj = JsonNode.Parse(body) as JsonObject; }
        catch (JsonException) { return; }
        if (obj is null) return;

        var method = obj["method"] is JsonValue m && m.TryGetValue<string>(out var s) ? s : null;
        var id = obj["id"];
        var p = obj["params"];

        if (method is null)
        {
            // A response to one of our requests.
            if (id is JsonValue v && v.TryGetValue<long>(out var rid)) conn.Complete(rid, obj);
            return;
        }

        // The first message after the handshake answer counts as "initialized" even if that
        // notification was lost: the peer has the answer and talks to us.
        if (!conn.IsLinked && method != BridgeProtocol.Initialize) conn.IsLinked = true;

        if (id is not null)
        {
            // A request from Mapiah.
            switch (method)
            {
                case BridgeProtocol.Ping:
                    await conn.RespondAsync(id.DeepClone(), new JsonObject()).ConfigureAwait(false);
                    break;
                case BridgeProtocol.Initialize:
                    await conn.RespondErrorAsync(id.DeepClone(), BridgeProtocol.InvalidRequest, "Already initialized.").ConfigureAwait(false);
                    break;
                default:
                    await conn.RespondErrorAsync(id.DeepClone(), BridgeProtocol.MethodNotFound, "Method not found: " + method).ConfigureAwait(false);
                    break;
            }
            return;
        }

        switch (method)
        {
            case BridgeProtocol.Initialized:
                break;
            case BridgeProtocol.Shutdown:
                conn.Close();
                break;
            case BridgeProtocol.SelectionChanged:
                Raise(SelectionChanged, Read<SelectionChangedParams>(p));
                break;
            case BridgeProtocol.DocumentOpened:
                Raise(DocumentOpened, Read<DocumentParams>(p));
                break;
            case BridgeProtocol.DocumentClosed:
                Raise(DocumentClosed, Read<DocumentParams>(p));
                break;
            case BridgeProtocol.DocumentSaved:
                Raise(DocumentSaved, Read<DocumentParams>(p));
                break;
            case BridgeProtocol.DocumentDirty:
                Raise(DocumentDirtyChanged, Read<DocumentDirtyParams>(p));
                break;
            // Unknown notifications are ignored.
        }
    }

    private static T? Read<T>(JsonNode? node) where T : class
    {
        if (node is null) return null;
        try { return node.Deserialize<T>(BridgeProtocol.Json); }
        catch (JsonException) { return null; }
    }

    private void Raise<T>(EventHandler<T>? handler, T? args) where T : class
    {
        if (handler is null || args is null) return;
        if (args is DocumentParams { File: null or "" } or DocumentDirtyParams { File: null or "" }) return;
        try { handler(this, args); }
        catch (Exception) { /* a subscriber's failure must not end the link */ }
    }

    private void RaiseConnectionChanged()
    {
        try { ConnectionChanged?.Invoke(this, EventArgs.Empty); }
        catch (Exception) { /* as above */ }
    }

    public async ValueTask DisposeAsync()
    {
        if (_stop.IsCancellationRequested) return;
        try { await DisconnectAsync().ConfigureAwait(false); } catch { /* closing anyway */ }
        _stop.Cancel();
        lock (_gate)
        {
            try { _listener?.Stop(); } catch (SocketException) { }
            _listener = null;
            _current?.Close();
        }
        _stop.Dispose();
    }

    // ---------------------------------------------------------------- one connection

    private sealed class Connection(TcpClient client)
    {
        private readonly SemaphoreSlim _write = new(1, 1);
        private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonObject>> _pending = new();
        private long _nextId;
        private int _closed;

        public Stream Stream { get; } = client.GetStream();
        public BridgePeer? Peer { get; set; }
        public volatile bool IsLinked;
        public bool IsClosed => Volatile.Read(ref _closed) != 0;

        public async Task<JsonElement?> RequestAsync(string method, object @params, TimeSpan timeout, CancellationToken ct)
        {
            var id = Interlocked.Increment(ref _nextId);
            var tcs = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = tcs;
            try
            {
                var message = new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = id,
                    ["method"] = method,
                    ["params"] = JsonSerializer.SerializeToNode(@params, BridgeProtocol.Json),
                };
                if (!await SendAsync(message).ConfigureAwait(false)) return null;
                var response = await tcs.Task.WaitAsync(timeout, ct).ConfigureAwait(false);
                if (response["error"] is not null) return null;
                return response["result"] is { } r ? JsonSerializer.SerializeToElement(r) : JsonSerializer.SerializeToElement(new { });
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { return null; }
            finally { _pending.TryRemove(id, out _); }
        }

        public Task<bool> NotifyAsync(string method, object @params) =>
            SendAsync(new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["method"] = method,
                ["params"] = JsonSerializer.SerializeToNode(@params, BridgeProtocol.Json),
            });

        public Task<bool> RespondAsync(JsonNode? id, JsonNode? result) =>
            SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result });

        public Task<bool> RespondErrorAsync(JsonNode? id, int code, string message) =>
            SendAsync(new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
            });

        public void Complete(long id, JsonObject response)
        {
            if (_pending.TryGetValue(id, out var tcs)) tcs.TrySetResult(response);
        }

        private async Task<bool> SendAsync(JsonObject message)
        {
            if (IsClosed) return false;
            var body = JsonSerializer.SerializeToUtf8Bytes(message, BridgeProtocol.Json);
            await _write.WaitAsync().ConfigureAwait(false);
            try
            {
                await BridgeFraming.WriteAsync(Stream, body).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException or InvalidOperationException)
            {
                Close();
                return false;
            }
            finally { _write.Release(); }
        }

        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            try { client.Dispose(); } catch { /* already gone */ }
            foreach (var tcs in _pending.Values) tcs.TrySetCanceled();
        }
    }
}
