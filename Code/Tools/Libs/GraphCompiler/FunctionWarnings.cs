// SPDX-License-Identifier: MIT OR Apache-2.0
// What lets a function run but is hardly meant: wires that join nothing, nodes
// nothing leads to, a loop that never ends, a hook whose result comes too late.
namespace Fluxion.Graph.Compiler;

sealed partial class FunctionCompiler
{
    /// <summary>The first node the function may wait at, itself or in a function it calls; null if it never waits. Which
    /// functions wait is known once every one of them is compiled.</summary>
    public Node? WaitsAt() => flow?.Reached.Find(Waits).Node;

    /// <summary>The nodes that run where a function of the engine's is called that takes time, by them or for a value they
    /// read.</summary>
    readonly HashSet<Node> waiting = [];

    bool Waits(Visit v) =>
        waiting.Contains(v.Node) || !v.Ends && (v.Node.Kind == "graph.call" ? told.Waiting.Contains(v.Node.Member) : cat.Nodes.Find(v.Node.Kind)?.Waits ?? false);

    /// <summary>What the function is warned of, told once all functions are compiled.</summary>
    public void Warn()
    {
        if (flow == null) return;
        cat.Index(f);
        try { WarnOfAll(); }
        // It is compiled, whatever keeps this from being told.
        catch (Exception e) when (e is not OutOfMemoryException) { Warn(0, $"the compiler cannot tell what else looks wrong: {e.Message}"); }
        finally { cat.Forget(); }
    }

    void WarnOfAll()
    {
        WarnOfNames();
        WarnOfWires();
        WarnOfNodes();
        if (result != null && f.Kind == FunctionKind.Hook)
        {
            if (GivesLate() is { } given) Warn(given.Id, $"{f.Name} gives a value, and the engine does not wait for it: after a wait it is not given");
        }
        else if (result != null && f.Connectable && WaitsAt() is { } late)
            Warn(late.Id, $"{f.Name} gives a value and may wait: who calls it from outside of the graph has none when the call comes back");
        if (toldNodes.Count == 0) WarnOfEndlessLoops();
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

    /// <summary>The first node that gives the function's value where the run comes after a wait; null if none does.</summary>
    Node? GivesLate()
    {
        var late = new HashSet<Visit>();
        var open = new Queue<Visit>(flow!.Reached.Where(Waits));
        while (open.TryDequeue(out var at))
            foreach (var next in flow.After(at))
            {
                if (next.Node.Kind == "return") return next.Node;
                if (late.Add(next)) open.Enqueue(next);
            }
        return null;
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
            var (leaves, enters) = cat.PinsOf(f, l);
            if (leaves == null) Warn(from.Id, $"a wire from \"{l.From.Pin}\", which this node does not have", l.From.Pin, l);
            else if (enters == null) Warn(to.Id, $"a wire to \"{l.To.Pin}\", which this node does not have", l.To.Pin, l);
            else if (leaves.Value.Exec != enters.Value.Exec) Warn(to.Id, $"a wire that joins a run and a value", l.To.Pin, l);
            else if (leaves.Value.Exec && cat.WireFrom(f, from, l.From.Pin) != l) Warn(from.Id, $"more than one wire from \"{l.From.Pin}\": the run goes along the first only", l.From.Pin, l);
            else if (!leaves.Value.Exec && cat.WireInto(f, to, l.To.Pin) != l) Warn(to.Id, $"more than one wire to \"{l.To.Pin}\": the first only is read", l.To.Pin, l);
        }
    }

    void WarnOfNodes()
    {
        foreach (var n in f.Nodes)
        {
            if (flow!.IsRun(n) || flow.IsWanted(n) || toldNodes.Contains(n.Id)) continue;
            if (flow.IsReached(n)) Warn(n.Id, $"the run comes to this node by \"{cat.StartingOver(n)}\" only, which starts it over: nothing goes on from it");
            else if (Fault(n) is { } fault) Warn(n.Id, fault);
            else if (!flow.IsPure(n))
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
        if (cat.WireInto(f, n, "condition") is not { } l) return IsYes(n, "condition");
        return nodes.Node(l.From.Node) is { Kind: "literal" } literal && IsYes(literal, "value");
    }

    static bool IsYes(Node n, string pin) => n.Values.GetValueOrDefault(pin) is { } v && v.GetValueKind() == System.Text.Json.JsonValueKind.True;

    bool Stops(Visit v) => v.Node.Kind == "return" || Waits(v);

    /// <summary>What the bodies of a node that is a loop begin with; none for another node.</summary>
    List<Visit> BodiesOf(Node loop)
    {
        var bodies = new List<Visit>();
        foreach (var s in cat.Nodes.Find(loop.Kind)!.Out)
            if (s.Loops && cat.WireFrom(f, loop, s.Name) is { } l && nodes.Node(l.To.Node) is { } body) bodies.Add(new(body, cat.StartsOver(body, l.To.Pin)));
        return bodies;
    }

    /// <summary>The loops nothing leads out of and nothing waits in: the game would hang, or the budget end the call.</summary>
    void WarnOfEndlessLoops()
    {
        FormattableString endless = $"a loop that never ends: nothing in it waits or leads out of it";
        // None can lie in more loops than there are.
        int loops = flow!.Reached.Count(v => BodiesOf(v.Node).Count > 0);
        foreach (var (loop, _) in flow.Reached.Where(v => !v.Ends && IsForever(v.Node)))
        {
            // Each with how many loops it is in within this one: a "Leave the loop" there leaves another.
            var inside = new HashSet<(Visit, int)>();
            var open = new Stack<(Visit At, int Within)>(BodiesOf(loop).Select(body => (body, 0)));
            bool stops = false;
            while (!stops && open.TryPop(out var step))
            {
                if (!inside.Add(step)) continue;
                var (at, within) = step;
                stops = Stops(at) || at.Node.Kind == "flow.break" && within == 0;
                var bodies = BodiesOf(at.Node);
                foreach (var next in flow.After(at)) open.Push((next, bodies.Contains(next) ? Math.Min(within + 1, loops) : within));
            }
            if (!stops) Warn(loop.Id, endless);
        }

        // A run that leads back into itself: the nodes from which no way leads to an end.
        var leading = new Dictionary<Visit, List<Visit>>();
        var ends = new Stack<Visit>();
        foreach (var at in flow.Reached)
        {
            bool isForever = !at.Ends && IsForever(at.Node);
            var next = isForever ? BodiesOf(at.Node) : flow.After(at).ToList();
            foreach (var to in next)
            {
                if (!leading.TryGetValue(to, out var from)) leading[to] = from = [];
                from.Add(at);
            }
            int ways = at.Ends ? 0 : cat.Pins(f, at.Node).Count(p => p.Output && p.Exec);
            if (Stops(at) || !isForever && (ways == 0 || next.Count < ways)) ends.Push(at);
        }
        var ending = new HashSet<Visit>();
        while (ends.TryPop(out var at))
            if (ending.Add(at))
                foreach (var from in leading.GetValueOrDefault(at) ?? []) ends.Push(from);
        int turningAt = flow.Reached.FindIndex(at => !ending.Contains(at));
        if (turningAt < 0) return;
        // Some way from there comes round to where it was.
        var turning = flow.Reached[turningAt];
        var been = new HashSet<Visit>();
        while (been.Add(turning))
        {
            if (IsForever(turning.Node)) return;   // Told above.
            turning = flow.After(turning).First();
        }
        Warn(turning.Node.Id, endless);
    }
}
