// Hooks: commands run when something happens in the IDE (a workspace or file opened, a save, a build,
// a git Sync / Pull / Push finished). They come from three places, in this
// order: the three original single-command settings (open, save, build — still detached, so nothing
// changes for people who use them), the user's hook list in the settings, and the project's
// `hooks.json` in its config folder (run only in a trusted folder).

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Therion.Build.Automation;

public enum HookEvent { WorkspaceOpened, FileOpened, FileSaved, BuildStarted, BuildFinished, BuildFailed, SyncFinished }

public enum HookSource { Legacy, User, Project }

/// <param name="Command">A shell command line (variables expanded, paths quoted).</param>
/// <param name="Task">Instead of a command: the id of a task to run.</param>
/// <param name="Detached">Start and forget: no output, no timeout, nothing waits.</param>
public sealed record HookDefinition(
    HookEvent Event,
    string? Command = null,
    string? Task = null,
    string? WorkingDirectory = null,
    IReadOnlyDictionary<string, string>? Env = null,
    int TimeoutSeconds = 60,
    bool Detached = false,
    bool Enabled = true)
{
    [JsonIgnore] public HookSource Source { get; init; } = HookSource.User;
}

/// <summary>How a git Sync, Pull or Push ended, for the <see cref="HookEvent.SyncFinished"/> hooks.</summary>
/// <param name="Operation">"sync", "pull" or "push".</param>
/// <param name="Succeeded">The operation did all it set out to do.</param>
/// <param name="Outcome">How it ended: done, failed, cancelled, conflicts, blocked, pushRejected, wouldOverwrite, signInCancelled.</param>
/// <param name="From">The commit HEAD was at before (null before the first commit, or when not known).</param>
/// <param name="To">The commit HEAD is at after.</param>
public sealed record GitSyncOutcome(string Operation, bool Succeeded, string Outcome, string? From = null, string? To = null)
{
    /// <summary>HEAD moved: commits came in (a merge) or were made.</summary>
    public bool Changed => From is not null && To is not null && !string.Equals(From, To, StringComparison.Ordinal);
}

/// <summary>What happened, for variables and the hook's environment.</summary>
public sealed record HookContext(
    HookEvent Event,
    string? File = null,
    string? WorkspaceRoot = null,
    string? ActiveThconfig = null,
    string? Entry = null,
    BuildOutcome? Outcome = null,
    GitSyncOutcome? Sync = null);

public static class HookCatalog
{
    private sealed class FileDto
    {
        public int Version { get; set; } = 1;
        public List<HookDefinition>? Hooks { get; set; }
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Reads a project's hooks.json; a broken file is an error value.</summary>
    public static (IReadOnlyList<HookDefinition> Hooks, string? Error) LoadProject(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return ([], null);
        try
        {
            var dto = JsonSerializer.Deserialize<FileDto>(json, Json);
            var all = (dto?.Hooks ?? []).Select(h => h with { Source = HookSource.Project }).ToList();
            // A hook with neither (or both) a command and a task is reported; the others still run.
            static bool Broken(HookDefinition h) => string.IsNullOrWhiteSpace(h.Command) == string.IsNullOrWhiteSpace(h.Task);
            var bad = all.Where(Broken).ToList();
            // Not Except: that is a set operation and would also merge hooks listed twice on purpose.
            return (all.Where(h => !Broken(h)).ToList(), bad.Count == 0 ? null
                : $"hooks.json: each hook needs either a command or a task ({string.Join(", ", bad.Select(h => h.Event))})");
        }
        catch (JsonException ex) { return ([], $"hooks.json (line {(ex.LineNumber ?? 0) + 1}): {ex.Message}"); }
    }

    /// <summary>All hooks in run order: the original settings, then the user's list, then the project's.</summary>
    public static IReadOnlyList<HookDefinition> Merge(
        string? legacyOpen, string? legacySave, string? legacyBuild,
        IEnumerable<HookDefinition> user, IEnumerable<HookDefinition> project)
    {
        var list = new List<HookDefinition>();
        void Legacy(HookEvent ev, string? command)
        {
            if (!string.IsNullOrWhiteSpace(command))
                list.Add(new HookDefinition(ev, command, Detached: true) { Source = HookSource.Legacy });
        }
        Legacy(HookEvent.FileOpened, legacyOpen);
        Legacy(HookEvent.FileSaved, legacySave);
        Legacy(HookEvent.BuildStarted, legacyBuild);
        list.AddRange(user.Select(h => h with { Source = HookSource.User }));
        list.AddRange(project.Select(h => h with { Source = HookSource.Project }));
        return list;
    }

