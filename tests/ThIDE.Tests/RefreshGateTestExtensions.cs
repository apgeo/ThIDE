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
        gate.Settle();
    }

    /// <summary>Runs dispatcher work until the gate's rebuild (queued, or on a pool thread) has been applied.</summary>
    public static void Settle(this RefreshGate gate)
    {
        var deadline = System.DateTime.UtcNow.AddSeconds(10);
        do
        {
            Pump();
            if (gate.IsIdle) return;
            System.Threading.Thread.Sleep(2);
        } while (System.DateTime.UtcNow < deadline);
        throw new System.TimeoutException("The panel's rebuild did not finish.");
    }

    /// <summary>Runs the queued dispatcher work (the coalesced, Background-priority rebuilds).</summary>
    public static void Pump() => Dispatcher.UIThread.RunJobs();
}
