// Combine both additions: input lists, appended shot rows and equates combined, mine first and nothing
// twice; anything that is not only additions refused. The working files are written the way git writes
// a conflict. Invented survey data only.

using System.Text;
using Therion.Core;

namespace Therion.Vcs.Tests;

public sealed class SurveyMergeTests
{
    private static string Lf(params string[] lines) => string.Concat(lines.Select(l => l + "\n"));

    private static string Conflict(string[] before, string[] mine, string[] theirs, string[] after, string? ancestor = null) =>
        Lf([.. before, "<<<<<<< HEAD", .. mine, .. ancestor is null ? Array.Empty<string>() : ["||||||| base", ancestor], "=======", .. theirs, ">>>>>>> origin/main", .. after]);

    // ---- input lists ----------------------------------------------------------------------------

    private static readonly string[] IndexStart = ["survey cave", "  input north.th"];
    private static readonly string[] IndexEnd = ["endsurvey"];

    [Fact]
    public void Input_lines_both_sides_added_are_combined_mine_first()
    {
        var ancestor = Lf([.. IndexStart, .. IndexEnd]);
        var mine = Lf([.. IndexStart, "  input east.th", "  input west.th", .. IndexEnd]);
        var theirs = Lf([.. IndexStart, "  input south.th", .. IndexEnd]);
        var working = Conflict(IndexStart, ["  input east.th", "  input west.th"], ["  input south.th"], IndexEnd);

        var r = SurveyMerge.CombineFile(working, ancestor, mine, theirs);

        Assert.True(r.Succeeded, r.Refusal.ToString());
        Assert.Equal(1, r.Blocks);
        Assert.Equal(Lf([.. IndexStart, "  input east.th", "  input west.th", "  input south.th", .. IndexEnd]), r.Text);
    }

    [Fact]
    public void An_input_mine_already_has_is_not_written_twice()
    {
        var ancestor = Lf([.. IndexStart, .. IndexEnd]);
        var mine = Lf([.. IndexStart, "  input east.th", .. IndexEnd]);
        var theirs = Lf([.. IndexStart, "  input south.th", "  input  east.th   # also mine", .. IndexEnd]);
        var working = Conflict(IndexStart, ["  input east.th"], ["  input south.th", "  input  east.th   # also mine"], IndexEnd);

        var r = SurveyMerge.CombineFile(working, ancestor, mine, theirs);

        Assert.True(r.Succeeded, r.Refusal.ToString());
        Assert.Equal(Lf([.. IndexStart, "  input east.th", "  input south.th", .. IndexEnd]), r.Text);
    }

    [Fact]
    public void Input_lines_in_a_diff3_style_block_are_combined()
    {
        var ancestor = Lf([.. IndexStart, .. IndexEnd]);
        var mine = Lf([.. IndexStart, "  input east.th", .. IndexEnd]);
        var theirs = Lf([.. IndexStart, "  input south.th", .. IndexEnd]);
        var working = Lf([.. IndexStart, "<<<<<<< HEAD", "  input east.th", "||||||| merged common ancestors", "=======", "  input south.th", ">>>>>>> origin/main", .. IndexEnd]);

        var r = SurveyMerge.CombineFile(working, ancestor, mine, theirs);

        Assert.True(r.Succeeded, r.Refusal.ToString());
        Assert.Equal(Lf([.. IndexStart, "  input east.th", "  input south.th", .. IndexEnd]), r.Text);
    }

    // ---- shot rows ------------------------------------------------------------------------------

    private static readonly string[] CentreStart =
    [
        "survey north", "  centreline", "    team \"Ana Pop\"", "    data normal from to length compass clino", "    1 2 5.0 90 0",
    ];
    private static readonly string[] CentreEnd = ["  endcentreline", "endsurvey"];

