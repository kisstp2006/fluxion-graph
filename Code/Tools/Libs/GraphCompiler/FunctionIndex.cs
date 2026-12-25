// SPDX-License-Identifier: MIT OR Apache-2.0
// A function's nodes and links by name, made once: a function itself looks
// through its lists each time it is asked, which a thousand nodes notice.
namespace Fluxion.Graph.Compiler;

/// <summary>What a function held when this was made. Where a number or a pin is there twice, the first counts, as
/// <see cref="Function.Node(uint)"/>, <see cref="Function.Into"/> and <see cref="Function.OutOf"/> have it.</summary>
sealed class FunctionIndex
{
    readonly Dictionary<uint, Node> nodes = [];
    readonly Dictionary<End, Link> into = [], outOf = [];
    readonly Dictionary<uint, List<Link>> leaving = [];

    /// <summary>Each node's pins and the type an operator is worked out in, kept by the catalog once it was asked.</summary>
    public readonly Dictionary<Node, List<Pin>> Pins = [];
    public readonly Dictionary<Node, string> Types = [];

    public FunctionIndex(Function f)
    {
        foreach (var n in f.Nodes) nodes.TryAdd(n.Id, n);
        foreach (var l in f.Links)
        {
            into.TryAdd(l.To, l);
            outOf.TryAdd(l.From, l);
            if (!leaving.TryGetValue(l.From.Node, out var links)) leaving[l.From.Node] = links = [];
            links.Add(l);
        }
    }

    public Node? Node(uint id) => nodes.GetValueOrDefault(id);
    public Link? Into(uint node, string pin) => into.TryGetValue(new(node, pin), out var l) ? l : null;
    public Link? OutOf(uint node, string pin) => outOf.TryGetValue(new(node, pin), out var l) ? l : null;
    /// <summary>Every link leaving a node, in the file's order.</summary>
    public IReadOnlyList<Link> Leaving(uint node) => leaving.TryGetValue(node, out var links) ? links : [];
}
