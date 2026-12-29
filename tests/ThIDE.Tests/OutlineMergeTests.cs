using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Text;
using ThIDE.ViewModels;
using Xunit;

namespace ThIDE.Tests;

/// <summary>The outline keeps the rows that are still there, so an edit or a save does not lay the whole tree out again.</summary>
public sealed class OutlineMergeTests
{
    private static List<OutlineNode> Sketch(IEnumerable<string> ids, int blankLines = 0)
    {
        var sb = new StringBuilder(new string('\n', blankLines)).Append("scrap s1\n");
        foreach (var id in ids) sb.Append("line ").Append(id).Append("\n  0 0\n  1 1\nendline\n");
        return OutlineViewModel.BuildTree(sb.Append("endscrap\n").ToString(), includeStations: false);
    }

    private static string Flat(IEnumerable<OutlineNode> nodes) =>
        string.Join(";", nodes.Select(n => $"{n.Kind}|{n.Title}|{n.Line}({Flat(n.Children)})"));

    [Theory]
    [InlineData("a b c d", "a b c d")]
    [InlineData("a b c d", "a x c d")]
    [InlineData("a b c d", "a b new c d")]
    [InlineData("a b c d", "a d")]
    [InlineData("a a a", "a a")]
    [InlineData("a b", "b a")]
    [InlineData("a", "")]
    [InlineData("", "a b")]
    public void The_merged_tree_equals_the_new_one(string before, string after)
    {
        static string[] Ids(string s) => s.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
        var shown = new System.Collections.ObjectModel.ObservableCollection<OutlineNode>(Sketch(Ids(before)));
        OutlineViewModel.Merge(shown, Sketch(Ids(after), blankLines: 3));
        Assert.Equal(Flat(Sketch(Ids(after), blankLines: 3)), Flat(shown));
    }

    [Fact]
    public void An_unchanged_or_moved_sketch_replaces_no_row_and_one_new_line_adds_one()
    {
        var ids = Enumerable.Range(0, 2800).Select(i => "l" + i).ToList();
        var shown = new System.Collections.ObjectModel.ObservableCollection<OutlineNode>(Sketch(ids));
        int changes = 0;
        void Count(object? s, NotifyCollectionChangedEventArgs e) => changes++;
        shown.CollectionChanged += Count;
        shown[0].Children.CollectionChanged += Count;

        OutlineViewModel.Merge(shown, Sketch(ids));
        OutlineViewModel.Merge(shown, Sketch(ids, blankLines: 2));
        Assert.Equal(0, changes);

        ids.Insert(1400, "new");
        OutlineViewModel.Merge(shown, Sketch(ids));
        Assert.Equal(1, changes);
    }
}
