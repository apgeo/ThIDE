// Tells a panel's RefreshGate whether the panel is on screen. Dock keeps only the active tab of a
// tool well (and an opened auto-hide pane) in the visual tree, and a TabControl only its selected
// tab, so "attached to the visual tree and visible" is what the user can see.

using System;
using Avalonia;
using Avalonia.Controls;

namespace ThIDE.Views.Docking;

internal static class PanelShownTracker
{
    /// <summary>Calls <paramref name="shownChanged"/> with true/false as <paramref name="view"/> comes on and goes off screen.</summary>
    public static void Track(Control view, Action<bool> shownChanged)
    {
        bool attached = false;
        bool last = false;
        void Update()
        {
            bool now = attached && view.IsVisible;
            if (now == last) return;
            last = now;
            shownChanged(now);
        }
        view.AttachedToVisualTree += (_, _) => { attached = true; Update(); };
        view.DetachedFromVisualTree += (_, _) => { attached = false; Update(); };
        view.PropertyChanged += (_, e) => { if (e.Property == Visual.IsVisibleProperty) Update(); };
    }

    /// <summary>Tracks the <see cref="ContentControl.DataContext"/>'s gate, re-reading it when the DataContext changes.</summary>
    public static void Track(Control view, Func<object?, ThIDE.Services.RefreshGate?> gateOf)
    {
        ThIDE.Services.RefreshGate? current = null;
        bool shown = false;
        view.DataContextChanged += (_, _) =>
        {
            var next = gateOf(view.DataContext);
            if (ReferenceEquals(next, current)) return;
            if (shown) current?.SetShown(false);
            current = next;
            if (shown) current?.SetShown(true);
        };
        Track(view, s => { shown = s; current?.SetShown(s); });
    }
}
