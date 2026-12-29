// SPDX-License-Identifier: MIT OR Apache-2.0
// Components' fields from a graph's nodes, and what is told of a graph that is
// watched: every node, value and wire in its order, and that the marks change
// nothing else.
using System.Text;
using System.Text.Json.Nodes;
using Fluxion.Graph;
using Fluxion.Graph.Compiler;
using Fluxion.Reflect;
using Fluxion.Scripting;

sealed unsafe partial class SoundTests
{
    // ------------------------------------------------------------------ components

    void FieldsOfComponentsTest()
    {
        var g = Graph(("before", "float"), ("other", "float"), ("at", "Point"), ("has", "bool"), ("had", "bool"), ("name", world.Text));
        var f = Hook(g, out var last);
        // Its own, twice what it was; the field of another thing; a field of a field; what it is called.
        var energy = Node(f, "component.get", "Lamp.Energy");
        f.Link(energy, "value", Next(f, ref last, "var.set", "before"), "value");
        var twice = Node(f, "math.add");
        f.Link(energy, "value", twice, "a");
        f.Link(energy, "value", twice, "b");
        var set = Next(f, ref last, "component.set", "Lamp.Energy");
        f.Link(twice, "value", set, "value");
        f.Link(set, "value", Next(f, ref last, "var.set", "other"), "value");
        Next(f, ref last, "component.set", "Lamp.At.Y").Set("value", 5);
        f.Link(Node(f, "component.get", "Lamp.At"), "value", Next(f, ref last, "var.set", "at"), "value");
        f.Link(Node(f, "component.get", "Lamp.Name"), "value", Next(f, ref last, "var.set", "name"), "value");
        // Taken off and added again: it is a new one.
        Next(f, ref last, "component.remove", "Lamp");
        f.Link(Node(f, "component.has", "Lamp"), "value", Next(f, ref last, "var.set", "has"), "value");
        Next(f, ref last, "component.add", "Lamp");
        f.Link(Node(f, "component.has", "Lamp"), "value", Next(f, ref last, "var.set", "had"), "value");

        fixed (byte* name = "hall"u8)
        {
            World.LampOf(World.Own) = new() { Energy = 2, At = new() { X = 3 }, Name = new(name, 4) };
            var on = world.Run(GraphFile.Parse(g.Write()));
            var at = World.Get<Point>(on, "at");
            Check(World.Get<float>(on, "before") == 2 && World.Get<float>(on, "other") == 4, "read, and set");
            Check(at.X == 3 && at.Y == 5 && World.Get<ReflectStr>(on, "name").ToString() == "hall", "a field of a field, and text");
            Check(!World.Get<bool>(on, "has") && World.Get<bool>(on, "had") && World.LampOf(World.Own).Energy == 1, "taken off, and added anew");
            on.Dispose();
        }
    }

    /// <summary>What nobody gives is what a new one has: a turn of zeros is none that turns nothing.</summary>
    void StartsAsNewTest()
    {
        var api = ApiDescription.Parse("""
            {"handle":"h","functions":[{"name":"turn","params":[{"name":"by","type":"Turn"}]}],"hooks":[{"name":"run"}],"components":[{"name":"Door","type":"Door"}],"types":[
              {"name":"h","kind":"int","size":8,"alignment":8,"bits":64,"signed":false},{"name":"float","kind":"float","size":4,"alignment":4,"bits":32},
              {"name":"Turn","kind":"record","size":8,"alignment":4,"default":[0,1],"fields":[{"name":"X","type":"float","offset":0},{"name":"W","type":"float","offset":4}]},
              {"name":"Door","kind":"record","size":16,"alignment":4,"fields":[{"name":"Hinge","type":"Turn","offset":0},{"name":"Size","type":"float","offset":8,"default":2},{"name":"Wear","type":"float","offset":12}]}]}
            """);
        var g = Graph(("turned", "Turn"), ("door", "Door"));
        var f = Hook(g, out var last);
        var catalog = new Catalog(api, g);
        string StartOf(string kind, string member, string socket, string type = "") => catalog.Look(f, Node(f, kind, member, type)).Inputs.First(s => s.Name == socket).Default?.ToJsonString() ?? "none";
        string starts = string.Join(' ', StartOf("call", "turn", "by"), StartOf("component.set", "Door.Hinge", "value"), StartOf("component.set", "Door.Size", "value"),
                                    StartOf("component.set", "Door.Wear", "value"), StartOf("make", "", "Size", "Door"));
        Check(starts == "[0,1] [0,1] 2 0 2", starts);

        g = Graph(("turned", "Turn"), ("door", "Door"));
        f = Hook(g, out last);
        Next(f, ref last, "call", "turn");
        Next(f, ref last, "component.set", "Door.Size");
        f.Link(Node(f, "make", type: "Door").Set("Wear", 3), "value", Next(f, ref last, "var.set", "door"), "value");
        Next(f, ref last, "component.set", "Door.Hinge").Set("value", new System.Text.Json.Nodes.JsonArray(5));
        var result = GraphCompiler.Compile(g, api);
        Check(result.Problems.Count == 0 && Has(result.Image!, 0, 1) && Has(result.Image!, 2) && Has(result.Image!, 0, 1, 2, 3) && Has(result.Image!, 5, 1), Said(result));

        static bool Has(byte[] image, params float[] numbers) => image.AsSpan().IndexOf([.. numbers.SelectMany(BitConverter.GetBytes)]) >= 0;
    }

