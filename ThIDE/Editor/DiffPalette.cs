// The colours of a diff, per theme (light, dark, high contrast). Three kinds of line each have their
// own hue: added (bluish green), removed (vermilion) and edited (reddish purple: a line that has its
// old text on one side and its new text on the other); inside an edited line, the removed words take the
// removed colour and the added words the added colour, stronger than the line. The hues are from the
// Okabe-Ito set, chosen so the three stay apart for red-green (protanopia, deuteranopia) and blue-yellow
// (tritanopia) colour blindness; the tests check the distances on a simulation of each. Colour is never
// the only sign: the gutter shows +, − or ~, added words are underlined and removed words struck through.

using System.Collections.Generic;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Therion.Vcs;

namespace ThIDE.Editor;

internal enum DiffTheme { Light, Dark, HighContrast }

/// <summary>A diff's colours for one theme: each role's hue, and how strongly lines and words are tinted.</summary>
internal sealed class DiffPalette
{
    private DiffPalette(DiffTheme theme, Color background, Color added, Color removed, Color changed,
        byte lineAlpha, byte wordAlpha, byte changedLineAlpha, Color current, Color glyph)
    {
        Theme = theme;
        Background = background;
        Added = added;
        Removed = removed;
        Changed = changed;
        LineAlpha = lineAlpha;
        WordAlpha = wordAlpha;
        ChangedLineAlpha = changedLineAlpha;
        AddedLine = Brush(added, lineAlpha);
        RemovedLine = Brush(removed, lineAlpha);
        ChangedLine = Brush(changed, changedLineAlpha);
        AddedWord = Brush(added, wordAlpha);
        RemovedWord = Brush(removed, wordAlpha);
        AddedMark = new ImmutablePen(Brush(added, 0xFF), 1.5);
        RemovedMark = new ImmutablePen(Brush(removed, 0xFF), 1);
        AddedGlyph = Brush(added, 0xFF);
        RemovedGlyph = Brush(removed, 0xFF);
        ChangedGlyph = Brush(changed, 0xFF);
        Current = Brush(current, 0xC0);
        Glyph = Brush(glyph, 0xFF);
    }

    public DiffTheme Theme { get; }
    /// <summary>The editor background the tints are made for.</summary>
    public Color Background { get; }
    public Color Added { get; }
    public Color Removed { get; }
    public Color Changed { get; }
    public byte LineAlpha { get; }
    public byte WordAlpha { get; }
    public byte ChangedLineAlpha { get; }

    public IBrush AddedLine { get; }
    public IBrush RemovedLine { get; }
    public IBrush ChangedLine { get; }
    public IBrush AddedWord { get; }
    public IBrush RemovedWord { get; }
    /// <summary>The underline under added words and the line through removed words.</summary>
    public IPen AddedMark { get; }
    public IPen RemovedMark { get; }
    public IBrush AddedGlyph { get; }
    public IBrush RemovedGlyph { get; }
    public IBrush ChangedGlyph { get; }
    /// <summary>The gutter's mark on the change shown as current.</summary>
    public IBrush Current { get; }
    /// <summary>The text drawn on the current change's mark.</summary>
    public IBrush Glyph { get; }

    public static IBrush Space { get; } = new ImmutableSolidColorBrush(Color.FromArgb(0x1C, 0x80, 0x80, 0x80));
    public static IPen SpaceHatch { get; } = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80)), 1);

    public static DiffPalette Light { get; } = new(DiffTheme.Light, Color.Parse("#FFFFFF"),
        Color.Parse("#009E73"), Color.Parse("#D55E00"), Color.Parse("#8E6BBF"), 0x40, 0x80, 0x38, Color.Parse("#1F6FEB"), Colors.White);

    public static DiffPalette Dark { get; } = new(DiffTheme.Dark, Color.Parse("#1E1E1E"),
        Color.Parse("#2BC48A"), Color.Parse("#F07A3A"), Color.Parse("#A88BE0"), 0x48, 0x90, 0x48, Color.Parse("#4C9AFF"), Colors.Black);

    public static DiffPalette HighContrast { get; } = new(DiffTheme.HighContrast, Color.Parse("#000000"),
        Color.Parse("#3FE0A0"), Color.Parse("#FF8C40"), Color.Parse("#A88BE0"), 0x70, 0xC0, 0x70, Color.Parse("#FFFF00"), Colors.Black);

    public static IReadOnlyList<DiffPalette> All { get; } = [Light, Dark, HighContrast];

    /// <summary>The theme for the system's contrast setting and the app's light or dark look: high contrast wins.</summary>
    public static DiffTheme ThemeFor(bool highContrast, bool dark) =>
        highContrast ? DiffTheme.HighContrast : dark ? DiffTheme.Dark : DiffTheme.Light;

    public static DiffPalette For(DiffTheme theme) => theme switch
    {
        DiffTheme.Dark => Dark,
        DiffTheme.HighContrast => HighContrast,
        _ => Light,
    };

    /// <summary>The hue of a role.</summary>
    public Color Of(DiffRole role) => role switch
    {
        DiffRole.Added => Added,
        DiffRole.Removed => Removed,
        DiffRole.Changed => Changed,
        _ => Background,
    };

    /// <summary>The tint of a whole line of this kind.</summary>
    public IBrush? LineBrush(DiffLineKind kind) => kind switch
    {
        DiffLineKind.Added => AddedLine,
        DiffLineKind.Removed => RemovedLine,
        DiffLineKind.Changed => ChangedLine,
        _ => null,
    };

    /// <summary>The colour of the gutter sign of a line of this kind.</summary>
    public IBrush? GlyphBrush(DiffLineKind kind) => kind switch
    {
        DiffLineKind.Added => AddedGlyph,
        DiffLineKind.Removed => RemovedGlyph,
        DiffLineKind.Changed => ChangedGlyph,
        _ => null,
    };

    /// <summary>The colour of the changed words on the left (removed) or right (added) side.</summary>
    public IBrush WordBrush(bool leftSide) => DiffMarks.WordRole(leftSide) == DiffRole.Removed ? RemovedWord : AddedWord;

    /// <summary>A tint as it shows on the background (alpha blended), for the tests' colour checks.</summary>
    public Color Blend(Color color, byte alpha) => Blend(color, alpha, Background);

    public static Color Blend(Color color, byte alpha, Color under)
    {
        double a = alpha / 255.0;
        byte Mix(byte c, byte b) => (byte)System.Math.Round(c * a + b * (1 - a));
        return Color.FromRgb(Mix(color.R, under.R), Mix(color.G, under.G), Mix(color.B, under.B));
    }

    private static ImmutableSolidColorBrush Brush(Color c, byte alpha) => new ImmutableSolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
}
