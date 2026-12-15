// Merge conflict markers: found as git writes them (two-way and diff3, \n and \r\n, any ASCII-compatible
// encoding), resolved to mine, theirs or both, and reported by every Therion parser as one clear
// error. Invented survey text only.

using System.Text;
using Therion.Core;

namespace Therion.Syntax.Tests;

public sealed class ConflictMarkerScannerTests
{
    private const string TwoWay =
        "survey north\n" +
        "  centreline\n" +
        "<<<<<<< HEAD\n" +
        "    1 2 5.5 90 0\n" +
        "=======\n" +
        "    1 2 7.0 90 0\n" +
        "    2 3 4.0 10 -5\n" +
        ">>>>>>> origin/main\n" +
        "  endcentreline\n" +
        "endsurvey\n";

    private const string Diff3 =
        "survey north\n" +
        "<<<<<<< HEAD\n" +
        "  input mine.th\n" +
        "||||||| merged common ancestors\n" +
        "  input old.th\n" +
        "=======\n" +
        "  input theirs.th\n" +
        ">>>>>>> origin/main\n" +
        "endsurvey\n";

    [Fact]
    public void A_two_way_block_is_found_with_its_labels_and_parts()
    {
        var scan = ConflictMarkerScanner.Scan(TwoWay);

        var block = Assert.Single(scan.Blocks);
        Assert.Empty(scan.Stray);
        Assert.Equal(2, block.Start.Line);
        Assert.Equal(4, block.Separator.Line);
        Assert.Equal(7, block.End.Line);
        Assert.Equal("HEAD", block.MineLabel);
        Assert.Equal("origin/main", block.TheirsLabel);
        Assert.False(block.HasAncestor);
        Assert.Equal("    1 2 5.5 90 0\n", Part(TwoWay, block.Mine));
        Assert.Equal("    1 2 7.0 90 0\n    2 3 4.0 10 -5\n", Part(TwoWay, block.Theirs));
        Assert.Equal(TwoWay.IndexOf("<<<<<<<", StringComparison.Ordinal), block.Whole.Start);
        Assert.Equal(TwoWay.IndexOf("  endcentreline", StringComparison.Ordinal), block.Whole.End);
    }

    [Fact]
    public void A_diff3_block_has_the_common_ancestor()
    {
        var block = Assert.Single(ConflictMarkerScanner.Scan(Diff3).Blocks);

        Assert.True(block.HasAncestor);
        Assert.Equal("  input mine.th\n", Part(Diff3, block.Mine));
        Assert.Equal("  input old.th\n", Part(Diff3, block.Ancestor!.Value));
        Assert.Equal("  input theirs.th\n", Part(Diff3, block.Theirs));
    }

    [Theory]
    [InlineData(ConflictChoice.Mine, "survey north\n  input mine.th\nendsurvey\n")]
    [InlineData(ConflictChoice.Theirs, "survey north\n  input theirs.th\nendsurvey\n")]
    [InlineData(ConflictChoice.Both, "survey north\n  input mine.th\n  input theirs.th\nendsurvey\n")]
    public void Resolving_a_block_keeps_mine_theirs_or_both_and_drops_the_markers(ConflictChoice choice, string expected)
    {
        var block = Assert.Single(ConflictMarkerScanner.Scan(Diff3).Blocks);
        var result = ConflictMarkerScanner.Apply(Diff3, ConflictMarkerScanner.Resolve(Diff3, block, choice));

        Assert.Equal(expected, result);
        Assert.False(ConflictMarkerScanner.Scan(result).HasMarkers);
    }

    [Fact]
    public void Crlf_line_breaks_are_kept_and_offsets_count_them()
    {
        var crlf = TwoWay.Replace("\n", "\r\n");
        var block = Assert.Single(ConflictMarkerScanner.Scan(crlf).Blocks);

        Assert.Equal("HEAD", block.MineLabel);
        Assert.Equal("    1 2 5.5 90 0\r\n", Part(crlf, block.Mine));
        var theirs = ConflictMarkerScanner.Apply(crlf, ConflictMarkerScanner.Resolve(crlf, block, ConflictChoice.Theirs));
        Assert.Equal("survey north\r\n  centreline\r\n    1 2 7.0 90 0\r\n    2 3 4.0 10 -5\r\n  endcentreline\r\nendsurvey\r\n", theirs);
    }

    [Fact]
    public void Keep_both_puts_a_line_break_between_sides_that_lack_one()
    {
        const string text = "<<<<<<< HEAD\nmine\n=======\ntheirs\n>>>>>>> x";
        var block = Assert.Single(ConflictMarkerScanner.Scan(text).Blocks);
        Assert.Equal("mine\ntheirs\n", ConflictMarkerScanner.Apply(text, ConflictMarkerScanner.Resolve(text, block, ConflictChoice.Both)));
    }

    [Fact]
    public void Latin1_bytes_are_scanned_without_knowing_the_encoding()
    {
        var latin1 = Encoding.Latin1;
        var text = "survey peștera -title \"Peştera din Râpă\"\n<<<<<<< HEAD\n  # măsurat de Ână\n=======\n  # măsurat de Öö\n>>>>>>> theirs\nendsurvey\n";
        var bytes = latin1.GetBytes(text.Replace('ș', 's').Replace('ă', 'a').Replace('â', 'a').Replace('Â', 'A'));

        var block = Assert.Single(ConflictMarkerScanner.Scan(bytes).Blocks);
        Assert.Equal(1, block.Start.Line);
        Assert.Equal(5, block.End.Line);
        Assert.True(ConflictMarkerScanner.Scan(Encoding.UTF8.GetBytes(text)).HasMarkers);
    }