    /// <summary>The enabled hooks for an event, in run order.</summary>
    public static IEnumerable<HookDefinition> For(IEnumerable<HookDefinition> hooks, HookEvent ev) =>
        hooks.Where(h => h.Enabled && h.Event == ev);
}

public static class HookVariables
{
    /// <summary>
    /// Expands <c>{file}</c> and <c>${name}</c> variables. With <paramref name="quote"/> (for a shell
    /// command line) every value is quoted as one shell word, so a path with spaces or quotes
    /// stays one argument; a <c>{file}</c> the user already wrapped in quotes is not quoted twice.
    /// Unknown variables are left as written.
    /// </summary>
    public static string Expand(string template, HookContext ctx, Func<string, string> quote, Func<string, string?>? env = null)
    {
        string Q(string? v) => quote(v ?? "");
        var file = ctx.File;
        // One pass, so a value that itself contains "${...}" is never expanded again: the legacy
        // {file} (optionally already in quotes), or a ${name} / ${env:NAME} variable.
        return System.Text.RegularExpressions.Regex.Replace(template,
            @"(?<legacy>""\{file\}""|'\{file\}'|(?<!\$)\{file\})|\$\{(?<env>env:)?(?<name>[A-Za-z_][A-Za-z0-9_]*)\}", m =>
        {
            if (m.Groups["legacy"].Success) return Q(file);
            var name = m.Groups["name"].Value;
            if (m.Groups["env"].Success) return Q((env ?? System.Environment.GetEnvironmentVariable)(name));
            return name switch
            {
                "file" => Q(file),
                "fileDirname" => Q(file is null ? null : Path.GetDirectoryName(file)),
                "fileBasename" => Q(file is null ? null : Path.GetFileName(file)),
                "workspaceRoot" => Q(ctx.WorkspaceRoot),
                "activeThconfig" => Q(ctx.ActiveThconfig),
                "entry" => Q(ctx.Entry),
                "gitOperation" => Q(ctx.Sync?.Operation),
                "gitFrom" => Q(ctx.Sync?.From),
                "gitTo" => Q(ctx.Sync?.To),
                _ => m.Value,
            };
        });
    }

    /// <summary>The THIDE_* environment every hook gets.</summary>
    public static Dictionary<string, string> Environment(HookContext ctx)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["THIDE_EVENT"] = ctx.Event.ToString(),
            ["THIDE_FILE"] = ctx.File ?? "",
            ["THIDE_WORKSPACE"] = ctx.WorkspaceRoot ?? "",
            ["THIDE_THCONFIG"] = ctx.ActiveThconfig ?? "",
            ["THIDE_ENTRY"] = ctx.Entry ?? "",
        };
        if (ctx.Outcome is { } o)
        {
            env["THIDE_BUILD_EXIT"] = o.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
            env["THIDE_BUILD_ERRORS"] = o.Errors.ToString(System.Globalization.CultureInfo.InvariantCulture);
            env["THIDE_BUILD_WARNINGS"] = o.Warnings.ToString(System.Globalization.CultureInfo.InvariantCulture);
            env["THIDE_BUILD_LOG"] = o.LogPath ?? "";
            env["THIDE_OUTPUTS"] = string.Join(Path.PathSeparator, o.Artifacts);
            env["THIDE_ELAPSED_MS"] = ((long)o.Elapsed.TotalMilliseconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        if (ctx.Sync is { } g)
        {
            env["THIDE_GIT_OPERATION"] = g.Operation;
            env["THIDE_GIT_SUCCEEDED"] = g.Succeeded ? "1" : "0";
            env["THIDE_GIT_OUTCOME"] = g.Outcome;
            env["THIDE_GIT_FROM"] = g.From ?? "";
            env["THIDE_GIT_TO"] = g.To ?? "";
            env["THIDE_GIT_CHANGED"] = g.Changed ? "1" : "0";
        }
        return env;
    }
}