    [Fact]
    public void Shot_rows_both_sides_appended_are_combined_mine_first()
    {
        var ancestor = Lf([.. CentreStart, .. CentreEnd]);
        var mine = Lf([.. CentreStart, "    2 3 4.0 100 -5", "    3 4 2.5 120 -2", .. CentreEnd]);
        var theirs = Lf([.. CentreStart, "    2 5 3.0 200 10", .. CentreEnd]);
        var working = Conflict(CentreStart, ["    2 3 4.0 100 -5", "    3 4 2.5 120 -2"], ["    2 5 3.0 200 10"], CentreEnd);

        var r = SurveyMerge.CombineFile(working, ancestor, mine, theirs);

        Assert.True(r.Succeeded, r.Refusal.ToString());
        Assert.Equal(Lf([.. CentreStart, "    2 3 4.0 100 -5", "    3 4 2.5 120 -2", "    2 5 3.0 200 10", .. CentreEnd]), r.Text);
    }

    [Fact]
    public void A_row_both_sides_added_is_written_once()
    {
        var ancestor = Lf([.. CentreStart, .. CentreEnd]);
        var mine = Lf([.. CentreStart, "    2 3 4.0 100 -5", "    3 4 2.5 120 -2", .. CentreEnd]);
        var theirs = Lf([.. CentreStart, "    2 5 3.0 200 10", "    2  3  4.0  100  -5", .. CentreEnd]);
        var working = Conflict(CentreStart, ["    2 3 4.0 100 -5", "    3 4 2.5 120 -2"], ["    2 5 3.0 200 10", "    2  3  4.0  100  -5"], CentreEnd);

        var r = SurveyMerge.CombineFile(working, ancestor, mine, theirs);

        Assert.True(r.Succeeded, r.Refusal.ToString());
        Assert.Equal(Lf([.. CentreStart, "    2 3 4.0 100 -5", "    3 4 2.5 120 -2", "    2 5 3.0 200 10", .. CentreEnd]), r.Text);
    }

    [Fact]
    public void Lines_both_added_alike_first_stay_outside_the_block_as_git_writes_it()
    {
        var ancestor = Lf([.. CentreStart, .. CentreEnd]);
        var mine = Lf([.. CentreStart, "    2 3 4.0 100 -5", "    3 4 2.5 120 -2", .. CentreEnd]);
        var theirs = Lf([.. CentreStart, "    2 3 4.0 100 -5", "    3 6 1.0 10 0", .. CentreEnd]);
        // git sets the common first row before the block.
        var working = Conflict([.. CentreStart, "    2 3 4.0 100 -5"], ["    3 4 2.5 120 -2"], ["    3 6 1.0 10 0"], CentreEnd);

        var r = SurveyMerge.CombineFile(working, ancestor, mine, theirs);

        Assert.True(r.Succeeded, r.Refusal.ToString());
        Assert.Equal(Lf([.. CentreStart, "    2 3 4.0 100 -5", "    3 4 2.5 120 -2", "    3 6 1.0 10 0", .. CentreEnd]), r.Text);
    }

    [Fact]
    public void An_edited_row_next_to_the_additions_is_refused()
    {
        var ancestor = Lf([.. CentreStart, .. CentreEnd]);
        var start = CentreStart[..^1];
        var mine = Lf([.. start, "    1 2 5.5 90 0", "    2 3 4.0 100 -5", .. CentreEnd]);
        var theirs = Lf([.. CentreStart, "    2 5 3.0 200 10", .. CentreEnd]);
        var working = Conflict(start, ["    1 2 5.5 90 0", "    2 3 4.0 100 -5"], ["    1 2 5.0 90 0", "    2 5 3.0 200 10"], CentreEnd);

        var r = SurveyMerge.CombineFile(working, ancestor, mine, theirs);

        Assert.False(r.Succeeded);
        Assert.Equal(CombineRefusal.NotOnlyAdditions, r.Refusal);
        Assert.Equal(5, r.Line);
        Assert.Null(r.Text);
    }

    [Fact]
    public void Both_sides_editing_the_same_row_is_refused()
    {
        var ancestor = Lf([.. CentreStart, .. CentreEnd]);
        var start = CentreStart[..^1];
        var mine = Lf([.. start, "    1 2 5.5 90 0", .. CentreEnd]);
        var theirs = Lf([.. start, "    1 2 6.0 90 0", .. CentreEnd]);
        var working = Conflict(start, ["    1 2 5.5 90 0"], ["    1 2 6.0 90 0"], CentreEnd);

        Assert.Equal(CombineRefusal.NotOnlyAdditions, SurveyMerge.CombineFile(working, ancestor, mine, theirs).Refusal);
    }