    /// <summary>Through a wire to "of", on another thing than its own; one without a lamp is an error at the node.</summary>
    void ComponentsOfOthersTest()
    {
        var g = Graph(("who", world.Api.Handle));
        var f = Hook(g, out var last);
        var set = Next(f, ref last, "component.set", "Lamp.Energy").Set("value", 9).Set("of", 0);
        f.Link(Node(f, "var.get", "who"), "value", set, "of");
        Next(f, ref last, "component.set", "Lamp.Energy").Set("value", 3).Set("of", 0);
        World.LampOf(World.Own).Energy = 0;
        World.LampOf(2).Energy = 0;
        world.Run(g, on => { ulong two = 2; on.Set("who", &two); }).Dispose();
        Check(World.LampOf(2).Energy == 9 && World.LampOf(World.Own).Energy == 3, "each its own");

        World.LampOf(4, isLit: false);
        string said = "";
        try { world.Run(g, on => { ulong four = 4; on.Set("who", &four); }); }
        catch (Exception e) { said = e.Message; }
        Check(said == "run: it has no Lamp", said);
    }

    void WhatComponentsHaveNotTest()
    {
        string Problem(ApiDescription api, string kind, string member)
        {
            var g = Graph();
            Hook(g, out var last);
            var f = g.Functions[0];
            if (kind is "component.get" or "component.has") f.Link(Node(f, kind, member), "value", Next(f, ref last, "local.set", "l"), "value");
            else Next(f, ref last, kind, member);
            f.Locals.Add(new() { Name = "l", Type = "int" });
            return Said(GraphCompiler.Compile(g, api));
        }
        foreach (var kind in new[] { "component.get", "component.set" })
        {
            Check(Problem(world.Api, kind, "Lantern.Energy").Contains("no component with a field called Lantern.Energy"), kind);
            Check(Problem(world.Api, kind, "Lamp.Glow").Contains("no component has a field called Lamp.Glow"), kind);
            Check(Problem(world.Api, kind, "Lamp").Contains("no component with a field called Lamp"), kind);
        }
        foreach (var kind in new[] { "component.has", "component.add", "component.remove" })
            Check(Problem(world.Api, kind, "Lantern").Contains("the engine has no component called Lantern"), kind);
        Check(Problem(world.Api, "component.set", "Lamp.Name").Contains("Lamp.Name can only be read"), "text it does not keep");

        // Of every sort a field may be, as an engine written in C describes them; a component's name may have points in it.
        var api = ApiDescription.Parse("""
            {"handle":"h","components":[{"name":"Game.Door","type":"door"}],"types":[
              {"name":"h","kind":"int","size":8,"alignment":8,"bits":64,"signed":false},{"name":"int","kind":"int","size":4,"alignment":4,"bits":32,"signed":true},
              {"name":"text","kind":"string","size":16,"alignment":8},{"name":"ints","kind":"list","size":16,"alignment":8,"item":"int"},
              {"name":"texts","kind":"array","size":32,"alignment":8,"item":"text","count":2},{"name":"maybe","kind":"optional","size":8,"alignment":4,"item":"int"},
              {"name":"inner","kind":"record","size":32,"alignment":8,"fields":[{"name":"a","type":"int","offset":0},{"name":"b","type":"text","offset":8}]},
              {"name":"door","kind":"record","size":128,"alignment":8,"fields":[
                {"name":"plain","type":"int","offset":0},{"name":"made","type":"int","offset":4,"read_only":true},{"name":"bits","type":"int","offset":8,"bit_offset":1,"bit_size":3},
                {"name":"title","type":"text","offset":16},{"name":"list","type":"ints","offset":32},{"name":"pair","type":"texts","offset":48},{"name":"maybe","type":"maybe","offset":80},
                {"name":"inner","type":"inner","offset":88},{"name":"open","type":"int","property":true},{"name":"label","type":"text","property":true},
                {"name":"count","type":"int","property":true,"read_only":true},{"name":"whole","type":"inner","property":true}]}]}
            """);
        string fields = string.Join(" ", api.FieldsOf(api.Components["Game.Door"]).Select(x => x.Path + (x.CanSet ? "+" : "")));
        Check(fields == "plain+ made title pair maybe+ inner open+ label+ count whole+", fields);
        Check(api.Field("Game.Door.inner.a") is { CanSet: true, Type: "int" } && api.Field("Game.Door.whole.a") == null && api.Field("Game.Door.plain.a") == null &&
              api.Field("Game.Door.") == null && api.Field("Game.Door.made") is { CanSet: false } && api.Field("") == null, "fields within fields");
        Check(Problem(api, "component.set", "Game.Door.open") == "run: the engine has no hook called run" && Problem(api, "component.set", "Game.Door.made").Contains("can only be read"), "a property");
    }

