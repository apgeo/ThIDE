// The Blender panel's part of a batch of small additions, on its ViewModel: the two options of a
// reveal by date (a counter of months, time per survey date), deleting a composite of the user's,
// the built-in composites under their names in the interface's language, and the script
// generator said to be deprecated where it is chosen. A fake render service; no Blender, no view.
// Every file here is invented and written by the test.

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Therion.Blender;
using Therion.Blender.Execution;
using Therion.Blender.Presets;
using Therion.Blender.Sources;
using Therion.Cave3D;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

// The names and texts compared are read in a language this test sets: no test that switches the
// UI language may run beside these.
[Collection(UiLanguageCollection.Name)]
public sealed class BlenderDefaultsBatchPanelTests : System.IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "thide-vm-batch-" + System.Guid.NewGuid().ToString("N"));

    public BlenderDefaultsBatchPanelTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private sealed class Service : IBlenderRenderService
    {
        public RenderResult Result { get; set; } = new() { Succeeded = true, OutputPaths = ImmutableArray.Create("out/render.mp4"), FrameCount = 2 };

        public Task<RenderResult> RenderAsync(SceneSpec spec, RenderSource source, RenderOptions options, System.IProgress<RenderProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult(Result);

        public Task<string> ExportScriptAsync(SceneSpec spec, RenderSource source, string outputDir, System.IProgress<RenderProgress>? progress = null, CancellationToken ct = default, bool interactive = false)
            => Task.FromResult(Path.Combine(outputDir, "render.py"));
    }

    private sealed class Sources : IBlenderSourceProvider
    {
        public bool HasProject => false;
        public IReadOnlyList<ModelArtifact> DiscoverArtifacts() => [];
        public Task<RenderSource> AcquireAsync(ModelSourceRequest request, CancellationToken ct = default)
            => Task.FromResult(new RenderSource(new ResolvedModelSource { Path = "m.lox", Format = CaveSourceFormat.Lox, Kind = ModelSourceKind.ExternalFile }, []));
    }

    private BlenderAnimationViewModel Vm(Service? service = null, PresetStore? store = null)
        => new(service ?? new Service(), new Sources(), store) { UseExternalFile = true, ExternalFilePath = "m.lox" };

    // ---- a reveal by date ----

    [Fact]
    public void ByDate_MonthsAndTimePerDate_ReachTheSpec_AndAreOffOtherwise()
    {
        UiLanguageCollection.In(CultureInfo.InvariantCulture, () =>
        {
            var vm = Vm();
            vm.RevealMode = RevealChoice.Date;
            Assert.Equal((false, false), (vm.RevealCountMonths, vm.RevealPerDate));
            Assert.Equal((RevealCounterUnit.Year, RevealPacing.Even), (vm.CurrentSpec.Reveal!.CounterUnit, vm.CurrentSpec.Reveal.Pacing));

            vm.RevealCountMonths = true;
            vm.RevealPerDate = true;
            Assert.Equal((RevealCounterUnit.Month, RevealPacing.PerDate), (vm.CurrentSpec.Reveal!.CounterUnit, vm.CurrentSpec.Reveal.Pacing));
            Assert.Empty(vm.Blockers);

            // Another kind of reveal has neither, and nothing to refuse.
            vm.RevealMode = RevealChoice.Distance;
            Assert.Equal((RevealCounterUnit.Year, RevealPacing.Even), (vm.CurrentSpec.Reveal!.CounterUnit, vm.CurrentSpec.Reveal.Pacing));
            Assert.Empty(vm.Blockers);

            // A preset that has them shows them ticked.
            var store = new PresetStore(Path.Combine(_root, "presets"));
            store.Save(BuiltInPresets.OrbitShowcase() with
            {
                Name = "History by month", BuiltIn = false,
                Spec = BuiltInPresets.OrbitShowcase().Spec with
                {
                    Reveal = new RevealSpec { By = RevealBy.Date, CounterUnit = RevealCounterUnit.Month, Pacing = RevealPacing.PerDate },
                },
            });
            var loaded = Vm(store: store);
            loaded.SelectedPreset = loaded.Presets.Single(p => p.Name == "History by month");
            Assert.Equal((RevealChoice.Date, true, true), (loaded.RevealMode, loaded.RevealCountMonths, loaded.RevealPerDate));
        });
    }

    // ---- composites ----

    [Fact]
    public void AUsersComposite_CanBeDeleted_ABuiltInOneCannot()
    {
        UiLanguageCollection.In(CultureInfo.InvariantCulture, () =>
        {
            string presets = Path.Combine(_root, "presets");
            var store = new PresetStore(presets);
            store.SaveComposite(new CompositePreset { Name = "Mine", Storyboard = BuiltInComposites.All[0].Storyboard });
            var vm = Vm(store: store);

            vm.SelectedComposite = vm.Composites.First(c => c.Composite.BuiltIn);
            Assert.False(vm.DeleteCompositeCommand.CanExecute(null));

            vm.SelectedComposite = vm.Composites.Single(c => c.Name == "Mine");
            Assert.True(vm.SelectedComposite.CanDelete);
            Assert.True(vm.DeleteCompositeCommand.CanExecute(null));
            vm.DeleteCompositeCommand.Execute(null);

            Assert.DoesNotContain(vm.Composites, c => c.Name == "Mine");
            Assert.Empty(Directory.GetFiles(presets, "*" + PresetStore.CompositeExtension));
            Assert.Equal(string.Format(CultureInfo.CurrentCulture, Tr.Get("Blender_Status_CompositeDeleted"), "Mine"), vm.StatusMessage);
            Assert.Equal(BuiltInComposites.All.Count, vm.Composites.Count);
            Assert.NotNull(vm.SelectedComposite);

            // Without a store of the user's, nothing can be deleted.
            var bare = Vm();
            Assert.False(bare.DeleteCompositeCommand.CanExecute(null));
        });
    }

    [Fact]
    public void TheBuiltInComposites_AreListedUnderTheirNamesInTheInterfacesLanguage()
    {
        UiLanguageCollection.In(CultureInfo.GetCultureInfo("ro"), () =>
        {
            var vm = Vm();
            Assert.Equal(["Prezentare", "Parcurs complet", "Istoria explorării"], vm.Composites.Select(c => c.Name));
            Assert.StartsWith("O orbită", vm.Composites[0].Description);
            // What is added is the composite itself, under its own name.
            Assert.Equal("Showcase", vm.Composites[0].Composite.Name);
        });
        UiLanguageCollection.In(CultureInfo.InvariantCulture, () =>
            Assert.Equal(["Showcase", "Grand tour", "Exploration history"], Vm().Composites.Select(c => c.Name)));
    }

    // ---- the script generator ----

    [Fact]
    public async Task TheScriptGenerator_IsSaidToBeDeprecated_WhenChosen_AndWhenItRenders()
    {
        var saved = UiLanguageCollection.Pinned;
        Tr.Culture = CultureInfo.InvariantCulture;
        try
        {
            var service = new Service { Result = new RenderResult { Succeeded = true, OutputPaths = ImmutableArray.Create("out/r.mp4"), Warnings = [SceneBuilders.GeneratorDeprecation] } };
            var vm = Vm(service);
            Assert.False(vm.GeneratorChosen);
            var raised = new List<string?>();
            vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            vm.Builder = SceneBuilder.Generator;
            Assert.True(vm.GeneratorChosen);
            Assert.Contains(nameof(BlenderAnimationViewModel.GeneratorChosen), raised);
            Assert.Contains("only into the player", Tr.Get("Blender_Builder_Deprecated"));
            Assert.DoesNotContain("removed", Tr.Get("Blender_Builder_Deprecated"));

            await vm.RenderCommand.ExecuteAsync(null);
            Assert.Contains(Tr.Get("Blender_Builder_Deprecated"), vm.Warnings);
            Assert.DoesNotContain(SceneBuilders.GeneratorDeprecation, vm.Warnings);

            Tr.Culture = CultureInfo.GetCultureInfo("ro");
            Assert.Contains("doar în player", Tr.Get("Blender_Builder_Deprecated"));
            Assert.DoesNotContain("eliminat", Tr.Get("Blender_Builder_Deprecated"));
            Assert.Contains("învechit", Tr.Get("Opt_Blender_Builder_Generator"));
        }
        finally
        {
            UiLanguageCollection.Pinned = saved;
        }
    }
}
