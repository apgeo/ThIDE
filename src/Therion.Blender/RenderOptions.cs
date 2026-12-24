// How a render is to be made, beside what it shows (SceneSpec): which of the two scene builders
// builds the scene in Blender, whether it is a quick draft, and what becomes of the frames of a
// render in two stages. Plain data, and one pure function that says which builder a spec gets.
//
// There are two builders. The player builds a scene from a scene plan; it draws the texts over
// the picture in a second stage, renders drafts and can go on with a render that was stopped. The
// script generator writes a Python script for the one scene; it is kept as it was, for
// comparison, and for whatever a later spec may ask for before the player carries it.

using Therion.Blender.Plan;

namespace Therion.Blender;

/// <summary>What builds the scene in Blender.</summary>
public enum SceneBuilder
{
    /// <summary>The player when it carries everything the spec asks for, otherwise the script
    /// generator. The player carries every spec there is, so this is the player.</summary>
    Auto,
    /// <summary>The player; a spec it cannot carry is refused, with what it cannot carry.</summary>
    Player,
    /// <summary>The script generator.</summary>
    Generator,
}

/// <summary>How a render is to be made.</summary>
public sealed record RenderOptions
{
    public SceneBuilder Builder { get; init; } = SceneBuilder.Auto;

    /// <summary>A quick draft instead of the render: half the size, in Blender's solid view,
    /// written beside the real output under the base name with <c>-draft</c> added. Always built
    /// by the player, whatever <see cref="Builder"/> says.</summary>
    public bool Draft { get; init; }

    /// <summary>Keep the frames a movie is made from. The render then takes two stages (the
    /// frames, then the output from them) whether it has texts or not.</summary>
    public bool KeepFrames { get; init; }

    /// <summary>Render nothing: write the output again from the frames in
    /// <see cref="FramesDirectory"/>, with the texts as the spec has them now. For a title or a
    /// caption that changed; the scene must be the one the frames were rendered from.</summary>
    public bool ComposeOnly { get; init; }

    /// <summary>Where the frames of a render in two stages are kept. A render that finds frames
    /// of the same scene there goes on with them, so a render that was stopped can be started
    /// again. Null keeps them in the render's scratch folder (or, with <see cref="KeepFrames"/>,
    /// in <c>&lt;base name&gt;-frames</c> beside the output), where nothing is continued.</summary>
    public string? FramesDirectory { get; init; }

    /// <summary>Render only these frames of the scene's first stage into
    /// <see cref="FramesDirectory"/> (which it needs), and write no output: several renders,
    /// one per GPU, can share one frames folder, each with a range of its own, and the output is
    /// written from them after with <see cref="ComposeOnly"/>. A range of frames that are there
    /// already, from the same scene, renders nothing. Not for a film: a range belongs to one
    /// scene (render one shot of it alone).</summary>
    public FrameRange? FrameRange { get; init; }

    /// <summary>Whether the walls are split into parts the render can leave out where the camera
    /// is far from them (<see cref="WallPartsMode"/>).</summary>
    public WallPartsMode Parts { get; init; } = WallPartsMode.Auto;

    /// <summary>The name a queue of renders lists this render under; null for the output's base
    /// name.</summary>
    public string? JobName { get; init; }

    /// <summary>Who asks for the render, for a queue of renders to say: "panel", "agent", or a
    /// name of the caller's; null when nobody says.</summary>
    public string? Owner { get; init; }
}

/// <summary>Frames <see cref="First"/> to <see cref="Last"/> of a scene, both counted, from 1.</summary>
public sealed record FrameRange(int First, int Last)
{
    /// <summary>How many frames the range holds.</summary>
    public int Count => Last - First + 1;

    /// <summary>Reads "A-B"; null when the text is not two frame numbers with the first no
    /// larger than the second, both from 1.</summary>
    public static FrameRange? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split('-');
        if (parts.Length != 2
            || !int.TryParse(parts[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int first)
            || !int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int last)
            || first < 1 || last < first)
            return null;
        return new FrameRange(first, last);
    }

    public override string ToString() => $"{First}-{Last}";
}

