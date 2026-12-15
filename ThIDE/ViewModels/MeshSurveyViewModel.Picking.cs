// Pointing at the model to place guide points: the model is shown in the 3-D viewer (alone, or with
// the last derived survey), a click on its walls adds a point there — or moves the point waiting for
// one — and the guide's points are marked on the model. A picked point is on the wall, so it is
// snapped onto the passage side of it (Surface); the user can change that per point.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Therion.Cave3D;
using Therion.Cave3D.Parsing;
using Therion.MeshSurvey;
using Therion.MeshSurvey.Output;
using Therion.MeshSurvey.Plan;
using Therion.Workspace.Import;
using ThIDE.Resources;

namespace ThIDE.ViewModels;

public sealed partial class MeshSurveyViewModel
{
    private IMeshSurveyViewer? _viewer;

    /// <summary>The .lox of the model alone, written for the last "Show model".</summary>
    public string? ModelPreviewPath { get; private set; }

    /// <summary>A click on the model's walls in the 3-D viewer places a point while this is on.</summary>
    [ObservableProperty] private bool _isPicking;

    /// <summary>A picked point gets a leg from the point before it.</summary>
    [ObservableProperty] private bool _connectPicked = true;

    /// <summary>The point the next click moves (instead of adding one), if any.</summary>
    [ObservableProperty] private GuidePointRow? _pickTarget;

    /// <summary>What picking is doing now, for the line under the buttons.</summary>
    [ObservableProperty] private string _pickStatus = "";

    public bool CanPick => _viewer is not null;

    private void AttachViewer(IMeshSurveyViewer? viewer)
    {
        _viewer = viewer;
        if (viewer is not null) viewer.Picked += OnViewerPicked;
    }

    /// <summary>Stops picking and takes the markers away (the dialog is closing).</summary>
    public void DetachViewer()
    {
        if (_viewer is not { } viewer) return;
        viewer.Picked -= OnViewerPicked;
        viewer.Picking = false;
        viewer.SetMarkers([]);
        _viewer = null;
    }

    private bool CanShowModel() => _session is not null && !IsRunning && !IsOpening && _viewer is not null;

    /// <summary>Shows the model alone in the 3-D viewer: its mesh, or, for a point cloud, the surface of
    /// its void (built now when no run has built it, with the run's progress and Cancel).</summary>
    [RelayCommand(CanExecute = nameof(CanShowModel))]
    public async Task ShowModelAsync()
    {
        if (_session is not { } session || _viewer is null || IsRunning) return;
        ErrorMessage = "";
        var issues = new List<string>();
        var options = BuildOptions(issues);
        if (issues.Count > 0) { ErrorMessage = string.Join(Environment.NewLine, issues); return; }
        options = options with { Input = _openedInput ?? options.Input };
        bool cloud = session.Model.Mesh is null;
        using var cts = _runCts = new CancellationTokenSource();
        var token = cts.Token;
        if (cloud)
        {
            IsRunning = true;
            ProgressValue = 0;
            ProgressText = Tr.Get("MeshSurvey_Progress_Start");
        }
        var progress = new Progress<MeshSurveyProgress>(p =>
        {
            ProgressValue = 100.0 * Math.Clamp(p.Fraction, 0, 1);
            ProgressText = string.Format(CultureInfo.InvariantCulture, Tr.Get("MeshSurvey_Progress_Stage"),
                Tr.Find("MeshSurvey_Stage_" + p.Stage) ?? p.Stage, p.Fraction * 100);
        });
        try
        {
            string name = Path.GetFileNameWithoutExtension(ModelPath);
            var path = await Task.Run(() =>
            {
                var grid = cloud ? session.VoidForPreview(options, progress, token) : null;
                var dir = Path.Combine(Path.GetTempPath(), "ThIDE", "mesh-survey", Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(dir);
                var target = Path.Combine(dir, ScaffoldValueRules.SafeSurveyName(name) + "-model.lox");
                LoxWriter.WriteFile(PreviewModel.ModelOnly(session, grid, name), target);
                return target;
            }, token).ConfigureAwait(true);
            ModelPreviewPath = path;
            _viewer.Show(path);
            PushMarkers();
            if (cloud) { ProgressValue = 100; ProgressText = ""; }
        }
        catch (OperationCanceledException) { ProgressText = Tr.Get("MeshSurvey_Progress_Cancelled"); }
        catch (Exception ex) { ProgressText = ""; Fail(ex); }
        finally
        {
            if (cloud) IsRunning = false;
            _runCts = null;
        }
    }

    /// <summary>True when the viewer shows this dialog's model (alone or with a derived survey).</summary>
    private bool ViewerShowsModel =>
        _viewer?.ShownPath is { } shown && (SamePath(shown, ModelPreviewPath) || SamePath(shown, PreviewPath));

    private static bool SamePath(string a, string? b) =>
        b is not null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.Ordinal);

