// Implementation Plan §5.1 — equate graph as a union-find structure.
// Two stations linked by `equate` end up in the same equivalence class.

using System.Collections.Generic;
using System.Collections.Immutable;

namespace Therion.Semantics;

/// <summary>Disjoint-set union over qualified station names.</summary>
public sealed class EquateGraph
{
    private readonly Dictionary<QualifiedName, QualifiedName> _parent = new();
    private readonly Dictionary<QualifiedName, int> _rank = new();
    private bool _frozen;

    /// <summary>
    /// Points every name straight at its class's representative and makes the graph read-only, so
    /// several threads can read it at once (<see cref="Find"/> then writes nothing, and answers an
    /// unknown name with itself without adding it). <see cref="Add"/> of a new name and
    /// <see cref="Union"/> then throw. A bound <see cref="SemanticModel"/>'s graph is frozen.
    /// </summary>
    public void Freeze()
    {
        if (_frozen) return;
        foreach (var n in new List<QualifiedName>(_parent.Keys))
        {
            var r = n;
            while (!_parent[r].Equals(r)) r = _parent[r];
            _parent[n] = r;
        }
        _frozen = true;
    }

    /// <summary>True once <see cref="Freeze"/> has been called: the graph is read-only.</summary>
    public bool IsFrozen => _frozen;

    /// <summary>
    /// A frozen graph with the same classes; this one is left as it is (still editable). Returns
    /// this graph itself when it is already frozen.
    /// </summary>
    public EquateGraph ToFrozen()
    {
        if (_frozen) return this;
        var copy = new EquateGraph();
        foreach (var n in _parent.Keys)
        {
            var r = n;
            while (!_parent[r].Equals(r)) r = _parent[r];
            copy._parent[n] = r;
            copy._rank[n] = _rank[n];
        }
        copy._frozen = true;
        return copy;
    }

    public void Add(QualifiedName name)
    {
        if (!_parent.ContainsKey(name))
        {
            if (_frozen) throw new System.InvalidOperationException("The equate graph is frozen.");
            _parent[name] = name;
            _rank[name] = 0;
        }
    }

    public QualifiedName Find(QualifiedName name)
    {
        if (_frozen) return _parent.TryGetValue(name, out var rep) ? rep : name;
        Add(name);
        var root = name;
        while (!_parent[root].Equals(root))
            root = _parent[root];
        // path compression
        var cur = name;
        while (!_parent[cur].Equals(root))
        {
            var next = _parent[cur];
            _parent[cur] = root;
            cur = next;
        }
        return root;
    }

    public void Union(QualifiedName a, QualifiedName b)
    {
        if (_frozen) throw new System.InvalidOperationException("The equate graph is frozen.");
        var ra = Find(a);
        var rb = Find(b);
        if (ra.Equals(rb)) return;
        if (_rank[ra] < _rank[rb]) (ra, rb) = (rb, ra);
        _parent[rb] = ra;
        if (_rank[ra] == _rank[rb]) _rank[ra]++;
    }

    /// <summary>
    /// Returns all equivalence classes (groups of ?2 elements only). Read-only: a bound model's graph
    /// is shared by panels that read it on several threads at once, so no path compression here.
    /// </summary>
    public ImmutableArray<ImmutableArray<QualifiedName>> Groups()
    {
        var buckets = new Dictionary<QualifiedName, List<QualifiedName>>();
        foreach (var n in _parent.Keys)
        {
            var r = n;
            while (!_parent[r].Equals(r)) r = _parent[r];
            if (!buckets.TryGetValue(r, out var list))
                buckets[r] = list = new List<QualifiedName>();
            list.Add(n);
        }
        var b = ImmutableArray.CreateBuilder<ImmutableArray<QualifiedName>>();
        foreach (var g in buckets.Values)
            if (g.Count >= 2) b.Add(g.ToImmutableArray());
        return b.ToImmutable();
    }
}