    [Theory]
    [InlineData("  <<<<<<< HEAD")]                // indented
    [InlineData("# <<<<<<< HEAD")]                // in a comment
    [InlineData("title \"<<<<<<< HEAD\"")]        // inside a string
    [InlineData("<<<<<<<< HEAD")]                 // eight markers
    [InlineData("<<<<<<<HEAD")]                   // no space before the label
    [InlineData("======= x")]                     // the separator takes no label
    [InlineData("=====")]
    [InlineData("  =======")]
    [InlineData(">>>>>>")]
    public void Lines_that_only_look_like_markers_are_not_markers(string line)
    {
        Assert.Null(ConflictMarkerScanner.Classify(line));
        Assert.False(ConflictMarkerScanner.Scan("survey a\n" + line + "\nendsurvey\n").HasMarkers);
    }

    [Theory]
    [InlineData("<<<<<<< HEAD", ConflictMarkerKind.Start)]
    [InlineData("<<<<<<<", ConflictMarkerKind.Start)]
    [InlineData("||||||| base", ConflictMarkerKind.Base)]
    [InlineData("=======", ConflictMarkerKind.Separator)]
    [InlineData("=======  ", ConflictMarkerKind.Separator)]
    [InlineData(">>>>>>> origin/main", ConflictMarkerKind.End)]
    [InlineData(">>>>>>>\tbranch", ConflictMarkerKind.End)]
    public void Marker_lines_are_classified(string line, ConflictMarkerKind kind) =>
        Assert.Equal(kind, ConflictMarkerScanner.Classify(line));

    [Fact]
    public void Markers_out_of_order_are_stray()
    {
        // A separator with no start, a start the user's edit left open, and a complete block after it.
        const string text =
            "=======\n" +
            "<<<<<<< HEAD\n" +
            "a\n" +
            "<<<<<<< HEAD\n" +
            "b\n" +
            "=======\n" +
            "c\n" +
            ">>>>>>> x\n" +
            ">>>>>>> y\n";
        var scan = ConflictMarkerScanner.Scan(text);

        var block = Assert.Single(scan.Blocks);
        Assert.Equal(3, block.Start.Line);
        Assert.Equal([0, 1, 8], scan.Stray.Select(s => s.Line));
        Assert.Equal([0, 1, 3, 5, 7, 8], scan.MarkerLines.Order());
    }

    [Fact]
    public void Text_without_markers_scans_to_nothing() =>
        Assert.Same(ConflictScan.None, ConflictMarkerScanner.Scan("survey a\n  # ==== notes ====\nendsurvey\n"));

    // ---- the diagnostic ------------------------------------------------------------------

    [Fact]
    public void Every_parser_reports_one_error_per_block_and_not_the_marker_lines_themselves()
    {
        var th = new ThParser().Parse("/invented/north.th", TwoWay);
        var conflict = Assert.Single(th.Diagnostics, d => d.Code.Value == DiagnosticCodes.UnresolvedMergeConflict);
        Assert.Equal(DiagnosticSeverity.Error, conflict.Severity);
        Assert.Equal(3, conflict.Span.Start.Line);
        Assert.Equal("Unresolved merge conflict (lines 3-8): keep one version, or both, and delete the conflict markers.", conflict.Message);
        // No "unknown command <<<<<<<" or the like on the marker lines.
        Assert.DoesNotContain(th.Diagnostics, d => d.Code.Value != DiagnosticCodes.UnresolvedMergeConflict && d.Span.Start.Line is 3 or 5 or 8);

        const string sketch = "encoding utf-8\nscrap s1\n<<<<<<< HEAD\npoint 1 2 station\n=======\npoint 3 4 station\n>>>>>>> x\nendscrap\n";
        Assert.Single(new Th2Parser().Parse("/invented/s.th2", sketch).Diagnostics, d => d.Code.Value == DiagnosticCodes.UnresolvedMergeConflict);

        const string config = "source north.th\n<<<<<<< HEAD\nexport map -o plan.pdf\n=======\nexport map -o plan2.pdf\n>>>>>>> x\n";
        Assert.Single(new ThconfigParser().Parse("/invented/thconfig", config).Diagnostics, d => d.Code.Value == DiagnosticCodes.UnresolvedMergeConflict);
    }

    [Fact]
    public void A_stray_marker_is_reported_on_its_own_line()
    {
        var d = Assert.Single(new ThParser().Parse("/invented/a.th", "survey a\n=======\nendsurvey\n").Diagnostics,
            x => x.Code.Value == DiagnosticCodes.UnresolvedMergeConflict);
        Assert.Equal("Leftover merge conflict marker '======='.", d.Message);
        Assert.Equal(2, d.Span.Start.Line);
    }

    [Fact]
    public void A_file_without_markers_gets_no_conflict_diagnostic() =>
        Assert.DoesNotContain(new ThParser().Parse("/invented/a.th", "survey a\n  # <<<<<<< not a marker\nendsurvey\n").Diagnostics,
            d => d.Code.Value == DiagnosticCodes.UnresolvedMergeConflict);

    private static string Part(string text, TextRange r) => text.Substring(r.Start, r.Length);
}