    partial void OnIsPickingChanged(bool value)
    {
        if (_viewer is null) { if (value) IsPicking = false; return; }
        _viewer.Picking = value;
        if (!value) PickTarget = null;
        UpdatePickStatus();
        // Turning picking on shows the model when the viewer shows something else.
        if (value && !ViewerShowsModel && ShowModelCommand.CanExecute(null)) _ = ShowModelAsync();
    }

    partial void OnPickTargetChanged(GuidePointRow? value) => UpdatePickStatus();

    /// <summary>The next click on the walls moves <paramref name="row"/> there (picking is turned on).</summary>
    [RelayCommand]
    public void PickInto(GuidePointRow? row)
    {
        if (row is null || _viewer is null) return;
        if (ReferenceEquals(row, StartPoint)) StartAutomatic = false;
        PickTarget = row;
        IsPicking = true;
    }

    private void UpdatePickStatus()
    {
        PickStatus = !IsPicking ? ""
            : PickTarget is { } t ? string.Format(CultureInfo.CurrentCulture, Tr.Get("MeshSurvey_Pick_Into"), t.Name)
            : Tr.Get("MeshSurvey_Pick_Adding");
    }

    private void OnViewerPicked(object? sender, Model3DSurfacePoint p)
    {
        if (!IsPicking || _session is not { } session) return;
        // A click on another model than this dialog's means nothing here.
        if (p.ModelPath is null || !(SamePath(p.ModelPath, ModelPreviewPath) || SamePath(p.ModelPath, PreviewPath)))
        {
            PickStatus = Tr.Get("MeshSurvey_Pick_OtherModel");
            return;
        }
        var model = new CaveVector3(p.X, p.Y, p.Z);
        PlacePicked(GuideFrame == GuideFrame.Source ? session.Model.ModelToSource(model) : model);
    }

    /// <summary>Places a point picked on the walls (in the guide's frame): into the waiting point, or as a
    /// new point joined to the one before it.</summary>
    internal void PlacePicked(CaveVector3 position)
    {
        if (PickTarget is { } target)
        {
            target.Snap = GuideSnap.Surface;
            target.SetPosition(position);
            PickTarget = null;
        }
        else
        {
            var previous = ActivePoints().LastOrDefault();
            bool hadPosition = previous is not null && previous.TryGetPosition(out _);
            AddPoint();
            var row = Points[^1];
            row.Snap = GuideSnap.Surface;
            row.SetPosition(position);
            if (ConnectPicked && previous is not null && hadPosition)
            {
                var leg = Hook(new GuideLegRow { From = previous.Name, To = row.Name });
                Legs.Add(leg);
                ScheduleCheck(leg);
                RefreshIssues();
            }
        }
        UpdatePickStatus();
        PushMarkers();
    }

    /// <summary>Shows the guide's points on the model (in model coordinates).</summary>
    private void PushMarkers()
    {
        if (_viewer is null) return;
        var markers = new List<Model3DPointMarker>();
        var session = _session;
        foreach (var row in ActivePoints())
        {
            if (!row.TryGetPosition(out var p)) continue;
            if (GuideFrame == GuideFrame.Source)
            {
                if (session is null) continue;
                p = session.Model.SourceToModel(p);
            }
            bool start = ReferenceEquals(row, StartPoint);
            markers.Add(new Model3DPointMarker(start ? "start" : row.Name, row.Name, p.X, p.Y, p.Z, start ? "#2e7d32" : "#ef6c00"));
        }
        _viewer.SetMarkers(markers);
    }
}
