// SPDX-License-Identifier: MIT OR Apache-2.0
// What goes into what: numbers too large for their type, things and lists that
// are no numbers, formulas of two types, what an editor offers at the end of a
// wire, names of before, and what is wrong in the engine's description or in a
// file of a newer version.
using System.Text.Json.Nodes;
using Fluxion.Graph;
using Fluxion.Graph.Compiler;

sealed unsafe partial class SoundTests
{
    void NumbersTooLargeTest()
    {
        foreach (var (type, number, fits) in new[]
        {
            ("int", "3000000000", false), ("int", "2147483647", true), ("int", "-2147483648", true), ("int", "-2147483649", false), ("sbyte", "200", false), ("sbyte", "-128", true), ("short", "40000", false),
            ("long", "18446744073709551615", false), ("long", "9223372036854775807", true), ("byte", "256", false), ("byte", "255", true), ("byte", "-1", true), ("uint", "4294967295", true),
            ("ulong", "18446744073709551615", true), ("Short2", "40000", false), ("UShort2", "40000", true), ("float", "1e300", false), ("double", "1e300", true),
        })
        {
            var g = Graph(("v", type));
            var f = Hook(g, out var last);
            var set = Next(f, ref last, "var.set", "v").Set("value", JsonNode.Parse(number));
            var problems = GraphCompiler.Compile(g, world.Api).Problems;
            Check(fits ? problems.Count == 0 : problems is [{ Pin: "value" } p] && p.Node == set.Id && p.Message.Contains("does not fit"), $"{number} as a {type}: {string.Join("; ", problems)}");
        }
        // A number in a formula that its type does not hold: worked with in one that does.
        var nodes = NodeSet.BuiltIn.With("""
            { "nodes": [ { "kind": "test.small", "of": ["number"], "in": [ { "name": "a" } ], "out": [ { "name": "value", "type": "bool" } ], "is": "a < 200" },
                         { "kind": "test.large", "of": ["number"], "in": [ { "name": "a" } ], "out": [ { "name": "value", "type": "long" } ], "is": "a + 3000000000" } ] }
            """);
        var wide = Graph(("a", "sbyte"), ("i", "int"), ("small", "bool"), ("large", "long"));
        (wide.Variables[0].Default, wide.Variables[1].Default) = (100, 5);
        var h = Hook(wide, out var at);
        foreach (var (kind, from, to) in new[] { ("test.small", "a", "small"), ("test.large", "i", "large") })
        {
            var n = Node(h, kind);
            h.Link(Node(h, "var.get", from), "value", n, "a");
            h.Link(n, "value", Next(h, ref at, "var.set", to), "value");
        }
        using var on = RunWith(wide, nodes);
        Check(World.Get<bool>(on, "small") && World.Get<long>(on, "large") == 3000000005, $"{World.Get<bool>(on, "small")} {World.Get<long>(on, "large")}");
    }

    GraphInstance RunWith(GraphFile g, NodeSet nodes)
    {
        var result = GraphCompiler.Compile(g, world.Api, nodes: nodes);
        if (result.Image == null) throw new Exception("does not compile: " + Said(result));
        var on = world.Vm.CreateInstance(world.Load(result.Image), World.Own);
        world.Host.CallHook(on.Module, world.RunHook, (void*)on.Pointer);
        return on;
    }

