// Live link between ThIDE and Mapiah ("IDE bridge") — protocol v1 names and message shapes.
//
// ThIDE listens on 127.0.0.1 and starts Mapiah with --ide_bridge=127.0.0.1:<port>; the shared secret
// travels in the MAPIAH_IDE_BRIDGE_TOKEN environment variable, never on the command line. Mapiah
// stays unaware of Therion projects: every cross-app reference is an absolute file path and a 1-based,
// inclusive line range of the file as it is on disk. Unknown fields are ignored and unknown
// notifications dropped, so the two applications can be released independently.
//
// Mapiah has the link from 1.5.0; the specification is Mapiah's docs/ide_bridge_protocol.md
// (https://github.com/rsevero/mapiah/blob/main/docs/ide_bridge_protocol.md). A Mapiah started with
// --ide_bridge always runs as its own process, even while another Mapiah is open, so the link always
// belongs to the Mapiah ThIDE started.

using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Therion.Build.Mapiah.Bridge;

/// <summary>Protocol constants: version, method names, launch argument and error codes.</summary>
public static class BridgeProtocol
{
    public const int Version = 1;

    /// <summary>The command-line switch, given as one token: <c>--ide_bridge=127.0.0.1:&lt;port&gt;</c>.</summary>
    public const string ArgumentPrefix = "--ide_bridge=";

    /// <summary>The environment variable that carries the shared secret.</summary>
    public const string TokenEnvironmentVariable = "MAPIAH_IDE_BRIDGE_TOKEN";

    // Handshake and lifetime.
    public const string Initialize = "initialize";
    public const string Initialized = "initialized";
    public const string Shutdown = "shutdown";
    public const string Ping = "$/ping";

    // Mapiah → ThIDE.
    public const string SelectionChanged = "selection/changed";
    public const string DocumentOpened = "document/opened";
    public const string DocumentClosed = "document/closed";
    public const string DocumentDirty = "document/dirty";
    public const string DocumentSaved = "document/saved";

    // ThIDE → Mapiah.
    public const string DocumentOpen = "document/open";
    public const string Reveal = "reveal";
    public const string OverlaySet = "overlay/set";
    public const string OverlayClear = "overlay/clear";
    public const string DocumentReload = "document/reload";
    public const string WindowFocus = "window/focus";

    // JSON-RPC error codes.
    public const int MethodNotFound = -32601;
    public const int InvalidRequest = -32600;
    public const int InvalidParams = -32602;

    /// <summary>Selection causes: a user action, or the echo of a ThIDE <c>reveal</c>.</summary>
    public const string CauseUser = "user";
    public const string CauseReveal = "reveal";

    /// <summary>The named highlight layers ThIDE sends.</summary>
    public const string LayerGit = "git";
    /// <summary>Station points whose station the survey data moved against the git base (Mapiah takes any layer name).</summary>
    public const string LayerGitStations = "git-stations";
    public const string LayerStations = "stations";
    public const string LayerDiagnostics = "diagnostics";

    /// <summary>
    /// The capability of a Mapiah that draws an <see cref="OverlayItem.Shape"/> as a ghost outline, takes
    /// an item with a shape and no lines, and knows the styles <see cref="OverlayStyle.Moved"/> and
    /// <see cref="OverlayStyle.Reordered"/>. One without it ignores all three.
    /// </summary>
    public const string CapabilityOverlayShapes = "overlayShapes";

    /// <summary>What ThIDE answers to <c>initialize</c> in <c>capabilities</c>.</summary>
    public static readonly IReadOnlyList<string> ServerCapabilities =
        ["selection", "documentEvents", "reveal", "overlay", "open", "reload", "focus"];