    [Fact]
    public void Only_comments_added_on_both_sides_are_refused()
    {
        string[] head = ["survey cave"], tail = ["endsurvey"];
        var ancestor = Lf([.. head, .. tail]);
        var mine = Lf([.. head, "# from one caver", .. tail]);
        var theirs = Lf([.. head, "# from another", "", .. tail]);
        var working = Conflict(head, ["# from one caver"], ["# from another", ""], tail);

        Assert.Equal(CombineRefusal.UnsupportedLines, SurveyMerge.CombineFile(working, ancestor, mine, theirs).Refusal);
    }

    [Fact]
    public void Rows_added_together_with_a_command_are_refused()
    {
        var ancestor = Lf([.. CentreStart, .. CentreEnd]);
        var mine = Lf([.. CentreStart, "    2 3 4.0 100 -5", .. CentreEnd]);
        var theirs = Lf([.. CentreStart, "    flags duplicate", "    2 5 3.0 200 10", .. CentreEnd]);
        var working = Conflict(CentreStart, ["    2 3 4.0 100 -5"], ["    flags duplicate", "    2 5 3.0 200 10"], CentreEnd);

        Assert.Equal(CombineRefusal.UnsupportedLines, SurveyMerge.CombineFile(working, ancestor, mine, theirs).Refusal);
    }

    [Fact]
    public void Rows_and_inputs_added_together_are_refused()
    {
        var ancestor = Lf([.. CentreStart, .. CentreEnd]);
        var mine = Lf([.. CentreStart, "    2 3 4.0 100 -5", .. CentreEnd]);
        var theirs = Lf([.. CentreStart, "    equate 2 1@other", .. CentreEnd]);
        var working = Conflict(CentreStart, ["    2 3 4.0 100 -5"], ["    equate 2 1@other"], CentreEnd);

        Assert.Equal(CombineRefusal.MixedLines, SurveyMerge.CombineFile(working, ancestor, mine, theirs).Refusal);
    }

    [Fact]
    public void Rows_read_under_different_data_lines_are_refused()
    {
        var ancestor = Lf([.. CentreStart, .. CentreEnd]);
        var theirsStart = CentreStart.Select(l => l.Contains("data") ? "    data normal from to compass clino length" : l).ToArray();
        var mine = Lf([.. CentreStart, "    2 3 4.0 100 -5", .. CentreEnd]);
        var theirs = Lf([.. theirsStart, "    2 5 200 10 3.0", .. CentreEnd]);
        var working = Conflict(theirsStart, ["    2 3 4.0 100 -5"], ["    2 5 200 10 3.0"], CentreEnd);

        Assert.Equal(CombineRefusal.DataContextDiffers, SurveyMerge.CombineFile(working, ancestor, mine, theirs).Refusal);
    }

    [Fact]
    public void Interleaved_rows_are_refused()
    {
        string[] start = ["survey north", "  centreline", "    data normal station newline length compass clino", "    1", "    5.0 90 0", "    2"];
        var ancestor = Lf([.. start, .. CentreEnd]);
        var mine = Lf([.. start, "    4.0 100 -5", "    3", .. CentreEnd]);
        var theirs = Lf([.. start, "    3.0 200 10", "    5", .. CentreEnd]);
        var working = Conflict(start, ["    4.0 100 -5", "    3"], ["    3.0 200 10", "    5"], CentreEnd);

        Assert.Equal(CombineRefusal.InterleavedData, SurveyMerge.CombineFile(working, ancestor, mine, theirs).Refusal);
    }

    [Fact]
    public void Rows_outside_a_centreline_are_refused()
    {
        string[] start = ["survey north"];
        var ancestor = Lf([.. start, "endsurvey"]);
        var mine = Lf([.. start, "  1 2 3 4 5", "endsurvey"]);
        var theirs = Lf([.. start, "  6 7 8 9 10", "endsurvey"]);
        var working = Conflict(start, ["  1 2 3 4 5"], ["  6 7 8 9 10"], ["endsurvey"]);

        Assert.Equal(CombineRefusal.UnsupportedLines, SurveyMerge.CombineFile(working, ancestor, mine, theirs).Refusal);
    }

