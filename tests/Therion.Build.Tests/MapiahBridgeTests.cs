// The ThIDE end of the Mapiah live link: framing, the token handshake, one Mapiah at a time, and the
// messages both ways — driven by a fake Mapiah over a real loopback socket.

using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Therion.Build.Mapiah.Bridge;

namespace Therion.Build.Tests;

public sealed class BridgeFramingTests
{
    [Fact]
    public async Task A_framed_message_reads_back_and_the_end_of_the_stream_is_null()
    {
        var body = Encoding.UTF8.GetBytes("{\"a\":\"ș\"}");
        using var ms = new MemoryStream();
        await BridgeFraming.WriteAsync(ms, body);
        await BridgeFraming.WriteAsync(ms, Encoding.UTF8.GetBytes("{}"));
        ms.Position = 0;

        Assert.Equal(body, await BridgeFraming.ReadAsync(ms));
        Assert.Equal("{}", Encoding.UTF8.GetString((await BridgeFraming.ReadAsync(ms))!));
        Assert.Null(await BridgeFraming.ReadAsync(ms));
    }

    [Fact]
    public void The_length_counts_bytes_not_characters()
    {
        var framed = Encoding.ASCII.GetString(BridgeFraming.Frame(Encoding.UTF8.GetBytes("ăâ")));
        Assert.StartsWith("Content-Length: 4\r\n\r\n", framed);
    }

    [Fact]
    public async Task Other_headers_are_ignored_and_the_header_name_is_case_insensitive()
    {
        using var ms = new MemoryStream(Encoding.ASCII.GetBytes("Content-Type: application/json\r\ncontent-length: 2\r\n\r\n{}"));
        Assert.Equal("{}", Encoding.UTF8.GetString((await BridgeFraming.ReadAsync(ms))!));
    }

    [Theory]
    [InlineData("Content-Type: x\r\n\r\n{}")]            // no length
    [InlineData("Content-Length: abc\r\n\r\n{}")]        // not a number
    [InlineData("Content-Length: 10\r\n\r\n{}")]         // body cut short
    [InlineData("Content-Length: 2\r\n")]                 // header cut short
    [InlineData("Content-Length: 999999999\r\n\r\n")]    // too large
    public async Task Malformed_frames_are_rejected(string raw)
    {
        using var ms = new MemoryStream(Encoding.ASCII.GetBytes(raw));
        await Assert.ThrowsAsync<InvalidDataException>(() => BridgeFraming.ReadAsync(ms));
    }
}

public sealed class BridgeTokenTests
{
    [Fact]
    public void Tokens_are_random_url_safe_and_compared_exactly()
    {
        var a = BridgeToken.Create();
        var b = BridgeToken.Create();
        Assert.NotEqual(a, b);
        Assert.True(a.Length >= 40);
        Assert.DoesNotContain('+', a);
        Assert.DoesNotContain('/', a);
        Assert.True(BridgeToken.Matches(a, a));
        Assert.False(BridgeToken.Matches(a, b));
        Assert.False(BridgeToken.Matches(a, a[..^1]));
        Assert.False(BridgeToken.Matches(a, null));
        Assert.False(BridgeToken.Matches("", ""));
    }

    [Fact]
    public void The_launch_argument_is_one_token()
    {
        Assert.Equal("--ide_bridge=127.0.0.1:4711", BridgeProtocol.Argument(4711));
    }
}

