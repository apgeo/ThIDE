// Performance profiles: named sets of overrides on top of the user's own settings, applied when the
// settings are read, so settings.json keeps the user's values and switching projects rewrites nothing.
//
// Layers, each overriding the one before:
//   built-in defaults → the user's settings (Preferences) → the default profile (Preferences; may be
//   "Auto": Large project when the open project is large) → the project's own profile → the
//   project's own changes (a switch changed while a profile is active turns it into Custom).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Therion.Workspace.Editing;

namespace ThIDE.Services.Performance;

public static class PerformanceProfile
{
    public const string Standard = "Standard";
    public const string LargeProject = "LargeProject";
    public const string LowResources = "LowResources";
    /// <summary>Only as the default profile: Large project for a large project, else Standard.</summary>
    public const string Auto = "Auto";

    public static readonly IReadOnlyList<string> All = new[] { Standard, LargeProject, LowResources };

    public static bool IsKnown(string? name) => name is Standard or LargeProject or LowResources;
}

/// <summary>A project's own choice: its profile (null: the default profile) and the switches changed on top.</summary>
public sealed record ProjectPerformanceChoice
{
    public string? Profile { get; init; }
    public IReadOnlyDictionary<string, string> Overrides { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// Projects are keyed by their workspace root. One folder can reach the app under several spellings
/// (a trailing separator; another letter case on Windows and macOS), so keys are compared the way the
/// file system compares paths, and a key is written once, without a trailing separator.
/// </summary>
public static class ProjectRoots
{
    public static string Normalize(string root) => Path.TrimEndingDirectorySeparator(root);

    public static bool Same(string? a, string? b) =>
        a is null || b is null ? a is null && b is null : FilePaths.Comparer.Equals(Normalize(a), Normalize(b));

    /// <summary>The project's own choice, or null when it has none.</summary>
    public static ProjectPerformanceChoice? ChoiceFor(AppSettings user, string? root)
    {
        if (root is null) return null;
        if (user.ProjectPerformance.TryGetValue(root, out var exact)) return exact;
        foreach (var (key, choice) in user.ProjectPerformance)
            if (Same(key, root)) return choice;
        return null;
    }

    /// <summary><paramref name="map"/> with the project's choice replaced (null: removed), under one key.</summary>
    public static IReadOnlyDictionary<string, ProjectPerformanceChoice> WithChoice(
        IReadOnlyDictionary<string, ProjectPerformanceChoice> map, string root, ProjectPerformanceChoice? choice)
    {
        var copy = new Dictionary<string, ProjectPerformanceChoice>(StringComparer.Ordinal);
        foreach (var (key, value) in map)
            if (!Same(key, root)) copy[key] = value;
        if (choice is not null) copy[Normalize(root)] = choice;
        return copy;
    }

    /// <summary>Whether the project was large when last opened (see <see cref="AppSettings.LargeProjects"/>).</summary>
    public static bool WasLarge(AppSettings user, string? root) => root is not null && user.LargeProjects.Any(r => Same(r, root));

    /// <summary>The settings with <paramref name="root"/> remembered as large, or no longer.</summary>
    public static AppSettings WithLarge(AppSettings user, string root, bool large)
    {
        if (WasLarge(user, root) == large) return user;
        var list = user.LargeProjects.Where(r => !Same(r, root)).ToList();
        if (large) list.Add(Normalize(root));
        return user with { LargeProjects = list };
    }

    public static bool IsMuted(AppSettings user, string root) => user.PerformanceSuggestionsMuted.Any(r => Same(r, root));

    /// <summary><paramref name="user"/> with suggestions for the project muted, or no longer muted.</summary>
    public static AppSettings WithMuted(AppSettings user, string root, bool muted)
    {
        if (IsMuted(user, root) == muted) return user;
        var list = user.PerformanceSuggestionsMuted.Where(r => !Same(r, root)).ToList();
        if (muted) list.Add(Normalize(root));
        return user with { PerformanceSuggestionsMuted = list };
    }
}

/// <summary>Where a setting's value in force comes from.</summary>
public enum SettingSource
{
    /// <summary>The user's own setting (Preferences).</summary>
    User,
    /// <summary>The default profile, which the project has not replaced with its own.</summary>
    DefaultProfile,
    /// <summary>The profile chosen for the project.</summary>
    ProjectProfile,
    /// <summary>The project's own change, on top of its profile.</summary>
    Project,
}

/// <summary>A setting a profile may override.</summary>
public sealed record PerformanceKnob(string Key, Func<AppSettings, object> Get, Func<AppSettings, object, AppSettings> Set)
{
    public string Format(object v) => Convert.ToString(v, CultureInfo.InvariantCulture) ?? string.Empty;

    public object? Parse(string text, object like) => like switch
    {
        bool => bool.TryParse(text, out var b) ? b : null,
        int => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : null,
        _ => null,
    };
}

public static class PerformanceProfiles
{
    private static PerformanceKnob B(string key, Func<AppSettings, bool> get, Func<AppSettings, bool, AppSettings> set) =>
        new(key, s => get(s), (s, v) => set(s, (bool)v));
    private static PerformanceKnob I(string key, Func<AppSettings, int> get, Func<AppSettings, int, AppSettings> set) =>
        new(key, s => get(s), (s, v) => set(s, (int)v));

    /// <summary>Every setting a profile can override.</summary>
    public static readonly IReadOnlyList<PerformanceKnob> Knobs = new[]
    {
        B(nameof(AppSettings.ValidateOnType), s => s.ValidateOnType, (s, v) => s with { ValidateOnType = v }),
        B(nameof(AppSettings.AutoRecalcLeads), s => s.AutoRecalcLeads, (s, v) => s with { AutoRecalcLeads = v }),
        B(nameof(AppSettings.EnableProjectAnalytics), s => s.EnableProjectAnalytics, (s, v) => s with { EnableProjectAnalytics = v }),
        B(nameof(AppSettings.EnableObjectBrowserEntities), s => s.EnableObjectBrowserEntities, (s, v) => s with { EnableObjectBrowserEntities = v }),
        B(nameof(AppSettings.EnableTodoScan), s => s.EnableTodoScan, (s, v) => s with { EnableTodoScan = v }),
        B(nameof(AppSettings.EnableMediaScan), s => s.EnableMediaScan, (s, v) => s with { EnableMediaScan = v }),
        B(nameof(AppSettings.EnableModel3DAutoPreview), s => s.EnableModel3DAutoPreview, (s, v) => s with { EnableModel3DAutoPreview = v }),
        B(nameof(AppSettings.EditorShowMinimap), s => s.EditorShowMinimap, (s, v) => s with { EditorShowMinimap = v }),
        B(nameof(AppSettings.DiagnosticsWorkspaceScope), s => s.DiagnosticsWorkspaceScope, (s, v) => s with { DiagnosticsWorkspaceScope = v }),
        B(nameof(AppSettings.EnableLivePreview), s => s.EnableLivePreview, (s, v) => s with { EnableLivePreview = v }),
        B(nameof(AppSettings.EnableMapAutoPreview), s => s.EnableMapAutoPreview, (s, v) => s with { EnableMapAutoPreview = v }),
        B(nameof(AppSettings.EditorShowIndentGuides), s => s.EditorShowIndentGuides, (s, v) => s with { EditorShowIndentGuides = v }),
        B(nameof(AppSettings.GitFetchOnOpen), s => s.GitFetchOnOpen, (s, v) => s with { GitFetchOnOpen = v }),
        I(nameof(AppSettings.MaxHighlightLines), s => s.MaxHighlightLines, (s, v) => s with { MaxHighlightLines = v }),
        I(nameof(AppSettings.MaxHighlightKB), s => s.MaxHighlightKB, (s, v) => s with { MaxHighlightKB = v }),
        I(nameof(AppSettings.MaxParseLines), s => s.MaxParseLines, (s, v) => s with { MaxParseLines = v }),
        I(nameof(AppSettings.MaxParseKB), s => s.MaxParseKB, (s, v) => s with { MaxParseKB = v }),
    };

    private static readonly Dictionary<string, PerformanceKnob> ByKey = Knobs.ToDictionary(k => k.Key, StringComparer.Ordinal);

    private static readonly IReadOnlyDictionary<string, object> LargeValues = new Dictionary<string, object>(StringComparer.Ordinal)
    {
        [nameof(AppSettings.ValidateOnType)] = false,
        [nameof(AppSettings.AutoRecalcLeads)] = false,
        [nameof(AppSettings.EnableProjectAnalytics)] = false,
        [nameof(AppSettings.EnableObjectBrowserEntities)] = false,
        [nameof(AppSettings.EnableTodoScan)] = false,
        [nameof(AppSettings.EnableMediaScan)] = false,
        [nameof(AppSettings.EnableModel3DAutoPreview)] = false,
        [nameof(AppSettings.EditorShowMinimap)] = false,
    };

    private static readonly IReadOnlyDictionary<string, object> LowValues = new Dictionary<string, object>(LargeValues, StringComparer.Ordinal)
    {
        [nameof(AppSettings.DiagnosticsWorkspaceScope)] = false,
        [nameof(AppSettings.EnableLivePreview)] = false,
        [nameof(AppSettings.EnableMapAutoPreview)] = false,
        [nameof(AppSettings.EditorShowIndentGuides)] = false,
        [nameof(AppSettings.GitFetchOnOpen)] = false,
        [nameof(AppSettings.MaxHighlightLines)] = 10000,
        [nameof(AppSettings.MaxHighlightKB)] = 512,
        [nameof(AppSettings.MaxParseLines)] = 10000,
        [nameof(AppSettings.MaxParseKB)] = 256,
    };

    /// <summary>The values a profile sets (Standard sets none).</summary>
    public static IReadOnlyDictionary<string, object> ValuesOf(string? profile) => profile switch
    {
        PerformanceProfile.LargeProject => LargeValues,
        PerformanceProfile.LowResources => LowValues,
        _ => new Dictionary<string, object>(),
    };

    /// <summary>A project is large from any one of: ≥ 400 files, ≥ 50 000 stations, or an open that took ≥ 3 s.</summary>
    public static bool IsLarge(ProjectSize? size, TimeSpan? openTook = null) =>
        (size is { } s && (s.Files >= 400 || s.Stations >= 50_000)) || openTook >= TimeSpan.FromSeconds(3);

    /// <summary>The profile in force for a project: its own choice, else the default (Auto resolved by size).</summary>
    public static string ActiveProfile(AppSettings user, ProjectPerformanceChoice? choice, bool projectIsLarge)
    {
        if (PerformanceProfile.IsKnown(choice?.Profile)) return choice!.Profile!;
        var d = user.DefaultPerformanceProfile;
        if (d == PerformanceProfile.Auto) return projectIsLarge ? PerformanceProfile.LargeProject : PerformanceProfile.Standard;
        return PerformanceProfile.IsKnown(d) ? d! : PerformanceProfile.Standard;
    }

    /// <summary>The effective settings: <paramref name="user"/> with the profile's values and the project's own changes.</summary>
    public static AppSettings Apply(AppSettings user, string profile, IReadOnlyDictionary<string, string>? overrides)
    {
        var s = user;
        foreach (var (key, value) in ValuesOf(profile))
            if (ByKey.TryGetValue(key, out var knob)) s = knob.Set(s, value);
        if (overrides is not null)
            foreach (var (key, text) in overrides)
                if (ByKey.TryGetValue(key, out var knob) && knob.Parse(text, knob.Get(s)) is { } v) s = knob.Set(s, v);
        return s;
    }

    /// <summary>Where each overridden setting's value comes from: the profile or the project's own change.</summary>
    public static IReadOnlyDictionary<string, string> Sources(string profile, IReadOnlyDictionary<string, string>? overrides)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in ValuesOf(profile).Keys) map[key] = profile;
        if (overrides is not null) foreach (var key in overrides.Keys) map[key] = "Custom";
        return map;
    }

