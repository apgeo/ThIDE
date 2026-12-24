// The lines of a text snapshot, split the way AvaloniaEdit splits a document ("\r\n", "\n" and "\r"
// each end a line; a line's text excludes its delimiter). Lets the editor's whole-document passes
// (folds, block pairs, layout regions, missing-file checks) run on a plain string off the UI thread
// with the same line numbers and offsets the TextDocument would report.

using System;
using System.Collections;
using System.Collections.Generic;

namespace ThIDE.Editor;

internal sealed class TextLines : IReadOnlyList<string>
{
    private readonly string _text;
    private readonly List<int> _starts;
    private readonly List<int> _lengths;

    private TextLines(string text, List<int> starts, List<int> lengths)
    {
        _text = text;
        _starts = starts;
        _lengths = lengths;
    }

    public static TextLines Split(string text)
    {
        var starts = new List<int>(text.Length / 24 + 1);
        var lengths = new List<int>(text.Length / 24 + 1);
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c != '\r' && c != '\n') continue;
            starts.Add(start);
            lengths.Add(i - start);
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            start = i + 1;
        }
        starts.Add(start);
        lengths.Add(text.Length - start);
        return new TextLines(text, starts, lengths);
    }

    /// <summary>The whole text the lines were split from.</summary>
    public string Text => _text;

    public int Count => _starts.Count;

    /// <summary>The text of the line at 0-based <paramref name="index"/> (without its delimiter).</summary>
    public string this[int index] => _text.Substring(_starts[index], _lengths[index]);

    /// <summary>Offset of the first character of the line at 0-based <paramref name="index"/>.</summary>
    public int Offset(int index) => _starts[index];

    /// <summary>Length of the line at 0-based <paramref name="index"/>, delimiter excluded.</summary>
    public int Length(int index) => _lengths[index];

    /// <summary>1-based line and column of <paramref name="offset"/>, as TextDocument.GetLocation reports them.</summary>
    public (int Line, int Column) Location(int offset)
    {
        offset = Math.Clamp(offset, 0, _text.Length);
        int lo = 0, hi = _starts.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (_starts[mid] <= offset) lo = mid; else hi = mid - 1;
        }
        return (lo + 1, offset - _starts[lo] + 1);
    }

    public IEnumerator<string> GetEnumerator()
    {
        for (int i = 0; i < Count; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
