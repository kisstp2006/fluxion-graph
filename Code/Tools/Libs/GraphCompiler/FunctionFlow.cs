// SPDX-License-Identifier: MIT OR Apache-2.0
// What can be said of a function before it is compiled: which nodes the run
// reaches, which value nodes wait for each other, which values may be read
// though the node that gives them was not run, and which are worked out once for
// many. All of it goes over lists, never by calls within calls: a function may
// have thousands of nodes in a row. A node is a number here, its place in the
// function.
using System.Runtime.InteropServices;

namespace Fluxion.Graph.Compiler;

/// <summary>A node the run comes to. Where it <paramref name="Ends"/> it came in by an input that only starts the node over, and
/// goes on nowhere.</summary>
readonly record struct Visit(Node Node, bool Ends = false);

sealed class FunctionFlow
{
    const int None = -1;

    readonly FunctionIndex index;
    readonly List<Node> nodes;
    readonly bool[] isPure;

    /// <summary>The nodes that are started over, and the number of each such visit: those after the numbers of the nodes.</summary>
    readonly List<int> startedOver = [];
    readonly Dictionary<int, int> visitOver = [];

    /// <summary>For each node where its ways on begin among all of them, one after another, and where its sources do; those of
    /// the last end where one more would begin.</summary>
    readonly int[] firstAfter, firstSource;
    readonly List<int> after;
    readonly List<End> sources;

    /// <summary>What the run comes to, each before those only it leads to, and where each is in the list.</summary>
    public readonly List<Visit> Reached = [];
    readonly List<int> reached = [];
    readonly int[] reachedAt;
    /// <summary>For each reached node, the one closest before it that every way to it goes through.</summary>
    int[] before = [];

    /// <summary>The value nodes, each after those it is worked out from, and the reached node each is worked out at or
    /// after, whichever wants it; None for one nothing wants.</summary>
    readonly List<int> values = [];
    readonly int[] wantedAt;
    readonly bool[] ringed;
    /// <summary>For each value node whether it is the same all through a call, and whether it is wanted at more than one node.</summary>
    readonly bool[] isSteady, isWantedByMany;
    readonly Dictionary<int, List<Node>> keptFrom = [];

    readonly Dictionary<End, int> readAt = [];

    public FunctionFlow(Catalog cat, Function f, FunctionIndex index, Node entry)
    {
        (this.index, nodes) = (index, f.Nodes);
        int count = nodes.Count;
        (isPure, ringed, isSteady, isWantedByMany, wantedAt) = (new bool[count], new bool[count], new bool[count], new bool[count], new int[count]);
        Array.Fill(wantedAt, None);
        (firstAfter, firstSource, after, sources) = (new int[count + 1], new int[count + 1], new(f.Links.Count), new(f.Links.Count));
        for (int i = 0; i < count; i++)
        {
            var n = nodes[i];
            isPure[i] = cat.IsPure(f, n);
            isSteady[i] = isPure[i] && cat.IsSteady(f, n);
            (firstAfter[i], firstSource[i]) = (after.Count, sources.Count);
            foreach (var p in cat.Pins(f, n))
                if (p.Output && p.Exec && cat.WireFrom(f, n, p.Name) is { } on) GoOn(on);
                else if (!p.Output && !p.Exec && cat.WireInto(f, n, p.Name) is { } from) sources.Add(from.From);
            if (cat.IsKnown(n.Kind)) continue;
            // The links of a kind that is not known are all there is to go by.
            foreach (var l in index.Leaving(n.Id))
                if (index.Node(l.To.Node) is { } led && cat.FindPin(f, led, l.To.Pin, false) is { Exec: true }) GoOn(l);
        }
        (firstAfter[count], firstSource[count]) = (after.Count, sources.Count);

        reachedAt = new int[count + startedOver.Count];
        Array.Fill(reachedAt, None);
        Reach(index.PlaceOf(entry));
        FindRings();
        FindSteady();
        FindReads();

        void GoOn(Link l)
        {
            if (index.PlaceOf(l.To.Node) is not (>= 0 and var to)) return;
            if (cat.Socket(nodes[to], l.To.Pin, false) is { Ends: true })
            {
                if (visitOver.TryAdd(to, count + startedOver.Count)) startedOver.Add(to);
                to = visitOver[to];
            }
            after.Add(to);
        }
    }

