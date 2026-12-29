// SPDX-License-Identifier: MIT OR Apache-2.0
// What is seen of graphs without an event for each mark: the same as the marks
// tell, up to where it is let go of; and an entry called on many instances at
// once, while they stand still, go away and raise.
using System.Runtime.InteropServices;
using System.Text;
using Fluxion.Graph;
using Fluxion.Graph.Compiler;
using Fluxion.Reflect;
using Fluxion.Scripting;

sealed unsafe partial class SoundTests
{
    ulong LoadWatched(GraphFile g)
    {
        var result = GraphCompiler.Compile(g, world.Api, watched: true);
        Check(result.Image != null, Said(result));
        return world.Load(result.Image!);
    }

    void Run(GraphInstance on) => world.Host.CallHook(on.Module, world.RunHook, (void*)on.Pointer);

    static string Read(Value value)
    {
        var text = new StringBuilder();
        ReadAll(value.Type, value.Address, text);
        return text.ToString();
    }

    /// <summary>Graphs at random, told and counted at once: each mark has its count, each socket the value, whole, that the
    /// mark shows, and each function whose it is.</summary>
    void SeenAsToldTest()
    {
        const int Graphs = 400;
        int compared = 0, marks = 0;
        world.Vm.Budget = 500;
        for (int seed = 0; seed < Graphs; seed++)
        {
            var image = GraphCompiler.Compile(AtRandom(new Random(seed)), world.Api, watched: true).Image;
            if (image == null) continue;
            ulong module = world.Load(image);
            using var on = world.Vm.CreateInstance(module, World.Own);
            using var seen = new GraphSeen(world.Vm, module, textRoom: 4096);
            Dictionary<GraphMarkInfo, uint> told = [];
            void Tell(GraphMark mark)
            {
                var info = new GraphMarkInfo(mark.Function, mark.Kind, mark.Number, mark.Count > 0 ? mark.Socket(0) : 0, (uint)mark.Count);
                CollectionsMarshal.GetValueRefOrAddDefault(told, info, out _)++;
                for (int i = 0; i < mark.Count; i++)
                {
                    int socket = (int)mark.Socket(i);
                    string want = Read(mark.Value(i)), have = Read(seen.Value(socket));
                    Check(have == want && seen.Take(socket) == SeenState.Seen, $"graph {seed}: {have} for {want}");
                    Check(seen.CallOf(socket) == seen.Call((int)mark.Function), "of this call");
                }
                Check(seen.By((int)mark.Function) == on, "whose it is");
                marks++;
            }
            world.Vm.Marked += Tell;
            on.Watched = true;
            on.See(seen);
            Run(on);
            World.Unfinished.Clear();
            world.Vm.Tick(1);
            world.Vm.Marked -= Tell;
            // A node whose code stands in two places has two marks that say the same.
            Dictionary<GraphMarkInfo, uint> counted = [];
            for (int i = 0; i < seen.Marks.Length; i++)
            {
                var mark = seen.Marks[i];
                if (seen.Times[i] > 0) CollectionsMarshal.GetValueRefOrAddDefault(counted, mark.Values > 0 ? mark : mark with { Socket = 0 }, out _) += seen.Times[i];
            }
            Check(counted.Count == told.Count && !counted.Except(told).Any(), $"graph {seed}: counted {string.Join(", ", counted)} and told {string.Join(", ", told)}");
            compared++;
        }
        world.Vm.Budget = World.Budget;
        World.Unfinished.Clear();
        Check(compared > Graphs / 10 && marks > 1000, $"enough of them compile: {compared}, with {marks} marks");
    }

    /// <summary>keep(1), keep_text("a long word"), keep(2): their nodes.</summary>
    GraphFile Three(out Node first, out Node text, out Node last)
    {
        var g = Graph();
        var f = Hook(g, out var at);
        first = Next(f, ref at, "call", "keep").Set("x", 1);
        text = Next(f, ref at, "call", "keep_text").Set("text", "lóng");
        last = Next(f, ref at, "call", "keep").Set("x", 2);
        return g;
    }