    void ThingsAreNoNumbersTest()
    {
        var api = world.Described(root => root["lists"]!.AsArray().Add(new JsonObject { ["type"] = "words", ["item"] = world.Text }));
        string thing = api.Handle;
        var g = Graph(("n", "float"), ("i", "int"), ("who", thing), ("numbers", "floats"), ("words", "words"), ("big", "ulong"));
        void Wrong(string what, Func<Function, Node, Node> last)
        {
            g.Functions.Clear();
            var f = Hook(g, out var start);
            var n = last(f, start);
            var result = GraphCompiler.Compile(g, api);
            Check(result.Problems.Count == 1 && result.Problems[0].Node == n.Id, $"{what}: {Said(result)}");
        }
        Node Get(Function f, string name) => Node(f, "var.get", name);
        Node Set(Function f, Node start, string to, Node from)
        {
            f.Link(from, "value", Next(f, ref start, "var.set", to), "value");
            return start;
        }
        Wrong("a thing and one", (f, start) =>
        {
            var sum = Node(f, "math.add").Set("b", 1);
            f.Link(Node(f, "self"), "value", sum, "a");
            Set(f, start, "n", sum);
            return sum;
        });
        foreach (var (to, from) in new[] { ("who", "n"), ("who", "big"), ("n", "who"), ("big", "who"), ("i", "numbers"), ("words", "numbers"), ("numbers", "who") }) Wrong($"{from} into {to}", (f, start) => Set(f, start, to, Get(f, from)));
        Wrong("a thing as seconds", (f, start) =>
        {
            var wait = Next(f, ref start, "flow.wait");
            f.Link(Node(f, "self"), "value", wait, "seconds");
            return wait;
        });
        Wrong("a thing as yes or no", (f, start) =>
        {
            var branch = Next(f, ref start, "flow.branch");
            f.Link(Node(f, "self"), "value", branch, "condition");
            return branch;
        });
        // A thing is still one, and one of two.
        g.Functions.Clear();
        var h = Hook(g, out var at);
        var (same, pick) = (Node(h, "compare.eq"), Node(h, "logic.pick").Set("condition", true));
        h.Link(Node(h, "self"), "value", same, "a");
        h.Link(Get(h, "who"), "value", same, "b");
        h.Link(Node(h, "self"), "value", pick, "yes");
        h.Link(Get(h, "who"), "value", pick, "no");
        h.Link(pick, "value", Next(h, ref at, "var.set", "who"), "value");
        h.Link(same, "value", Next(h, ref at, "var.set", "n"), "value");
        Check(GraphCompiler.Compile(g, api).Image != null, Said(GraphCompiler.Compile(g, api)));
    }

    /// <summary>"condition ? this : that" of two types, and what a node that runs gives in a type finer than its socket's.</summary>
    void FormulasOfTwoTypesTest()
    {
        var nodes = NodeSet.BuiltIn.With("""
            { "nodes": [
              { "kind": "test.either", "in": [ { "name": "c", "type": "bool" }, { "name": "a", "type": "int" }, { "name": "b", "type": "float" } ], "out": [ { "name": "value", "type": "double" } ], "is": "c ? a : b" },
              { "kind": "test.half", "in": [ { "name": "c", "type": "bool" }, { "name": "a", "type": "int" }, { "name": "b", "type": "float" } ], "out": [ { "name": "value", "type": "double" } ], "is": "c ? a : 2.5" },
              { "kind": "test.other", "in": [ { "name": "c", "type": "bool" }, { "name": "a", "type": "int" }, { "name": "b", "type": "float" } ], "out": [ { "name": "value", "type": "double" } ], "is": "(c ? b : a) + (c ? 0.25 : a)" },
              { "kind": "test.far", "of": ["float"], "in": [ { "name": "in", "type": "run" }, { "name": "a" } ], "out": [ { "name": "then", "type": "run" }, { "name": "value", "type": "float" } ], "is": "abs(a)" }
            ] }
            """);
        foreach (var (kind, yes, no) in new[] { ("test.either", 7.0, 2.75), ("test.half", 7.0, 2.5), ("test.other", 3.0, 14.0) })
            foreach (bool sure in new[] { true, false })
            {
                var g = Graph(("d", "double"));
                var f = Hook(g, out var last);
                f.Link(Node(f, kind).Set("c", sure).Set("a", 7).Set("b", 2.75), "value", Next(f, ref last, "var.set", "d"), "value");
                using var on = RunWith(g, nodes);
                Check(World.Get<double>(on, "d") == (sure ? yes : no), $"{kind}, {sure}: {World.Get<double>(on, "d")}");
            }

        // Read in the turn before it runs, and in the one after.
        var loop = Graph(("exact", "double"));
        loop.Variables[0].Default = -1.5;
        var h = Hook(loop, out var at);
        var turns = Next(h, ref at, "flow.for").Set("to", 2);
        var (before, far, after) = (Node(h, "call", "keep"), Node(h, "test.far"), Node(h, "call", "keep"));
        h.Link(turns, "body", before, "in");
        h.Link(before, "then", far, "in");
        h.Link(far, "then", after, "in");
        h.Link(Node(h, "var.get", "exact"), "value", far, "a");
        h.Link(far, "value", before, "x");
        h.Link(far, "value", after, "x");
        world.Kept.Clear();
        RunWith(loop, nodes).Dispose();
        Check(string.Join(" ", world.Kept) == "0 1.5 1.5 1.5", string.Join(" ", world.Kept));
    }