    /// <summary>Where <paramref name="key"/>'s value in force comes from, for a project with <paramref name="choice"/>.</summary>
    public static SettingSource SourceOf(string key, string profile, ProjectPerformanceChoice? choice)
    {
        if (choice?.Overrides.ContainsKey(key) == true) return SettingSource.Project;
        if (!ValuesOf(profile).ContainsKey(key)) return SettingSource.User;
        return PerformanceProfile.IsKnown(choice?.Profile) ? SettingSource.ProjectProfile : SettingSource.DefaultProfile;
    }

    /// <summary>The value <paramref name="key"/> has without the project's own change: the profile's, else the user's.</summary>
    public static object Underneath(string key, string profile, AppSettings user) =>
        ValuesOf(profile).TryGetValue(key, out var v) ? v : ByKey[key].Get(user);

    /// <summary>
    /// Splits settings a caller saved (read from the effective settings, perhaps changed) back into the
    /// layers: a setting the profile or the project controls and the caller left as it was keeps the
    /// user's own value; one the caller changed becomes the project's own change, or stops being one
    /// when the profile or the user's own setting gives that value anyway. Everything else is the
    /// user's. Returns the user's settings to store and the project's changes (null: unchanged).
    /// </summary>
    public static (AppSettings User, IReadOnlyDictionary<string, string>? Overrides) Split(
        AppSettings saved, AppSettings effectiveBefore, AppSettings userBefore, string profile,
        IReadOnlyDictionary<string, string>? overridesBefore)
    {
        var controlled = Sources(profile, overridesBefore);
        if (controlled.Count == 0) return (saved, null);
        var user = saved;
        Dictionary<string, string>? overrides = null;
        foreach (var key in controlled.Keys)
        {
            var knob = ByKey[key];
            var now = knob.Get(saved);
            user = knob.Set(user, knob.Get(userBefore));   // the user's own value stays
            if (Equals(now, knob.Get(effectiveBefore))) continue;
            overrides ??= new Dictionary<string, string>(overridesBefore ?? new Dictionary<string, string>(), StringComparer.Ordinal);
            if (Equals(now, Underneath(key, profile, userBefore))) overrides.Remove(key);
            else overrides[key] = knob.Format(now);
        }
        return (user, overrides);
    }
}