    static int Place(GraphSeen seen, Node node, MarkKind kind = MarkKind.Ran)
    {
        for (int i = 0; i < seen.Marks.Length; i++)
            if (seen.Marks[i].Kind == kind && seen.Marks[i].Number == node.Id) return i;
        throw new Exception($"no mark of node {node.Id}");
    }

    /// <summary>Told only at the stops, and at each node with a step on; what is too long is cut; what nobody asks for is left out.</summary>
    void StopsTest()
    {
        ulong module = LoadWatched(Three(out var first, out var text, out var last));
        using var on = world.Vm.CreateInstance(module, World.Own);
        using var seen = new GraphSeen(world.Vm, module, textRoom: 2);
        List<uint> told = [];
        void Tell(GraphMark mark)
        {
            if (mark.Kind == MarkKind.Ran) told.Add(mark.Number);
        }
        world.Vm.Marked += Tell;
        on.See(seen);
        Run(on);
        Check(told.Count == 0 && world.Kept.SequenceEqual(["1", "lóng", "2"]), "nobody is told");
        int said = (int)seen.Marks[Place(seen, text)].Socket, x = (int)seen.Marks[Place(seen, last)].Socket;
        // The second letter has two bytes, and room for one.
        Check(seen.State(said) == (SeenState.Seen | SeenState.Cut) && ((ReflectStr*)seen.Value(said).Address)->ToString() == "l", "cut at a letter");
        Check(seen.State(x) == SeenState.Seen && *(float*)seen.Value(x).Address == 2 && seen.Value(x).Type.Same(seen.Value((int)seen.Marks[Place(seen, first)].Socket).Type), "a number");
        seen.Stops[Place(seen, text)] = 1;
        seen.Take(x);
        seen.Keep(x, false);
        Run(on);
        Check(told.SequenceEqual([text.Id]) && seen.State(x) == 0, "told at the stop alone");
        seen.Keep(x, true);
        seen.Step = true;
        told.Clear();
        Run(on);
        Check(told.SequenceEqual([1u, first.Id, text.Id, last.Id]) && seen.State(x) == SeenState.Seen && seen.Step, "and at each with a step on");
        Check(seen.Times[Place(seen, first)] == 3, "all are counted");
        // No longer, from the middle of the call on: its memory is gone.
        told.Clear();
        void End(GraphMark mark) => seen.Dispose();
        world.Vm.Marked += End;
        Run(on);
        world.Vm.Marked -= End;
        world.Vm.Marked -= Tell;
        Check(told.SequenceEqual([1u]) && world.Kept.Count == 12, "it goes on unseen");
        Throws<ObjectDisposedException>(() => _ = seen.Times.Length);
        Throws<ObjectDisposedException>(() => on.See(seen));
        on.See(null);
    }

    void Throws<T>(Action act) where T : Exception
    {
        try { act(); }
        catch (T) { checks++; return; }
        throw new Exception($"check failed: no {typeof(T).Name}");
    }

    /// <summary>Whatever goes first: who is seen, the code, the runtime, or who looks.</summary>
    void SeenEndsTest()
    {
        var g = Three(out _, out _, out var last);
        ulong module = LoadWatched(g);
        var on = world.Vm.CreateInstance(module, World.Own);
        using var seen = new GraphSeen(world.Vm, module);
        on.See(seen);
        Run(on);
        int place = Place(seen, last);
        Check(seen.Times[place] == 1 && seen.By(0) == on, "it is seen");
        Check(world.Host.Reload(module, GraphCompiler.Compile(g, world.Api, watched: true).Image!) == ScriptingStatus.Ok, "reloaded");
        Run(on);
        Check(seen.Times[place] == 1 && seen.By(0) == null, "not after a reload");
        using var anew = new GraphSeen(world.Vm, module);
        on.See(anew);
        Run(on);
        Check(anew.Times[place] == 1, "but by another");
        on.Dispose();
        Check(anew.By(0) == null, "nor once it is disposed");
        Throws<ArgumentException>(() => new GraphSeen(world.Vm, 12345));
        Throws<ArgumentOutOfRangeException>(() => anew.State(anew.Sockets));
        Throws<ArgumentOutOfRangeException>(() => anew.By(1));

        // A graph of another shape has no place here.
        ulong small = LoadWatched(Graph());
        using var other = world.Vm.CreateInstance(small, World.Own);
        Throws<ScriptingException>(() => other.See(anew));

    }