    /// <summary>A visit's node, and the visit's number.</summary>
    int NodeOf(int visit) => visit < nodes.Count ? visit : startedOver[visit - nodes.Count];
    int NumberOf(Visit v) => index.PlaceOf(v.Node) is var at && v.Ends ? visitOver[at] : at;
    Visit VisitOf(int visit) => new(nodes[NodeOf(visit)], visit >= nodes.Count);
    (int First, int End) WaysOn(int visit) => visit < nodes.Count ? (firstAfter[visit], firstAfter[visit + 1]) : (0, 0);

    /// <summary>A node whose value is worked out where it is wanted, and which the run does not come to.</summary>
    public bool IsPure(Node n) => isPure[index.PlaceOf(n)];
    public bool IsReached(Node n) => IsRun(n) || visitOver.TryGetValue(index.PlaceOf(n), out int over) && reachedAt[over] != None;
    /// <summary>Whether the run comes to it, and not only to start it over.</summary>
    public bool IsRun(Node n) => reachedAt[index.PlaceOf(n)] != None;
    /// <summary>A value node that a reached one wants, directly or through others.</summary>
    public bool IsWanted(Node n) => wantedAt[index.PlaceOf(n)] != None;
    /// <summary>A value node that waits for itself, directly or through others.</summary>
    public bool IsInRing(Node n) => ringed[index.PlaceOf(n)];
    /// <summary>Whether a reached node reads this output, directly or through value nodes.</summary>
    public bool IsRead(End output) => readAt.ContainsKey(output);

    /// <summary>Whether an output may be read where its node has not run in this call: on another way than the node's, or
    /// before it.</summary>
    public bool MayBeReadUnset(End output) =>
        index.PlaceOf(output.Node) is not (>= 0 and var n) || reachedAt[n] is not (>= 0 and var given) ||
        readAt.TryGetValue(output, out int read) && (read == given || Meet(read, given) != given);

    /// <summary>What the run goes on to from there, by its run pins that a link leaves.</summary>
    public IEnumerable<Visit> After(Visit v)
    {
        var (first, end) = WaysOn(NumberOf(v));
        for (int i = first; i < end; i++) yield return VisitOf(after[i]);
    }

    /// <summary>Whether there are values that nothing changes during a call and that more than one node reads.</summary>
    public bool CanKeep => keptFrom.Count > 0;

    /// <summary>Those of them that can be worked out as the run comes there, once for all who read them later.</summary>
    public IReadOnlyList<Node> KeptFrom(Visit v) =>
        keptFrom.Count > 0 && reachedAt[NumberOf(v)] is >= 0 and var at && keptFrom.TryGetValue(at, out var kept) ? kept : [];

    /// <summary>The outputs a node's value pins are linked to.</summary>
    public ReadOnlySpan<End> Sources(Node n) => SourcesOf(index.PlaceOf(n));

    ReadOnlySpan<End> SourcesOf(int at) => CollectionsMarshal.AsSpan(sources)[firstSource[at]..firstSource[at + 1]];

