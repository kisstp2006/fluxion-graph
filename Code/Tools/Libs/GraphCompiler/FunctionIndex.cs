// SPDX-License-Identifier: MIT OR Apache-2.0
// A function's nodes and links by name, made once: a function itself looks
// through its lists each time it is asked, which a thousand nodes notice.
namespace Fluxion.Graph.Compiler;

/// <summary>What a function held when this was made. Where a number or a pin is there twice, the first counts, as
/// <see cref="Function.Node(uint)"/>, <see cref="Function.Into"/> and <see cref="Function.OutOf"/> have it.</summary>
sealed class FunctionIndex
{
    readonly List<Node> nodes;
    readonly Dictionary<uint, int> places;
    readonly Dictionary<End, Link> into, outOf;
    Dictionary<uint, List<Link>>? leaving;
    readonly List<Link> links;

    /// <summary>Each node's pins and the type an operator is worked out in, kept by the catalog once it was asked.</summary>
    public readonly Dictionary<Node, List<Pin>> Pins;
    public readonly Dictionary<Node, string> Types = [];

    public FunctionIndex(Function f)
    {
        (nodes, links) = (f.Nodes, f.Links);
        // Room for all at once: growing step by step takes longer than all the rest.
        (places, Pins, into, outOf) = (new(nodes.Count), new(nodes.Count), new(links.Count), new(links.Count));
        for (int i = 0; i < nodes.Count; i++) places.TryAdd(nodes[i].Id, i);
        foreach (var l in links)
        {
            into.TryAdd(l.To, l);
            outOf.TryAdd(l.From, l);
        }
    }

    public Node? Node(uint id) => places.TryGetValue(id, out int at) ? nodes[at] : null;
    /// <summary>A node's place among the function's, -1 for none.</summary>
    public int PlaceOf(uint id) => places.TryGetValue(id, out int at) ? at : -1;
    public int PlaceOf(Node n) => places.TryGetValue(n.Id, out int at) && nodes[at] == n ? at : nodes.IndexOf(n);
    public Link? Into(uint node, string pin) => into.TryGetValue(new(node, pin), out var l) ? l : null;
    public Link? OutOf(uint node, string pin) => outOf.TryGetValue(new(node, pin), out var l) ? l : null;

    /// <summary>Every link leaving a node, in the file's order.</summary>
    public IReadOnlyList<Link> Leaving(uint node)
    {
        if (leaving == null)
        {
            leaving = [];
            foreach (var l in links)
            {
                if (!leaving.TryGetValue(l.From.Node, out var from)) leaving[l.From.Node] = from = [];
                from.Add(l);
            }
        }
        return leaving.TryGetValue(node, out var found) ? found : [];
    }
}
