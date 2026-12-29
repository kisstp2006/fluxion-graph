// SPDX-License-Identifier: MIT OR Apache-2.0
// What lets a function run but is hardly meant: wires that join nothing, nodes
// nothing leads to, a loop that never ends, a hook whose result comes too late.
namespace Fluxion.Graph.Compiler;

sealed partial class FunctionCompiler
{
    /// <summary>The first node the function may wait at, itself or in a function it calls; null if it never waits. Which
    /// functions wait is known once every one of them is compiled.</summary>
    public Node? WaitsAt() => flow?.Reached.Find(Waits);

    bool Waits(Node n) => n.Kind switch
    {
        "graph.call" => told.Waiting.Contains(n.Member),
        "call" => api.Function(n.Member)?.TakesTime ?? false,
        _ => cat.Nodes.Find(n.Kind)?.Waits ?? false,
    };

    /// <summary>What the function is warned of, told once all functions are compiled.</summary>
    public void Warn()
    {
        if (flow == null) return;
        cat.Index(f);
        WarnOfNames();
        WarnOfWires();
        WarnOfNodes();
        if (result != null && f.Kind == FunctionKind.Hook && WaitsAt() is { } wait)
            Warn(wait.Id, $"{f.Name} gives a value, and the engine does not wait for it: after a wait it is not given");
        else if (result != null && f.Connectable && WaitsAt() is { } late)
            Warn(late.Id, $"{f.Name} gives a value and may wait: who calls it from outside of the graph has none when the call comes back");
        if (toldNodes.Count == 0) WarnOfEndlessLoops();
        cat.Forget();
    }

    void Warn(uint at, FormattableString words, string? pin = null, Link? wire = null) =>
        told.Warnings.Add(Problem.Of(f.Name, at, words) with { IsWarning = true, Pin = pin, Wire = wire, Repair = wire == null ? Repair.None : Repair.TakeOffWire });

    /// <summary>What the engine calls otherwise now: the graph works, but the old name may be given to something else one day.</summary>
    void WarnOfNames()
    {
        void WarnOfName(uint at, string name, string now)
        {
            if (now != name) told.Warnings.Add(Problem.Of(f.Name, at, $"{name} is called {now} now") with { IsWarning = true, Repair = Repair.UseNewName, NewName = now });
        }
        if (f.Kind == FunctionKind.Handler && api.Event(f.Event) is { } e) WarnOfName(0, f.Event, e.Name);
        foreach (var n in f.Nodes) WarnOfName(n.Id, n.Member, cat.NowCalled(n));
    }

    void WarnOfWires()
    {
        foreach (var l in f.Links)
        {
            if (toldWires.Contains(l)) continue;
            var (from, to) = (nodes.Node(l.From.Node), nodes.Node(l.To.Node));
            if (from == null || to == null)
            {
                if (to != null) Warn(to.Id, $"a wire from node {l.From.Node}, which is gone", l.To.Pin, l);
                else Warn(from?.Id ?? 0, $"a wire to node {l.To.Node}, which is gone", l.From.Pin, l);
                continue;
            }
            // The pins of a node that is wrong as a whole cannot be told, and it was told or will be.
            if (Fault(from) != null || Fault(to) != null || from.Kind == "entry" && unknownStart) continue;
            var (leaves, enters) = (cat.FindPin(f, from, l.From.Pin, true), cat.FindPin(f, to, l.To.Pin, false));
            if (leaves == null) Warn(from.Id, $"a wire from \"{l.From.Pin}\", which this node does not have", l.From.Pin, l);
            else if (enters == null) Warn(to.Id, $"a wire to \"{l.To.Pin}\", which this node does not have", l.To.Pin, l);
            else if (leaves.Value.Exec != enters.Value.Exec) Warn(to.Id, $"a wire that joins a run and a value", l.To.Pin, l);
            else if (leaves.Value.Exec && nodes.OutOf(from.Id, l.From.Pin) != l) Warn(from.Id, $"more than one wire from \"{l.From.Pin}\": the run goes along the first only", l.From.Pin, l);
            else if (!leaves.Value.Exec && nodes.Into(to.Id, l.To.Pin) != l) Warn(to.Id, $"more than one wire to \"{l.To.Pin}\": the first only is read", l.To.Pin, l);
        }
    }

