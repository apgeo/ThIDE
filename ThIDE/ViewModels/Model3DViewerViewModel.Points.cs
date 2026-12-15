// Points on the walls of the model in the 3-D viewer: a dialog that places points by pointing at the
// model (Derive Survey from 3-D Model) turns picking on, hears the points clicked, and shows its own
// points as markers. Coordinates are the model's own, as the viewer gives station coordinates.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace ThIDE.ViewModels;

/// <summary>A point a dialog shows in the 3-D viewer, labelled.</summary>
public sealed record Model3DPointMarker(string Id, string Label, double X, double Y, double Z, string? Color = null);

/// <summary>A point of the walls clicked in the 3-D viewer, in the model's coordinates; <c>Feature</c> is
/// what was hit (scraps, walls, model). <c>ModelPath</c> is the model shown when it was clicked.</summary>
public sealed record Model3DSurfacePoint(double X, double Y, double Z, string Feature, string? ModelPath);

public sealed partial class Model3DViewerViewModel
{
    private bool _surfacePicking;
    private IReadOnlyList<Model3DPointMarker> _pointMarkers = [];

    /// <summary>Raised when the walls are clicked while <see cref="SurfacePicking"/> is on.</summary>
    public event EventHandler<Model3DSurfacePoint>? SurfacePicked;

    /// <summary>A click on the walls is reported (and the pointer is a crosshair) while this is on.</summary>
    public bool SurfacePicking
    {
        get => _surfacePicking;
        set
        {
            if (_surfacePicking == value) return;
            _surfacePicking = value;
            OnPropertyChanged();
            ApplySurfacePicking();
        }
    }

    /// <summary>The markers shown for a dialog's points (replacing those shown before).</summary>
    public IReadOnlyList<Model3DPointMarker> PointMarkers => _pointMarkers;

    public void SetPointMarkers(IEnumerable<Model3DPointMarker> markers)
    {
        _pointMarkers = markers.ToList();
        ApplyPointMarkers();
    }

    private void ApplySurfacePicking()
    {
        if (_viewerReady) ScriptRequested?.Invoke(this, $"cvSetSurfacePicking({(_surfacePicking ? "true" : "false")})");
    }

    private void ApplyPointMarkers()
    {
        if (_viewerReady) ScriptRequested?.Invoke(this, "cvSetPointMarkers(" + PointMarkersJson(_pointMarkers) + ")");
    }

    /// <summary>The markers as the page's <c>cvSetPointMarkers</c> takes them.</summary>
    internal static string PointMarkersJson(IEnumerable<Model3DPointMarker> markers) =>
        JsonSerializer.Serialize(markers.Select(m => new
        {
            id = m.Id,
            label = m.Label,
            x = Finite(m.X),
            y = Finite(m.Y),
            z = Finite(m.Z),
            color = m.Color,
        }));

    private static double Finite(double v) => double.IsFinite(v) ? v : 0;

    private void HandleSurface(JsonElement root)
    {
        if (!_surfacePicking) return;
        if (!TryNumber(root, "x", out double x) || !TryNumber(root, "y", out double y) || !TryNumber(root, "z", out double z)) return;
        var point = new Model3DSurfacePoint(x, y, z, Str(root, "feature") ?? "", CurrentModelPath);
        Status = string.Format(CultureInfo.InvariantCulture, "{0:F2}, {1:F2}, {2:F2}", x, y, z);
        SurfacePicked?.Invoke(this, point);
    }

    private static bool TryNumber(JsonElement root, string name, out double value)
    {
        value = 0;
        return root.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out value) && double.IsFinite(value);
    }
}
