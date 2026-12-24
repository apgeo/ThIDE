// The small mark next to a Preferences row whose value in force comes from the project's performance
// profile or from the project's own change rather than from the user's own setting. It follows the
// row as it is edited: it shows where the value will come from once the dialog is confirmed.

using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ThIDE.Resources;
using ThIDE.Services.Performance;

namespace ThIDE.ViewModels;

public sealed partial class SettingSourceBadge : ObservableObject
{
    private readonly Action _useMine;

    public SettingSourceBadge(string key, Action useMine)
    {
        Key = key;
        _useMine = useMine;
    }

    /// <summary>The setting (its AppSettings property name).</summary>
    public string Key { get; }

    public string AutomationId => "Preferences.Source." + Key;
    public string UseMineAutomationId => "Preferences.UseMine." + Key;

    [ObservableProperty] private SettingSource _source;
    [ObservableProperty] private string _text = string.Empty;
    [ObservableProperty] private string _toolTip = string.Empty;
    [ObservableProperty] private bool _canUseMine;

    public bool IsVisible => Source != SettingSource.User;

    partial void OnSourceChanged(SettingSource value) => OnPropertyChanged(nameof(IsVisible));

    /// <summary>Puts the user's own setting back in the row (applied with the rest on OK).</summary>
    [RelayCommand]
    private void UseMine() => _useMine();

    /// <summary>Recomputes the mark, in the current UI language.</summary>
    /// <param name="source">Where the row's value will come from.</param>
    /// <param name="profile">The profile in force for the project.</param>
    /// <param name="shown">The value in the row.</param>
    /// <param name="mine">The user's own setting.</param>
    /// <param name="profileValue">What the profile sets this setting to (null: it does not).</param>
    internal void Update(SettingSource source, string profile, object shown, object mine, object? profileValue)
    {
        Source = source;
        var name = PerformanceAdvice.ProfileName(profile);
        Text = source switch
        {
            SettingSource.Project => Tr.Get("Pref_Src_Project"),
            SettingSource.User => string.Empty,
            _ => Fmt("Pref_Src_Profile", name),
        };
        CanUseMine = source != SettingSource.User && !Equals(shown, mine);
        if (source == SettingSource.User) { ToolTip = string.Empty; return; }

        var lines = new System.Collections.Generic.List<string>
        {
            source switch
            {
                SettingSource.DefaultProfile => Fmt("Pref_Src_DefaultProfileTip", name),
                SettingSource.ProjectProfile => Fmt("Pref_Src_ProjectProfileTip", name),
                _ => Tr.Get("Pref_Src_ProjectTip"),
            },
        };
        if (source == SettingSource.Project && profileValue is not null)
            lines.Add(Fmt("Pref_Src_ProfileSets", name, Value(profileValue)));
        lines.Add(Fmt("Pref_Src_Yours", Value(mine)));
        lines.Add(Tr.Get("Pref_Src_EditTip"));
        ToolTip = string.Join(Environment.NewLine, lines);
    }

    private static string Fmt(string key, params object[] args) => string.Format(Tr.Culture, Tr.Get(key), args);

    private static string Value(object v) =>
        v is bool b ? Tr.Get(b ? "Perf_On" : "Perf_Off") : Convert.ToString(v, Tr.Culture) ?? string.Empty;
}
