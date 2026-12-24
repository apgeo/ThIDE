// The structural analysis re-runs only while something shows its results: its own panel (or the
// popped-out plot / stereonet), or the Mainline Preview while it draws the planes.

using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Therion.Core;
using Therion.Semantics;
using Therion.Syntax;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Tests;

public sealed class StructuralGeologyGatingTests
{
    // One structural station ("geo1") with three legs: one plane. The dip changes with `clino`.
    private static string Survey(int clino) => $"""
        survey s
          centreline
            data normal from to length compass clino
            1 geo1 5 10 -5
            geo1 a 2 0 0
            geo1 b 2 90 0
            geo1 c 2 180 {clino}
          endcentreline
        endsurvey
        """;

    /// <summary>An in-memory project whose text <see cref="Edit"/> replaces, raising DocumentChanged.</summary>
    private sealed class Project
    {
        private const string Path = "/invented/s.th";
        private WorkspaceSemanticModel _workspace = null!;
        private SemanticModel _model = null!;
        private EventHandler? _changed;
        public IDocumentService Documents { get; }

        public Project(int clino)
        {
            Load(clino);
            Documents = WorkspaceEditServiceTests.Stub<IDocumentService>.Create(
                m => m.Name switch { "get_Workspace" => _workspace, "get_CurrentSemantics" => _model, _ => null },
                (m, args) => { if (m.Name == "add_DocumentChanged") _changed += (EventHandler)args[0]!; });
        }

        private void Load(int clino)
        {
            _model = new SemanticBinder().Bind(new ThParser().Parse(Path, Survey(clino)).Value!);
            _workspace = new WorkspaceSemanticModel(
                new Dictionary<string, SemanticModel> { [Path] = _model }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
                XviIndex.Empty, ImmutableArray<FileGraphEdge>.Empty, ImmutableArray<Diagnostic>.Empty);
        }

        public void Edit(int clino)
        {
            Load(clino);
            _changed?.Invoke(Documents, EventArgs.Empty);
        }
    }

    private static (Project Project, LivePreviewViewModel Preview, StructuralGeologyViewModel Structural) Build(int clino = -30)
    {
        var project = new Project(clino);
        var preview = new LivePreviewViewModel(project.Documents);
        return (project, preview, new StructuralGeologyViewModel(project.Documents, preview: preview));
    }

    private static string Label(LivePreviewViewModel preview) => Assert.Single(preview.PlaneLines).Label;

    [Fact]
    public void Hidden_and_not_drawn_in_the_preview_it_does_not_rerun() => UiThread.Run(() =>
    {
        var (project, preview, structural) = Build();
        preview.Gate.ShowNow();                      // the preview is on screen, planes off
        project.Edit(-40);
        structural.Gate.Settle();
        Assert.Empty(structural.Planes);
        Assert.True(structural.Gate.IsStale);

        preview.Gate.SetShown(false);
        structural.ShowPlanesInPreview = true;       // planes on, but the preview is off screen
        project.Edit(-50);
        structural.Gate.Settle();
        Assert.Empty(structural.Planes);
        Assert.False(structural.Gate.IsShown);
    });

    [Fact]
    public void The_preview_drawing_the_planes_keeps_them_current() => UiThread.Run(() =>
    {
        var (project, preview, structural) = Build();
        structural.ShowPlanesInPreview = true;
        preview.Gate.ShowNow();                      // now it is a viewer: the analysis catches up
        structural.Gate.Settle();
        Assert.Single(structural.Planes);
        var before = Label(preview);

        project.Edit(-70);
        preview.Gate.Settle();
        structural.Gate.Settle();
        Assert.NotEqual(before, Label(preview));
        Assert.Equal(Label(preview), $"{structural.Planes[0].Plane.Strike:0}/{structural.Planes[0].Plane.Dip:0}°");

        structural.ShowPlanesInPreview = false;      // no longer a viewer
        Assert.False(structural.Gate.IsShown);
        Assert.Empty(preview.PlaneLines);
    });

    [Fact]
    public void With_two_viewers_it_reruns_until_both_have_gone() => UiThread.Run(() =>
    {
        var (project, preview, structural) = Build();
        structural.Gate.ShowNow();                   // viewer 1: its own panel
        structural.ShowPlanesInPreview = true;
        preview.Gate.ShowNow();                      // viewer 2: the preview drawing the planes
        structural.Gate.Settle();
        var first = Assert.Single(structural.Planes).Plane.Dip;

        structural.Gate.SetShown(false);             // the panel goes; the preview still draws them
        Assert.True(structural.Gate.IsShown);
        project.Edit(-70);
        preview.Gate.Settle();
        structural.Gate.Settle();
        Assert.NotEqual(first, Assert.Single(structural.Planes).Plane.Dip);

        preview.Gate.SetShown(false);                // the last viewer goes
        Assert.False(structural.Gate.IsShown);
        project.Edit(-10);
        structural.Gate.Settle();
        Assert.True(structural.Gate.IsStale);

        for (int i = 0; i < 5; i++)                  // toggled while the preview is hidden: still no viewer
            structural.ShowPlanesInPreview = !structural.ShowPlanesInPreview;
        Assert.False(structural.ShowPlanesInPreview);
        structural.ShowPlanesInPreview = true;
        Assert.False(structural.Gate.IsShown);
        preview.Gate.SetShown(true);
        Assert.True(structural.Gate.IsShown);
        structural.Gate.Settle();
        Assert.False(structural.Gate.IsStale);
        preview.Gate.SetShown(false);
        Assert.False(structural.Gate.IsShown);       // the toggles left no extra viewer behind
    });

    [Fact]
    public void Its_own_panel_shown_reruns_on_project_changes() => UiThread.Run(() =>
    {
        var (project, _, structural) = Build();
        structural.Gate.ShowNow();
        var before = Assert.Single(structural.Planes).Plane.Dip;

        project.Edit(-70);
        structural.Gate.Settle();
        Assert.NotEqual(before, Assert.Single(structural.Planes).Plane.Dip);

        structural.Gate.SetShown(false);
        project.Edit(-10);
        structural.Gate.Settle();
        Assert.True(structural.Gate.IsStale);        // held until shown again
        structural.Gate.ShowNow();
        Assert.False(structural.Gate.IsStale);
    });
}
