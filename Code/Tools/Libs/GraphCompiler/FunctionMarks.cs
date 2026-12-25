// SPDX-License-Identifier: MIT OR Apache-2.0
// The marks of a graph compiled to be watched: at each node that runs once its
// inputs are ready, at each value once it is in its place, and along each wire
// of the run. Compiled without them, nothing here writes any code.
namespace Fluxion.Graph.Compiler;

sealed partial class FunctionCompiler
{
    /// <summary>What this function's marks show, each mark's one after another.</summary>
    readonly List<(string Pin, Val Value)> sockets = [];
    readonly Dictionary<Link, uint> wireNumbers = [];

    /// <summary>The node that runs, and the inputs it was given since its last mark.</summary>
    Node? running;
    readonly List<(string Pin, Val Value)> inputs = [];
    /// <summary>The outputs read more than once at the running node, and shown at the first.</summary>
    readonly HashSet<End> shown = [];

    void Begin(Node n)
    {
        running = n;
        inputs.Clear();
        shown.Clear();
    }

    /// <summary>An input's value, kept for the mark if it is one of the running node's own.</summary>
    Val Given(Node n, string pin, Val v)
    {
        if (m.Watched && n == running) inputs.Add((pin, v));
        return v;
    }

    /// <summary>The node begins, with the inputs it was given.</summary>
    internal void Ran(Node n)
    {
        Mark(MarkKind.Ran, n.Id, inputs);
        inputs.Clear();
    }

    /// <summary>An output has its value.</summary>
    void Seen(Node n, string pin, Val v)
    {
        if (m.Watched) Mark(MarkKind.Seen, n.Id, [(pin, v)]);
    }

    /// <summary>One read from where it always is, each time it is wanted.</summary>
    void SeenAgain(Node n, string pin, Val v)
    {
        if (!m.Watched || !shown.Add(new(n.Id, pin))) return;
        uint saved = node;
        node = n.Id;
        Seen(n, pin, v);
        node = saved;
    }

    /// <summary>The run goes along a wire.</summary>
    void Took(Link wire)
    {
        if (!m.Watched) return;
        if (wireNumbers.Count == 0)
            for (int i = 0; i < f.Links.Count; i++) wireNumbers.TryAdd(f.Links[i], (uint)i);
        Mark(MarkKind.Took, wireNumbers[wire], []);
    }

    void Mark(MarkKind kind, uint number, List<(string Pin, Val Value)> values)
    {
        if (!m.Watched) return;
        Op(Graph.Op.Mark, (uint)kind, number, m.Image.Sockets.Count + sockets.Count, values.Count);
        sockets.AddRange(values);
    }

    /// <summary>The function is done: where its sockets are is known, now that its constants are.</summary>
    void WriteSockets(int shift) =>
        m.Image.Sockets.AddRange(sockets.Select(s => (s.Pin, s.Value.Type.Name, (uint)(s.Value.Slot.Offset + (s.Value.Slot.Const ? 0 : shift)))));
}
