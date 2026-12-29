// SPDX-License-Identifier: MIT OR Apache-2.0
// Where the run goes: nodes that are only started over, functions of the engine
// that had an effect once and have none now, sockets that share a name, what is
// too large, and what may wait.
using System.Text.Json.Nodes;
using Fluxion.Graph;
using Fluxion.Graph.Compiler;

sealed unsafe partial class SoundTests
{
    const int FlagOfPure = (int)ApiDescription.PureFlag, FlagOfTime = (int)ApiDescription.TakesTimeFlag;

    static string All(CompileResult result) => string.Join("; ", result.Problems.Concat(result.Warnings));

    /// <summary>One that never ends would take all the memory there is: it ends the program instead.</summary>
    static T Ending<T>(Func<T> act)
    {
        const int MostSeconds = 20;
        T? made = default;
        Exception? thrown = null;
        var thread = new Thread(() =>
        {
            try { made = act(); }
            catch (Exception e) { thrown = e; }
        }) { IsBackground = true };
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(MostSeconds)))
        {
            Console.Error.WriteLine("check failed: it does not end");
            Environment.Exit(1);
        }
        return thrown == null ? made! : throw new Exception(thrown.Message, thrown);
    }

    /// <summary>A node started over from inside of a loop it leads to: the run does not go on from there.</summary>
    void ResetInsideOfALoopTest()
    {
        foreach (var (kind, first) in new[] { ("flow.in_turn", "0"), ("flow.once", "then"), ("flow.every", "then") })
        {
            var g = Graph(("sure", "bool"));
            var f = Hook(g, out var last);
            var again = Next(f, ref last, kind);
            var loop = Node(f, "flow.while").Set("condition", true);
            f.Link(again, first, loop, "in");
            var branch = Node(f, "flow.branch");
            f.Link(Node(f, "var.get", "sure"), "value", branch, "condition");
            f.Link(loop, "body", branch, "in");
            f.Link(branch, "true", Node(f, "flow.wait").Set("seconds", 1), "in");
            f.Link(branch, "false", again, "reset");
            var result = Ending(() => GraphCompiler.Compile(g, world.Api));
            Check(result.Image != null && result.Warnings.Count == 0, $"{kind}: {All(result)}");
        }
    }

    void OnlyStartedOverTest()
    {
        // The loop only starts the other over: what waits behind that one is not in the loop.
        var g = Graph(("total", "int"));
        var f = Hook(g, out var last);
        var order = Next(f, ref last, "flow.sequence");
        var once = Node(f, "flow.once");
        f.Link(order, "0", once, "in");
        f.Link(once, "then", Node(f, "flow.wait").Set("seconds", 1), "in");
        var loop = Node(f, "flow.while").Set("condition", true);
        f.Link(order, "1", loop, "in");
        f.Link(loop, "body", once, "reset");
        var result = GraphCompiler.Compile(g, world.Api);
        Check(result.Image != null && result.Warnings is [{ } endless] && endless.Node == loop.Id && endless.Message.Contains("never ends"), All(result));

        foreach (string kind in new[] { "flow.once", "flow.in_turn", "flow.every" })
        {
            g = Graph(("total", "int"));
            f = Hook(g, out last);
            var only = Node(f, kind);
            f.Link(last, "then", only, "reset");
            var behind = Node(f, "var.set", "total").Set("value", 1);
            f.Link(only, kind == "flow.in_turn" ? "0" : "then", behind, "in");
            result = GraphCompiler.Compile(g, world.Api);
            Check(result.Image != null && result.Warnings.Count == 2 && result.Warnings.Any(w => w.Node == only.Id && w.Message.Contains("reset")) &&
                  result.Warnings.Any(w => w.Node == behind.Id && w.Message.Contains("never runs")), $"{kind}: {All(result)}");
            Check(World.Get<int>(world.Run(g), "total") == 0, "and it does not run");
        }
    }

    /// <summary>The engine's "give" had an effect when these graphs were made, and has none now: it runs where it stands.</summary>
    void CallWithoutAnEffectInTheRunTest()
    {
        var now = world.Described(root => World.Named(root, "functions", "give")["flags"] = FlagOfPure);
        Check(now.Function("give")!.Pure, "it has no effect now");
        GraphInstance Run(GraphFile g, out CompileResult result)
        {
            result = GraphCompiler.Compile(g, now);
            Check(result.Image != null && result.Warnings.Count == 0, All(result));
            var on = world.Vm.CreateInstance(world.Load(result.Image!), World.Own);
            world.Host.CallHook(on.Module, world.RunHook, (void*)on.Pointer);
            return on;
        }
        var g = Graph(("from", "int"), ("a", "int"), ("b", "int"), ("sure", "bool"));
        g.Variables[0].Default = 5;
        g.Variables[3].Default = true;
        var f = Hook(g, out var last);
        var branch = Next(f, ref last, "flow.branch");
        f.Link(Node(f, "var.get", "sure"), "value", branch, "condition");
        var give = Node(f, "call", "give");
        f.Link(Node(f, "var.get", "from"), "value", give, "x");
        f.Link(branch, "true", give, "in");
        last = give;
        f.Link(give, "value", Next(f, ref last, "var.set", "a"), "value");
        // What it gave when it ran, and not what it would give now.
        Next(f, ref last, "var.set", "from").Set("value", 9);
        f.Link(give, "value", Next(f, ref last, "var.set", "b"), "value");
        using (var on = Run(g, out _)) Check(World.Get<int>(on, "a") == 5 && World.Get<int>(on, "b") == 5, $"{World.Get<int>(on, "a")} and {World.Get<int>(on, "b")}");

        // An editor has where to draw its wires to.
        var catalog = new Catalog(now, g);
        Check(catalog.Look(f, give) is { Runs: true } look && look.Inputs[0] is { Name: "in", IsRun: true } && look.Outputs[0] is { Name: "then", IsRun: true }, "it has its sockets for the run");
        f.Links.RemoveAll(l => l.To == new End(give.Id, "in"));
        Check(catalog.Look(f, give) is { Runs: false } alone && alone.Inputs.All(s => !s.IsRun) && alone.Outputs.All(s => !s.IsRun), "and none without the wire");

        // The other way round: "add" had no effect once, and has one now.
        var with = world.Described(root => World.Named(root, "functions", "add")["flags"] = 0);
        g = Graph(("a", "float"));
        f = Hook(g, out last);
        var add = Node(f, "call", "add").Set("a", 1).Set("b", 2);
        f.Link(add, "value", Next(f, ref last, "var.set", "a"), "value");
        var told = GraphCompiler.Compile(g, with);
        Check(told.Image != null && told.Warnings is [{ } empty] && empty.Node == add.Id && empty.Message.Contains("never runs") && empty.Message.Contains("empty"), All(told));
    }

    void ManySequencesOfOneWayTest()
    {
        const int Many = 5000;
        var g = Graph(("total", "int"));
        var f = Hook(g, out var last);
        for (int i = 0; i < Many; i++)
        {
            var one = Node(f, "flow.sequence", "1");
            f.Link(last, i == 0 ? "then" : "0", one, "in");
            last = one;
        }
        f.Link(last, "0", Node(f, "var.set", "total").Set("value", 7), "in");
        OnSmallStack(() => GraphCompiler.Compile(g, world.Api));
        Check(World.Get<int>(world.Run(g), "total") == 7, "to its end");
    }

    void EmptyTextIsACaseTest()
    {
        foreach (var (text, way) in new[] { ("", 1), ("a", 2), ("b", 3) })
        {
            var g = Graph(("name", world.Text), ("went", "int"));
            g.Variables[0].Default = text;
            var f = Hook(g, out var last);
            var choose = Next(f, ref last, "flow.choose").Set("cases", new JsonArray("", "a"));
            f.Link(Node(f, "var.get", "name"), "value", choose, "value");
            foreach (var (pin, to) in new[] { ("", 1), ("a", 2), ("else", 3) }) f.Link(choose, pin, Node(f, "var.set", "went").Set("value", to), "in");
            Check(World.Get<int>(world.Run(g), "went") == way, $"\"{text}\" goes {World.Get<int>(world.Run(g), "went")}");
            Check(new Catalog(world.Api, g).Look(f, choose).Outputs.All(s => s.Title.Length > 0), "it is called something");
        }
    }

    /// <summary>What a function takes may be called as the sockets of the run are, in a file that is there already.</summary>
    void NamedAsTheRunTest()
    {
        foreach (bool runFirst in new[] { true, false })
        {
            var g = Graph(("total", "float"), ("by", "float"));
            g.Variables[1].Default = 2;
            var own = new Function { Name = "sum", Params = [new("in", "float"), new("then", "float")] };
            g.Functions.Add(own);
            var start = own.Put("entry");
            var add = Node(own, "math.add");
            var set = Node(own, "var.set", "total");
            var after = Node(own, "var.set", "by").Set("value", 9);
            var links = new List<Action> { () => own.Link(start, "then", set, "in"), () => own.Link(start, "then", add, "b"), () => own.Link(start, "in", add, "a"), () => own.Link(add, "value", set, "value"), () => own.Link(set, "then", after, "in") };
            if (!runFirst) links.Reverse();
            foreach (var link in links) link();
            var f = Hook(g, out var last);
            var call = Node(f, "graph.call", "sum").Set("then", 3);
            var from = Node(f, "var.get", "by");
            links = [() => f.Link(last, "then", call, "in"), () => f.Link(from, "value", call, "in")];
            if (!runFirst) links.Reverse();
            foreach (var link in links) link();
            var result = GraphCompiler.Compile(g, world.Api);
            Check(result.Image != null && result.Warnings.Count == 0, All(result));
            using var on = world.Run(g);
            Check(World.Get<float>(on, "total") == 5 && World.Get<float>(on, "by") == 9, $"{World.Get<float>(on, "total")}");
        }
        Check(GraphNames.Fault("in") != null && GraphNames.Fault("then", []) != null && GraphNames.Fault("Then") == null, "no new one is called so");
    }

    void WaitsBehindACallTest()
    {
        var late = world.Described(root =>
        {
            World.Named(root, "functions", "send_hit")["flags"] = FlagOfTime;
            World.Named(World.Named(root, "classes", "Night"), "methods", "set_power")["flags"] = FlagOfTime;
        });
        foreach (var (kind, member) in new[] { ("send", "hit"), ("script.set", "Night.power") })
        {
            var g = Graph();
            var f = Hook(g, out var last);
            var loop = Next(f, ref last, "flow.while").Set("condition", true);
            f.Link(loop, "body", Node(f, kind, member), "in");
            var result = GraphCompiler.Compile(g, late);
            Check(result.Waiting.Contains("run") && result.Warnings.Count == 0, $"{kind}: {All(result)}");
            result = GraphCompiler.Compile(g, world.Api);
            Check(result.Waiting.Count == 0 && result.Warnings.Count == 1, $"{kind} that takes no time: {All(result)}");
        }
    }

    /// <summary>What makes the code too large is told at once, and by its reason.</summary>
    void TooLargeTest()
    {
        const long MostBytes = 40 << 20;
        var g = Graph(("total", "float"));
        var f = Hook(g, out var last);
        last = Next(f, ref last, "flow.sequence");
        for (int i = 0; i < 40; i++)
        {
            var next = Node(f, "flow.sequence");
            f.Link(last, "0", next, "in");
            f.Link(last, "1", next, "in");
            last = next;
        }
        long before = GC.GetAllocatedBytesForCurrentThread();
        var result = GraphCompiler.Compile(g, world.Api);
        long used = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(result.Problems is [{ } meeting] && meeting.Message.Contains("lead to") && used < MostBytes, $"{Said(result)}, {used >> 20} MB");

        // Many that share one end are no harm: it is written out once for each.
        const int Sharing = 3000;
        g = Graph(("total", "float"));
        f = Hook(g, out last);
        var end = Node(f, "var.set", "total").Set("value", 1);
        for (int i = 0; i < Sharing; i++)
        {
            var next = Node(f, "flow.sequence");
            f.Link(last, i == 0 ? "then" : "1", next, "in");
            f.Link(next, "0", end, "in");
            last = next;
        }
        Check(GraphCompiler.Compile(g, world.Api).Image != null, "many with one end: " + Said(GraphCompiler.Compile(g, world.Api)));

        // Values read by many: kept where nothing can change them, and else told as what they are.
        const int Many = 1000;
        foreach (bool changes in new[] { false, true })
        {
            g = Graph(("total", "float"));
            f = Hook(g, out last);
            Node? sum = null;
            for (int i = 0; i < Many; i++)
            {
                var next = Node(f, "math.add").Set("b", 1);
                if (sum != null) f.Link(sum, "value", next, "a");
                else if (changes) f.Link(Node(f, "var.get", "total"), "value", next, "a");
                sum = next;
            }
            for (int i = 0; i < Many; i++) f.Link(sum!, "value", Next(f, ref last, "var.set", "total"), "value");
            result = GraphCompiler.Compile(g, world.Api);
            if (changes) Check(result.Problems is [{ } values] && values.Message.Contains("worked out again for each"), Said(result));
            else Check(World.Get<float>(world.Run(g), "total") == Many, Said(result));
        }
    }
}
