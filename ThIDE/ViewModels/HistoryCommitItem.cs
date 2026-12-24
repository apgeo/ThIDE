// One commit row of the History view: the commit, its place in the graph, the branches and tags at it,
// and all of that in words, for the tooltip and for screen readers.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Therion.Vcs;
using ThIDE.Resources;

namespace ThIDE.ViewModels;

public enum HistoryLabelKind { CurrentBranch, LocalBranch, RemoteBranch, Tag, CurrentPosition }

/// <summary>A branch, a tag or the current position, at a commit.</summary>
public sealed record HistoryLabel(HistoryLabelKind Kind, string Name)
{
    public bool IsCurrent => Kind is HistoryLabelKind.CurrentBranch or HistoryLabelKind.CurrentPosition;
    public bool IsLocal => Kind is HistoryLabelKind.CurrentBranch or HistoryLabelKind.LocalBranch;
    public bool IsRemote => Kind == HistoryLabelKind.RemoteBranch;
    public bool IsTag => Kind == HistoryLabelKind.Tag;

    /// <summary>What the label shows: the name, with the mark of the branch list (●) on the current one.</summary>
    public string Text => Kind switch
    {
        HistoryLabelKind.CurrentBranch => "● " + Name,
        HistoryLabelKind.CurrentPosition => "● " + Tr.Get("Git_Graph_YouAreHere"),
        _ => Name,
    };

    /// <summary>The label in words: "current branch main", "tag v1".</summary>
    public string Description => string.Format(Tr.Culture, Tr.Get(Kind switch
    {
        HistoryLabelKind.CurrentBranch => "Git_Graph_CurrentBranchFmt",
        HistoryLabelKind.LocalBranch => "Git_Graph_LocalBranchFmt",
        HistoryLabelKind.RemoteBranch => "Git_Graph_RemoteBranchFmt",
        HistoryLabelKind.Tag => "Git_Graph_TagFmt",
        _ => "Git_Graph_CurrentPosition",
    }), Name);
}

/// <summary>One commit row.</summary>
public sealed class HistoryCommitItem : ObservableObject
{
    /// <summary>More labels than this at one commit are counted, not shown (the tooltip has them all).</summary>
    public const int MaxLabels = 3;

    private Func<string, string>? _nameOf;

    public HistoryCommitItem(HistoryEntry entry, GraphRow? row = null)
    {
        Entry = entry;
        Row = row ?? new GraphRow(entry.Oid, 0, []);
    }

    public HistoryEntry Entry { get; }
    /// <summary>The commit's place in the graph and the lines that cross its row.</summary>
    public GraphRow Row { get; }
    public string Oid => Entry.Oid;
    public string ShortOid => Entry.ShortOid;
    public string Subject => Entry.Subject;
    public string Author => Entry.Author;
    public string WhenText => Entry.When == DateTimeOffset.MinValue ? "" : Entry.When.LocalDateTime.ToString("g", CultureInfo.CurrentCulture);
    public bool IsMerge => Entry.IsMerge;

    /// <summary>The branches and tags here, the current one first.</summary>
    public IReadOnlyList<HistoryLabel> Labels { get; private set; } = [];
    public IReadOnlyList<HistoryLabel> ShownLabels => Labels.Count <= MaxLabels ? Labels : Labels.Take(MaxLabels).ToList();
    public string MoreLabels => Labels.Count <= MaxLabels ? "" : "+" + (Labels.Count - MaxLabels).ToString(Tr.Culture);
    public bool HasMoreLabels => Labels.Count > MaxLabels;

    /// <summary>The commit the files are at.</summary>
    public bool IsHead { get; private set; }
    public bool IsNotPushed { get; private set; }
    public bool IsNotPulled { get; private set; }
    /// <summary>Not part of the current branch.</summary>
    public bool IsElsewhere { get; private set; }
    /// <summary>↑ not pushed yet, ↓ not pulled yet.</summary>
    public string Mark => IsNotPushed ? "↑" : IsNotPulled ? "↓" : "";
    public bool HasMark => Mark.Length > 0;
    public string MarkText => IsNotPushed ? Tr.Get("Git_Graph_NotPushed") : IsNotPulled ? Tr.Get("Git_Graph_NotPulled") : "";

    /// <summary>The author, the date, and in a file's history a rename.</summary>
    public string Detail
    {
        get
        {
            var text = Author + "  ·  " + WhenText;
            if (Entry.OldPath is { } old) text += "  ·  " + string.Format(Tr.Get("Git_History_RenamedFromFmt"), old);
            return text;
        }
    }