public sealed class MapiahBridgeServerTests : IAsyncLifetime
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private const string Secret = "test-secret";
    private MapiahBridgeServer _server = null!;

    public Task InitializeAsync()
    {
        _server = new MapiahBridgeServer(Secret, "ThIDE", "9.9", handshakeTimeout: TimeSpan.FromSeconds(2), requestTimeout: TimeSpan.FromSeconds(3));
        _server.Start();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _server.DisposeAsync();

    [Fact]
    public void It_listens_on_a_loopback_port_chosen_by_the_system()
    {
        Assert.True(_server.IsListening);
        Assert.InRange(_server.Port, 1, 65535);
        Assert.Equal(_server.Port, _server.Start());   // idempotent
        Assert.False(_server.IsConnected);
    }

    [Fact]
    public async Task The_handshake_answers_with_the_server_and_links_after_initialized()
    {
        var linked = Signal(h => _server.ConnectionChanged += h);
        await using var mapiah = await FakeMapiah.ConnectAsync(_server.Port);
        var result = await mapiah.InitializeAsync(Secret);

        Assert.Equal(1, (int)result["protocolVersion"]!);
        Assert.Equal("ThIDE", (string?)result["server"]!["name"]);
        Assert.Equal("9.9", (string?)result["server"]!["version"]);
        Assert.Contains("reveal", result["capabilities"]!.AsArray().Select(n => (string?)n));

        await mapiah.NotifyAsync("initialized", new JsonObject());
        await linked.WaitAsync(Wait);
        Assert.True(_server.IsConnected);
        Assert.Equal("Mapiah", _server.Peer!.Name);
        Assert.Equal("1.4.0", _server.Peer.Version);
        Assert.True(_server.Peer.Supports("overlay"));
        Assert.False(_server.Peer.Supports("teleport"));
        Assert.False(_server.Peer.SupportsOverlayShapes);
    }

    [Fact]
    public void Only_a_peer_that_lists_overlayShapes_supports_ghosts()
    {
        Assert.True(new BridgePeer("Mapiah", "x", ["overlay", BridgeProtocol.CapabilityOverlayShapes]).SupportsOverlayShapes);
        Assert.False(new BridgePeer("Mapiah", "1.5.0", ["overlay"]).SupportsOverlayShapes);
        // A peer that lists nothing "supports" every group of methods, but not items it would drop.
        Assert.True(new BridgePeer("Mapiah", null, null).Supports("overlay"));
        Assert.False(new BridgePeer("Mapiah", null, null).SupportsOverlayShapes);
    }

    [Fact]
    public async Task An_overlay_item_with_a_shape_and_no_lines_sends_the_shape_without_lines()
    {
        await using var mapiah = await FakeMapiah.ConnectLinkedAsync(_server, Secret);
        Assert.True(await _server.SetOverlayAsync("/c/plan.th2", "git",
        [
            new OverlayItem(3, 3, OverlayStyle.Reordered),
            new OverlayItem(0, 0, OverlayStyle.Removed, "gone", new OverlayShape([[1, 2], [3.5, -4]], Closed: true)),
            new OverlayItem(5, 6, OverlayStyle.Moved, Shape: new OverlayShape([[0, 0], [1, 1]], Closed: false)),
        ]));
        var set = await mapiah.ReadAsync();
        Assert.Equal("""{"file":"/c/plan.th2","layer":"git","items":[{"firstLine":3,"lastLine":3,"style":"reordered"},"""
            + """{"style":"removed","tooltip":"gone","shape":{"points":[[1,2],[3.5,-4]],"closed":true}},"""
            + """{"firstLine":5,"lastLine":6,"style":"moved","shape":{"points":[[0,0],[1,1]],"closed":false}}]}""",
            set!["params"]!.ToJsonString());
    }

    [Fact]
    public async Task A_wrong_token_closes_the_socket_without_an_answer()
    {
        await using var mapiah = await FakeMapiah.ConnectAsync(_server.Port);
        await mapiah.SendAsync(FakeMapiah.InitializeMessage("wrong"));
        Assert.Null(await mapiah.ReadAsync());   // closed, nothing sent
        Assert.False(_server.IsConnected);
    }

    [Fact]
    public async Task A_later_protocol_version_is_answered_with_version_1()
    {
        await using var mapiah = await FakeMapiah.ConnectAsync(_server.Port);
        var message = FakeMapiah.InitializeMessage(Secret);
        message["params"]!["protocolVersion"] = 2;
        await mapiah.SendAsync(message);
        var answer = await mapiah.ReadAsync();
        Assert.Equal(1, (int)answer!["result"]!["protocolVersion"]!);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(null)]
    public async Task An_offer_without_version_1_closes_the_socket_without_an_answer(int? version)
    {
        await using var mapiah = await FakeMapiah.ConnectAsync(_server.Port);
        var message = FakeMapiah.InitializeMessage(Secret);
        var parameters = message["params"]!.AsObject();
        if (version is { } v) parameters["protocolVersion"] = v; else parameters.Remove("protocolVersion");
        await mapiah.SendAsync(message);
        Assert.Null(await mapiah.ReadAsync());
        Assert.False(_server.IsConnected);
    }

    [Fact]
    public async Task Anything_but_initialize_first_closes_the_socket()
    {
        await using var mapiah = await FakeMapiah.ConnectAsync(_server.Port);
        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = "/x.th2" });
        Assert.Null(await mapiah.ReadAsync());
    }

    [Fact]
    public async Task Silence_past_the_handshake_timeout_closes_the_socket()
    {
        await using var mapiah = await FakeMapiah.ConnectAsync(_server.Port);
        Assert.Null(await mapiah.ReadAsync());
    }

    [Fact]
    public async Task A_second_connection_is_refused_while_the_first_is_linked_and_accepted_once_it_is_gone()
    {
        await using var first = await FakeMapiah.ConnectLinkedAsync(_server, Secret);

        await using (var second = await FakeMapiah.ConnectAsync(_server.Port))
        {
            await second.TrySendAsync(FakeMapiah.InitializeMessage(Secret));
            Assert.Null(await second.ReadAsync());   // closed without an answer
        }
        Assert.True(_server.IsConnected);
        // The first one still works.
        Assert.NotNull(await _server.RevealAsync([new RevealTarget("/a.th2", 1, 1)]));
        Assert.Equal("reveal", (string?)(await first.ReadAsync())!["method"]);

        var gone = Signal(h => _server.ConnectionChanged += h);
        await first.DisposeAsync();
        await gone.WaitAsync(Wait);
        Assert.False(_server.IsConnected);

        await using var third = await FakeMapiah.ConnectLinkedAsync(_server, Secret);
        Assert.True(_server.IsConnected);
    }

    [Fact]
    public async Task Mapiah_notifications_become_events()
    {
        var selection = new TaskCompletionSource<SelectionChangedParams>(TaskCreationOptions.RunContinuationsAsynchronously);
        var opened = new TaskCompletionSource<DocumentParams>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dirty = new TaskCompletionSource<DocumentDirtyParams>(TaskCreationOptions.RunContinuationsAsynchronously);
        var saved = new TaskCompletionSource<DocumentParams>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource<DocumentParams>(TaskCreationOptions.RunContinuationsAsynchronously);
        _server.SelectionChanged += (_, e) => selection.TrySetResult(e);
        _server.DocumentOpened += (_, e) => opened.TrySetResult(e);
        _server.DocumentDirtyChanged += (_, e) => dirty.TrySetResult(e);
        _server.DocumentSaved += (_, e) => saved.TrySetResult(e);
        _server.DocumentClosed += (_, e) => closed.TrySetResult(e);

        await using var mapiah = await FakeMapiah.ConnectLinkedAsync(_server, Secret);
        await mapiah.NotifyAsync("document/opened", new JsonObject { ["file"] = "/c/plan.th2" });
        await mapiah.NotifyAsync("document/dirty", new JsonObject { ["file"] = "/c/plan.th2", ["dirty"] = true });
        await mapiah.NotifyAsync("selection/changed", JsonNode.Parse("""
            {"seq":7,"file":"/c/plan.th2","dirty":true,"cause":"user","futureField":1,
             "elements":[{"kind":"point","type":"station","id":"p1","name":"3","scrap":"s1","firstLine":12,"lastLine":12}]}
            """)!);
        await mapiah.NotifyAsync("document/saved", new JsonObject { ["file"] = "/c/plan.th2" });
        await mapiah.NotifyAsync("document/closed", new JsonObject { ["file"] = "/c/plan.th2" });

        Assert.Equal("/c/plan.th2", (await opened.Task.WaitAsync(Wait)).File);
        Assert.True((await dirty.Task.WaitAsync(Wait)).Dirty);
        var sel = await selection.Task.WaitAsync(Wait);
        Assert.Equal(7, sel.Seq);
        Assert.True(sel.Dirty);
        Assert.False(sel.IsEcho);
        var el = Assert.Single(sel.Elements);
        Assert.Equal(("point", "station", "p1", "3", "s1", 12, 12), (el.Kind, el.Type, el.Id, el.Name, el.Scrap, el.FirstLine, el.LastLine));
        Assert.Equal("/c/plan.th2", (await saved.Task.WaitAsync(Wait)).File);
        Assert.Equal("/c/plan.th2", (await closed.Task.WaitAsync(Wait)).File);
    }

    [Fact]
    public async Task An_echo_of_a_reveal_is_marked_as_such()
    {
        var selection = new TaskCompletionSource<SelectionChangedParams>(TaskCreationOptions.RunContinuationsAsynchronously);
        _server.SelectionChanged += (_, e) => selection.TrySetResult(e);
        await using var mapiah = await FakeMapiah.ConnectLinkedAsync(_server, Secret);
        await mapiah.NotifyAsync("selection/changed", JsonNode.Parse("""{"seq":1,"file":"/a.th2","dirty":false,"cause":"reveal","inReplyTo":4,"elements":[]}""")!);
        var sel = await selection.Task.WaitAsync(Wait);
        Assert.True(sel.IsEcho);
        Assert.Equal(4, sel.InReplyTo);
    }

    [Fact]
    public async Task Unknown_requests_get_method_not_found_unknown_notifications_are_ignored_and_ping_answers()
    {
        await using var mapiah = await FakeMapiah.ConnectLinkedAsync(_server, Secret);
        await mapiah.NotifyAsync("something/new", new JsonObject());
        var unknown = await mapiah.RequestAsync(41, "something/else", new JsonObject());
        Assert.Equal(41, (int)unknown["id"]!);
        Assert.Equal(-32601, (int)unknown["error"]!["code"]!);

        var ping = await mapiah.RequestAsync(42, "$/ping", new JsonObject());
        Assert.Equal(42, (int)ping["id"]!);
        Assert.NotNull(ping["result"]);
        Assert.True(_server.IsConnected);
    }

    [Fact]
    public async Task ThIDE_sends_reveal_overlays_reload_and_focus_in_the_spec_shapes()
    {
        await using var mapiah = await FakeMapiah.ConnectLinkedAsync(_server, Secret);

        var seq1 = await _server.RevealAsync([new RevealTarget("/c/plan.th2", 5, 7)]);
        var seq2 = await _server.RevealAsync([new RevealTarget("/c/plan.th2", 9, 9)], open: true, focus: true);
        Assert.NotNull(seq1);
        Assert.True(seq2 > seq1);
        Assert.True(await _server.SetOverlayAsync("/c/plan.th2", "git",
            [new OverlayItem(3, 4, OverlayStyle.Added), new OverlayItem(8, 8, OverlayStyle.Equated, "= 3@entrance")]));
        Assert.True(await _server.ClearOverlayAsync("stations"));
        Assert.True(await _server.ClearOverlayAsync("git", "/c/plan.th2"));
        Assert.True(await _server.ReloadDocumentAsync("/c/plan.th2"));
        Assert.True(await _server.FocusWindowAsync());

        var r1 = await mapiah.ReadAsync();
        Assert.Equal("reveal", (string?)r1!["method"]);
        Assert.Null(r1["id"]);
        Assert.Equal(seq1, (long)r1["params"]!["seq"]!);
        Assert.Equal("""[{"file":"/c/plan.th2","firstLine":5,"lastLine":7}]""", r1["params"]!["targets"]!.ToJsonString());
        Assert.False((bool)r1["params"]!["open"]!);
        Assert.False((bool)r1["params"]!["focus"]!);
        var r2 = await mapiah.ReadAsync();
        Assert.True((bool)r2!["params"]!["open"]!);
        Assert.True((bool)r2["params"]!["focus"]!);

        var set = await mapiah.ReadAsync();
        Assert.Equal("overlay/set", (string?)set!["method"]);
        Assert.Equal("""{"file":"/c/plan.th2","layer":"git","items":[{"firstLine":3,"lastLine":4,"style":"added"},{"firstLine":8,"lastLine":8,"style":"equated","tooltip":"= 3@entrance"}]}""",
            set["params"]!.ToJsonString());
        var clearAll = await mapiah.ReadAsync();
        Assert.Equal("""{"layer":"stations"}""", clearAll!["params"]!.ToJsonString());
        var clearOne = await mapiah.ReadAsync();
        Assert.Equal("""{"layer":"git","file":"/c/plan.th2"}""", clearOne!["params"]!.ToJsonString());
        var reload = await mapiah.ReadAsync();
        Assert.Equal("document/reload", (string?)reload!["method"]);
        Assert.Equal("""{"file":"/c/plan.th2"}""", reload["params"]!.ToJsonString());
        var focus = await mapiah.ReadAsync();
        Assert.Equal("window/focus", (string?)focus!["method"]);
        Assert.Equal("{}", focus["params"]!.ToJsonString());
    }

    [Fact]
    public async Task Document_open_is_a_request_whose_answer_comes_back()
    {
        await using var mapiah = await FakeMapiah.ConnectLinkedAsync(_server, Secret);
        var answer = _server.OpenDocumentAsync("/c/plan.th2", focus: true);

        var request = await mapiah.ReadAsync();
        Assert.Equal("document/open", (string?)request!["method"]);
        Assert.Equal("""{"file":"/c/plan.th2","focus":true}""", request["params"]!.ToJsonString());
        await mapiah.SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = request["id"]!.DeepClone(), ["result"] = new JsonObject { ["ok"] = true } });

        var result = await answer.WaitAsync(Wait);
        Assert.NotNull(result);
        Assert.True(result!.Ok);

        // An error answer or no answer: null.
        var failing = _server.OpenDocumentAsync("/c/other.th2");
        var r2 = await mapiah.ReadAsync();
        await mapiah.SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = r2!["id"]!.DeepClone(), ["error"] = new JsonObject { ["code"] = -32000, ["message"] = "no" } });
        Assert.Null(await failing.WaitAsync(Wait));
        Assert.Null(await _server.OpenDocumentAsync("/c/silent.th2"));   // times out after 3 s
    }

    [Fact]
    public async Task Without_a_linked_Mapiah_nothing_is_sent()
    {
        Assert.Null(await _server.RevealAsync([new RevealTarget("/a.th2", 1, 1)]));
        Assert.False(await _server.SetOverlayAsync("/a.th2", "git", []));
        Assert.Null(await _server.OpenDocumentAsync("/a.th2"));
        Assert.False(await _server.PingAsync());
    }

    [Fact]
    public async Task Shutdown_from_Mapiah_ends_the_link_and_disconnect_sends_shutdown()
    {
        var a = await FakeMapiah.ConnectLinkedAsync(_server, Secret);
        var gone = Signal(h => _server.ConnectionChanged += h);
        await a.NotifyAsync("shutdown", new JsonObject());
        await gone.WaitAsync(Wait);
        Assert.False(_server.IsConnected);
        await a.DisposeAsync();

        await using var b = await FakeMapiah.ConnectLinkedAsync(_server, Secret);
        await _server.DisconnectAsync();
        var bye = await b.ReadAsync();
        Assert.Equal("shutdown", (string?)bye!["method"]);
        Assert.Null(await b.ReadAsync());
    }

    private static Task Signal(Action<EventHandler> subscribe)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        subscribe((_, _) => tcs.TrySetResult());
        return tcs.Task;
    }
}

