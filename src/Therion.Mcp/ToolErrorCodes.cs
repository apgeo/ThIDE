namespace Therion.Mcp;

/// <summary>
/// Stable error tokens. A model branches on these, so they are part of the wire contract: adding is
/// free, renaming is a breaking change (TOOL-REGISTRY changelog).
/// </summary>
public static class ToolErrorCodes
{
    public const string WorkspaceNotLoaded = "workspace_not_loaded";
    public const string WorkspaceLoadFailed = "workspace_load_failed";
    public const string PathOutsideWorkspace = "path_outside_workspace";
    public const string FileNotFound = "file_not_found";
    public const string InvalidArgument = "invalid_argument";
    public const string ReadFailed = "read_failed";
    public const string UnknownDiagnosticCode = "unknown_diagnostic_code";
    public const string SymbolNotFound = "symbol_not_found";
    public const string ModelUnavailable = "model_unavailable";

    // ---- mutations (T-02.1) --------------------------------------------------------------------

    /// <summary>A planned edit no longer matches the text it was planned against. Re-plan.</summary>
    public const string StalePlan = "stale_plan";

    /// <summary>The caller's <c>expectedSha256</c> does not match the file on disk.</summary>
    public const string FileChanged = "file_changed";

    /// <summary>A create step would overwrite something. Nothing is ever overwritten by a create.</summary>
    public const string FileExists = "file_exists";

    public const string WriteFailed = "write_failed";

    /// <summary>The path is in the project's config folder (hooks, tasks), which agent tools never write.</summary>
    public const string ProtectedPath = "protected_path";

    /// <summary>The new text holds a character the file's declared encoding cannot represent.</summary>
    public const string UnrepresentableCharacter = "unrepresentable_character";

    /// <summary>The requested new name is already taken in the same scope.</summary>
    public const string NameCollision = "name_collision";

    /// <summary>The file does not parse, so its tree cannot be re-emitted without losing text.</summary>
    public const string ParseErrors = "parse_errors";

    /// <summary>The source file could not be read as the survey format it claims to be.</summary>
    public const string ImportFailed = "import_failed";

    /// <summary>The project holds nothing of the kind the export would contain.</summary>
    public const string NothingToExport = "nothing_to_export";

    /// <summary>An external tool (the Therion compiler) is not installed or cannot be found.</summary>
    public const string ToolNotFound = "tool_not_found";

    /// <summary>The compiler could not be run at all — not "it reported errors", which is a success.</summary>
    public const string BuildFailed = "build_failed";

    /// <summary>Another compilation of the workspace is running; Therion is run one build at a time.</summary>
    public const string BuildBusy = "build_busy";

    // ---- Blender renders -----------------------------------------------------------------------

    /// <summary>The host refused a render (its own panel holds the renderer), or too many renders
    /// have not ended yet.</summary>
    public const string RenderBusy = "render_busy";

    /// <summary>No render job has that id (or none was started yet). Finished jobs are kept a while, not forever.</summary>
    public const string JobNotFound = "job_not_found";

    /// <summary>
    /// The target is open in the IDE with unsaved changes, so writing disk would fork the user's state.
    /// Only the in-app host can raise this (Q-01, resolved at T-03.6); the headless server cannot know.
    /// </summary>
    public const string FileDirty = "file_dirty";

    // ---- ring R3 (in-app UI, T-03.3 / T-03.4) --------------------------------------------------

    /// <summary>The IDE UI cannot be reached — no main window yet, or the host is headless.</summary>
    public const string UiUnavailable = "ui_unavailable";

    /// <summary>"Follow the agent" is off, so the UI-action tools are declined by the user's choice.</summary>
    public const string UiControlDisabled = "ui_control_disabled";

    /// <summary>A UI action ran but could not do its thing (unknown tool id, symbol not found, …).</summary>
    public const string UiActionFailed = "ui_action_failed";

    // ---- guarded R3 (run_command / settings, T-03.5) -------------------------------------------

    /// <summary>The command is on the excluded list (opens an OS/modal dialog) and is never run.</summary>
    public const string CommandExcluded = "command_excluded";

    /// <summary>The build would run the thconfig's shell commands and the user did not approve it.</summary>
    public const string NotTrusted = "not_trusted";

    /// <summary>A gated command was called without <c>confirm:true</c>. Re-call with the confirmation.</summary>
    public const string ConfirmationRequired = "confirmation_required";

    // ---- git (read-only) -----------------------------------------------------------------------

    /// <summary>The project folder is not inside a git repository.</summary>
    public const string NotARepository = "not_a_repository";

    /// <summary>Git has not been allowed in the project folder (in ThIDE, or by starting the server with --allow-git).</summary>
    public const string GitNotAllowed = "git_not_allowed";

    /// <summary>A revision (commit, branch, tag) names no commit.</summary>
    public const string RevisionNotFound = "revision_not_found";

    /// <summary>Git ran and failed; the message is git's.</summary>
    public const string GitFailed = "git_failed";
}

/// <summary>
/// Result-size and paging caps. Local hosts run small context windows: a tool that dumps a whole
/// workspace into one message costs the model the very context it needs to act on the answer.
/// </summary>
public static class ToolLimits
{
    /// <summary>Default byte budget for a single text payload (~100 KB, per TOOL-REGISTRY).</summary>
    public const int DefaultMaxBytes = 100_000;

    /// <summary>Ceiling a caller may raise <c>maxBytes</c> to.</summary>
    public const int HardMaxBytes = 1_000_000;

    /// <summary>Default page size for list-returning tools.</summary>
    public const int DefaultPageLimit = 200;

    /// <summary>Ceiling a caller may raise <c>limit</c> to.</summary>
    public const int MaxPageLimit = 2_000;

    /// <summary>Clamps a caller-supplied page size; non-positive means "use the default".</summary>
    public static int ClampLimit(int limit) =>
        limit <= 0 ? DefaultPageLimit : Math.Min(limit, MaxPageLimit);

    /// <summary>Clamps a caller-supplied byte budget; non-positive means "use the default".</summary>
    public static int ClampBytes(int maxBytes) =>
        maxBytes <= 0 ? DefaultMaxBytes : Math.Min(maxBytes, HardMaxBytes);

    /// <summary>
    /// The longest prefix of <paramref name="text"/> that fits in <paramref name="budget"/> UTF-8
    /// bytes, never splitting a surrogate pair — half an emoji is not text.
    /// </summary>
    public static string Utf8Prefix(string text, int budget)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(text) <= budget) return text;

        int bytes = 0, i = 0;
        while (i < text.Length)
        {
            int width = char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? 2 : 1;
            int cost = System.Text.Encoding.UTF8.GetByteCount(text.AsSpan(i, width));
            if (bytes + cost > budget) break;
            bytes += cost;
            i += width;
        }
        return text[..i];
    }
}
