// The diff colours keep added, removed and edited lines apart for everyone: on a simulation of each
// common colour blindness (Machado et al. 2009, severity 1: protanopia, deuteranopia, tritanopia) the
// three line tints, and the added and removed word tints, stay far apart (CIE76 ΔE on the blended colour),
// in the light, dark and high-contrast themes. The old green / red pair does not: that is the reported case.

using Avalonia.Media;
using Therion.Vcs;
using ThIDE.Editor;

namespace ThIDE.Tests;

public sealed class DiffPaletteTests
{
    private static readonly Dictionary<string, double[,]> Vision = new()
    {
        ["normal"] = new double[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } },
        ["protanopia"] = new[,] { { 0.152286, 1.052583, -0.204868 }, { 0.114503, 0.786281, 0.099216 }, { -0.003882, -0.048116, 1.051998 } },
        ["deuteranopia"] = new[,] { { 0.367322, 0.860646, -0.227968 }, { 0.280085, 0.672501, 0.047413 }, { -0.011820, 0.042940, 0.968881 } },
        ["tritanopia"] = new[,] { { 1.255528, -0.076749, -0.178779 }, { -0.078411, 0.930809, 0.147602 }, { 0.004733, 0.691367, 0.303900 } },
    };

    private static double Linear(double c) { c /= 255; return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
    private static double Gamma(double c) { c = Math.Clamp(c, 0, 1); return 255 * (c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055); }

    private static double[] Simulate(Color c, double[,] m)
    {
        var l = new[] { Linear(c.R), Linear(c.G), Linear(c.B) };
        var o = new double[3];
        for (int i = 0; i < 3; i++) o[i] = Gamma(m[i, 0] * l[0] + m[i, 1] * l[1] + m[i, 2] * l[2]);
        return o;
    }

    private static double[] Lab(double[] rgb)
    {
        double r = Linear(rgb[0]), g = Linear(rgb[1]), b = Linear(rgb[2]);
        double x = (0.4124 * r + 0.3576 * g + 0.1805 * b) / 0.95047, y = 0.2126 * r + 0.7152 * g + 0.0722 * b, z = (0.0193 * r + 0.1192 * g + 0.9505 * b) / 1.08883;
        static double F(double t) => t > 0.008856 ? Math.Cbrt(t) : 7.787 * t + 16.0 / 116;
        return [116 * F(y) - 16, 500 * (F(x) - F(y)), 200 * (F(y) - F(z))];
    }

    private static double DeltaE(Color a, Color b, double[,] vision)
    {
        var la = Lab(Simulate(a, vision));
        var lb = Lab(Simulate(b, vision));
        return Math.Sqrt(Math.Pow(la[0] - lb[0], 2) + Math.Pow(la[1] - lb[1], 2) + Math.Pow(la[2] - lb[2], 2));
    }

    private static void AllApart(IReadOnlyDictionary<string, Color> colors, double min, string what)
    {
        var names = colors.Keys.ToList();
        foreach (var (vision, m) in Vision)
            for (int i = 0; i < names.Count; i++)
                for (int j = i + 1; j < names.Count; j++)
                {
                    var d = DeltaE(colors[names[i]], colors[names[j]], m);
                    Assert.True(d >= min, $"{what}: {names[i]} and {names[j]} are {d:0.0} apart for {vision} (at least {min} wanted)");
                }
    }

    public static TheoryData<string> Themes => new() { "Light", "Dark", "HighContrast" };
    private static DiffPalette Of(string theme) => DiffPalette.For(Enum.Parse<DiffTheme>(theme));

    [Theory]
    [MemberData(nameof(Themes))]
    public void Added_removed_and_edited_lines_stay_apart_in_every_kind_of_colour_vision(string theme)
    {
        var p = Of(theme);
        AllApart(new Dictionary<string, Color>
        {
            ["added"] = p.Blend(p.Added, p.LineAlpha),
            ["removed"] = p.Blend(p.Removed, p.LineAlpha),
            ["edited"] = p.Blend(p.Changed, p.ChangedLineAlpha),
            ["unchanged"] = p.Background,
        }, 7, theme + " lines");
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void Added_and_removed_words_stay_apart_in_every_kind_of_colour_vision(string theme)
    {
        var p = Of(theme);
        // A changed word is drawn on its edited line's tint.
        var line = p.Blend(p.Changed, p.ChangedLineAlpha);
        AllApart(new Dictionary<string, Color>
        {
            ["added word"] = DiffPalette.Blend(p.Added, p.WordAlpha, line),
            ["removed word"] = DiffPalette.Blend(p.Removed, p.WordAlpha, line),
        }, 15, theme + " words");
        AllApart(new Dictionary<string, Color>
        {
            ["added word"] = p.Blend(p.Added, p.WordAlpha),
            ["removed word"] = p.Blend(p.Removed, p.WordAlpha),
        }, 15, theme + " words on the background");
    }

    [Fact]
    public void The_old_green_and_red_were_alike_for_red_green_colour_blindness()
    {
        var white = Colors.White;
        var green = DiffPalette.Blend(Color.FromRgb(0x2E, 0xA0, 0x43), 0x2E, white);
        var red = DiffPalette.Blend(Color.FromRgb(0xE5, 0x39, 0x35), 0x2E, white);
        Assert.True(DeltaE(green, red, Vision["deuteranopia"]) < 7);
    }

    [Fact]
    public void Every_kind_of_line_has_a_brush_and_a_sign()
    {
        foreach (var p in DiffPalette.All)
            foreach (var kind in new[] { DiffLineKind.Added, DiffLineKind.Removed, DiffLineKind.Changed })
            {
                Assert.NotNull(p.LineBrush(kind));
                Assert.NotNull(p.GlyphBrush(kind));
                Assert.NotEmpty(DiffMarks.Glyph(kind));
            }
        Assert.Null(DiffPalette.Light.LineBrush(DiffLineKind.Same));
        Assert.NotSame(DiffPalette.Light.WordBrush(leftSide: true), DiffPalette.Light.WordBrush(leftSide: false));
    }

    [Theory]
    [InlineData(false, false, "Light")]
    [InlineData(false, true, "Dark")]
    [InlineData(true, false, "HighContrast")]
    [InlineData(true, true, "HighContrast")]
    public void High_contrast_wins_over_the_light_or_dark_look(bool highContrast, bool dark, string expected)
    {
        var theme = Enum.Parse<DiffTheme>(expected);
        Assert.Equal(theme, DiffPalette.ThemeFor(highContrast, dark));
        Assert.Same(DiffPalette.For(theme), DiffPalette.For(DiffPalette.ThemeFor(highContrast, dark)));
    }
}
