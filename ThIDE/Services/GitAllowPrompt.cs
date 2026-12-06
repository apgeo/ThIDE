using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using ThIDE.Resources;
using ThIDE.Views;

namespace ThIDE.Services;

/// <summary>The "Allow git in this folder?" question, asked over the main window.</summary>
public static class GitAllowPrompt
{
    public static Task<bool> AskAsync(string folder) => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        if ((Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is not { } owner)
            return false;
        var dialog = new ConfirmDialog(Tr.Get("Git_Allow_Title"), string.Format(Tr.Get("Git_Allow_Message"), folder), Tr.Get("Git_Allow_Confirm"));
        return await dialog.ShowAsync(owner);
    });
}
