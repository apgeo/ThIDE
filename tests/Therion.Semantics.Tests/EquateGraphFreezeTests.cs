// A bound model's equate graph is read by several panels on pool threads at once, so it is frozen:
// lookups answer the same as before and write nothing.

using System;
using System.Linq;
using System.Threading.Tasks;
using Therion.Semantics;
using Therion.Syntax;

namespace Therion.Semantics.Tests;

public class EquateGraphFreezeTests
{
    private static SemanticModel Bind(string text) =>
        new SemanticBinder().Bind(new ThParser().Parse("/invented/eq.th", text).Value!);

    [Fact]
    public void A_frozen_graph_answers_as_before_and_refuses_changes()
    {
        var graph = new EquateGraph();
        for (int i = 1; i < 50; i++) graph.Union(QualifiedName.Of("a", (i - 1).ToString()), QualifiedName.Of("a", i.ToString()));
        graph.Union(QualifiedName.Of("b", "0"), QualifiedName.Of("b", "1"));
        var before = Enumerable.Range(0, 50).Select(i => graph.Find(QualifiedName.Of("a", i.ToString()))).Distinct().ToList();
        var groupsBefore = graph.Groups().Select(g => g.Length).OrderBy(n => n).ToList();

        graph.Freeze();

        Assert.Equal(before, Enumerable.Range(0, 50).Select(i => graph.Find(QualifiedName.Of("a", i.ToString()))).Distinct().ToList());
        Assert.Equal(groupsBefore, graph.Groups().Select(g => g.Length).OrderBy(n => n).ToList());
        var stranger = QualifiedName.Of("c", "9");
        Assert.Equal(stranger, graph.Find(stranger));                       // unknown: its own class, not added
        Assert.Throws<InvalidOperationException>(() => graph.Union(QualifiedName.Of("a", "0"), stranger));
        Assert.Throws<InvalidOperationException>(() => graph.Add(stranger));
        graph.Add(QualifiedName.Of("a", "3"));                              // a known name is fine
    }

    [Fact]
    public void A_bound_models_graph_is_shared_safely_by_threads()
    {
        var model = Bind("survey s\n  centreline\n    data normal from to length compass clino\n" +
            string.Concat(Enumerable.Range(0, 200).Select(i => $"    {i} {i + 1} 1 0 0\n")) +
            "  endcentreline\n" +
            string.Concat(Enumerable.Range(0, 100).Select(i => $"  equate {i * 2} {i * 2 + 1}\n")) +
            "endsurvey\n");
        var root = model.Equates.Find(QualifiedName.Of("s", "0"));
        Assert.Equal(root, model.Equates.Find(QualifiedName.Of("s", "1")));

        Parallel.For(0, 64, _ =>
        {
            for (int i = 0; i < 201; i++) model.Equates.Find(QualifiedName.Of("s", i.ToString()));
            Assert.Equal(100, model.Equates.Groups().Length);
            model.Equates.Find(QualifiedName.Of("elsewhere", "x"));
        });
        Assert.Equal(root, model.Equates.Find(QualifiedName.Of("s", "1")));
    }

    [Fact]
    public void A_model_freezes_its_own_copy_and_leaves_the_callers_graph_editable()
    {
        var graph = new EquateGraph();
        graph.Union(QualifiedName.Of("s", "0"), QualifiedName.Of("s", "1"));
        var model = new SemanticModel(
            System.Collections.Frozen.FrozenDictionary<QualifiedName, StationSymbol>.Empty,
            System.Collections.Frozen.FrozenDictionary<QualifiedName, SurveySymbol>.Empty,
            System.Collections.Immutable.ImmutableArray<ShotSymbol>.Empty,
            graph,
            System.Collections.Immutable.ImmutableArray<Therion.Core.Diagnostic>.Empty);

        Assert.True(model.Equates.IsFrozen);
        Assert.False(graph.IsFrozen);
        graph.Union(QualifiedName.Of("s", "1"), QualifiedName.Of("s", "2"));     // still the caller's to extend
        Assert.Equal(graph.Find(QualifiedName.Of("s", "0")), graph.Find(QualifiedName.Of("s", "2")));
        Assert.Equal(model.Equates.Find(QualifiedName.Of("s", "0")), model.Equates.Find(QualifiedName.Of("s", "1")));
        Assert.Equal(QualifiedName.Of("s", "2"), model.Equates.Find(QualifiedName.Of("s", "2")));   // the model kept its own classes
        Assert.Throws<InvalidOperationException>(() => model.Equates.Union(QualifiedName.Of("s", "0"), QualifiedName.Of("s", "9")));

        var bound = Bind("survey s\n  centreline\n    data normal from to length compass clino\n    0 1 1 0 0\n  endcentreline\nendsurvey\n");
        Assert.True(bound.Equates.IsFrozen);
        Assert.Same(bound.Equates, bound.Equates.ToFrozen());                    // a frozen graph is not copied again
    }
}