    /// <summary>Every node with those after it: once each, a node put in the list when all it leads to is; then the list
    /// turned round, and each node's last common node before it found by going over the list until nothing changes.</summary>
    void Reach(int entry)
    {
        var seen = new bool[reachedAt.Length];
        var open = new Stack<(int Visit, int Next)>();
        void Open(int visit)
        {
            seen[visit] = true;
            open.Push((visit, WaysOn(visit).First));
        }
        Open(entry);
        while (open.TryPop(out var top))
        {
            if (top.Next == WaysOn(top.Visit).End)
            {
                reached.Add(top.Visit);
                continue;
            }
            open.Push((top.Visit, top.Next + 1));
            int next = after[top.Next];
            if (!seen[next] && !isPure[NodeOf(next)]) Open(next);
        }
        reached.Reverse();
        for (int i = 0; i < reached.Count; i++)
        {
            Reached.Add(VisitOf(reached[i]));
            reachedAt[reached[i]] = i;
        }

        // The reached nodes that lead to each, one after another as the ways on are.
        var firstLeading = new int[reached.Count + 1];
        void EachWay(Action<int, int> way)
        {
            for (int i = 0; i < reached.Count; i++)
            {
                var (first, end) = WaysOn(reached[i]);
                for (int k = first; k < end; k++)
                    if (reachedAt[after[k]] is >= 0 and var to) way(i, to);
            }
        }
        EachWay((_, to) => firstLeading[to + 1]++);
        for (int i = 0; i < reached.Count; i++) firstLeading[i + 1] += firstLeading[i];
        var leading = new int[firstLeading[^1]];
        var filled = firstLeading[..^1];
        EachWay((from, to) => leading[filled[to]++] = from);

        before = new int[reached.Count];
        Array.Fill(before, None);
        before[0] = 0;
        for (bool changed = true; changed;)
        {
            changed = false;
            for (int i = 1; i < before.Length; i++)
            {
                int common = None;
                for (int k = firstLeading[i]; k < firstLeading[i + 1]; k++)
                    if (before[leading[k]] != None) common = common == None ? leading[k] : Meet(common, leading[k]);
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
        var (order, lowest) = (new int[nodes.Count], new int[nodes.Count]);
        Array.Fill(order, None);
        int opened = 0;
        var group = new Stack<int>();
        var isGrouped = new bool[nodes.Count];
        var open = new Stack<(int Node, int Next)>();

        void Open(int at)
        {
            order[at] = lowest[at] = opened++;
            group.Push(at);
            isGrouped[at] = true;
            open.Push((at, firstSource[at]));
        }

        for (int root = 0; root < nodes.Count; root++)
        {
            if (!isPure[root] || order[root] != None) continue;
            Open(root);
            while (open.TryPop(out var top))
            {
                int at = top.Node;
                if (top.Next < firstSource[at + 1])
                {
                    open.Push((at, top.Next + 1));
                    int from = index.PlaceOf(sources[top.Next].Node);
                    if (from == None || !isPure[from]) continue;
                    if (from == at) ringed[from] = true;
                    if (order[from] == None) Open(from);
                    else if (isGrouped[from]) lowest[at] = Math.Min(lowest[at], order[from]);
                    continue;
                }
                if (open.TryPeek(out var waiting)) lowest[waiting.Node] = Math.Min(lowest[waiting.Node], lowest[at]);
                if (lowest[at] != order[at]) continue;
                bool isAlone = group.Peek() == at;
                int member;
                do
                {
                    member = group.Pop();
                    isGrouped[member] = false;
                    values.Add(member);
                    ringed[member] |= !isAlone;
                } while (member != at);
            }
        }
    }

    void FindSteady()
    {
        foreach (int n in values)
        {
            isSteady[n] &= !ringed[n];
            foreach (var output in SourcesOf(n))
                isSteady[n] &= index.PlaceOf(output.Node) is >= 0 and var from && (isSteady[from] || nodes[from].Kind == "entry");
        }
    }

    /// <summary>Where each output is read: the last node that every way to all its readers goes through. Value nodes hand on
    /// what wants them to what they are worked out from.</summary>
    void FindReads()
    {
        void Want(End output, int at, bool byMany = false)
        {
            int n = index.PlaceOf(output.Node);
            if (n == None) return;
            if (isPure[n])
            {
                isWantedByMany[n] |= byMany || wantedAt[n] != None && wantedAt[n] != at;
                wantedAt[n] = wantedAt[n] == None ? at : Meet(wantedAt[n], at);
            }
            else readAt[output] = readAt.TryGetValue(output, out int known) ? Meet(known, at) : at;
        }
        for (int i = 0; i < reached.Count; i++)
            foreach (var output in SourcesOf(NodeOf(reached[i]))) Want(output, i);
        for (int i = values.Count - 1; i >= 0; i--)
        {
            int n = values[i];
            if (wantedAt[n] == None) continue;
            foreach (var output in SourcesOf(n)) Want(output, wantedAt[n], isWantedByMany[n] && !isSteady[n]);
        }
        foreach (int n in values)
        {
            if (!isSteady[n] || !isWantedByMany[n]) continue;
            if (!keptFrom.TryGetValue(wantedAt[n], out var kept)) keptFrom[wantedAt[n]] = kept = [];
            kept.Add(nodes[n]);
        }
        // The members of a ring have no order among them.
        var open = new Stack<int>(Enumerable.Range(0, nodes.Count).Where(n => ringed[n] && wantedAt[n] != None));
        while (open.TryPop(out int n))
            foreach (var output in SourcesOf(n))
                if (index.PlaceOf(output.Node) is >= 0 and var from && isPure[from] && wantedAt[from] == None)
                {
                    wantedAt[from] = wantedAt[n];
                    open.Push(from);
                }
    }
}