    void WarnOfNodes()
    {
        foreach (var n in f.Nodes)
        {
            if (flow!.IsReached(n) || flow.IsWanted(n) || toldNodes.Contains(n.Id)) continue;
            if (Fault(n) is { } fault) Warn(n.Id, fault);
            else if (!cat.IsPure(n))
            {
                bool read = nodes.Leaving(n.Id).Any(l => flow.IsRead(l.From));
                Warn(n.Id, read ? (FormattableString)$"nothing leads to this node, so it never runs, and what it gives stays empty" : $"nothing leads to this node, so it never runs");
            }
            else if (flow.IsInRing(n)) Warn(n.Id, Ringed);
            else if (nodes.Leaving(n.Id).All(l => nodes.Node(l.To.Node) == null)) Warn(n.Id, $"nothing uses what this node gives");
        }
    }

    // ------------------------------------------------------------------ loops

    /// <summary>A While whose condition is always yes.</summary>
    bool IsForever(Node n)
    {
        if (n.Kind != "flow.while") return false;
        if (nodes.Into(n.Id, "condition") is not { } l) return IsYes(n, "condition");
        return nodes.Node(l.From.Node) is { Kind: "literal" } literal && IsYes(literal, "value");
    }

    static bool IsYes(Node n, string pin) => n.Values.GetValueOrDefault(pin) is { } v && v.GetValueKind() == System.Text.Json.JsonValueKind.True;

    bool Stops(Node n) => n.Kind == "return" || Waits(n);

    IEnumerable<Node> LoopBody(Node loop) => nodes.OutOf(loop.Id, "body") is { } l && nodes.Node(l.To.Node) is { } body ? [body] : [];

    bool IsLoopBody(Node n, Node next) =>
        cat.Nodes.Find(n.Kind)!.Out.Any(s => s.Loops && nodes.OutOf(n.Id, s.Name) is { } l && l.To.Node == next.Id);

    /// <summary>The loops nothing leads out of and nothing waits in: the game would hang, or the budget end the call.</summary>
    void WarnOfEndlessLoops()
    {
        FormattableString endless = $"a loop that never ends: nothing in it waits or leads out of it";
        foreach (var loop in flow!.Reached.Where(IsForever))
        {
            // Each with how many loops it is in within this one: a "Leave the loop" there leaves another.
            var inside = new HashSet<(Node, int)>();
            var open = new Stack<(Node Node, int Within)>(LoopBody(loop).Select(body => (body, 0)));
            bool stops = false;
            while (!stops && open.TryPop(out var at))
            {
                if (!inside.Add(at)) continue;
                var (n, within) = at;
                stops = Stops(n) || n.Kind == "flow.break" && within == 0;
                foreach (var next in flow.After(n)) open.Push((next, IsLoopBody(n, next) ? within + 1 : within));
            }
            if (!stops) Warn(loop.Id, endless);
        }

        // A run that leads back into itself: the nodes from which no way leads to an end.
        var leading = new Dictionary<Node, List<Node>>();
        var ends = new Stack<Node>();
        foreach (var n in flow.Reached)
        {
            var next = (IsForever(n) ? LoopBody(n) : flow.After(n)).ToList();
            foreach (var to in next)
            {
                if (!leading.TryGetValue(to, out var from)) leading[to] = from = [];
                from.Add(n);
            }
            int ways = cat.Pins(f, n).Count(p => p.Output && p.Exec);
            if (Stops(n) || !IsForever(n) && (ways == 0 || next.Count < ways)) ends.Push(n);
        }
        var ending = new HashSet<Node>();
        while (ends.TryPop(out var n))
            if (ending.Add(n))
                foreach (var from in leading.GetValueOrDefault(n) ?? []) ends.Push(from);
        if (flow.Reached.Find(n => !ending.Contains(n)) is not { } turning) return;
        // Some way from there comes round to where it was.
        var been = new HashSet<Node>();
        while (been.Add(turning))
        {
            if (IsForever(turning)) return;   // Told above.
            turning = flow.After(turning).First();
        }
        Warn(turning.Id, endless);
    }
}
