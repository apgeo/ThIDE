// The editor's whole-document passes run on a text snapshot off the UI thread once typing pauses.
// These tests pin that the snapshot-based passes give what the per-keystroke ones did on the live
// document (line splitting, block pairs, breadcrumb path, missing-file warnings), and the small
// pieces that keep the UI thread cheap: fold and region diffing, the stale-result guard and the
// File.Exists cache. All text is synthetic.

using System.Text;
using AvaloniaEdit.Document;
using AvaloniaEdit.Folding;
using Therion.Core;
using Therion.Syntax;
using ThIDE.Editor;

namespace ThIDE.Tests;

public class EditorAnalysisTests
{
    // ---------- line splitting matches AvaloniaEdit ----------

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("a\n")]
    [InlineData("a\r\nb\rc\n\nd")]
    [InlineData("\r\n\r\n")]
    [InlineData("x\r")]
    [InlineData("\n\r")]
    public void Lines_split_like_the_document(string text)
    {
        var doc = new TextDocument(text);
        var lines = TextLines.Split(text);

        Assert.Equal(doc.LineCount, lines.Count);
        for (int i = 0; i < lines.Count; i++)
        {
            var dl = doc.GetLineByNumber(i + 1);
            Assert.Equal(dl.Offset, lines.Offset(i));
            Assert.Equal(dl.Length, lines.Length(i));
            Assert.Equal(doc.GetText(dl), lines[i]);
        }
        for (int off = 0; off <= text.Length; off++)
        {
            var loc = doc.GetLocation(off);
            if (off > 0 && text[off - 1] == '\r' && off < text.Length && text[off] == '\n') continue; // inside a CRLF
            Assert.Equal((loc.Line, loc.Column), lines.Location(off));
        }
    }

    // ---------- block structure: pairs and breadcrumb ----------

    [Fact]
    public void Block_pairs_and_breadcrumb_match_the_line_scans_on_random_documents()
    {
        var rng = new Random(1234);
        string[] pieces =
        {
            "survey a", "survey b -title \"x\"", "endsurvey", "centreline", "centerline", "endcentreline",
            "endcenterline", "scrap s1", "endscrap", "map m", "endmap", "source", "source x.th", "endsource",
            "line wall", "endline", "  1 2 3.0 10 0", "# comment", "", "   ", "endfoo", "layout l", "endlayout",
        };
        for (int round = 0; round < 60; round++)
        {
            var sb = new StringBuilder();
            int n = rng.Next(1, 80);
            for (int i = 0; i < n; i++)
            {
                if (i > 0) sb.Append(rng.Next(4) == 0 ? "\r\n" : "\n");
                sb.Append(rng.Next(3) == 0 ? "  " : "").Append(pieces[rng.Next(pieces.Length)]);
            }
            var text = sb.ToString();
            var doc = new TextDocument(text);
            var structure = BlockStructure.Build(TextLines.Split(text));

            Assert.Equal(ReferencePairs(doc).OrderBy(p => p.Key), structure.Pairs.OrderBy(p => p.Key));
            Assert.Equal(ReferencePairs(doc).OrderBy(p => p.Key), TherionBlocks.BuildPairs(doc).OrderBy(p => p.Key));
            for (int line = 1; line <= doc.LineCount; line++)
                Assert.Equal(ReferenceEnclosing(doc, line), structure.EnclosingBlocks(line));
        }
    }

    [Fact]
    public void Breadcrumb_lists_the_enclosing_blocks_outermost_first()
    {
        var text = "survey cave\n  centreline\n    0 1 10 0 0\n  endcentreline\n  scrap s1\n  endscrap\nendsurvey\n";
        var s = BlockStructure.Build(TextLines.Split(text));

        Assert.Equal(new[] { ("f", 1), ("survey cave", 1), ("centreline", 2) }, s.BreadcrumbPath(3, "f"));
        Assert.Equal(new[] { ("f", 1), ("survey cave", 1) }, s.BreadcrumbPath(4, "f"));    // the closer line is outside
        Assert.Equal(new[] { ("f", 1), ("survey cave", 1), ("scrap s1", 5) }, s.BreadcrumbPath(5, "f"));
        Assert.Equal(new[] { ("f", 1) }, s.BreadcrumbPath(8, "f"));
        Assert.Equal(new[] { ("f", 1) }, BlockStructure.Empty.BreadcrumbPath(3, "f"));
    }

    // The old breadcrumb scan (line 1 to the caret), kept here as the reference.
    private static List<(string Label, int Line)> ReferenceEnclosing(TextDocument doc, int caretLine)
    {
        var stack = new List<(string Label, int Line, string Type)>();
        for (int i = 1; i <= Math.Min(caretLine, doc.LineCount); i++)
        {
            var text = doc.GetText(doc.GetLineByNumber(i));
            var fw = TherionBlocks.FirstWord(text);
            if (fw.Length == 0) continue;
            if (TherionBlocks.IsBlockOpenerLine(text, out var type))
                stack.Add((TherionBlocks.BlockLabel(type, text), i, type));
            else if (TherionBlocks.CloserType(fw) is { } ctype)
                for (int k = stack.Count - 1; k >= 0; k--)
                    if (stack[k].Type == ctype) { stack.RemoveRange(k, stack.Count - k); break; }
        }
        return stack.ConvertAll(s => (s.Label, s.Line));
    }

    // The old pairing scan, kept here as the reference.
    private static Dictionary<int, int> ReferencePairs(TextDocument document)
    {
        var pairs = new Dictionary<int, int>();
        var stack = new Stack<(string Type, int Line)>();
        for (int n = 1; n <= document.LineCount; n++)   // not document.Lines: that is bound to the UI thread
        {
            var line = document.GetLineByNumber(n);
            var text = document.GetText(line);
            var fw = TherionBlocks.FirstWord(text);
            if (fw.Length == 0) continue;
            if (TherionBlocks.IsBlockOpenerLine(text, out var otype)) stack.Push((otype, line.LineNumber));
            else if (TherionBlocks.CloserType(fw) is { } ctype)
            {
                while (stack.Count > 0 && stack.Peek().Type != ctype) stack.Pop();
                if (stack.Count > 0)
                {
                    var open = stack.Pop();
                    pairs[open.Line] = line.LineNumber;
                    pairs[line.LineNumber] = open.Line;
                }
            }
        }
        return pairs;
    }

    // ---------- folds ----------

    [Fact]
    public void Folds_of_a_snapshot_cover_blocks_and_regions()
    {
        var text = "survey a\r\n  centreline\r\n  endcentreline\r\nendsurvey\r\n#@region Notes\r\n# x\r\n#@endregion\r\n";
        var folds = TherionFoldingStrategy.CreateFoldings(TextLines.Split(text));
        var doc = new TextDocument(text);

        Assert.Equal(3, folds.Count);
        Assert.Equal((0, doc.GetLineByNumber(4).EndOffset), (folds[0].StartOffset, folds[0].EndOffset));
        Assert.Equal("survey a", folds[0].Name);
        Assert.Equal(doc.GetLineByNumber(2).Offset, folds[1].StartOffset);
        Assert.Equal(doc.GetLineByNumber(3).EndOffset, folds[1].EndOffset);
        Assert.Equal("Notes", folds[2].Name);
    }

    [Fact]
    public void Same_foldings_ignores_order_and_sees_any_difference()
    {
        var next = new List<NewFolding> { new(0, 10) { Name = "a" }, new(2, 5) { Name = "b" } };

        Assert.True(TherionFoldingStrategy.SameFoldings(new[] { (2, 5, (string?)"b"), (0, 10, (string?)"a") }, next));
        Assert.False(TherionFoldingStrategy.SameFoldings(new[] { (0, 10, (string?)"a"), (2, 6, (string?)"b") }, next));
        Assert.False(TherionFoldingStrategy.SameFoldings(new[] { (0, 10, (string?)"a"), (2, 5, (string?)"c") }, next));
        Assert.False(TherionFoldingStrategy.SameFoldings(new[] { (0, 10, (string?)"a") }, next));
        Assert.False(TherionFoldingStrategy.SameFoldings(
            new[] { (0, 10, (string?)"a"), (2, 5, (string?)"b"), (3, 4, (string?)"c") }, next));
        Assert.True(TherionFoldingStrategy.SameFoldings(Array.Empty<(int, int, string?)>(), new List<NewFolding>()));
    }

    [Fact]
    public void Same_regions_compares_line_by_line()
    {
        var a = new Dictionary<int, EmbeddedRegion> { [2] = EmbeddedRegion.MetaPost, [3] = EmbeddedRegion.Tex };
        var b = new Dictionary<int, EmbeddedRegion> { [3] = EmbeddedRegion.Tex, [2] = EmbeddedRegion.MetaPost };
        var c = new Dictionary<int, EmbeddedRegion> { [2] = EmbeddedRegion.MetaPost, [4] = EmbeddedRegion.Tex };

        Assert.True(EditorAnalysis.SameRegions(a, b));
        Assert.False(EditorAnalysis.SameRegions(a, c));
        Assert.True(EditorAnalysis.SameRegions(null, new Dictionary<int, EmbeddedRegion>()));
        Assert.False(EditorAnalysis.SameRegions(null, a));
    }

    // ---------- missing-file warnings ----------

    private static readonly string Dir = Path.Combine(Path.GetTempPath(), "thide-synthetic-project");
    private static string In(params string[] parts) => Path.GetFullPath(Path.Combine(new[] { Dir }.Concat(parts).ToArray()));

    [Fact]
    public void Missing_includes_are_flagged_with_their_place()
    {
        var existing = new HashSet<string> { In("here.th"), In("sub", "plain.th"), In("sub", "a.th") };
        var probed = new List<string>();
        bool Exists(string p) { probed.Add(p); return existing.Contains(p); }

        var text = "survey x\r\n  input here.th\r\n  input \"missing one.th\"\r\n  load sub/plain\r\n" +
                   "  source gone\r\n  export map -o out.pdf\r\n  input sub\\a.th\r\nendsurvey\r\n";
        var warnings = MissingFileScan.Scan(TextLines.Split(text), In("main.th"), Exists);

        // On Windows '\' is a separator, so line 7 finds its file there; elsewhere it is flagged.
        int[] expected = Path.DirectorySeparatorChar == '\\' ? new[] { 3, 5 } : new[] { 3, 5, 7 };
        Assert.Equal(expected, warnings.Select(w => w.Span.Start.Line));
        Assert.All(warnings, w => Assert.Equal("TH_LINK_404", w.Code.Value));
        Assert.Equal("Referenced file not found: 'missing one.th'.", warnings[0].Message);
        var doc = new TextDocument(text);
        var first = warnings[0].Span;
        Assert.Equal("missing one.th", text.Substring(first.StartOffset, first.Length));
        var loc = doc.GetLocation(first.StartOffset);
        Assert.Equal((loc.Line, loc.Column), (first.Start.Line, first.Start.Column));
        Assert.Contains(In("sub", "plain.th"), probed);   // implicit extension tried
        if (Path.DirectorySeparatorChar == '/')
            Assert.Contains("'sub/a.th' exists", warnings[2].Hint);
        Assert.Empty(MissingFileScan.Scan(TextLines.Split(text), "", Exists));
    }

    [Fact]
    public void Same_warnings_compares_place_and_text()
    {
        var text = "input a.th\ninput b.th\n";
        var w1 = MissingFileScan.Scan(TextLines.Split(text), In("m.th"), _ => false);
        var w2 = MissingFileScan.Scan(TextLines.Split(text), In("m.th"), _ => false);
        var w3 = MissingFileScan.Scan(TextLines.Split("\n" + text), In("m.th"), _ => false);

        Assert.True(MissingFileScan.SameWarnings(w1, w2));
        Assert.False(MissingFileScan.SameWarnings(w1, w3));
        Assert.False(MissingFileScan.SameWarnings(w1, w1.Take(1).ToList()));
    }

    // ---------- File.Exists cache ----------

    [Fact]
    public void Exists_answers_are_cached_until_they_expire_or_the_cache_is_cleared()
    {
        long now = 0;
        int probes = 0;
        bool present = false;
        var cache = new FileExistsCache(_ => { probes++; return present; }, () => now, TimeSpan.FromSeconds(3));

        Assert.False(cache.Exists("/p/a.th"));
        present = true;
        now = 2_999;
        Assert.False(cache.Exists("/p/a.th"));   // still the cached answer
        Assert.Equal(1, probes);

        now = 3_000;
        Assert.True(cache.Exists("/p/a.th"));    // expired: probed again
        Assert.Equal(2, probes);

        present = false;
        cache.Clear();
        Assert.False(cache.Exists("/p/a.th"));   // cleared: probed again
        Assert.Equal(3, probes);
    }

    [Fact]
    public void A_failing_probe_counts_as_missing()
    {
        var cache = new FileExistsCache(_ => throw new IOException(), () => 0, TimeSpan.FromSeconds(3));
        Assert.False(cache.Exists("/p/a.th"));
    }

    // ---------- stale results ----------

    [Fact]
    public void Only_the_latest_request_for_the_current_text_is_applied()
    {
        var guard = new StaleResultGuard();
        var first = guard.Begin();
        Assert.True(guard.IsCurrent(first));

        guard.TextChanged();
        Assert.False(guard.IsCurrent(first));          // the text moved on

        var second = guard.Begin();
        var third = guard.Begin();
        Assert.False(guard.IsCurrent(second));         // a newer request supersedes it
        Assert.True(guard.IsCurrent(third));

        guard.Invalidate();
        Assert.False(guard.IsCurrent(third));
    }

    // ---------- the whole analysis ----------

    [Fact]
    public void Analysis_bundles_every_pass_and_stops_when_cancelled()
    {
        var text = "survey a\n  input none.th\n  layout l\n    code metapost\n    x;\n    endcode\n  endlayout\nendsurvey\n";
        var result = EditorAnalysis.Compute(text, layoutRegions: true, In("a.th"), _ => false);

        Assert.Equal(2, result.Folds.Count);
        Assert.Equal(8, result.Blocks.Pairs[1]);
        Assert.NotNull(result.LayoutRegions);
        Assert.Equal(EmbeddedRegion.MetaPost, result.LayoutRegions![5]);
        Assert.Single(result.MissingFiles);

        var noLayout = EditorAnalysis.Compute(text, layoutRegions: false, filePath: null, _ => throw new InvalidOperationException());
        Assert.Null(noLayout.LayoutRegions);
        Assert.Empty(noLayout.MissingFiles);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => EditorAnalysis.Compute(text, true, In("a.th"), _ => false, cts.Token));
    }

    [Fact]
    public void A_pass_that_throws_is_reported_rather_than_lost()
    {
        var text = "survey a\n  input other.th\nendsurvey\n";
        var (result, failure) = EditorAnalysis.TryCompute(text, true, In("a.th"), _ => throw new InvalidOperationException("invented probe failure"));
        Assert.Null(result);
        Assert.Contains("invented probe failure", failure);

        var ok = EditorAnalysis.TryCompute(text, true, In("a.th"), _ => true);
        Assert.NotNull(ok.Result);
        Assert.Null(ok.Failure);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Equal((null, null), EditorAnalysis.TryCompute(text, true, In("a.th"), _ => true, cts.Token));
    }
}