    /// <summary>All in the list's order, with one step into C for as long as each returns.</summary>
    void CallEachTest()
    {
        ulong module = LoadWatched(Three(out var first, out _, out _));
        var entry = world.Host.Entry(module, "run");
        var all = Enumerable.Range(1, 5).Select(i => world.Vm.CreateInstance(module, (ulong)i)).ToArray();
        nint[] list = [.. all.Select(on => on.Pointer)];
        using var seen = new GraphSeen(world.Vm, module);
        foreach (var on in all) on.See(seen);
        List<GraphInstance?> ran = [];
        Action<int>? then = null;
        void Tell(GraphMark mark)
        {
            ran.Add(mark.Instance);
            then?.Invoke(Array.IndexOf(all, mark.Instance));
        }
        seen.Stops[Place(seen, first)] = 1;
        world.Vm.Marked += Tell;
        bool Ran(params int[] want)
        {
            bool did = ran.SequenceEqual(want.Select(i => all[i]));
            ran.Clear();
            return did;
        }
        Check(world.Vm.CallEach(list, entry) == new GraphCalls(5, GraphOutcome.Returned, null) && Ran(0, 1, 2, 3, 4), "each");
        // The second raises: its error is handed out, and none is left behind.
        then = i => { if (i == 1) throw new InvalidOperationException("enough"); };
        var calls = world.Vm.CallEach(list, entry);
        Check(calls is { Done: 2, How: GraphOutcome.Raised, Error.Message: "enough" } && calls.Error!.Value.Line == first.Id && !FluxionScripting.Raised && Ran(0, 1), $"stopped by {calls}");
        Check(world.Vm.CallEach(list.AsSpan(calls.Done), entry) is { Done: 3, How: GraphOutcome.Returned } && Ran(2, 3, 4), "and on behind it");
        // The host's number is another: who may run is to be seen anew.
        ulong changes = 7;
        then = i => { if (i == 2) changes++; };
        Check(world.Vm.CallEach(list, entry, null, in changes) is { Done: 3, How: GraphOutcome.Returned } && Ran(0, 1, 2), "stopped by a change");
        // One disposed before its turn, one taken out of the list.
        then = i => { if (i == 0) { all[1].Dispose(); list[3] = 0; } };
        Check(world.Vm.CallEach(list, entry) is { Done: 5, How: GraphOutcome.Returned } && Ran(0, 2, 4), "who is gone has no turn");
        list[1] = 0;
        then = null;
        Check(world.Vm.CallEach(list, default) is { Done: 5, How: GraphOutcome.Raised, Error.Code: (int)GraphError.Instance } && Ran(), "an entry of nothing");

        // No garbage, neither by the calls nor by what is seen of them.
        world.Vm.Marked -= Tell;
        var g = Graph(("v", "float"), ("w", "float"));
        var f = Hook(g, out var at);
        f.Link(Node(f, "var.get", "v"), "value", Next(f, ref at, "var.set", "w"), "value");
        ulong copies = LoadWatched(g);
        var run = world.Host.Entry(copies, "run");
        using var one = world.Vm.CreateInstance(copies);
        using var its = new GraphSeen(world.Vm, copies);
        one.See(its);
        nint[] few = [one.Pointer, 0, one.Pointer];
        world.Vm.CallEach(few, run, null, in changes);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            world.Vm.CallEach(few, run, null, in changes);
            its.Times.Clear();
            for (int socket = 0; socket < its.Sockets; socket++) its.Take(socket);
        }
        Check(GC.GetAllocatedBytesForCurrentThread() == before, "no garbage");
        foreach (var on in all) on.Dispose();
    }
}
