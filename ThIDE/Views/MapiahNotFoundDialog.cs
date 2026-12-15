// Shown when "Edit with Mapiah" is clicked but the Mapiah executable can't be detected.
// Points the user at the download page and the Settings → External Tools path override.

using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using System.Threading.Tasks;
using ThIDE.Resources;

namespace ThIDE.Views;

public enum MapiahNotFoundChoice { Cancel, Download, OpenSettings, InstallForMe }

public sealed class MapiahNotFoundDialog : Window
{
    public MapiahNotFoundDialog() : this(canInstall: false) { }

    /// <param name="canInstall">Offer "Install Mapiah for me" (ThIDE downloads and installs it per user).</param>
    public MapiahNotFoundDialog(bool canInstall)
    {
        Title = Tr.Get("Mapiah_Title");
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var message = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = string.Format(Tr.Get("Mapiah_Message"), System.OperatingSystem.IsWindows() ? "mapiah.exe" : "mapiah"),
        };

        var download = new Button { Content = Tr.Get("Mapiah_Download"), MinWidth = 130 };
        var settings = new Button { Content = Tr.Get("Mapiah_OpenSettings"), MinWidth = 110 };
        var cancel = new Button { Content = Tr.Get("Common_Close"), IsCancel = true, MinWidth = 80 };
        var install = new Button { Content = Tr.Get("MapiahUpd_InstallForMe"), MinWidth = 130, IsVisible = canInstall, IsDefault = canInstall };
        install.Click += (_, _) => Close(MapiahNotFoundChoice.InstallForMe);
        AutomationProperties.SetAutomationId(install, "MapiahNotFound.InstallForMe");
        download.Click += (_, _) => Close(MapiahNotFoundChoice.Download);
        settings.Click += (_, _) => Close(MapiahNotFoundChoice.OpenSettings);
        cancel.Click += (_, _) => Close(MapiahNotFoundChoice.Cancel);
        AutomationProperties.SetAutomationId(this, "MapiahNotFound.Window");
        AutomationProperties.SetAutomationId(download, "MapiahNotFound.Download");
        AutomationProperties.SetAutomationId(settings, "MapiahNotFound.OpenSettings");
        AutomationProperties.SetAutomationId(cancel, "MapiahNotFound.Close");

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { cancel, settings, download, install },
        };

        Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(18),
            Spacing = 14,
            Children = { message, buttons },
        };

        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(MapiahNotFoundChoice.Cancel); };
    }

    public Task<MapiahNotFoundChoice> ShowAsync(Window owner) => ShowDialog<MapiahNotFoundChoice>(owner);
}
