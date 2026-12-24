// Splits a Therion file into commands and arguments the way Therion's own reader does (thinput,
// thsplit_word, thsplit_args), for deciding what a configuration would run or write. ThIDE's parser is
// made for people: it reports and recovers. Here a difference from Therion would be a hole, so this
// follows the C++ code byte for byte. Text is Latin-1, one character per byte.

using System.Text;

namespace Therion.Build.Isolation;

/// <summary>One command line: the physical lines joined where they end in a backslash.</summary>
/// <param name="Raw">The physical lines as they are in the file, line ends included.</param>
/// <param name="Text">What Therion reads.</param>
/// <param name="Line">The first physical line (1-based).</param>
/// <param name="LineCount">How many physical lines it takes.</param>
/// <param name="Ambiguous">Reads differently depending on the platform's <c>char</c> type (or holds a NUL byte):
/// to be written out again as <see cref="Text"/>, so every Therion reads the same.</param>
internal sealed record TherionCommandLine(string Raw, string Text, int Line, int LineCount, bool Ambiguous)
{
    /// <summary>The first word: everything up to white space (quotes are not special here). A byte order mark is not part of it.</summary>
    public string Command { get; } = FirstWord(Text).Word;

    /// <summary>The arguments after the first word.</summary>
    public IReadOnlyList<string> Arguments { get; } = TherionCommandLines.SplitArguments(FirstWord(Text).Tail);

    private static (string Word, string Tail) FirstWord(string text)
    {
        int i = text.StartsWith(TherionCommandLines.Bom, StringComparison.Ordinal) ? TherionCommandLines.Bom.Length : 0;
        while (i < text.Length && text[i] < 33) i++;
        int end = i;
        while (end < text.Length && text[end] >= 33) end++;
        return (text[i..end], text[end..]);
    }
}

internal static class TherionCommandLines
{
    /// <summary>UTF-8's byte order mark, as Latin-1 text.</summary>
    public const string Bom = "\u00EF\u00BB\u00BF";

    /// <summary>The commands of <paramref name="text"/>, empty lines and comments included (as lines with no command, or one starting with '#').</summary>
    public static IEnumerable<TherionCommandLine> Read(string text)
    {
        var raw = new StringBuilder();
        var joined = new StringBuilder();
        int first = 1, count = 0, number = 0, start = 0;
        bool ambiguous = false;
        while (start < text.Length)
        {
            int newline = text.IndexOf('\n', start);
            int end = newline < 0 ? text.Length : newline;
            var line = text[start..end];
            raw.Append(text, start, (newline < 0 ? end : end + 1) - start);
            start = newline < 0 ? text.Length : newline + 1;
            number++;
            if (count++ == 0) first = number;

            // Therion takes the line as a C string, then drops trailing "characters below 33": with a
            // signed char (x86, Apple) that takes bytes from 0x80 up as well, elsewhere it does not.
            int nul = line.IndexOf('\0');
            if (nul >= 0) { line = line[..nul]; ambiguous = true; }
            int signedEnd = line.Length, unsignedEnd = line.Length;
            while (signedEnd > 0 && (line[signedEnd - 1] < 33 || line[signedEnd - 1] > 127)) signedEnd--;
            while (unsignedEnd > 0 && line[unsignedEnd - 1] < 33) unsignedEnd--;
            bool continues = signedEnd > 0 && line[signedEnd - 1] == '\\';
            if (continues)
            {
                if (signedEnd != unsignedEnd) ambiguous = true;
                joined.Append(line, 0, signedEnd - 1);
                if (start < text.Length) continue;
            }
            else joined.Append(line, 0, unsignedEnd);

            yield return new TherionCommandLine(raw.ToString(), joined.ToString(), first, count, ambiguous);
            raw.Clear();
            joined.Clear();
            count = 0;
            ambiguous = false;
        }
    }

    /// <summary>Therion's <c>thsplit_args</c>: words, "quoted" ("" stands for one quote) and [bracketed] arguments, up to a word that starts with '#'.</summary>
    public static IReadOnlyList<string> SplitArguments(string text)
    {
        var list = new List<string>();
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c < 33) { i++; continue; }
            if (c == '#') break;
            if (c == '"')
            {
                var value = new StringBuilder();
                i++;
                while (i < text.Length)
                {
                    if (text[i] != '"') { value.Append(text[i++]); continue; }
                    if (i + 1 < text.Length && text[i + 1] == '"') { value.Append('"'); i += 2; continue; }
                    i++;
                    break;
                }
                list.Add(value.ToString());
                continue;
            }
            if (c == '[')
            {
                int level = 1, from = ++i;
                while (i < text.Length)
                {
                    if (text[i] == '[') level++;
                    else if (text[i] == ']' && --level == 0) break;
                    i++;
                }
                list.Add(text[from..i]);
                i++;
                continue;
            }
            int at = i;
            while (i < text.Length && text[i] >= 33) i++;
            list.Add(text[at..i]);
        }
        return list;
    }

    /// <summary>A command line that Therion splits into exactly these arguments.</summary>
    public static string Compose(string command, IEnumerable<string> arguments) =>
        string.Join(' ', arguments.Select(Quote).Prepend(command));

    private static string Quote(string argument) =>
        argument.Length > 0 && argument[0] != '#' && argument.All(c => c > 32 && c is not ('"' or '[' or ']') && c < 128)
        && !argument.EndsWith('\\')
            ? argument
            : "\"" + argument.Replace("\"", "\"\"") + "\"";

    /// <summary>A path argument (its UTF-8 bytes as Latin-1 text) as a file name.</summary>
    public static string ToPath(string argument) => Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(argument));

    /// <summary>A file name as an argument.</summary>
    public static string FromPath(string path) => Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(path));
}