    void NamesOfBeforeTest()
    {
        var api = ApiDescription.Parse("""
            { "handle": "thing", "components": [ { "name": "Lamp", "type": "Lamp" } ],
              "types": [ { "name": "Lamp", "kind": "record", "size": 12, "alignment": 4, "fields": [
                { "name": "Glow", "type": "float", "offset": 0, "former": ["Power", "Shine"] }, { "name": "Power", "type": "float", "offset": 4, "former": ["Glow"] }, { "name": "Heat", "type": "float", "offset": 8 } ] } ],
              "classes": [ { "name": "Night", "former": ["Dusk"], "script": true, "type": "Night",
                "methods": [ { "name": "get_power", "result": "float" }, { "name": "get_force", "result": "float" }, { "name": "Ring", "former": ["Call"] }, { "name": "Call", "former": ["Ring"] } ],
                "fields": [ { "name": "power", "type": "float", "former": ["force", "old"] }, { "name": "force", "type": "float", "former": ["power"] } ] } ] }
            """);
        Check(api.Field("Lamp.Power")?.Path == "Power" && api.Field("Lamp.Glow")?.Path == "Glow" && api.Field("Lamp.Shine")?.Path == "Glow", "a name something has now is its");
        Check(api.FieldOfScript("Dusk.power")?.Name == "power" && api.FieldOfScript("Dusk.force")?.Name == "force" && api.FieldOfScript("Dusk.old")?.Name == "power" &&
              api.Function("Dusk.Ring")?.Name == "Night.Ring" && api.Function("Dusk.Call")?.Name == "Night.Call", "of a class that was called otherwise too");
    }

    // ------------------------------------------------------------------ what is offered

    /// <summary>All that is offered at a wire's end goes there: put there it is no problem, whatever else is wired to the
    /// node already.</summary>
    void WhatIsOfferedFitsTest()
    {
        var g = Graph(("whole", "int"), ("number", "float"), ("exact", "double"), ("at", "Point"), ("sure", "bool"), ("name", world.Text), ("who", world.Api.Handle), ("all", "floats"), ("one", "Byte1"));
        (string Kind, string Pin, string OtherPin, string Other)[] ends =
        [
            ("math.abs", "a", "", ""), ("math.round", "a", "", ""), ("math.sqrt", "a", "", ""), ("math.add", "a", "", ""), ("math.add", "b", "a", "whole"), ("math.add", "a", "b", "whole"), ("math.add", "a", "b", "at"),
            ("math.lerp", "a", "b", "at"), ("math.lerp", "b", "a", "number"), ("math.length", "a", "", ""), ("math.dot", "a", "b", "at"), ("compare.eq", "a", "", ""), ("compare.eq", "b", "a", "name"),
            ("compare.eq", "a", "b", "who"), ("compare.lt", "a", "", ""), ("logic.pick", "yes", "no", "at"), ("logic.pick", "no", "", ""), ("text.join", "value", "", ""), ("list.has", "item", "list", "all"), ("list.count", "list", "", ""),
        ];
        var wrong = new List<string>();
        int tried = 0;
        void Try(string where, Action<Function, Node, Entry> wire, Func<Function, (Node Node, string Pin, bool FromOutput, Node Runs)> begin, bool isRun = false)
        {
            g.Functions.Clear();
            var f = Hook(g, out _);
            var (n, pin, fromOutput, _) = begin(f);
            foreach (var e in new Catalog(world.Api, g).Entries(f, new(n.Id, pin), fromOutput))
            {
                g.Functions.Clear();
                f = Hook(g, out var start);
                var (one, _, _, runs) = begin(f);
                var other = e.Make(f, 0, 0);
                other.Id = 1000;
                f.Nodes.Add(other);
                wire(f, one, e);
                var cat = new Catalog(world.Api, g);
                if (!cat.IsPure(f, runs)) f.Link(start, "then", runs, "in");
                else f.Link(AsText(f, runs, cat.Pins(f, runs).First(p => p.Output).Name), "value", Next(f, ref start, "call", "keep_text"), "text");
                var result = GraphCompiler.Compile(g, world.Api);
                tried++;
                if (result.Problems.Where(p => !p.Message.Contains("no list is wired") && !p.Message.Contains("a reroute nothing feeds")).Select(p => p.ToString()).FirstOrDefault() is { } said) wrong.Add($"{e.Title} ({e.Kind} {e.Type}) at {where}: {said}");
            }
        }
        foreach (var (kind, pin, otherPin, other) in ends)
            Try($"{kind} {pin}{(other.Length > 0 ? $" beside {other}" : "")}", (f, one, e) => f.Link(f.Node(1000)!, e.Pin, one, pin), f =>
            {
                var n = Node(f, kind);
                if (other.Length > 0) f.Link(Node(f, "var.get", other), "value", n, otherPin);
                if (kind.StartsWith("list.") && other.Length == 0 && pin != "list") f.Link(Node(f, "var.get", "all"), "value", n, "list");
                return (n, pin, false, n);
            });
        foreach (string cases in new[] { "", "whole", "name", "one" })
            Try($"flow.choose {cases}", (f, one, e) => f.Link(f.Node(1000)!, e.Pin, one, "value"), f =>
            {
                var n = Node(f, "flow.choose");
                return (n, "value", false, n);
            });
        Check(wrong.Count == 0 && tried > 300, $"{wrong.Count} of {tried}: {string.Join("\n", wrong.Take(40))}");

        // A wire that is drawn between two that are there says the same.
        g.Functions.Clear();
        var h = Hook(g, out _);
        var add = Node(h, "math.add");
        h.Link(Node(h, "var.get", "whole"), "value", add, "b");
        var catalog = new Catalog(world.Api, g);
        Check(catalog.SuitsBetween(h, new(Node(h, "var.get", "at").Id, "value"), new(add.Id, "a")) == null &&
              catalog.SuitsBetween(h, new(Node(h, "var.get", "number").Id, "value"), new(add.Id, "a")) != null, "beside what is wired already");
    }