    /// <summary>The argument that tells Mapiah where to connect.</summary>
    public static string Argument(int port) => ArgumentPrefix + "127.0.0.1:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Camel-case names, nulls left out, case-insensitive reading.</summary>
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

/// <summary>The shared secret: random per ThIDE session, compared in constant time.</summary>
public static class BridgeToken
{
    /// <summary>A new random token (256 bits, URL-safe base64 without padding).</summary>
    public static string Create()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>
    /// True when <paramref name="candidate"/> equals <paramref name="expected"/>. Both are hashed first,
    /// so the comparison takes the same time whatever the candidate's length or content.
    /// </summary>
    public static bool Matches(string expected, string? candidate)
    {
        if (string.IsNullOrEmpty(expected) || candidate is null) return false;
        var a = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var b = SHA256.HashData(Encoding.UTF8.GetBytes(candidate));
        return CryptographicOperations.FixedTimeEquals(a, b);
    }
}

/// <summary>A program's name and version, as sent in the handshake.</summary>
public sealed record BridgePeerInfo(string? Name, string? Version);

/// <summary><c>initialize</c> params (Mapiah → ThIDE).</summary>
public sealed record InitializeParams
{
    public int ProtocolVersion { get; init; }
    public string? Token { get; init; }
    public BridgePeerInfo? Client { get; init; }
    public IReadOnlyList<string>? Capabilities { get; init; }
}

/// <summary><c>initialize</c> result (ThIDE → Mapiah).</summary>
public sealed record InitializeResult(int ProtocolVersion, BridgePeerInfo Server, IReadOnlyList<string> Capabilities);

/// <summary>One selected Mapiah element. Lines are on-disk, 1-based and inclusive.</summary>
public sealed record BridgeElement
{
    /// <summary><c>point</c>, <c>line</c>, <c>area</c>, <c>scrap</c> or <c>other</c>.</summary>
    public string? Kind { get; init; }
    /// <summary>The Therion type (<c>station</c>, <c>wall</c>, <c>label</c>…), when there is one.</summary>
    public string? Type { get; init; }
    /// <summary>The element's Therion <c>-id</c>.</summary>
    public string? Id { get; init; }
    /// <summary>A station point's <c>-name</c>.</summary>
    public string? Name { get; init; }
    /// <summary>The id of the scrap that holds the element.</summary>
    public string? Scrap { get; init; }
    public int FirstLine { get; init; }
    public int LastLine { get; init; }
}

/// <summary><c>selection/changed</c> params.</summary>
public sealed record SelectionChangedParams
{
    public long Seq { get; init; }
    public string File { get; init; } = string.Empty;
    public bool Dirty { get; init; }
    public string? Cause { get; init; }
    public long? InReplyTo { get; init; }
    public IReadOnlyList<BridgeElement> Elements { get; init; } = [];

    /// <summary>True when the selection echoes a ThIDE <c>reveal</c> (ThIDE ignores those).</summary>
    [JsonIgnore]
    public bool IsEcho => string.Equals(Cause, BridgeProtocol.CauseReveal, StringComparison.Ordinal);
}

/// <summary>Params naming one file: <c>document/opened|closed|saved|reload</c>.</summary>
public sealed record DocumentParams(string File);

/// <summary><c>document/dirty</c> params.</summary>
public sealed record DocumentDirtyParams(string File, bool Dirty);

/// <summary><c>document/open</c> params.</summary>
public sealed record DocumentOpenParams(string File, bool? Focus = null);

/// <summary><c>document/open</c> result.</summary>
public sealed record DocumentOpenResult(bool Ok, string? Error = null);

/// <summary>A line range in one file for <c>reveal</c>.</summary>
public sealed record RevealTarget(string File, int FirstLine, int LastLine);

/// <summary><c>reveal</c> params.</summary>
public sealed record RevealParams(long Seq, IReadOnlyList<RevealTarget> Targets, bool? Open = null, bool? Focus = null);

/// <summary>Overlay styles.</summary>
public static class OverlayStyle
{
    public const string Added = "added";
    public const string Modified = "modified";
    public const string Removed = "removed";
    public const string Error = "error";
    public const string Warning = "warning";
    public const string Info = "info";
    public const string Equated = "equated";
    /// <summary>Something whose position changed (a station point whose station moved); needs <see cref="BridgeProtocol.CapabilityOverlayShapes"/>.</summary>
    public const string Moved = "moved";
    /// <summary>An element whose drawing order changed; needs <see cref="BridgeProtocol.CapabilityOverlayShapes"/>.</summary>
    public const string Reordered = "reordered";
}

/// <summary>
/// One highlighted line range. <see cref="Style"/> is one of <see cref="OverlayStyle"/>. An item with a
/// <see cref="Shape"/> may have no lines (0, left out of the message): only the ghost outline is drawn,
/// and only by a peer with <see cref="BridgeProtocol.CapabilityOverlayShapes"/>.
/// </summary>
public sealed record OverlayItem(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int FirstLine,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int LastLine,
    string Style, string? Tooltip = null, OverlayShape? Shape = null);

/// <summary>
/// A ghost outline in the file's own coordinates (Y up): <c>{"points": [[x, y], …], "closed": bool}</c>.
/// The protocol takes 2 to 10,000 points, at most 100,000 per layer, each coordinate finite and at most 10⁹
/// in absolute value.
/// </summary>
public sealed record OverlayShape(IReadOnlyList<double[]> Points, bool Closed);

/// <summary><c>overlay/set</c> params: replaces one layer of one file.</summary>
public sealed record OverlaySetParams(string File, string Layer, IReadOnlyList<OverlayItem> Items);

/// <summary><c>overlay/clear</c> params: one layer, for one file or (no file) every file.</summary>
public sealed record OverlayClearParams(string Layer, string? File = null);