    void PaletteOfComponentsTest()
    {
        var g = Graph();
        var f = Hook(g, out _);
        var catalog = new Catalog(world.Api, g);
        var entries = catalog.Entries(f).Where(e => e.Category == "Lamp").ToList();
        Check(string.Join(", ", entries.Select(e => e.Title)) == "Lamp energy, Set Lamp energy, Lamp at, Set Lamp at, Lamp name, Lamp colour, Set Lamp colour, " +
              "Has Lamp, Add Lamp, Take off Lamp", string.Join(", ", entries.Select(e => e.Title)));
        foreach (var e in entries)
        {
            var n = Node(f, e.Kind, e.Member);
            Check(catalog.Title(n) == e.Title && catalog.FindPin(f, n, "of", false)?.Type == world.Api.Handle &&
                  catalog.IsSelfUnlessWired(n, "of") && !catalog.IsSelfUnlessWired(n, "value"), e.Title);
        }
    }

    // ------------------------------------------------------------------ watching

    /// <summary>What a graph's "run" was told to come to, one after another: "ran 2 a=1", "seen 2 value=3", "took 0".</summary>
    List<string> ToldOf(GraphFile g, int ticks = 0)
    {
        List<string> told = [];
        var result = GraphCompiler.Compile(g, world.Api, watched: true);
        Check(result.Image != null, Said(result));
        using var on = world.Vm.CreateInstance(world.Load(result.Image!), World.Own);
        on.Watched = true;
        void Tell(GraphMark mark)
        {
            Check(mark.Instance == on && mark.Module == on.Module, "whose it is");
            string words = $"{mark.Kind.ToString().ToLowerInvariant()} {mark.Number}";
            for (int i = 0; i < mark.Count; i++) words += $" {Encoding.UTF8.GetString(mark.Pin(i))}={Shown(mark.Value(i))}";
            if (mark.Depth > 0) words += " in " + string.Join("<", mark.Calls().Select(c => c.Node));
            told.Add(words);
        }
        world.Vm.Marked += Tell;
        world.Host.CallHook(on.Module, world.RunHook, (void*)on.Pointer);
        for (int i = 0; i < ticks; i++) world.Vm.Tick(1);
        world.Vm.Marked -= Tell;
        return told;
    }

    static string Shown(Value v) => v.Kind switch
    {
        ReflectKind.Float => (*(float*)v.Address).ToString(System.Globalization.CultureInfo.InvariantCulture),
        ReflectKind.Bool => *(bool*)v.Address ? "yes" : "no",
        ReflectKind.String => $"'{*(ReflectStr*)v.Address}'",
        ReflectKind.Int when v.Type.Size == 4 => (*(int*)v.Address).ToString(),
        _ => v.Type.Name,
    };

    void Told(GraphFile g, int ticks, params string[] want)
    {
        var told = ToldOf(g, ticks);
        Check(told.SequenceEqual(want), "told: " + string.Join("; ", told));
    }