/// <summary>Whether a cave's walls are written as one mesh or as parts
/// (<see cref="Therion.CaveGeometry.WallParts"/>).</summary>
public enum WallPartsMode
{
    /// <summary>Parts for a large cave (<see cref="Therion.CaveGeometry.WallParts.IsLarge"/>),
    /// one mesh otherwise.</summary>
    Auto,
    /// <summary>Always parts.</summary>
    On,
    /// <summary>Always one mesh.</summary>
    Off,
}

/// <summary>Which builder a spec gets, and why.</summary>
/// <param name="Builder">The builder that builds the scene; meaningless when
/// <paramref name="Refusal"/> is set.</param>
/// <param name="NotCarried">The settings of the spec the player does not carry
/// (<see cref="ScenePlanBuilder.NotCarried"/>), when they decided: they made
/// <see cref="SceneBuilder.Auto"/> take the script generator, or the player refuse.</param>
/// <param name="LeftOut">The settings of the spec the chosen builder does not show: for the
/// script generator the texts only the player draws, for a draft what the player does not
/// carry.</param>
/// <param name="Refusal">Why the render cannot be made as asked; null when it can.</param>
public sealed record SceneBuilderChoice(
    SceneBuilder Builder, IReadOnlyList<string> NotCarried, IReadOnlyList<string> LeftOut, string? Refusal = null);

/// <summary>Chooses between the two scene builders.</summary>
public static class SceneBuilders
{
    /// <summary>What a render, an export or a choice by the script generator says of it: that it
    /// is the old builder, kept for testing and reference with bug fixes only, and that new
    /// features go only into the player. No date is set for its removal.</summary>
    public const string GeneratorDeprecation =
        "The script generator (builder \"generator\") is the old builder, deprecated and kept for testing and reference: "
        + "it gets bug fixes only, and new features go only into the player (builder \"auto\" or \"player\"), "
        + "which builds every scene. What it does not draw is named as left out.";

    /// <summary>
    /// The builder for <paramref name="spec"/> under <paramref name="options"/>. A draft is
    /// always the player's. Otherwise <see cref="SceneBuilder.Auto"/> takes the player when it
    /// carries the whole spec and the script generator when it does not;
    /// <see cref="SceneBuilder.Player"/> refuses a spec the player cannot carry; and keeping the
    /// frames or composing from them needs the player.
    /// </summary>
    /// <remarks>The player carries every spec (<see cref="ScenePlanBuilder.NotCarried"/> is
    /// empty), so <see cref="SceneBuilder.Auto"/> is the player and the player refuses nothing;
    /// the script generator builds a scene only when it is asked for.</remarks>
    public static SceneBuilderChoice Choose(SceneSpec spec, RenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return Choose(spec, options, ScenePlanBuilder.NotCarried(spec));
    }

    /// <summary><see cref="Choose(SceneSpec, RenderOptions?)"/> for a spec of which the player
    /// does not carry <paramref name="lost"/>: the rule itself, whatever the player carries
    /// today.</summary>
    internal static SceneBuilderChoice Choose(SceneSpec spec, RenderOptions? options, IReadOnlyList<string> lost)
    {
        options ??= new RenderOptions();
        if (options.Draft)
            return new SceneBuilderChoice(SceneBuilder.Player, [], lost);

        bool staged = options.KeepFrames || options.ComposeOnly || options.FrameRange is not null;
        string stagedWhat = options.ComposeOnly ? "Writing the output from the frames that are there"
            : options.FrameRange is not null ? "Rendering a range of frames" : "Keeping the frames";
        switch (options.Builder)
        {
            case SceneBuilder.Generator:
                return staged
                    ? new SceneBuilderChoice(SceneBuilder.Generator, [], [],
                        $"{stagedWhat} needs the player: the script generator renders in one stage.")
                    : new SceneBuilderChoice(SceneBuilder.Generator, [], NotDrawnByTheGenerator(spec));

            case SceneBuilder.Player:
                return lost.Count == 0
                    ? new SceneBuilderChoice(SceneBuilder.Player, [], [])
                    : new SceneBuilderChoice(SceneBuilder.Player, lost, [],
                        $"The player cannot build this scene: it does not carry {string.Join(", ", lost)}. " +
                        "Choose the script generator, or let the builder be chosen automatically.");

            case SceneBuilder.Auto:
                if (lost.Count == 0) return new SceneBuilderChoice(SceneBuilder.Player, [], []);
                return staged
                    ? new SceneBuilderChoice(SceneBuilder.Generator, lost, [],
                        $"{stagedWhat} needs the player, which does not carry {string.Join(", ", lost)}.")
                    : new SceneBuilderChoice(SceneBuilder.Generator, lost, NotDrawnByTheGenerator(spec));

            default:
                throw new ArgumentOutOfRangeException(nameof(options), options.Builder, "Unknown scene builder.");
        }
    }

