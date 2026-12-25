// SPDX-License-Identifier: MIT OR Apache-2.0
// What can be said of a function before it is compiled: which nodes the run
// reaches, which value nodes wait for each other, and which values may be read
// though the node that gives them was not run. All of it goes over lists, never
// by calls within calls: a function may have thousands of nodes in a row.
namespace Fluxion.Graph.Compiler;

sealed class FunctionFlow
{
    const int None = -1;

    readonly Catalog cat;
    readonly Function f;
    readonly FunctionIndex index;

    /// <summary>The nodes the run reaches, each before those only it leads to, and where each is in the list.</summary>
    public readonly List<Node> Reached = [];
    readonly Dictionary<Node, int> reachedAt = [];
    /// <summary>For each reached node, the one closest before it that every way to it goes through.</summary>
    int[] before = [];

    /// <summary>The value nodes, each after those it is worked out from, and the reached node each is worked out at or
    /// after, whichever wants it; None for one nothing wants.</summary>
    readonly List<Node> values = [];
    readonly Dictionary<Node, int> wantedAt = [];
    readonly HashSet<Node> ringed = [];

    readonly Dictionary<End, int> readAt = [];

    public FunctionFlow(Catalog cat, Function f, FunctionIndex index, Node entry)
    {
        (this.cat, this.f, this.index) = (cat, f, index);
        Reach(entry);
        FindRings();
        FindReads();
    }

    public bool IsReached(Node n) => reachedAt.ContainsKey(n);
    /// <summary>A value node that a reached one wants, directly or through others.</summary>
    public bool IsWanted(Node n) => wantedAt.ContainsKey(n);
    /// <summary>A value node that waits for itself, directly or through others.</summary>
    public bool IsInRing(Node n) => ringed.Contains(n);
    /// <summary>Whether a reached node reads this output, directly or through value nodes.</summary>
    public bool IsRead(End output) => readAt.ContainsKey(output);

    /// <summary>Whether an output may be read where its node has not run in this call: on another way than the node's, or
    /// before it.</summary>
    public bool MayBeReadUnset(End output) =>
        index.Node(output.Node) is not { } n || !reachedAt.TryGetValue(n, out int given) ||
        readAt.TryGetValue(output, out int read) && (read == given || Meet(read, given) != given);

    /// <summary>The nodes the run goes on to from n, by its run pins that a link leaves.</summary>
    public IEnumerable<Node> After(Node n)
    {
        // The links of a kind that is not known are all there is to go by.
        if (!Catalog.IsKnown(n.Kind))
        {
            foreach (var l in index.Leaving(n.Id))
                if (index.Node(l.To.Node) is { } to && cat.FindPin(f, to, l.To.Pin, false) is { Exec: true }) yield return to;
            yield break;
        }
        foreach (var p in cat.Pins(f, n))
            if (p.Output && p.Exec && index.OutOf(n.Id, p.Name) is { } l && index.Node(l.To.Node) is { } to) yield return to;
    }

    /// <summary>The outputs a node's value pins are linked to.</summary>
    public IEnumerable<End> Sources(Node n)
    {
        foreach (var p in cat.Pins(f, n))
            if (!p.Output && !p.Exec && index.Into(n.Id, p.Name) is { } l) yield return l.From;
    }