    void LeavingALoopIsOfferedInsideOfOneTest()
    {
        static bool Leaves(Entry e) => e.Kind is "flow.break" or "flow.continue";
        var g = Graph();
        var f = Hook(g, out var start);
        var catalog = new Catalog(world.Api, g);
        int At(Node n, string pin) => catalog.Entries(f, new(n.Id, pin), true).Count(Leaves);
        Check(At(start, "then") == 0 && !catalog.Entries(f).Any(Leaves), "no loop");
        var (loop, inside, both, behind) = (Node(f, "flow.for"), Node(f, "call", "keep"), Node(f, "call", "keep"), Node(f, "call", "keep"));
        var branch = Node(f, "flow.branch");
        f.Link(start, "then", branch, "in");
        f.Link(branch, "true", loop, "in");
        f.Link(branch, "false", both, "in");
        f.Link(loop, "body", inside, "in");
        f.Link(inside, "then", both, "in");
        f.Link(loop, "then", behind, "in");
        Check(At(loop, "body") == 2 && At(inside, "then") == 2 && At(loop, "then") == 0 && At(behind, "then") == 0 && At(both, "then") == 0 && At(start, "then") == 0 && catalog.Entries(f).Count(Leaves) == 2, "only inside");
    }

    // ------------------------------------------------------------------ what is told

    void SameWordsAtTwoSocketsTest()
    {
        var g = Graph(("at", "Point"));
        var f = Hook(g, out var last);
        var add = Node(f, "call", "add");
        foreach (string pin in new[] { "a", "b" }) f.Link(Node(f, "var.get", "at"), "value", add, pin);
        f.Link(add, "value", Next(f, ref last, "call", "keep"), "x");
        var problems = GraphCompiler.Compile(g, world.Api).Problems;
        Check(problems.Count == 2 && problems.Select(p => p.Pin).Order().SequenceEqual(["a", "b"]) && problems.Select(p => p.Wire).Distinct().Count() == 2, string.Join("; ", problems));
    }

    /// <summary>What is wrong in the engine's description is told as the graph's problems are.</summary>
    void FaultyDescriptionTest()
    {
        var api = world.Described(root =>
        {
            World.Named(root, "functions", "floats.done")["params"] = new JsonArray();
            root["types"]!.AsArray().Add(JsonNode.Parse("""{ "name": "Odd", "kind": "record", "size": 8, "alignment": 4, "fields": [ { "name": "x", "type": "gone", "offset": 0 } ] }"""));
            World.Named(root, "hooks", "ask")["result"] = "Odd";
        });
        var g = Graph(("all", "floats"), ("odd", "Odd"));
        var f = Hook(g, out var last);
        var each = Next(f, ref last, "flow.for_each");
        f.Link(Node(f, "var.get", "all"), "value", each, "list");
        var result = GraphCompiler.Compile(g, api);
        Check(result.Problems.Any(p => p.Node == each.Id && p.Message.Contains("floats.done")), Said(result));
        g = Graph();
        Hook(g, out _, "ask");
        result = GraphCompiler.Compile(g, api);
        Check(result.Problems is [{ Function: "ask" } gone] && gone.Message.Contains("gone"), Said(result));
    }

