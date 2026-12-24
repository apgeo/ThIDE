using System;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using ThIDE.ViewModels;
using ThIDE.Views;

namespace ThIDE;

public partial class App : Application
{
    /// <summary>
    /// file paths passed on the command line (OS "Open with ThIDE" / double-click of an
    /// associated .th/.thconfig). Captured at startup and opened by <see cref="MainWindow"/> once it
    /// is shown. Empty when launched without file arguments.
    /// </summary>
    public static System.Collections.Generic.IReadOnlyList<string> StartupFileArgs { get; private set; } =
        System.Array.Empty<string>();

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

    // disabled for now
    // #if DEBUG
    //     this.AttachDeveloperTools();
    // #endif
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // Swallow a benign Dock.Avalonia bug: its global pointer-moved handler calls
        // PointToScreen on a control that briefly isn't in a visual tree (e.g. while a
        // popup/flyout is up), throwing "Control does not belong to a visual tree". It's
        // harmless to the app, so we mark it handled instead of letting it crash (task 3).
        Dispatcher.UIThread.UnhandledException += OnDispatcherUnhandledException;

        var services = AppServices.Build();

        // record that we're running (and detect a leftover sentinel from a crashed run,
        // which puts the app in safe mode) before any layout/session restore happens.
        services.GetRequiredService<Services.ICrashRecoveryService>().MarkRunning();

        // opt-in (off by default) anonymous, local-only usage telemetry.
        services.GetService<Services.ITelemetryService>()?.TrackEvent("app.start");

        // Apply the persisted theme (mode + custom syntax colors) before the window shows (#2).
        services.GetRequiredService<Services.IThemeService>().Apply();

        // Apply the persisted UI language before MainWindow is built: its XAML and the code-built
        // menus read their strings while the window is constructed, which happens before the view
        // model (whose constructor also applies the language) is resolved for its DataContext.
        var uiLanguage = services.GetRequiredService<Services.IAppSettingsService>().Current.UiLanguage;
        if (!string.IsNullOrEmpty(uiLanguage))
            services.GetRequiredService<Services.ILanguageService>().SetLanguage(uiLanguage);

        // Measures, in memory, how long the UI does not react to input; hangs over 2 s go to the log.
        Services.Performance.UiResponsivenessMonitor.Start(services.GetRequiredService<Services.ILogService>());
        // A panel whose rebuild fails off the UI thread says so in the log instead of failing silently.
        var activityLog = services.GetRequiredService<Services.ILogService>();
        Services.RefreshGate.FailureReported += activityLog.Warning;
        // The performance profile follows the open project, and a lighter one is suggested when it is slow.
        services.GetRequiredService<Services.Performance.PerformanceAdvisor>();

        // The optional Git log file listens from the start (it writes only when turned on).
        var gitLogFile = services.GetRequiredService<Services.GitLogFileWriter>();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Exit += (_, _) => gitLogFile.Dispose();
            // stash any file paths passed on the command line so MainWindow can open them
            // after it has shown (covers OS file association + "Open with ThIDE").
            StartupFileArgs = ParseFileArgs(desktop.Args);

            // Closing the main window quits the app, even if tool/float/search windows
            // are still open (#9).
            desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnMainWindowClose;
            desktop.MainWindow = new MainWindow
            {
                DataContext = services.GetRequiredService<MainWindowViewModel>(),
            };
            // Stalls count from a few seconds after the window opens: start-up is not the project's cost.
            desktop.MainWindow.Opened += (_, _) => Avalonia.Threading.DispatcherTimer.RunOnce(
                Services.Performance.UiResponsivenessMonitor.Settled, System.TimeSpan.FromSeconds(5));

            // Whatever way the app ends, no Blender it started renders on without it.
            desktop.Exit += (_, _) => services.GetService<Therion.Blender.Execution.RenderQueue>()?.Shutdown(System.TimeSpan.FromSeconds(5));
            // The temporary copy of an old version that was built goes with the app.
            desktop.Exit += (_, _) => services.GetService<ViewModels.PastBuildViewModel>()?.Dispose();
            // The versions written for an external compare program go with the app.
            desktop.Exit += (_, _) => (services.GetService<Services.IExternalCompareService>() as System.IDisposable)?.Dispose();
            // The project's symbol index is written at most once in a while; the last one is written now.
            desktop.Exit += (_, _) => (services.GetService<Services.IWorkspaceSession>() as Services.WorkspaceSessionService)?.FlushSymbolIndex();

            // test/agent-only UI automation server; a no-op unless THIDE_UI_AUTOMATION=1.
            if (Services.UiAutomation.UiAutomationHost.IsRequested)
            {
                _ = Services.UiAutomation.UiAutomationHost.StartIfRequestedAsync(services.GetRequiredService<Services.ILogService>());
                desktop.Exit += (_, _) => Services.UiAutomation.UiAutomationHost.RequestShutdown();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    // keep only arguments that look like real, openable Therion file paths (skip option
    // flags and non-existent paths). Extensions mirror MainWindow.OpenableExtensions.
    // '/' starts an option only on Windows; on Linux/macOS it starts an absolute path.
    internal static System.Collections.Generic.IReadOnlyList<string> ParseFileArgs(string[]? args)
    {
        if (args is null || args.Length == 0) return System.Array.Empty<string>();
        var result = new System.Collections.Generic.List<string>();
        foreach (var a in args)
        {
            if (string.IsNullOrWhiteSpace(a) || a.StartsWith('-') || (a.StartsWith('/') && OperatingSystem.IsWindows())) continue;
            try { if (System.IO.File.Exists(a)) result.Add(System.IO.Path.GetFullPath(a)); }
            catch { /* malformed path arg — ignore */ }
        }
        return result;
    }

    private static void OnDispatcherUnhandledException(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (IsBenignDockHoverError(e.Exception)) { e.Handled = true; return; }
        // write a local crash report if the user opted in (no-op otherwise). Handling is
        // unchanged — we only record.
        try { AppServices.Provider.GetService<Services.ITelemetryService>()?.ReportException(e.Exception, "dispatcher-unhandled"); }
        catch { /* never let reporting mask the original failure */ }
    }

    // Narrowly matches the Dock.Avalonia DockControl.MovedHandler PointToScreen failure so
    // we never mask unrelated exceptions.
    private static bool IsBenignDockHoverError(Exception ex)
    {
        if (ex is not ArgumentException) return false;
        var trace = ex.StackTrace ?? string.Empty;
        return (trace.Contains("DockControl", StringComparison.Ordinal) ||
                trace.Contains("PointToScreen", StringComparison.Ordinal))
            && ex.Message.Contains("visual tree", StringComparison.OrdinalIgnoreCase);
    }
}