    /// <summary>What the graph shows at this row, in words.</summary>
    public string GraphText
    {
        get
        {
            var parts = Labels.Select(l => l.Description).ToList();
            if (MergeText() is { } merge) parts.Add(merge);
            if (HasMark) parts.Add(MarkText);
            if (IsElsewhere && !IsNotPulled) parts.Add(Tr.Get("Git_Graph_Elsewhere"));
            var starts = Row.Lines.Count(l => l.Part == GraphLinePart.Into);
            if (starts > 1) parts.Add(string.Format(Tr.Culture, Tr.Get("Git_Graph_SplitsFmt"), starts));
            if (Row.ActiveLanes > 1) parts.Add(string.Format(Tr.Culture, Tr.Get("Git_Graph_LaneFmt"), Row.Lane + 1, Row.ActiveLanes));
            if (Row.HiddenBelow || Row.Lines.Any(l => l.Part == GraphLinePart.Out && l.SkipsCommits)) parts.Add(Tr.Get("Git_Graph_Hidden"));
            return string.Join("; ", parts);
        }
    }

    /// <summary>The row for a screen reader: the subject, what the graph shows, who and when.</summary>
    public string AccessibleName
    {
        get
        {
            var graph = GraphText;
            return Subject + ". " + (graph.Length == 0 ? "" : graph + ". ") + Author + ", " + WhenText;
        }
    }

    public string Tip => GraphText is { Length: > 0 } graph ? Oid + "\n" + graph : Oid;

    /// <summary>"merge of X into Y", from the message git gives a merge, else from the parents.</summary>
    private string? MergeText()
    {
        if (!Entry.IsMerge) return null;
        string from;
        string? into;
        if (MergeSubject.TryParse(Entry.Subject) is { } named) (from, into) = named;
        else
        {
            from = string.Join(", ", Entry.Parents.Skip(1).Select(Name));
            into = Name(Entry.Parents[0]);
        }
        return into is null
            ? string.Format(Tr.Culture, Tr.Get("Git_Graph_MergeOfFmt"), from)
            : string.Format(Tr.Culture, Tr.Get("Git_Graph_MergeFmt"), from, into);

        string Name(string oid) => _nameOf?.Invoke(oid) ?? oid[..Math.Min(7, oid.Length)];
    }

    /// <summary>Sets what stands at this commit now (it changes with a fetch, a push or a new tag).</summary>
    /// <param name="nameOf">What a commit is called: a branch or tag at it, else its short id.</param>
    internal void Decorate(IReadOnlyList<HistoryLabel> labels, bool isHead, HistoryMarks marks, Func<string, string> nameOf)
    {
        bool pushed = marks.NotPushed.Contains(Oid), pulled = marks.NotPulled.Contains(Oid), elsewhere = marks.Elsewhere.Contains(Oid);
        _nameOf = nameOf;
        if (labels.SequenceEqual(Labels) && isHead == IsHead && pushed == IsNotPushed && pulled == IsNotPulled && elsewhere == IsElsewhere) return;
        (Labels, IsHead, IsNotPushed, IsNotPulled, IsElsewhere) = (labels, isHead, pushed, pulled, elsewhere);
        OnPropertyChanged(string.Empty);   // everything shown here follows from these
    }

    /// <summary>The labels of every commit that has some.</summary>
    internal static Dictionary<string, IReadOnlyList<HistoryLabel>> LabelsOf(GitRefSnapshot refs)
    {
        var map = refs.Refs.GroupBy(r => r.Oid, StringComparer.Ordinal).ToDictionary(g => g.Key, g => (IReadOnlyList<HistoryLabel>)g
            .Select(r => new HistoryLabel(r.IsCurrent ? HistoryLabelKind.CurrentBranch : r.Kind switch
            {
                GitRefKind.LocalBranch => HistoryLabelKind.LocalBranch,
                GitRefKind.RemoteBranch => HistoryLabelKind.RemoteBranch,
                _ => HistoryLabelKind.Tag,
            }, r.Name)).OrderBy(l => l.Kind).ToList(), StringComparer.Ordinal);
        if (refs is { Head: { } head, CurrentBranch: null })
            map[head] = [new HistoryLabel(HistoryLabelKind.CurrentPosition, ""), .. map.GetValueOrDefault(head) ?? []];
        return map;
    }
}
