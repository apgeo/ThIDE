// The rule that keeps the two scene builders honest: the script generator is frozen (bug fixes
// only), so every spec field added since that it does not draw is named as left out
// (SceneBuilders.GeneratorLeavesOut / NotDrawnByTheGenerator), and the user is told instead of
// getting an incomplete picture without a word. The spec's fields are walked by reflection and
// held to the fields the spec had when the generator was frozen (Goldens/generator-frozen-spec-fields.txt).
// Invented specs only; nothing here runs Blender.

using System.Collections;
using System.Reflection;
using System.Text.Json.Serialization;
using Therion.Blender;

namespace Therion.Blender.Tests;

public class GeneratorLeftOutTests
{
    /// <summary>The fields added after the freeze that the generator draws all the same, because
    /// it draws them through the planners it shares with the player: the route camera (and the
    /// tours, which are routes) comes from CameraPlanner, which the generator's script keys.</summary>
    private static readonly string[] DrawnThroughSharedPlanners = ["camera.route", "camera.template=Route"];

    [Fact]
    public void EverySpecFieldAddedSinceTheGeneratorWasFrozen_IsDrawnByItOrNamedAsLeftOut()
    {
        var frozen = File.ReadAllLines(CameraScriptGoldenTests.GoldenPath("generator-frozen-spec-fields.txt"))
            .Where(l => l.Length > 0 && !l.StartsWith('#')).ToHashSet(StringComparer.Ordinal);
        var unnamed = SpecFields()
            .Where(f => !frozen.Contains(f) && !Covered(f, SceneBuilders.GeneratorLeavesOut) && !Covered(f, DrawnThroughSharedPlanners))
            .ToList();
        Assert.True(unnamed.Count == 0,
            "These spec fields were added after the script generator was frozen, and it neither draws them nor names them as left out. "
            + "Add each to SceneBuilders.GeneratorLeavesOut and NotDrawnByTheGenerator (or, if the generator draws it through a "
            + "planner it shares with the player, to DrawnThroughSharedPlanners here):\n" + string.Join("\n", unnamed));
    }

    [Fact]
    public void TheFrozenFields_AreStillThere()
    {
        // A field of the freeze that is gone means the walk changed, not the spec: the snapshot
        // would then hold nothing to account.
        var now = SpecFields().ToHashSet(StringComparer.Ordinal);
        var frozen = File.ReadAllLines(CameraScriptGoldenTests.GoldenPath("generator-frozen-spec-fields.txt"))
            .Where(l => l.Length > 0 && !l.StartsWith('#'));
        Assert.Empty(frozen.Where(f => !now.Contains(f)));
    }

    /// <summary>A spec that sets each field the generator leaves out, by its name.</summary>
    private static readonly Dictionary<string, Func<SceneSpec, SceneSpec>> Setting = new(StringComparer.Ordinal)
    {
        ["labels.overlays.subtitle"] = s => Overlays(s, o => o with { Subtitle = "a subtitle" }),
        ["labels.overlays.titleSeconds"] = s => Overlays(s, o => o with { TitleSeconds = 3 }),
        ["labels.overlays.titleFade"] = s => Overlays(s, o => o with { TitleFade = 1 }),
        ["labels.overlays.titleFadeIn"] = s => Overlays(s, o => o with { TitleFadeIn = 1 }),
        ["labels.overlays.titleFadeOut"] = s => Overlays(s, o => o with { TitleFadeOut = 1 }),
        ["labels.overlays.credits"] = s => Overlays(s, o => o with { Credits = "invented survey team" }),
        ["labels.overlays.corner"] = s => Overlays(s, o => o with { Corner = "CC BY" }),
        ["labels.overlays.cornerCaptions"] = s => Overlays(s, o => o with { CornerCaptions = [new CaptionSpec { Text = "a", Start = 0, End = 1 }] }),
        ["labels.overlays.captions"] = s => Overlays(s, o => o with { Captions = [new CaptionSpec { Text = "a", Start = 0, End = 1 }] }),
        ["labels.overlays.endCard"] = s => Overlays(s, o => o with { EndCard = new EndCardSpec { Text = "the end" } }),
        ["labels.overlays.fadeFromBlack"] = s => Overlays(s, o => o with { FadeFromBlack = 1 }),
        ["labels.overlays.fadeToBlack"] = s => Overlays(s, o => o with { FadeToBlack = 1 }),
        ["annotations"] = s => s with { Annotations = [new AnnotationSpec { Kind = AnnotationKind.Label, Text = "here", Station = "1" }] },
        ["reveal"] = s => s with { Reveal = new RevealSpec() },
        ["lighting.hdriRotation"] = s => s with { Lighting = s.Lighting with { Rig = LightingRig.HdriFile, HdriPath = "sky.exr", HdriRotation = 90 } },
        ["lighting.lampReach"] = s => s with { Lighting = s.Lighting with { Rig = LightingRig.Headlamp, LampReach = true } },
        ["surface.cutaway"] = s => s with { Surface = new SurfaceSpec { Mode = SurfaceMode.Solid, Cutaway = new CutawaySpec() } },
    };

