// Git file states in the UI: style classes for the Explorer and the Source Control panel (so the
// colours follow the theme live), and a brush for the editor tab title.

using System;
using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Therion.Vcs;

namespace ThIDE.Converters;

public static class GitStateConverters
{
    /// <summary>True when the bound <see cref="GitFileState"/> is one of the comma-separated names in
    /// the parameter ("Added,Untracked,Renamed"). For <c>Classes.xxx</c> bindings.</summary>
    public static readonly IValueConverter Is = new FuncValueConverter<object?, object?, bool>((value, parameter) =>
    {
        if (value is not GitFileState state || parameter?.ToString() is not { } names) return false;
        foreach (var n in names.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            if (Enum.TryParse<GitFileState>(n, out var s) && s == state) return true;
        return false;
    });

    /// <summary>The theme brush for a state (<c>Git.ModifiedBrush</c> …), or unset for Unchanged.</summary>
    public static readonly IValueConverter Brush = new GitBrushConverter();

    /// <summary>The theme resource key for a state's colour, or null for Unchanged.</summary>
    public static string? ResourceKey(GitFileState state) => state switch
    {
        GitFileState.Modified => "Git.ModifiedBrush",
        GitFileState.Added or GitFileState.Untracked or GitFileState.Renamed => "Git.NewBrush",
        GitFileState.Deleted => "Git.DeletedBrush",
        GitFileState.Conflicted => "Git.ConflictedBrush",
        GitFileState.Ignored => "Git.IgnoredBrush",
        _ => null,
    };

    private sealed class GitBrushConverter : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is not GitFileState state || ResourceKey(state) is not { } key || Application.Current is not { } app)
                return AvaloniaProperty.UnsetValue;
            return app.TryGetResource(key, app.ActualThemeVariant, out var brush) ? brush : AvaloniaProperty.UnsetValue;
        }

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => Avalonia.Data.BindingOperations.DoNothing;
    }
}