    void MarksInTheirOrderTest()
    {
        // 1 -> 2 call keep(4 = 3 + total) -> 5 branch, no wire where it goes
        var g = Graph(("total", "float"));
        var f = Hook(g, out var last);
        var keep = Next(f, ref last, "call", "keep");
        var get = Node(f, "var.get", "total");
        var add = Node(f, "math.add").Set("b", 3);
        f.Link(get, "value", add, "a");
        f.Link(add, "value", keep, "x");
        Next(f, ref last, "flow.branch").Set("condition", true);
        Told(g, 0, "ran 1", "took 0", "seen 3 value=0", "seen 4 value=3", "ran 2 x=3", "took 3", "ran 5 condition=yes");
        Check(world.Kept is ["3"], "and it did what it does");

        // A loop's number each time round; what a set and a call give; a local, shown once a node.
        g = Graph(("total", "int"));
        f = Hook(g, out last);
        f.Locals.Add(new() { Name = "l", Type = "int" });
        var loop = Next(f, ref last, "flow.for").Set("from", 0).Set("to", 2);
        var give = Node(f, "call", "give");
        f.Link(loop, "body", give, "in");
        f.Link(loop, "index", give, "x");
        var local = Node(f, "local.get", "l");
        var sum = Node(f, "math.add");
        f.Link(local, "value", sum, "a");
        f.Link(local, "value", sum, "b");
        f.Link(sum, "value", Next(f, ref last, "local.set", "l"), "value");
        Told(g, 0, "ran 1", "took 0", "ran 2 from=0 to=2", "seen 2 index=0", "took 1", "ran 3 x=0", "seen 3 value=0", "seen 2 index=1", "took 1", "ran 3 x=1", "seen 3 value=1",
             "took 5", "seen 4 value=0", "seen 5 value=0", "ran 6 value=0", "seen 6 value=0");
    }

    void MarksOfCallsAndWaitsTest()
    {
        // One of the graph's own functions, in it a wait: the calls it is in, before the wait and after.
        var g = Graph();
        var f = Hook(g, out var last);
        var own = new Function { Name = "own", Params = [new("p", "float")], Result = "float" };
        g.Functions.Add(own);
        var start = own.Put("entry");
        var back = start;
        Next(own, ref back, "flow.next_frame");
        own.Link(start, "p", Next(own, ref back, "return"), "value");
        Next(f, ref last, "graph.call", "own").Set("p", 2);
        Told(g, 1, "ran 1", "took 0", "ran 2 p=2", "ran 1 in 1<2", "seen 1 p=2 in 1<2", "took 0 in 1<2", "ran 2 in 2<2", "took 1 in 2<2", "ran 3 value=2 in 3<2", "seen 2 value=2");

        // Asked each frame; and an event that is late, whose payload nothing reads.
        g = Graph(("go", "bool"));
        f = Hook(g, out last);
        f.Link(Node(f, "var.get", "go"), "value", Next(f, ref last, "flow.wait_until"), "condition");
        Told(g, 2, "ran 1", "took 0", "ran 3", "seen 2 value=no", "ran 3 condition=no", "seen 2 value=no", "ran 3 condition=no");
        g = Graph();
        f = Hook(g, out last);
        var wait = Next(f, ref last, "event.wait", "hit").Set("seconds", 0.5);
        f.Link(wait, "late", Node(f, "flow.reroute"), "in");
        Told(g, 1, "ran 1", "took 0", "ran 2 seconds=0.5", "took 1", "ran 3");

        // A component's field, and text.
        g = Graph();
        f = Hook(g, out last);
        World.LampOf(World.Own) = new() { Energy = 2 };
        Next(f, ref last, "component.set", "Lamp.Energy").Set("value", 4);
        f.Link(Node(f, "component.get", "Lamp.Energy"), "value", Next(f, ref last, "call", "keep"), "x");
        Next(f, ref last, "call", "keep_text").Set("text", "hé");
        Told(g, 0, "ran 1", "took 0", "ran 2 value=4", "seen 2 value=4", "took 1", "seen 3 value=4", "ran 4 x=4", "took 3", "ran 5 text='hé'");
    }

    /// <summary>What throws while it is told ends the call at the node, and the process goes on.</summary>
    void WatchThatThrowsTest()
    {
        var g = Graph();
        var f = Hook(g, out var last);
        var keep = Next(f, ref last, "call", "keep");
        using var on = world.Vm.CreateInstance(world.Load(GraphCompiler.Compile(g, world.Api, watched: true).Image!), World.Own);
        on.Watched = true;
        void Tell(GraphMark mark)
        {
            if (mark.Number == keep.Id && mark.Kind == MarkKind.Ran) throw new InvalidOperationException("enough");
        }
        world.Vm.Marked += Tell;
        var status = world.Host.CallHook(on.Module, world.RunHook, (void*)on.Pointer);
        world.Vm.Marked -= Tell;
        Check(status == ScriptingStatus.Raised && world.Kept.Count == 0 && world.Host.Diagnostics(on.Module) is [.., { Message: "enough" } said] && said.Line == keep.Id, "it ended there");
        Check(world.Host.CallHook(on.Module, world.RunHook, (void*)on.Pointer) == ScriptingStatus.Ok && world.Kept.Count == 1, "and goes on when nobody looks");
    }

