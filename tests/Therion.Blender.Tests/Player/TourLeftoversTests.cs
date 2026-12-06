// What the composites work left undone, without Blender: the priority deciding which side
// passages a count of them takes, the table and the notes of a tour in Romanian, and the
// built-in composites under their Romanian names. The cave is invented (SceneProbe/TourCave).

using Therion.Blender.Plan;
using Therion.Blender.Presets;
using Therion.Blender.Tests.SceneProbe;
using Therion.CaveGeometry;

namespace Therion.Blender.Tests.Player;

public class TourLeftoversTests
{
    private static readonly Lazy<GeometryResult> Cave = new(() => GeometryStage.Build(TourCave.Build()));

    private static TourPlan Plan(TourOptions options) => TourPlanner.Plan(Cave.Value.Centerline, Cave.Value.RecenteredModel, options);

    private static IEnumerable<string> Chosen(TourPlan plan) => plan.Branches.Where(b => b.Chosen).Select(b => b.Id);

    // ---- priority within the count ----

    [Fact]
    public void WithinTheCount_ThoseThePriorityNames_AreChosenFirst_InItsOrder_ThenByRank()
    {
        // By rank alone two places go to B3 and B1 (ranks 1 and 2).
        Assert.Equal(["B1", "B3"], Chosen(Plan(new TourOptions { MaxCount = 2 })));
        // Named, B5 (a lead, the lowest ranked) and B4 take them, whatever their rank.
        Assert.Equal(["B4", "B5"], Chosen(Plan(new TourOptions { MaxCount = 2, Priority = ["b5", "B4"] })));
        // One place: the first named.
        Assert.Equal(["B5"], Chosen(Plan(new TourOptions { MaxCount = 1, Priority = ["B5", "B4"] })));
        // Places left over go by rank; a name of no branch, or of one too short, takes none.
        Assert.Equal(["B3", "B4"], Chosen(Plan(new TourOptions { MaxCount = 2, Priority = ["B9", "B2", "B4"] })));
        var plan = Plan(new TourOptions { MaxCount = 2, Priority = ["B5", "B4"] });
        Assert.Equal(TourChoice.OverCount, plan.Branches.Single(b => b.Id == "B3").Choice);
        // Without a count to meet, the priority changes nothing.
        Assert.Equal(Chosen(Plan(new TourOptions())), Chosen(Plan(new TourOptions { Priority = ["B5", "B4"] })));
    }

    [Fact]
    public void ATourSpecsPriority_ReachesTheChoice_AsWellAsTheTimeBudget()
    {
        var spec = new TourSpec { MaxCount = 2, Priority = ["B5", "B4"] };
        Assert.Equal(["B5", "B4"], spec.ToOptions().Priority);
        var tour = TourBuilder.Build(Cave.Value, spec);
        Assert.Equal(["trunk", "B4", "B5"], tour.Rows.Where(r => r.Chosen).Select(r => r.Id));
    }

    // ---- a tour in Romanian ----

    [Fact]
    public void InRomanian_TheTableTheSummaryAndTheNotes_AreInRomanian_AndInEnglishAsBefore()
    {
        var en = TourBuilder.Build(Cave.Value, new TourSpec { TourSeconds = 40 });
        var ro = TourBuilder.Build(Cave.Value, new TourSpec { TourSeconds = 40, Language = "ro" });
        Assert.Equal(("en", "ro"), (en.Language, ro.Language));

        string[] lines = ro.TableText().Split('\n');
        Assert.StartsWith("Ramură", lines[0]);
        Assert.Contains("Joncțiune", lines[0]);
        Assert.Contains("Aleasă", lines[0]);
        Assert.Matches(@"^B4\s+t9 → t13\s+90 m\s+ocolire\s", lines[5]);
        Assert.Matches(@"^B2\s+t6\s+8 m\s.*nu \(scurtă\)\s+skip", lines[3]);
        Assert.Matches(@"^trunk\s.*\sda\s", lines[1]);
        Assert.StartsWith("Branch", en.TableText());
        Assert.Matches(@"^B2\s+t6\s+8 m\s.*no \(short\)\s+skip", en.TableText().Split('\n')[3]);

        Assert.StartsWith("un parcurs de ", ro.SummaryText());
        Assert.StartsWith("a tour of ", en.SummaryText());
        Assert.Contains("Filmul: ", ro.ReadmeText());
        Assert.Contains(" secvențe.", ro.ReadmeText());

        // The same notes, one for one, each in its language.
        Assert.Equal(en.Notices.Count, ro.Notices.Count);
        Assert.NotEmpty(ro.Notices);
        Assert.Contains(en.Notices, n => n.StartsWith("The tour stays in the part of the cave it starts in", StringComparison.Ordinal));
        Assert.Contains(ro.Notices, n => n.StartsWith("Parcursul rămâne în partea peșterii în care începe", StringComparison.Ordinal));
        Assert.DoesNotContain(ro.Notices, n => n.Contains(" the ", StringComparison.Ordinal) || n.Contains("tour", StringComparison.Ordinal));
    }