    [Fact]
    public void EachFieldTheGeneratorLeavesOut_IsNamedWhenASpecSetsIt()
    {
        Assert.Equal(SceneBuilders.GeneratorLeavesOut.Order(StringComparer.Ordinal), Setting.Keys.Order(StringComparer.Ordinal));
        var plain = SceneSpecTests.ValidSpec() with { Labels = new LabelsSpec() };
        Assert.Empty(SceneBuilders.NotDrawnByTheGenerator(plain));
        foreach (var (name, set) in Setting)
            Assert.True(SceneBuilders.NotDrawnByTheGenerator(set(plain)).Contains(name), $"a spec that sets {name} does not name it as left out");
    }

    [Fact]
    public void ARenderByTheGenerator_NamesWhatItLeavesOut()
    {
        var spec = SceneSpecTests.ValidSpec() with { Surface = new SurfaceSpec { Mode = SurfaceMode.Solid, Cutaway = new CutawaySpec() } };
        var choice = SceneBuilders.Choose(spec, new RenderOptions { Builder = SceneBuilder.Generator });
        Assert.Equal(SceneBuilder.Generator, choice.Builder);
        Assert.Contains("surface.cutaway", choice.LeftOut);
    }

    private static SceneSpec Overlays(SceneSpec spec, Func<OverlaySpec, OverlaySpec> change)
        => spec with { Labels = spec.Labels with { Overlays = change(spec.Labels.Overlays with { Title = "{cave}" }) } };

    /// <summary>A field is covered by a name when it is the name, or lies under it.</summary>
    private static bool Covered(string field, IEnumerable<string> names)
        => names.Any(n => field == n || field.StartsWith(n + ".", StringComparison.Ordinal)
                          || field.StartsWith(n + "[]", StringComparison.Ordinal) || field.StartsWith(n + "=", StringComparison.Ordinal));

    /// <summary>The spec's fields as its JSON names them, a path a field; an enum gives a path a
    /// value. Fields the JSON never holds are left out.</summary>
    internal static SortedSet<string> SpecFields()
    {
        var fields = new SortedSet<string>(StringComparer.Ordinal);
        Walk(typeof(SceneSpec), "", 0, fields);
        return fields;
    }

    private static void Walk(Type type, string path, int depth, SortedSet<string> fields)
    {
        if (depth > 8) return;
        foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (p.GetMethod is null || p.SetMethod is null) continue;
            if (p.GetCustomAttribute<JsonIgnoreAttribute>() is { Condition: JsonIgnoreCondition.Always }) continue;
            string name = char.ToLowerInvariant(p.Name[0]) + p.Name[1..];
            Leaf(p.PropertyType, path.Length == 0 ? name : path + "." + name, depth, fields);
        }
    }

    private static void Leaf(Type type, string path, int depth, SortedSet<string> fields)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        if (t.IsEnum)
        {
            foreach (string value in Enum.GetNames(t)) fields.Add(path + "=" + value);
            return;
        }
        if (t.IsPrimitive || t == typeof(string) || t == typeof(decimal))
        {
            fields.Add(path);
            return;
        }
        if (t.IsGenericType && t.GetGenericArguments().Length == 1 && typeof(IEnumerable).IsAssignableFrom(t))
        {
            Leaf(t.GetGenericArguments()[0], path + "[]", depth + 1, fields);
            return;
        }
        if (t.IsGenericType && t.GetGenericArguments().Length == 2)
        {
            fields.Add(path + "{}");
            Leaf(t.GetGenericArguments()[1], path + "{}", depth + 1, fields);
            return;
        }
        if (t.IsArray)
        {
            Leaf(t.GetElementType()!, path + "[]", depth + 1, fields);
            return;
        }
        if (t.Namespace?.StartsWith("Therion", StringComparison.Ordinal) == true)
        {
            fields.Add(path);
            Walk(t, path, depth + 1, fields);
            return;
        }
        fields.Add(path + ":" + t.Name);
    }
}