    /// <summary>Every name <see cref="NotDrawnByTheGenerator"/> may give: the spec's fields that
    /// were added after the script generator was frozen (or that only the player ever drew), as
    /// field paths; a name stands for the field and everything under it. A spec field or feature
    /// added from now on that the generator does not draw is added here and to
    /// <see cref="NotDrawnByTheGenerator"/>, so that a render by the generator names it instead of
    /// leaving it out unsaid (a test holds the spec's fields to this).</summary>
    public static readonly IReadOnlyList<string> GeneratorLeavesOut =
    [
        "labels.overlays.subtitle", "labels.overlays.titleSeconds", "labels.overlays.titleFade",
        "labels.overlays.titleFadeIn", "labels.overlays.titleFadeOut", "labels.overlays.credits",
        "labels.overlays.corner", "labels.overlays.cornerCaptions", "labels.overlays.captions",
        "labels.overlays.endCard", "labels.overlays.fadeFromBlack", "labels.overlays.fadeToBlack",
        "annotations", "reveal", "lighting.hdriRotation", "lighting.lampReach", "surface.cutaway",
    ];

    /// <summary>What of <paramref name="spec"/> a generated script does not draw, as field
    /// paths (<see cref="GeneratorLeavesOut"/>): everything that was added after the script
    /// generator was frozen, which only the player draws: the later overlays, the annotations,
    /// the reveal, the turn of an HDRI image, the reach of the head lamp and the cut-away of the
    /// terrain.</summary>
    public static IReadOnlyList<string> NotDrawnByTheGenerator(SceneSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var overlays = spec.Labels.Overlays;
        var lost = new List<string>();
        bool titled = !string.IsNullOrWhiteSpace(overlays.Title);
        if (titled && !string.IsNullOrWhiteSpace(overlays.Subtitle)) lost.Add("labels.overlays.subtitle");
        if (titled && overlays.TitleSeconds is not null) lost.Add("labels.overlays.titleSeconds");
        if (titled && overlays.TitleFade is not null) lost.Add("labels.overlays.titleFade");
        if (titled && overlays.TitleFadeIn is not null) lost.Add("labels.overlays.titleFadeIn");
        if (titled && overlays.TitleFadeOut is not null) lost.Add("labels.overlays.titleFadeOut");
        if (!string.IsNullOrWhiteSpace(overlays.Credits)) lost.Add("labels.overlays.credits");
        if (!string.IsNullOrWhiteSpace(overlays.Corner)) lost.Add("labels.overlays.corner");
        if (overlays.CornerCaptions.Count > 0) lost.Add("labels.overlays.cornerCaptions");
        if (overlays.Captions.Count > 0) lost.Add("labels.overlays.captions");
        if (overlays.EndCard is not null) lost.Add("labels.overlays.endCard");
        if (overlays.FadeFromBlack > 0) lost.Add("labels.overlays.fadeFromBlack");
        if (overlays.FadeToBlack > 0) lost.Add("labels.overlays.fadeToBlack");
        if (spec.Annotations.Count > 0) lost.Add("annotations");
        if (RevealPlanner.Applies(spec)) lost.Add("reveal");
        if (spec.Lighting is { Rig: LightingRig.HdriFile, HdriRotation: not 0.0 }) lost.Add("lighting.hdriRotation");
        if (spec.Lighting is { Rig: LightingRig.Headlamp, LampReach: true }) lost.Add("lighting.lampReach");
        if (spec.Surface is { Mode: not SurfaceMode.Off, Cutaway: not null }) lost.Add("surface.cutaway");
        return lost;
    }
}
