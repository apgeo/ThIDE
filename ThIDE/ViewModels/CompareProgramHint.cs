// A one-time hint in the built-in compare window: when this computer has other compare programs (Meld,
// WinMerge, KDiff3… or a diff tool set in git), the first comparison names them and offers the setting
// that "Open in external compare" uses. It is shown once; someone who already chose a program in
// Settings ▸ Git does not need it, and with no other program there is nothing to name (it waits until
// one is installed).

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Therion.Vcs;
using ThIDE.Resources;
using ThIDE.Services;

namespace ThIDE.ViewModels;

public static class CompareProgramHint
{
    /// <summary>Preferences ▸ Git, at the compare program.</summary>
    public const string PreferencesTarget = "git#Preferences.Git.CompareTool";

    /// <summary>The hint to show now, or null; once it is returned it is not returned again.</summary>
    public static async Task<string?> TakeAsync(IAppSettingsService settings, IExternalCompareService compare, CancellationToken ct = default)
    {
        if (settings.Current.GitCompareHintShown) return null;
        if (!string.IsNullOrEmpty(settings.Current.GitCompareTool))
        {
            settings.Update(s => s with { GitCompareHintShown = true });
            return null;
        }
        var options = await compare.OptionsAsync(ct).ConfigureAwait(true);
        var names = options.Where(o => o.Path is not null || o.Id == ExternalCompare.GitDifftoolId).Select(o => o.Name).ToList();
        if (names.Count == 0) return null;
        // Another window may have taken it meanwhile.
        if (settings.Current.GitCompareHintShown) return null;
        settings.Update(s => s with { GitCompareHintShown = true });
        return string.Format(Tr.Get("Diff_OtherProgramsFmt"), string.Join(", ", names));
    }
}