    // ---- equates --------------------------------------------------------------------------------

    [Fact]
    public void Equates_both_sides_added_are_combined_without_repeats()
    {
        string[] start = ["survey cave", "  input north.th", "  input south.th", "  equate 1@north 1@south"];
        var ancestor = Lf([.. start, "endsurvey"]);
        var mine = Lf([.. start, "  equate 4@north 7@south", "  # junction found in 2026", "endsurvey"]);
        var theirs = Lf([.. start, "  equate 9@north 2@south", "  equate 1@north 1@south", "endsurvey"]);
        var working = Conflict(start, ["  equate 4@north 7@south", "  # junction found in 2026"], ["  equate 9@north 2@south", "  equate 1@north 1@south"], ["endsurvey"]);

        var r = SurveyMerge.CombineFile(working, ancestor, mine, theirs);

        Assert.True(r.Succeeded, r.Refusal.ToString());
        Assert.Equal(Lf([.. start, "  equate 4@north 7@south", "  # junction found in 2026", "  equate 9@north 2@south", "endsurvey"]), r.Text);
    }

    // ---- what the files are ---------------------------------------------------------------------

    [Fact]
    public void No_ancestor_is_refused()
    {
        var working = Conflict([], ["survey a", "endsurvey"], ["survey b", "endsurvey"], []);
        var r = SurveyMerge.CombineFile(working, null, Lf("survey a", "endsurvey"), Lf("survey b", "endsurvey"));
        Assert.Equal(CombineRefusal.NoAncestor, r.Refusal);
    }

    [Fact]
    public void A_file_without_conflict_blocks_is_refused()
    {
        var text = Lf([.. IndexStart, .. IndexEnd]);
        Assert.Equal(CombineRefusal.NoConflict, SurveyMerge.CombineFile(text, text, text, text).Refusal);
    }

    [Fact]
    public void A_block_edited_by_hand_is_refused()
    {
        var ancestor = Lf([.. IndexStart, .. IndexEnd]);
        var mine = Lf([.. IndexStart, "  input east.th", .. IndexEnd]);
        var theirs = Lf([.. IndexStart, "  input south.th", .. IndexEnd]);
        var working = Conflict(IndexStart, ["  input east.th", "  input typed-by-hand.th"], ["  input south.th"], IndexEnd);

        Assert.Equal(CombineRefusal.BlockNotFound, SurveyMerge.CombineFile(working, ancestor, mine, theirs).Refusal);
    }

    [Fact]
    public void Every_block_must_combine_or_none_is()
    {
        var ancestor = Lf([.. IndexStart, "  # rows", .. CentreStart, .. CentreEnd]);
        var mine = Lf([.. IndexStart, "  input east.th", "  # rows", .. CentreStart.SkipLast(1), "    1 2 5.5 90 0", .. CentreEnd]);
        var theirs = Lf([.. IndexStart, "  input south.th", "  # rows", .. CentreStart.SkipLast(1), "    1 2 6.0 90 0", .. CentreEnd]);
        var working = Lf([.. IndexStart, "<<<<<<< HEAD", "  input east.th", "=======", "  input south.th", ">>>>>>> theirs", "  # rows",
            .. CentreStart.SkipLast(1), "<<<<<<< HEAD", "    1 2 5.5 90 0", "=======", "    1 2 6.0 90 0", ">>>>>>> theirs", .. CentreEnd]);

        var r = SurveyMerge.CombineFile(working, ancestor, mine, theirs);

        Assert.Equal(CombineRefusal.NotOnlyAdditions, r.Refusal);
        Assert.Null(r.Text);
    }

