// SPDX-License-Identifier: MIT OR Apache-2.0
// What can be said of a function before it is compiled: which nodes the run
// reaches, which value nodes wait for each other, and which values may be read
// though the node that gives them was not run. All of it goes over lists, never
// by calls within calls: a function may have thousands of nodes in a row. A node
// is a number here, its place in the function.
using System.Runtime.InteropServices;

namespace Fluxion.Graph.Compiler;

sealed class FunctionFlow
{
    const int None = -1;

    readonly FunctionIndex index;
    readonly List<Node> nodes;
    readonly bool[] isPure;

    /// <summary>For each node where its ways on begin among all of them, one after another, and where its sources do; those of
    /// the last end where one more would begin.</summary>
    readonly int[] firstAfter, firstSource;
    readonly List<int> after;
    readonly List<End> sources;

    /// <summary>The nodes the run reaches, each before those only it leads to, and where each is in the list.</summary>
    public readonly List<Node> Reached = [];
    readonly List<int> reached = [];
    readonly int[] reachedAt;
    /// <summary>For each reached node, the one closest before it that every way to it goes through.</summary>
    int[] before = [];

    /// <summary>The value nodes, each after those it is worked out from, and the reached node each is worked out at or
    /// after, whichever wants it; None for one nothing wants.</summary>
    readonly List<int> values = [];
    readonly int[] wantedAt;
    readonly bool[] ringed;

    readonly Dictionary<End, int> readAt = [];

    public FunctionFlow(Catalog cat, Function f, FunctionIndex index, Node entry)
    {
        (this.index, nodes) = (index, f.Nodes);
        int count = nodes.Count;
        (isPure, ringed) = (new bool[count], new bool[count]);
        (reachedAt, wantedAt) = (new int[count], new int[count]);
        Array.Fill(reachedAt, None);
        Array.Fill(wantedAt, None);
        (firstAfter, firstSource, after, sources) = (new int[count + 1], new int[count + 1], new(f.Links.Count), new(f.Links.Count));
        for (int i = 0; i < count; i++)
        {
            var n = nodes[i];
            isPure[i] = cat.IsPure(n);
            (firstAfter[i], firstSource[i]) = (after.Count, sources.Count);
            foreach (var p in cat.Pins(f, n))
                if (p.Output && p.Exec && index.OutOf(n.Id, p.Name) is { } on && index.PlaceOf(on.To.Node) is >= 0 and var to) after.Add(to);
                else if (!p.Output && !p.Exec && index.Into(n.Id, p.Name) is { } from) sources.Add(from.From);
            if (cat.IsKnown(n.Kind)) continue;
            // The links of a kind that is not known are all there is to go by.
            foreach (var l in index.Leaving(n.Id))
                if (index.Node(l.To.Node) is { } led && cat.FindPin(f, led, l.To.Pin, false) is { Exec: true }) after.Add(index.PlaceOf(led));
        }
        (firstAfter[count], firstSource[count]) = (after.Count, sources.Count);

        Reach(index.PlaceOf(entry));
        FindRings();
        FindReads();
    }

    public bool IsReached(Node n) => reachedAt[index.PlaceOf(n)] != None;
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

    /// <summary>The nodes the run goes on to from n, by its run pins that a link leaves.</summary>
    public IEnumerable<Node> After(Node n)
    {
        int at = index.PlaceOf(n);
        for (int i = firstAfter[at]; i < firstAfter[at + 1]; i++) yield return nodes[after[i]];
    }

    /// <summary>The outputs a node's value pins are linked to.</summary>
    public ReadOnlySpan<End> Sources(Node n) => SourcesOf(index.PlaceOf(n));

    ReadOnlySpan<End> SourcesOf(int at) => CollectionsMarshal.AsSpan(sources)[firstSource[at]..firstSource[at + 1]];

    /// <summary>Every node with those after it: once each, a node put in the list when all it leads to is; then the list
    /// turned round, and each node's last common node before it found by going over the list until nothing changes.</summary>
    void Reach(int entry)
    {
        var seen = new bool[nodes.Count];
        var open = new Stack<(int Node, int Next)>();
        void Open(int at)
        {
            seen[at] = true;
            open.Push((at, firstAfter[at]));
        }
        Open(entry);
        while (open.TryPop(out var top))
        {
            if (top.Next == firstAfter[top.Node + 1])
            {
                reached.Add(top.Node);
                continue;
            }
            open.Push((top.Node, top.Next + 1));
            int next = after[top.Next];
            if (!isPure[next] && !seen[next]) Open(next);
        }
        reached.Reverse();
        for (int i = 0; i < reached.Count; i++)
        {
            Reached.Add(nodes[reached[i]]);
            reachedAt[reached[i]] = i;
        }

        // The reached nodes that lead to each, one after another as the ways on are.
        var firstLeading = new int[reached.Count + 1];
        void EachWay(Action<int, int> way)
        {
            for (int i = 0; i < reached.Count; i++)
                for (int k = firstAfter[reached[i]]; k < firstAfter[reached[i] + 1]; k++)
                    if (reachedAt[after[k]] is >= 0 and var to) way(i, to);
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

    /// <summary>Where each output is read: the last node that every way to all its readers goes through. Value nodes hand on
    /// what wants them to what they are worked out from.</summary>
    void FindReads()
    {
        void Want(End output, int at)
        {
            int n = index.PlaceOf(output.Node);
            if (n == None) return;
            if (isPure[n]) wantedAt[n] = wantedAt[n] == None ? at : Meet(wantedAt[n], at);
            else readAt[output] = readAt.TryGetValue(output, out int known) ? Meet(known, at) : at;
        }
        for (int i = 0; i < reached.Count; i++)
            foreach (var output in SourcesOf(reached[i])) Want(output, i);
        for (int i = values.Count - 1; i >= 0; i--)
            if (wantedAt[values[i]] is >= 0 and var at)
                foreach (var output in SourcesOf(values[i])) Want(output, at);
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
