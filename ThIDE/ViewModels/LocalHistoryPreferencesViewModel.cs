// Preferences ▸ Local History: on or off, the limits, the space used, where the copies are, and Delete
// (immediate, after a question) for the open project or for all of them.

using System;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ThIDE.Resources;
using ThIDE.Services;

namespace ThIDE.ViewModels;

public sealed partial class LocalHistoryPreferencesViewModel : ObservableObject
{
    private readonly IAppSettingsService _settings;
    private readonly ILocalHistoryService _history;

    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private int _days;
    [ObservableProperty] private int _maxMb;
    [ObservableProperty] private int _maxFileMb;
    [ObservableProperty] private string _usedText = "";
    /// <summary>Why versions are not being recorded, or why a delete failed.</summary>
    [ObservableProperty] private string _problem = "";

    public LocalHistoryPreferencesViewModel(IAppSettingsService settings, ILocalHistoryService history)
    {
        _settings = settings;
        _history = history;
        var s = settings.Current;
        _enabled = s.LocalHistoryEnabled;
        _days = s.LocalHistoryDays;
        _maxMb = s.LocalHistoryMaxMb;
        _maxFileMb = s.LocalHistoryMaxFileMb;
        ShowProblem(history.LastProblem);
    }

    public string FolderText => string.Format(Tr.Get("Pref_LocalHistory_FolderFmt"), _history.Folder);
    public bool HasProject => _history.ProjectRoot is { Length: > 0 };

    /// <summary>Asks before deleting: message, button (set by the window; null answers no).</summary>
    public Func<string, string, Task<bool>>? Confirm { get; set; }

    private void ShowProblem(string reason) =>
        Problem = reason.Length == 0 ? "" : string.Format(Tr.Get("LocalHistory_NotRecordedFmt"), reason);

    public async Task RefreshAsync()
    {
        try
        {
            var (project, all) = await _history.UsedBytesAsync().ConfigureAwait(true);
            UsedText = HasProject
                ? string.Format(Tr.Get("Pref_LocalHistory_UsedFmt"), MapViewerViewModel.FormatSize(project), MapViewerViewModel.FormatSize(all))
                : string.Format(Tr.Get("Pref_LocalHistory_UsedAllFmt"), MapViewerViewModel.FormatSize(all));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { UsedText = IoErrorText.Reason(ex); }
    }

    public void Apply() => _settings.Update(s => s with
    {
        LocalHistoryEnabled = Enabled,
        LocalHistoryDays = Math.Clamp(Days, 1, 3650),
        LocalHistoryMaxMb = Math.Clamp(MaxMb, 10, 100_000),
        LocalHistoryMaxFileMb = Math.Clamp(MaxFileMb, 1, 100),
    });

    [RelayCommand]
    private Task DeleteProject() => DeleteAsync(
        string.Format(Tr.Get("Pref_LocalHistory_DeleteProjectFmt"), _history.ProjectRoot), _history.DeleteProjectHistoryAsync);

    [RelayCommand]
    private Task DeleteAll() => DeleteAsync(Tr.Get("Pref_LocalHistory_DeleteAllMessage"), _history.DeleteAllHistoryAsync);

    private async Task DeleteAsync(string message, Func<Task> delete)
    {
        if (Confirm is null || !await Confirm(message, Tr.Get("Pref_LocalHistory_DeleteOk")).ConfigureAwait(true)) return;
        try
        {
            await delete().ConfigureAwait(true);
            Problem = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Problem = string.Format(Tr.Get("Pref_LocalHistory_DeleteFailedFmt"), IoErrorText.Reason(ex));
        }
        await RefreshAsync().ConfigureAwait(true);
    }
}