    [Fact]
    public void Crlf_line_breaks_are_kept()
    {
        static string Crlf(string s) => s.Replace("\n", "\r\n");
        var ancestor = Crlf(Lf([.. IndexStart, .. IndexEnd]));
        var mine = Crlf(Lf([.. IndexStart, "  input east.th", .. IndexEnd]));
        var theirs = Crlf(Lf([.. IndexStart, "  input south.th", .. IndexEnd]));
        var working = Crlf(Conflict(IndexStart, ["  input east.th"], ["  input south.th"], IndexEnd));

        var r = SurveyMerge.CombineFile(working, ancestor, mine, theirs);

        Assert.True(r.Succeeded, r.Refusal.ToString());
        Assert.Equal(Crlf(Lf([.. IndexStart, "  input east.th", "  input south.th", .. IndexEnd])), r.Text);
    }

    [Fact]
    public void Latin1_bytes_come_out_as_they_went_in()
    {
        var latin1 = Encoding.Latin1;
        string[] start = ["survey peştera", "  centreline", "    data normal from to length compass clino", "    1 2 5.0 90 0 # à côté"];
        string[] end = ["  endcentreline", "endsurvey"];
        byte[] B(string s) => latin1.GetBytes(s);
        var ancestor = B(Lf([.. start, .. end]));
        var mine = B(Lf([.. start, "    2 3 4.0 100 -5 # été", .. end]));
        var theirs = B(Lf([.. start, "    2 5 3.0 200 10 # forêt", .. end]));
        var working = B(Conflict(start, ["    2 3 4.0 100 -5 # été"], ["    2 5 3.0 200 10 # forêt"], end));

        var (r, bytes) = SurveyMerge.CombineFile(working, ancestor, mine, theirs);

        Assert.True(r.Succeeded, r.Refusal.ToString());
        Assert.Equal(B(Lf([.. start, "    2 3 4.0 100 -5 # été", "    2 5 3.0 200 10 # forêt", .. end])), bytes);
    }

    [Fact]
    public void A_last_line_without_a_line_break_is_matched_as_git_writes_it()
    {
        var ancestor = "survey cave\n  input north.th";
        var mine = "survey cave\n  input north.th\n  input east.th";
        var theirs = "survey cave\n  input north.th\n  input south.th";
        // The last line changed for git (it got a line break), and both sides start alike: git sets that
        // line before the block in its default style and keeps it in the block in the diff3 style.
        var working = "survey cave\n  input north.th\n<<<<<<< m\n  input east.th\n=======\n  input south.th\n>>>>>>> t\n";
        var diff3 = "survey cave\n<<<<<<< m\n  input north.th\n  input east.th\n||||||| b\n  input north.th\n=======\n  input north.th\n  input south.th\n>>>>>>> t\n";

        var r = SurveyMerge.CombineFile(working, ancestor, mine, theirs);
        var r3 = SurveyMerge.CombineFile(diff3, ancestor, mine, theirs);

        Assert.True(r.Succeeded, r.Refusal.ToString());
        Assert.Equal("survey cave\n  input north.th\n  input east.th\n  input south.th\n", r.Text);
        Assert.True(r3.Succeeded, r3.Refusal.ToString());
        Assert.Equal(r.Text, r3.Text);
    }

    // ---- one block, as the editor asks --------------------------------------------------------

    [Fact]
    public void One_block_is_replaced_by_both_sides_lines()
    {
        var ancestor = Lf([.. IndexStart, .. IndexEnd]);
        var mine = Lf([.. IndexStart, "  input east.th", .. IndexEnd]);
        var theirs = Lf([.. IndexStart, "  input south.th", .. IndexEnd]);
        var working = Conflict(IndexStart, ["  input east.th"], ["  input south.th"], IndexEnd);
        var block = Assert.Single(ConflictMarkerScanner.Scan(working).Blocks);

        var r = SurveyMerge.CombineBlock(working, block, ancestor, mine, theirs);

        Assert.True(r.Succeeded, r.Refusal.ToString());
        Assert.Equal("  input east.th\n  input south.th\n", r.Text);
        Assert.Equal(Lf([.. IndexStart, "  input east.th", "  input south.th", .. IndexEnd]),
            ConflictMarkerScanner.Apply(working, new ConflictEdit(block.Whole.Start, block.Whole.Length, r.Text!)));
    }

    // ---- the three-way comparison ---------------------------------------------------------------

