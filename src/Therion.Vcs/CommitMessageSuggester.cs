// A commit message suggested from the changed files: "Update entrance.th, plan.th2; add north.th".
// The words come from the caller, so the suggestion is in the user's language.

namespace Therion.Vcs;

/// <param name="AndMore">A format with one argument: the count of files not named ("and {0} more").</param>
public sealed record CommitMessageWords(string Add, string Update, string Delete, string Rename, string AndMore)
{
    public static CommitMessageWords English { get; } = new("Add", "Update", "Delete", "Rename", "and {0} more");
}

public static class CommitMessageSuggester
{
    /// <summary>File names shown per verb before "and N more".</summary>
    public const int NamesPerVerb = 3;

    public static string Suggest(IReadOnlyList<GitFileEntry> entries, CommitMessageWords? words = null)
    {
        words ??= CommitMessageWords.English;
        var groups = new (string Verb, Func<GitFileEntry, bool> Is)[]
        {
            (words.Add, e => e.State is GitFileState.Added or GitFileState.Untracked),
            (words.Update, e => e.State is GitFileState.Modified or GitFileState.Conflicted),
            (words.Delete, e => e.State == GitFileState.Deleted),
            (words.Rename, e => e.State == GitFileState.Renamed),
        };
        var parts = new List<string>();
        foreach (var (verb, isOf) in groups)
        {
            var names = entries.Where(isOf).Select(e => Name(e.Path)).Distinct().ToList();
            if (names.Count == 0) continue;
            var shown = string.Join(", ", names.Take(NamesPerVerb));
            if (names.Count > NamesPerVerb)
                shown += " " + string.Format(System.Globalization.CultureInfo.CurrentCulture, words.AndMore, names.Count - NamesPerVerb);
            var v = parts.Count == 0 ? verb : LowerFirst(verb);
            parts.Add(v + " " + shown);
        }
        return string.Join("; ", parts);
    }

    private static string Name(string repoPath)
    {
        var p = repoPath.TrimEnd('/');
        var slash = p.LastIndexOf('/');
        return slash < 0 ? p : p[(slash + 1)..];
    }

    private static string LowerFirst(string s) =>
        s.Length == 0 ? s : char.ToLower(s[0], System.Globalization.CultureInfo.CurrentCulture) + s[1..];
}