    /// <summary>What an editor is given of the engine's it may put in a graph: a copy.</summary>
    void DefaultsAreCopiesTest()
    {
        var api = world.Described(root => World.Named(root, "functions", "turn")["params"]![0]!["default"] = new JsonArray(1, 2));
        var g = Graph();
        var f = Hook(g, out _);
        var turn = Node(f, "call", "turn");
        var catalog = new Catalog(api, g);
        var given = catalog.Look(f, turn).Inputs.Single(s => s.Name == "point").Default!;
        given[0] = 7;
        turn.Set("point", new JsonObject { ["kept"] = given });
        Check(catalog.Look(f, turn).Inputs.Single(s => s.Name == "point").Default!.ToJsonString() == "[1,2]" && catalog.DescribedDefault(turn, "point")!.Parent == null, "its own stays as it was");
    }

    // ------------------------------------------------------------------ files

    void NewNumberKeepsTheWiresTest()
    {
        var g = Graph(("total", "int"));
        var f = Hook(g, out var last);
        var one = Node(f, "literal", type: "int").Set("value", 4);
        one.Id = 0;
        var set = Next(f, ref last, "var.set", "total");
        f.Link(one, "value", set, "value");
        var second = Node(f, "literal", type: "int").Set("value", 5);
        second.Id = set.Id;
        for (int i = 0; i < 2; i++)
            if (GraphCompiler.Compile(g, world.Api).Problems.Find(p => p.Repair == Repair.GiveNewNumber) is { Message.Length: > 0 } p) f.GiveNewNumber(f.Nodes.Last(n => n.Id == p.Node));
        Check(one.Id != 0 && second.Id != set.Id && f.Nodes.Select(n => n.Id).Distinct().Count() == f.Nodes.Count, "each its own");
        using var on = world.Run(g);
        Check(World.Get<int>(on, "total") == 4, "with its wires");
    }

    void PatternNamedPatternTest()
    {
        var g = Graph(("name", world.Text));
        g.Variables[0].Default = "door";
        var f = Hook(g, out var last);
        var join = Node(f, "text.join").Set("pattern", "a {pattern} b");
        f.Link(join, "value", Next(f, ref last, "call", "keep_text"), "text");
        world.Run(g).Dispose();
        Check(world.Kept is ["a  b"], string.Join(";", world.Kept));
        var catalog = new Catalog(world.Api, g);
        Check(catalog.Look(f, join).Inputs is [{ Name: "pattern", CanBeSet: false }], "a value set there would take the place of the pattern");
        world.Kept.Clear();
        f.Link(Node(f, "var.get", "name"), "value", join, "pattern");
        world.Run(g).Dispose();
        Check(world.Kept is ["a door b"], string.Join(";", world.Kept));
    }

    /// <summary>What a newer version writes as another kind of value than this one reads is told, and written back as it was,
    /// until it is given a value here.</summary>
    void OfAnotherKindIsKeptTest()
    {
        const string File = """
            {"fluxion_graph":2,"name":["door"],"doc":3,"variables":[{"name":"speed","type":{"of":"float"},"exported":"always","hints":[1]}],
             "messages":[{"name":"Opened","doc":7}],
             "functions":[{"name":"run","kind":"hook","doc":false,"result":[],"connectable":3,"params":[{"name":"x","type":5}],
               "nodes":[{"id":1,"kind":"entry","at":"left","member":{"now":"x"},"type":5},{"id":2,"kind":7,"at":[0,0],"values":[4]}],
               "links":{"from":1},"comments":[{"at":[0,0],"size":4,"text":[],"color":1}]}]}
            """;
        var file = GraphFile.Parse(File);
        Check(file.Faults.Count > 10, "told: " + string.Join("; ", file.Faults));
        string written = file.Write(false);
        Check(JsonNode.DeepEquals(JsonNode.Parse(written), JsonNode.Parse(File)), written);
        var node = file.Functions[0].Nodes[0];
        (node.Member, node.At, file.Name) = ("own", (1, 2), "gate");
        var again = GraphFile.Parse(file.Write());
        Check(again.Name == "gate" && again.Functions[0].Nodes[0] is { Member: "own", At: (1, 2) } && again.Faults.Count == file.Faults.Count - 3, "what it is given here counts: " + file.Write());
    }
}
