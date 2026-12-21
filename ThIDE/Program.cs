using Avalonia;
using System;

namespace ThIDE;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        // Linux: bind the bundled HarfBuzz and PDFium to themselves before anything can load the system ones
        // (FreeType does so while fontconfig rebuilds a missing cache), which otherwise aborts
        // the first start of a new account. See BundledNativePreload.
        Services.BundledNativePreload.BindBundledLibraries();
        // Settings are plain JSON (no Avalonia involved), so they can be read this early; the
        // web-view environment workarounds must be applied before any WebKit process can spawn.
        Services.WebViewSupport.ConfigureEnvironment(new Services.AppSettingsService().Current);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
