// Implementation Plan §6, §6.1, §6.2. Workspace options exposed via DI.
// Decision #14: sidecar `.thp.json` overrides user profile.

namespace Therion.Workspace;

/// <summary>Strategy for resolving a project entry-point (see §6.1).</summary>
public enum EntryPointDiscoveryMode
{
    /// <summary>User picked a specific file.</summary>
    OpenFile,
    /// <summary>User picked a folder; auto-detect.</summary>
    OpenFolder,
    /// <summary>Explicit path supplied via CLI/sidecar.</summary>
    Explicit,
}

/// <summary>Per-workspace runtime options.</summary>
public sealed record WorkspaceOptions
{
    /// <summary>Default discovery strategy when none is specified.</summary>
    public EntryPointDiscoveryMode EntryPointDiscovery { get; init; } = EntryPointDiscoveryMode.OpenFile;

    /// <summary>Recurse into sub-directories when scanning a folder for entry points (Decision #20).</summary>
    public bool RecursiveFolderScan { get; init; } = false;

    /// <summary>Maximum recursion depth when <see cref="RecursiveFolderScan"/> is on (Decision #20).</summary>
    public int MaxFolderScanDepth { get; init; } = 3;

    /// <summary>
    /// Options for every file the workspace parses (lenient/strict, syntax version, validation).
    /// Null means <see cref="Therion.Syntax.ParserOptions.Default"/>.
    /// </summary>
    public Therion.Syntax.ParserOptions? ParserOptions { get; init; }

    /// <summary>Filename of the sidecar settings file (Decision #14).</summary>
    public string SidecarFileName { get; init; } = ".thp.json";
}