/// <summary>A minimal Mapiah: connects, frames JSON, reads framed JSON with a timeout.</summary>
internal sealed class FakeMapiah : IAsyncDisposable
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;

    private FakeMapiah(TcpClient client) { _client = client; _stream = client.GetStream(); }

    public static async Task<FakeMapiah> ConnectAsync(int port)
    {
        var client = new TcpClient();
        await client.ConnectAsync(System.Net.IPAddress.Loopback, port);
        return new FakeMapiah(client);
    }

    public static async Task<FakeMapiah> ConnectLinkedAsync(MapiahBridgeServer server, string token)
    {
        var linked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler handler = (_, _) => { if (server.IsConnected) linked.TrySetResult(); };
        server.ConnectionChanged += handler;
        try
        {
            var m = await ConnectAsync(server.Port);
            await m.InitializeAsync(token);
            await m.NotifyAsync("initialized", new JsonObject());
            await linked.Task.WaitAsync(TimeSpan.FromSeconds(10));
            return m;
        }
        finally { server.ConnectionChanged -= handler; }
    }

    public static JsonObject InitializeMessage(string token) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = 1,
        ["method"] = "initialize",
        ["params"] = new JsonObject
        {
            ["protocolVersion"] = 1,
            ["token"] = token,
            ["client"] = new JsonObject { ["name"] = "Mapiah", ["version"] = "1.4.0" },
            ["capabilities"] = new JsonArray("reveal", "selection", "overlay", "documentEvents", "open", "reload"),
        },
    };

    public async Task<JsonNode> InitializeAsync(string token)
    {
        await SendAsync(InitializeMessage(token));
        var answer = await ReadAsync() ?? throw new InvalidOperationException("no answer to initialize");
        Assert.Equal(1, (int)answer["id"]!);
        return answer["result"]!;
    }

    public Task NotifyAsync(string method, JsonNode @params) =>
        SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = @params });

    public async Task<JsonNode> RequestAsync(int id, string method, JsonNode @params)
    {
        await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = @params });
        return await ReadAsync() ?? throw new InvalidOperationException("no answer");
    }

    public Task SendAsync(JsonNode message) =>
        BridgeFraming.WriteAsync(_stream, Encoding.UTF8.GetBytes(message.ToJsonString()));

    public async Task TrySendAsync(JsonNode message)
    {
        try { await SendAsync(message); } catch (IOException) { /* the server may already have closed it */ }
    }

    /// <summary>The next message, or null when the server closed the connection.</summary>
    public async Task<JsonNode?> ReadAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            var body = await BridgeFraming.ReadAsync(_stream, cts.Token);
            return body is null ? null : JsonNode.Parse(body);
        }
        catch (IOException) { return null; }
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }
}