    /// <summary>One that is disposed by who watches it: the others told of the same mark still know whose it was, and none
    /// is told of what its call does yet.</summary>
    void WatchThatDisposesTest()
    {
        var g = Graph();
        var f = Hook(g, out var last);
        Next(f, ref last, "call", "keep");
        var on = world.Vm.CreateInstance(world.Load(GraphCompiler.Compile(g, world.Api, watched: true).Image!), World.Own);
        on.Watched = true;
        List<GraphInstance?> told = [];
        void End(GraphMark mark) => on.Dispose();
        void Tell(GraphMark mark) => told.Add(mark.Instance);
        world.Vm.Marked += End;
        world.Vm.Marked += Tell;
        var status = world.Host.CallHook(on.Module, world.RunHook, (void*)on.Pointer);
        world.Vm.Marked -= Tell;
        world.Vm.Marked -= End;
        Check(status == ScriptingStatus.Ok && told.Count == 1 && told[0] == on && world.Kept.Count == 1, $"told {told.Count} times");
    }

    /// <summary>Marks change nothing a graph does: the same graphs with and without them, side by side.</summary>
    void MarksChangeNothingTest()
    {
        const int Graphs = 600;
        int compared = 0;
        world.Vm.Budget = 500;
        for (int seed = 0; seed < Graphs; seed++)
        {
            var g = AtRandom(new Random(seed));
            var (plain, watched) = (GraphCompiler.Compile(g, world.Api), GraphCompiler.Compile(g, world.Api, watched: true));
            Check(plain.Problems.SequenceEqual(watched.Problems, ProblemsByWords) && plain.Warnings.SequenceEqual(watched.Warnings, ProblemsByWords), "the same is said of both");
            if (plain.Image == null) continue;
            Check(!HasMark(plain.Image) && HasMark(watched.Image!), "marks only where they were asked for");
            var (first, second) = (Did(plain.Image), Did(watched.Image!));
            Check(first == second, $"graph {seed} did {first} and with marks {second}");
            compared++;
        }
        world.Vm.Budget = World.Budget;
        Check(compared > Graphs / 10, $"enough of them compile: {compared}");
    }

    static readonly IEqualityComparer<Problem> ProblemsByWords = EqualityComparer<Problem>.Create((a, b) => a.ToString() == b.ToString(), p => p.ToString().GetHashCode());

    static bool HasMark(byte[] image)
    {
        fixed (byte* p = image) return ((ImageHeader*)p)->Flags == ImageFormat.HasMarks;
    }

    /// <summary>What an image did to its variables, its lamp and what was kept.</summary>
    string Did(byte[] image)
    {
        world.Vm.Seed = 1;   // The same chance each time.
        ulong module = world.Load(image);
        World.LampOf(World.Own) = new() { Energy = 2 };
        world.Kept.Clear();
        using var on = world.Vm.CreateInstance(module, World.Own);
        on.Watched = true;
        int answer = 0;
        world.Host.CallHook(module, world.RunHook, (void*)on.Pointer);
        world.Host.CallHook(module, world.AskHook, (void*)on.Pointer, null, &answer);
        World.Unfinished.Clear();
        world.Vm.Tick(1);
        World.Unfinished.Clear();
        string errors = string.Join(",", world.Host.Diagnostics(module).Select(d => $"{d.Line} {d.Message}"));
        string did = $"{answer} {World.HasLamp(World.Own)} {World.LampOf(World.Own, World.HasLamp(World.Own)).Energy} [{string.Join(",", world.Kept)}] {errors}";
        for (int i = 0; i < 4; i++)
        {
            var value = on.Variable($"v{i}")!.Value;
            var text = new StringBuilder();
            ReadAll(value.Type, value.Address, text);
            did += " " + text;
        }
        return did;
    }

    /// <summary>Every byte of a value, and of its text: what is not there to be read ends the test.</summary>
    static void ReadAll(ReflectType type, void* at, StringBuilder? text = null)
    {
        if (type.Kind == ReflectKind.String) text?.Append(((ReflectStr*)at)->ToString()).Append(((ReflectStr*)at)->Utf8.Length);
        else if (type.Kind == ReflectKind.Record)
            for (int i = 0; i < type.FieldCount; i++) ReadAll(type.Field(i).Type, (byte*)at + type.Field(i).Offset, text);
        else text?.Append(Convert.ToHexString(new ReadOnlySpan<byte>(at, type.Size)));
    }
}