    [Fact]
    public void Changes_on_one_side_only_are_no_conflict()
    {
        string[] a = ["a", "b", "c", "d"];
        string[] m = ["a", "B", "c", "d"];
        string[] t = ["a", "b", "c", "D"];
        Assert.Empty(SurveyMerge.ConflictRegions(a, m, t));
    }

    [Fact]
    public void The_same_change_on_both_sides_is_no_conflict()
    {
        string[] a = ["a", "b", "c"];
        string[] m = ["a", "x", "c"];
        Assert.Empty(SurveyMerge.ConflictRegions(a, m, m));
    }

    [Fact]
    public void Insertions_at_the_same_place_are_one_conflict()
    {
        string[] a = ["a", "b", "c"];
        string[] m = ["a", "b", "x", "y", "c"];
        string[] t = ["a", "q", "b", "z", "c"];
        var r = Assert.Single(SurveyMerge.ConflictRegions(a, m, t));
        Assert.Equal(new MergeConflictRegion(2, 2, 2, 4, 3, 4), r);
    }

    [Fact]
    public void Survey_files_are_dot_th()
    {
        Assert.True(SurveyMerge.IsSurveyFile("caves/north.TH"));
        Assert.False(SurveyMerge.IsSurveyFile("cave.thconfig"));
        Assert.False(SurveyMerge.IsSurveyFile("scrap.th2"));
    }

    [Theory]
    [InlineData("caves/north.th", true)]
    [InlineData("cave.thconfig", true)]
    [InlineData("caves/thconfig", true)]
    [InlineData("caves\\Thconfig", true)]
    [InlineData("scrap.th2", false)]
    [InlineData("thconfig.txt", false)]
    [InlineData("mythconfig", false)]
    public void Survey_and_configuration_files_can_be_combined(string path, bool can) =>
        Assert.Equal(can, SurveyMerge.CanCombine(path));

    // ---- a thconfig's source lines ----------------------------------------------------------

    private static readonly string[] ConfigStart = ["encoding utf-8", "source north.th"];
    private static readonly string[] ConfigEnd = ["", "export model -o cave.lox"];

    [Fact]
    public void Source_lines_both_sides_added_to_a_thconfig_are_combined_mine_first()
    {
        var ancestor = Lf([.. ConfigStart, .. ConfigEnd]);
        var mine = Lf([.. ConfigStart, "source east.th", .. ConfigEnd]);
        var theirs = Lf([.. ConfigStart, "source south.th", "source  east.th  # also mine", .. ConfigEnd]);
        var working = Conflict(ConfigStart, ["source east.th"], ["source south.th", "source  east.th  # also mine"], ConfigEnd);

        var r = SurveyMerge.CombineFile(working, ancestor, mine, theirs);

        Assert.True(r.Succeeded, r.Refusal.ToString());
        Assert.Equal(Lf([.. ConfigStart, "source east.th", "source south.th", .. ConfigEnd]), r.Text);
    }

    [Fact]
    public void A_thconfig_source_block_or_an_export_is_not_combined()
    {
        var ancestor = Lf([.. ConfigStart, .. ConfigEnd]);
        var mine = Lf([.. ConfigStart, "source east.th", .. ConfigEnd]);
        var theirsBlock = Lf([.. ConfigStart, "source", "  survey extra", "  endsurvey", "endsource", .. ConfigEnd]);
        var blockWorking = Conflict(ConfigStart, ["source east.th"], ["source", "  survey extra", "  endsurvey", "endsource"], ConfigEnd);
        var theirsExport = Lf([.. ConfigStart, "export map -o plan.pdf", .. ConfigEnd]);
        var exportWorking = Conflict(ConfigStart, ["source east.th"], ["export map -o plan.pdf"], ConfigEnd);

        Assert.Equal(CombineRefusal.UnsupportedLines, SurveyMerge.CombineFile(blockWorking, ancestor, mine, theirsBlock).Refusal);
        Assert.Equal(CombineRefusal.UnsupportedLines, SurveyMerge.CombineFile(exportWorking, ancestor, mine, theirsExport).Refusal);
    }
}