    [Fact]
    public void InRomanian_EveryKindOfNote_IsInRomanian()
    {
        // Budgets that leave things out, cut flights back short, and names of nothing.
        var specs = new[]
        {
            new TourSpec { Language = "ro", TourSeconds = 12, Mode = TourBranchMode.Return },
            new TourSpec { Language = "ro", BranchSeconds = 2, Mode = TourBranchMode.Return },
            new TourSpec { Language = "ro", TourSeconds = 60, Mode = TourBranchMode.Return, Priority = ["B9"], Include = ["nowhere"] },
            new TourSpec { Language = "ro", Modes = new Dictionary<string, TourBranchMode> { ["B4"] = TourBranchMode.Return, ["B8"] = TourBranchMode.Cut } },
        };
        var notices = specs.SelectMany(s => TourBuilder.Build(Cave.Value, s).Notices).Distinct().ToList();
        Assert.True(notices.Count >= 6, string.Join("\n", notices));
        string[] english = ["The tour", "is left", "is flown", "names no", "is a bypass", "is not visited", "takes more than", "The main passage"];
        Assert.All(notices, n => Assert.DoesNotContain(english, e => n.Contains(e, StringComparison.Ordinal)));
        Assert.Contains(notices, n => n.Contains("„B9” (priority) nu numește", StringComparison.Ordinal));
        Assert.Contains(notices, n => n.Contains("„nowhere” (include sau exclude)", StringComparison.Ordinal));
        Assert.Contains(notices, n => n.Contains("„B8” (modes)", StringComparison.Ordinal));
        Assert.Contains(notices, n => n.StartsWith("B4 este o ocolire", StringComparison.Ordinal));
    }

    // ---- the built-in composites in Romanian ----

    [Fact]
    public void TheBuiltInComposites_HaveRomanianNames_ThatFindThem_AndAUsersKeepsItsOwn()
    {
        var names = BuiltInComposites.All.Select(c => BuiltInComposites.LocalName(c, "ro")).ToList();
        Assert.Equal(["Prezentare", "Parcurs complet", "Istoria explorării"], names);
        Assert.Equal(BuiltInComposites.All.Select(c => c.Name), BuiltInComposites.All.Select(c => BuiltInComposites.LocalName(c, "en")));
        Assert.All(BuiltInComposites.All, c => Assert.NotEqual(c.Description, BuiltInComposites.LocalDescription(c, "ro")));
        Assert.Equal(BuiltInComposites.All[0].Description, BuiltInComposites.LocalDescription(BuiltInComposites.All[0], null));

        // A Romanian name finds the composite as its own name does, in any case.
        Assert.Same(BuiltInComposites.All[1].Name, BuiltInComposites.ByName("parcurs COMPLET")!.Name);
        Assert.Equal("Exploration history", BuiltInComposites.ByName("Istoria explorării")!.Name);
        Assert.Null(BuiltInComposites.ByName("Parcurs"));
        // So a user's composite cannot take it either.
        Assert.Equal(PresetNameProblem.BuiltIn, PresetStore.NameProblem("Prezentare", composite: true));

        var mine = new CompositePreset { Name = "Showcase copy", Storyboard = BuiltInComposites.All[0].Storyboard };
        Assert.Equal("Showcase copy", BuiltInComposites.LocalName(mine, "ro"));
    }
}
