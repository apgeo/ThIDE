using Avalonia.Threading;
using ThIDE.Services;

namespace ThIDE.Tests;

/// <summary>Panels rebuild only while shown; tests that read a panel's rows show it first.</summary>
internal static class RefreshGateTestExtensions
{
    /// <summary>The panel comes on screen; its pending rebuild runs.</summary>
    public static void ShowNow(this RefreshGate gate)
    {
        gate.SetShown(true);
        Pump();
    }

    /// <summary>Runs the queued dispatcher work (the coalesced, Background-priority rebuilds).</summary>
    public static void Pump() => Dispatcher.UIThread.RunJobs();
}