    /// <summary>Every node with those after it: once each, a node put in the list when all it leads to is; then the list
    /// turned round, and each node's last common node before it found by going over the list until nothing changes.</summary>
    void Reach(Node entry)
    {
        var seen = new HashSet<Node> { entry };
        var open = new Stack<(Node Node, IEnumerator<Node> Next)>();
        open.Push((entry, After(entry).GetEnumerator()));
        while (open.TryPeek(out var at))
        {
            if (at.Next.MoveNext())
            {
                var next = at.Next.Current;
                if (!cat.IsPure(next) && seen.Add(next)) open.Push((next, After(next).GetEnumerator()));
                continue;
            }
            Reached.Add(open.Pop().Node);
        }
        Reached.Reverse();
        for (int i = 0; i < Reached.Count; i++) reachedAt[Reached[i]] = i;

        var leading = Reached.Select(_ => new List<int>()).ToArray();
        for (int i = 0; i < Reached.Count; i++)
            foreach (var to in After(Reached[i]))
                if (reachedAt.TryGetValue(to, out int k)) leading[k].Add(i);
        before = [.. Enumerable.Repeat(None, Reached.Count)];
        before[0] = 0;
        for (bool changed = true; changed;)
        {
            changed = false;
            for (int i = 1; i < before.Length; i++)
            {
                int common = None;
                foreach (int from in leading[i])
                    if (before[from] != None) common = common == None ? from : Meet(common, from);
                changed |= before[i] != common;
                before[i] = common;
            }
        }
    }

    /// <summary>The last node that every way to both goes through.</summary>
    int Meet(int a, int b)
    {
        while (a != b)
        {
            while (a > b) a = before[a];
            while (b > a) b = before[b];
        }
        return a;
    }

    /// <summary>The value nodes in the order they can be worked out, and those that cannot, being in a ring: Tarjan's
    /// strongly connected components.</summary>
    void FindRings()
    {
        var order = new Dictionary<Node, int>();
        var lowest = new Dictionary<Node, int>();
        var group = new Stack<Node>();
        var grouped = new HashSet<Node>();
        var open = new Stack<(Node Node, IEnumerator<End> Next)>();

        void Open(Node n)
        {
            order[n] = lowest[n] = order.Count;
            group.Push(n);
            grouped.Add(n);
            open.Push((n, Sources(n).GetEnumerator()));
        }

        foreach (var root in f.Nodes)
        {
            if (!cat.IsPure(root) || order.ContainsKey(root)) continue;
            Open(root);
            while (open.TryPeek(out var at))
            {
                if (at.Next.MoveNext())
                {
                    if (index.Node(at.Next.Current.Node) is not { } from || !cat.IsPure(from)) continue;
                    if (from == at.Node) ringed.Add(from);
                    if (!order.ContainsKey(from)) Open(from);
                    else if (grouped.Contains(from)) lowest[at.Node] = Math.Min(lowest[at.Node], order[from]);
                    continue;
                }
                open.Pop();
                if (open.TryPeek(out var waiting)) lowest[waiting.Node] = Math.Min(lowest[waiting.Node], lowest[at.Node]);
                if (lowest[at.Node] != order[at.Node]) continue;
                bool alone = group.Peek() == at.Node;
                Node member;
                do
                {
                    member = group.Pop();
                    grouped.Remove(member);
                    values.Add(member);
                    if (!alone) ringed.Add(member);
                } while (member != at.Node);
            }
        }
    }

    /// <summary>Where each output is read: the last node that every way to all its readers goes through. Value nodes hand on
    /// what wants them to what they are worked out from.</summary>
    void FindReads()
    {
        void Want(End output, int at)
        {
            if (index.Node(output.Node) is not { } n) return;
            if (cat.IsPure(n)) wantedAt[n] = wantedAt.TryGetValue(n, out int known) ? Meet(known, at) : at;
            else readAt[output] = readAt.TryGetValue(output, out int known) ? Meet(known, at) : at;
        }
        for (int i = 0; i < Reached.Count; i++)
            foreach (var output in Sources(Reached[i])) Want(output, i);
        for (int i = values.Count - 1; i >= 0; i--)
            if (wantedAt.TryGetValue(values[i], out int at))
                foreach (var output in Sources(values[i])) Want(output, at);
        // The members of a ring have no order among them.
        var open = new Stack<Node>(ringed.Where(IsWanted));
        while (open.TryPop(out var n))
            foreach (var output in Sources(n))
                if (index.Node(output.Node) is { } from && cat.IsPure(from) && wantedAt.TryAdd(from, wantedAt[n])) open.Push(from);
    }
}
