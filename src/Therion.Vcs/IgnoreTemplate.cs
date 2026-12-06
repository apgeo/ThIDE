// The .gitignore and .gitattributes ThIDE offers when it puts a project under git. They are shown
// before anything is written, and the user may edit them.
//
// The .gitignore lists what this project's thconfigs actually export, not a list of extensions:
// .png, .xvi and even .pdf are outputs in one project and inputs (scans, old maps) in another.

using System.Text;

namespace Therion.Vcs;

public static class IgnoreTemplate
{
    /// <summary>
    /// A .gitignore for the repository at <paramref name="topLevel"/>: one anchored line per output file
    /// (full paths; those outside the repository are left out), Therion's log, and ThIDE's scratch
    /// configs written beside a thconfig.
    /// </summary>
    public static string GitIgnore(string topLevel, IEnumerable<string> outputFullPaths, IEnumerable<string>? logFullPaths = null)
    {
        var sb = new StringBuilder();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var outputs = outputFullPaths.Select(p => GitStatusIndex.RelativePath(topLevel, p)).Where(p => !string.IsNullOrEmpty(p))
            .Select(p => p!).OrderBy(p => p, StringComparer.Ordinal).ToList();
        if (outputs.Count > 0)
        {
            sb.Append("# Therion outputs (from this project's export lines)\n");
            foreach (var rel in outputs)
                if (seen.Add(rel)) sb.Append('/').Append(Escape(rel)).Append('\n');
        }
        sb.Append("# Therion's log\n");
        var logs = (logFullPaths ?? []).Select(p => GitStatusIndex.RelativePath(topLevel, p)).Where(p => !string.IsNullOrEmpty(p)).Select(p => p!).ToList();
        if (logs.Count == 0) sb.Append("therion.log\n");
        foreach (var rel in logs.OrderBy(p => p, StringComparer.Ordinal))
            if (seen.Add(rel)) sb.Append('/').Append(Escape(rel)).Append('\n');
        sb.Append("# ThIDE scratch configs written beside a thconfig\n");
        sb.Append(".thide-*\n");
        return sb.ToString();
    }

    /// <summary>Line endings normalised for the text formats, binary for scans and maps. No LFS.</summary>
    public static string GitAttributes() =>
        "* text=auto\n" +
        "*.th text\n" +
        "*.th2 text\n" +
        "*.thconfig text\n" +
        "*.xvi text\n" +
        "*.jpg binary\n" +
        "*.jpeg binary\n" +
        "*.png binary\n" +
        "*.tif binary\n" +
        "*.tiff binary\n" +
        "*.pdf binary\n";

    /// <summary>A path as a literal .gitignore pattern: the characters git treats as wildcards are escaped.</summary>
    internal static string Escape(string rel)
    {
        var sb = new StringBuilder(rel.Length);
        for (var i = 0; i < rel.Length; i++)
        {
            var c = rel[i];
            if (c is '*' or '?' or '[' or ']' or '\\' || (i == 0 && c is '!' or '#')) sb.Append('\\');
            sb.Append(c);
        }
        // A trailing space is dropped by git unless escaped.
        if (sb.Length > 0 && sb[^1] == ' ') sb.Insert(sb.Length - 1, '\\');
        return sb.ToString();
    }
}
