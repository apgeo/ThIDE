// The 3-D viewer as the "Derive Survey from 3-D Model" dialog uses it: show a model, hear the points
// of its walls clicked, and mark the guide points on it.

using System;
using System.Collections.Generic;

namespace ThIDE.ViewModels;

public interface IMeshSurveyViewer
{
    /// <summary>Shows a .lox in the viewer (bringing the viewer forward).</summary>
    void Show(string path);

    /// <summary>The model the viewer shows now, if any.</summary>
    string? ShownPath { get; }

    /// <summary>While on, a click on the walls raises <see cref="Picked"/>.</summary>
    bool Picking { get; set; }

    /// <summary>Replaces the markers shown for the dialog's points.</summary>
    void SetMarkers(IReadOnlyList<Model3DPointMarker> markers);

    event EventHandler<Model3DSurfacePoint>? Picked;
}

/// <summary>The dialog's link to the app's 3-D viewer panel. Disposing it stops picking and takes the markers away.</summary>
public sealed class Model3DViewerLink : IMeshSurveyViewer, IDisposable
{
    private readonly Model3DViewerViewModel _viewer;
    private readonly Action<string> _show;
    private bool _disposed;

    public Model3DViewerLink(Model3DViewerViewModel viewer, Action<string> show)
    {
        _viewer = viewer ?? throw new ArgumentNullException(nameof(viewer));
        _show = show ?? throw new ArgumentNullException(nameof(show));
        _viewer.SurfacePicked += OnPicked;
    }

    public event EventHandler<Model3DSurfacePoint>? Picked;

    public void Show(string path) => _show(path);

    public string? ShownPath => _viewer.CurrentModelPath;

    public bool Picking
    {
        get => _viewer.SurfacePicking;
        set => _viewer.SurfacePicking = value;
    }

    public void SetMarkers(IReadOnlyList<Model3DPointMarker> markers) => _viewer.SetPointMarkers(markers);

    private void OnPicked(object? sender, Model3DSurfacePoint point) => Picked?.Invoke(this, point);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _viewer.SurfacePicked -= OnPicked;
        _viewer.SurfacePicking = false;
        _viewer.SetPointMarkers([]);
    }
}
