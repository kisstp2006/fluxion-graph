// SPDX-License-Identifier: MIT OR Apache-2.0
// What an editor is told: a node's title and sockets, what goes at the end of a
// wire, what may be called how, and what mends a problem; and the nodes that
// stand for the game's own C# and for lists.
using System.Text.Json.Nodes;
using Fluxion.Graph;
using Fluxion.Graph.Compiler;

sealed unsafe partial class SoundTests
{
    /// <summary>A look's sockets in short: "in:Go, condition:Condition".</summary>
    static string Shown(IEnumerable<SocketLook> sockets) => string.Join(", ", sockets.Select(s => $"{s.Name}:{s.Title}"));

    void LooksTest()
    {
        var g = Graph(("Opening time", "float"), ("many", "e1"));
        g.Functions.Add(new() { Name = "Swing to", Params = [new("How far", "float", 90)], Doc = "Turns the door." });
        var f = Hook(g, out var start);
        var catalog = new Catalog(world.Api, g);

        var look = catalog.Look(f, Node(f, "flow.branch"));
        Check(look is { Title: "If", Id: "flow.branch", Family: "flow", Group: "Flow", Icon: "split", IsKnown: true, Runs: true, Common: true, Origin: NodeOrigin.Library, Doc.Length: > 0 }, look.ToString());
        Check(Shown(look.Inputs) == "in:Go, condition:Condition" && Shown(look.Outputs) == "true:True, false:False", Shown(look.Inputs) + "; " + Shown(look.Outputs));
        Check(look.Inputs[0].IsRun && look.Inputs[1] is { IsRun: false, Type: "bool", CanBeSet: true } on && on.Default!.GetValue<bool>() == false, "a yes or no to set");

        look = catalog.Look(f, Node(f, "var.get", "Opening time"));
        Check(look is { Title: "Opening time", Id: "var.get", Family: "value", Origin: NodeOrigin.Graph, Runs: false, Member: "Opening time" } && Shown(look.Outputs) == "value:Opening time", look.ToString());
        look = catalog.Look(f, Node(f, "graph.call", "Swing to"));
        Check(look is { Title: "Swing to", Doc: "Turns the door.", Origin: NodeOrigin.Graph, Family: "call" } && Shown(look.Inputs) == "in:Go, How far:How far" && Shown(look.Outputs) == "then:Done" &&
              look.Inputs[1].Default!.GetValue<int>() == 90, Shown(look.Inputs));
        look = catalog.Look(f, Node(f, "math.lerp"));
        Check(look.Inputs[2] is { Title: "Ratio", Type: "float" } part && part.Default!.GetValue<double>() == 0.5 && look.Symbol == "", "a default of the row's");

        // By what is wired to it.
        var choose = Node(f, "flow.choose");
        f.Link(Node(f, "literal", type: "Byte1"), "value", choose, "value");
        look = catalog.Look(f, choose);
        Check(Shown(look.Outputs) == "None:None, One:One, Many:Many, else:Default" && look.Inputs[1].Choices.SequenceEqual(["None", "One", "Many"]) && look.Settings[0].Type == "cases", Shown(look.Outputs));
        look = catalog.Look(f, Node(f, "text.join").Set("pattern", "{name}: {score:1}"));
        Check(Shown(look.Inputs) == "name:name, score:score" && look.Inputs.All(s => s.CanBeSet), Shown(look.Inputs));

        look = catalog.Look(f, Node(f, "component.set", "Lamp.At"));
        Check(look is { Title: "Set at", Group: "Lamp", Family: "call", Origin: NodeOrigin.Engine } && look.Inputs[1] is { Name: "of", IsSelf: true, CanBeSet: false } &&
              look.Inputs[2] is { Title: "Value", Type: "Point", CanBeSet: true } && Shown(look.Outputs) == "then:Done, value:At", look + Shown(look.Outputs));
        look = catalog.Look(f, Node(f, "script.get", "Night.power"));
        Check(look is { Title: "Night.power", Group: Catalog.YourScripts, Origin: NodeOrigin.Script, Doc: "How loud." } && Shown(look.Outputs) == "value:Power", look.ToString());
        look = catalog.Look(f, Node(f, "call", "Night.play_thunder"));
        Check(look is { Title: "Night.play_thunder", Id: "Night.play_thunder", Origin: NodeOrigin.Script } && Shown(look.Inputs) == "in:Go, self:Of, loudness:Loudness" && look.Inputs[1].IsSelf, look + Shown(look.Inputs));

        // One nobody knows is drawn by what the file says of it.
        var odd = Node(f, "plugin.odd", "x").Set("speed", 3);
        f.Link(start, "then", odd, "in");
        f.Link(odd, "went", choose, "in");
        look = catalog.Look(f, odd);
        Check(look is { IsKnown: false, Title: "plugin.odd" } && Shown(look.Inputs) == "in:In, speed:Speed" && Shown(look.Outputs) == "went:Went", Shown(look.Inputs));

        Check(catalog.Look(f, start) is { Title: "Run", Family: "event" } && catalog.Look(g.Functions[0], g.Functions[0].Put("entry")) is { Title: "Swing to", Doc: "Turns the door." } own &&
              Shown(own.Outputs) == "then:Then, How far:How far", "where a function begins");
        foreach (var e in catalog.Entries(f))
        {
            var n = Node(f, e.Kind, e.Member, e.Type);
            look = catalog.Look(f, n);
            Check(look.Title == e.Title && look.Id == e.Id && look.Icon == e.Icon && look.Family == e.Family && look.Group == e.Category && look.Doc == e.Doc && e.Icon.Length > 0, $"{e.Title} is what it was offered as");
            Check(look.Inputs.Concat(look.Outputs).Select(s => (s.Name, s.IsRun, s.Type)).SequenceEqual(catalog.Pins(f, n).Select(p => (p.Name, p.Exec, p.Type))) &&
                  look.Inputs.Concat(look.Outputs).All(s => s.Title.Length > 0 && !s.Title.Contains('{')), $"{e.Title} has the sockets the compiler reads");
        }
        Check(catalog.Beginnings().Single(b => b.Name == "run").IsThere && catalog.Beginnings().Single(b => b.Name == "hit") is { Kind: FunctionKind.Handler, IsThere: false }, "what a graph can begin with");
    }

    /// <summary>What is offered at the end of a wire goes there, and compiles with it.</summary>
    void OffersAtAWireTest()
    {
        var g = Graph(("speed", "float"), ("at", "Point"), ("note", world.Text), ("all", "floats"), ("open", "bool"));
        g.Functions.Add(new() { Name = "mine", Params = [new("x", "float")] });
        g.Functions[0].Put("entry");
        var f = Hook(g, out var start);
        var catalog = new Catalog(world.Api, g);
        List<Entry> At(Node n, string pin, bool fromOutput) => catalog.Entries(f, new(n.Id, pin), fromOutput);
        Entry? Of(List<Entry> all, string kind, string member = "") => all.Where(e => e.Kind == kind && (member.Length == 0 || e.Member == member)).Select(e => (Entry?)e).FirstOrDefault();

        var fromRun = At(start, "then", true);
        Check(fromRun[0].Origin == NodeOrigin.Graph && Of(fromRun, "flow.branch") is { Pin: "in" } && Of(fromRun, "math.add") == null && fromRun.All(e => e.Suits == Suits.Well), "the run goes on to what runs");
        Check(Of(At(Node(f, "return"), "in", false), "flow.for") is { Pin: "then" }, "and comes from what goes on");

        var number = At(Node(f, "var.get", "speed"), "value", true);
        Check(Of(number, "var.set", "speed") is { Pin: "value", Suits: Suits.Well } && Of(number, "graph.call", "mine") is { Pin: "x" } && Of(number, "math.dot") == null &&
              Of(number, "flow.for") is { Pin: "from", Suits: Suits.Converted } && Of(number, "text.join") is { Suits: Suits.Anyhow } && Of(number, "list.add") is { Pin: "item", Type: "floats" }, "a number");
        Check(number.Select(e => e.Suits).SequenceEqual(number.Select(e => e.Suits).Order()) && number[0].Origin == NodeOrigin.Graph, "the best first");
        var point = At(Node(f, "var.get", "at"), "value", true);
        Check(Of(point, "math.add") is { Pin: "a", Type: "" } && Of(point, "break") is { Type: "Point" } && Of(point, "math.sin") == null && Of(point, "call", "keep") == null, "a point");
        var list = At(Node(f, "var.get", "all"), "value", true);
        Check(Of(list, "flow.for_each") is { Pin: "list" } && Of(list, "math.add") == null && Of(list, "var.set", "speed") == null, "a list");
        var self = At(Node(f, "self"), "value", true);
        Check(Of(self, "component.set", "Lamp.Energy") is { Pin: "of" } && Of(self, "call", "Night.play_thunder") is { Pin: "self" } && Of(self, "math.add") == null && Of(self, "compare.eq") != null, "a thing");
        var toPoint = At(Node(f, "var.set", "at"), "value", false);
        Check(Of(toPoint, "math.add") is { Pin: "value", Type: "Point" } && Of(toPoint, "make") is { Type: "Point" } && Of(toPoint, "literal") == null, "into a point");

        // Each of them, put there.
        int tried = 0;
        foreach (var v in g.Variables)
            foreach (bool fromOutput in new[] { true, false })
            {
                var with = GraphFile.Parse(g.Write());
                var h = with.Functions[1];
                h.Nodes.RemoveAll(n => n.Kind != "entry");
                var begin = h.Nodes[0];
                var one = Node(h, fromOutput ? "var.get" : "var.set", v.Name);
                foreach (var e in new Catalog(world.Api, with).Entries(h, new(one.Id, "value"), fromOutput))
                {
                    var other = e.Make(h, 0, 0);
                    h.Nodes.Add(other);
                    h.Links.Clear();
                    if (fromOutput) h.Link(one, "value", other, e.Pin);
                    else h.Link(other, e.Pin, one, "value");
                    var cat = new Catalog(world.Api, with);
                    var last = fromOutput ? other : one;
                    if (cat.IsPure(h, last)) h.Link(last, cat.Pins(h, last).First(p => p.Output).Name, Node(h, "text.join"), "value");
                    var wire = h.Links[0];
                    var used = last;
                    if (cat.IsPure(h, last)) h.Link(h.Nodes[^1], "value", used = Next(h, ref begin, "call", "keep_text"), "text");
                    else h.Links.Add(new(new(begin.Id, "then"), new(last.Id, cat.Pins(h, last).First(p => p.Exec && !p.Output).Name)));
                    var result = GraphCompiler.Compile(with, world.Api);
                    Check(!result.Problems.Concat(result.Warnings).Any(p => p.Wire == wire) && (result.Problems.Count == 0 || e.Kind is "flow.for_each" or "list.at" or "list.add" or "list.remove" or "list.has" or "list.count" or "flow.break"),
                          $"{e.Title} at {v.Name}, {fromOutput}: {Said(result)}");
                    tried++;
                    h.Nodes.RemoveAll(n => n != h.Nodes[0] && n != one);
                    begin = h.Nodes[0];
                }
            }
        Check(tried > 300, $"{tried} of them");
        Check(catalog.Between(f, "float", world.Text) is { Kind: "convert", Pin: "a" } && catalog.Between(f, "Point", "float") == null && catalog.Between(f, "floats", "int") == null, "what goes between");
    }

    void NamesTest()
    {
        Check(GraphNames.Fault("Opening time") == null && GraphNames.Fault("Tür öffnen!") == null && GraphNames.Fault("") != null && GraphNames.Fault("a.b") != null && GraphNames.Fault("a\"b") != null &&
              GraphNames.Fault("Type") != null && GraphNames.Fault("speed", ["Speed"]) != null && GraphNames.Fault("speed", ["Speeds"]) == null, "what may be a name");
        var g = Graph(("type", "int"), ("Graph", "int"), ("a.b", "int"), ("speed", "int"), ("Speed", "int"));
        g.Variables[1].Exported = true;
        g.Messages = [new() { Name = "Opened" }, new() { Name = "opened" }, new() { Name = "x.y" }];
        g.Functions.Add(new() { Name = "do.it" });
        g.Functions.Add(new() { Name = "no.good", Connectable = true });
        foreach (var f in g.Functions) f.Put("entry");
        var result = GraphCompiler.Compile(g, world.Api);
        Check(result.Problems.Count == 3 && new[] { "two messages called Opened", "message x.y", "no.good" }.All(words => result.Problems.Any(p => p.Message.Contains(words) && !p.IsWarning)), Said(result));
        Check(result.Problems.Where(p => p.Subject is { Kind: SubjectKind.Message }).Select(p => p.Subject!.Value.Name).Order().SequenceEqual(["Opened", "x.y"]), "which message it is: " + Said(result));
        // "type" and "Graph" are for the engine to warn of.
        Check(result.Warnings.Count == 3 && new[] { "variable a.b", "speed, Speed", "do.it" }.All(words => result.Warnings.Any(p => p.Message.Contains(words) && p.IsWarning)), string.Join("; ", result.Warnings));
    }

    /// <summary>What a problem says can mend it does.</summary>
    void RepairsTest()
    {
        var g = Graph(("total", "float"));
        var f = Hook(g, out var last);
        var set = Next(f, ref last, "var.set", "total").Set("value", "much");
        var first = Next(f, ref last, "script.set", "Dusk.force").Set("value", 2);
        var second = Next(f, ref last, "script.set", "Night.power").Set("value", 3);
        f.Links.Add(new(new(77, "value"), new(second.Id, "value")));
        f.Nodes.Add(new() { Id = set.Id, Kind = "self" });
        var result = GraphCompiler.Compile(g, world.Api);
        Check(result.Problems.Count == 3 && result.Problems.All(p => p is { IsWarning: false, Repair: not Repair.None }), Said(result));
        for (int round = 0; round < 6; round++)
        {
            result = GraphCompiler.Compile(g, world.Api);
            foreach (var p in result.Problems.Concat(result.Warnings))
            {
                var n = f.Node(p.Node)!;
                if (p.Repair == Repair.TakeOffWire) f.Links.Remove(p.Wire!.Value);
                else if (p.Repair == Repair.GiveNewNumber) f.Nodes.Last(x => x.Id == p.Node).Id = f.NewId();
                else if (p.Repair == Repair.PutBackValue) n.Values.Remove(p.Pin!);
                else if (p.Repair == Repair.UseNewName) n.Member = p.NewName!;
            }
        }
        Check(result.Image != null && result.Warnings.All(w => w.Repair == Repair.None) && first.Member == "Night.power", $"{Said(result)} {string.Join("; ", result.Warnings)}");
    }

    /// <summary>A script's fields and methods, on the graph's own thing and on another, and a message to one.</summary>
    void ScriptsOfTheGameTest()
    {
        var g = Graph(("other", world.Api.Handle));
        var f = Hook(g, out var last);
        World.Power[World.Own] = 4;
        World.Power[3] = 5;
        f.Link(Node(f, "script.get", "Night.power"), "value", Next(f, ref last, "call", "keep"), "x");
        var get = Node(f, "script.get", "Night.power");
        f.Link(Node(f, "var.get", "other"), "value", get, "of");
        f.Link(get, "value", Next(f, ref last, "call", "keep"), "x");
        var set = Next(f, ref last, "script.set", "Dusk.force").Set("value", 6);
        f.Link(set, "value", Next(f, ref last, "call", "keep"), "x");
        var elsewhere = Next(f, ref last, "script.set", "Night.power").Set("value", 7);
        f.Link(Node(f, "var.get", "other"), "value", elsewhere, "of");
        Next(f, ref last, "call", "Night.play_thunder").Set("loudness", 0.5);
        f.Link(Node(f, "var.get", "other"), "value", Next(f, ref last, "call", "Night.play_thunder"), "self");
        Next(f, ref last, "send", "hit").Set("payload", 8);
        f.Link(Node(f, "var.get", "other"), "value", Next(f, ref last, "send", "hit"), "of");
        // A function whose parameter is the graph's own thing unless another is wired.
        Next(f, ref last, "call", "nudge").Set("by", 2);
        f.Link(Node(f, "var.get", "other"), "value", Next(f, ref last, "call", "nudge").Set("by", 1), "thing");
        tried.UnionWith(f.Nodes.Select(n => n.Kind));
        using var on = world.Run(g, i => { ulong three = 3; i.Set("other", &three); });
        Check(string.Join("; ", world.Kept) == "4; 5; 6; thunder 7 0.5; thunder 3 0; hit 7 8; hit 3 0; nudge 7 2; nudge 3 1" && World.Power[World.Own] == 6 && World.Power[3] == 7, string.Join("; ", world.Kept));

        var looks = new Catalog(world.Api, g).Look(f, Node(f, "call", "nudge")).Inputs;
        Check(looks.Single(s => s.Name == "thing") is { IsSelf: true, CanBeSet: false } && looks.Single(s => s.Name == "by") is { IsSelf: false, CanBeSet: true }, "shown as its own thing");

        string Problem(string kind, string member)
        {
            var x = Graph();
            var h = Hook(x, out var at);
            var n = Node(h, kind, member);
            h.Link(at, "then", n, "in");
            return Said(GraphCompiler.Compile(x, world.Api));
        }
        Check(Problem("script.set", "Night.size").Contains("can only be read") && Problem("script.set", "Night.gone").Contains("no script") && Problem("send", "named").Contains("one thing"), "what cannot be done");
        var entries = new Catalog(world.Api, g).Entries(f).ToList();
        Check(entries.Count(e => e.Kind.StartsWith("script.")) == 3 && !entries.Any(e => e.Kind == "call" && (e.Member.Contains("get_") || e.Member.StartsWith("floats.") || e.Member == "send_hit")) &&
              entries.Where(e => e.Kind == "send").Select(e => e.Member).SequenceEqual(["hit"]), "each is offered once");
    }

    void ListsTest()
    {
        World.Lists.Clear();
        World.Lists.Add([1, 2, 3]);
        World.Taken = 0;
        var g = Graph(("all", "floats"), ("seen", "int"));
        var f = Hook(g, out var last);
        Node All() => Node(f, "var.get", "all");
        Node Of(string kind)
        {
            var n = Node(f, kind);
            f.Link(All(), "value", n, "list");
            return n;
        }
        Node Do(string kind)
        {
            var n = Next(f, ref last, kind);
            f.Link(All(), "value", n, "list");
            return n;
        }
        void Keep(Node from, string pin = "value") => f.Link(AsText(f, from, pin), "value", Next(f, ref last, "call", "keep_text"), "text");

        Do("list.add").Set("item", 4);
        Keep(Of("list.count"));
        Keep(Of("list.at").Set("index", 3));
        Keep(Of("list.has").Set("item", 2));
        Keep(Do("list.remove").Set("item", 2));
        Keep(Do("list.remove").Set("item", 2));
        // What the loop adds is not gone over.
        var each = Do("flow.for_each");
        var body = Node(f, "list.add");
        f.Link(All(), "value", body, "list");
        f.Link(each, "item", body, "item");
        f.Link(each, "body", body, "in");
        var told = Node(f, "call", "keep");
        f.Link(body, "then", told, "in");
        f.Link(each, "item", told, "x");
        Keep(each, "index");
        Keep(Of("list.count"));
        static void WithList(GraphInstance on)
        {
            ulong first = 1;
            on.Set("all", &first);
        }
        tried.UnionWith(f.Nodes.Select(n => n.Kind));
        using (world.Run(g, WithList)) { }
        Check(string.Join(" ", world.Kept) == "4 4 true true false 1 3 4 3 6" && World.Taken == 0, $"{string.Join(" ", world.Kept)}, {World.Taken} copies left");

        // Left in the middle, by a way out and by the function's end, and gone through with waits in it.
        foreach (string way in new[] { "flow.break", "return", "flow.next_frame", "nothing" })
        {
            World.Lists.Clear();
            World.Lists.Add(way == "nothing" ? [] : [5, 6, 7]);
            world.Kept.Clear();
            g = Graph(("all", "floats"));
            f = Hook(g, out last);
            each = Do("flow.for_each");
            told = Node(f, "call", "keep");
            f.Link(each, "item", told, "x");
            f.Link(each, "body", told, "in");
            if (way != "nothing") f.Link(told, "then", Node(f, way), "in");
            f.Link(each, "item", Next(f, ref last, "call", "keep"), "x");
            using var on = world.Run(g, WithList);
            // The copy that the loop goes over is held by what waits, and by nothing once it is over.
            Span<bool> held = [false];
            world.Vm.FindHeld([(ulong)World.Lists.Count], held);
            Check(held[0] == (way == "flow.next_frame"), $"{way}: whether a call that waits holds the list");
            for (int i = 0; i < 4; i++) world.Vm.Tick(0);
            world.Vm.FindHeld([(ulong)World.Lists.Count], held);
            Check(!held[0], $"{way}: nothing waits, and nothing is held");
            string wanted = way switch { "flow.break" => "5 5", "return" => "5", "nothing" => "0", _ => "5 6 7 7" };
            Check(string.Join(" ", world.Kept) == wanted && World.Taken == 0, $"{way}: {string.Join(" ", world.Kept)}, {World.Taken} copies left");
        }

        // A variable's list is its own: set, it holds what the other does, and is the same list still.
        World.Lists.Clear();
        World.Lists.AddRange([[1], [2, 3]]);
        world.Kept.Clear();
        g = Graph(("all", "floats"), ("others", "floats"));
        f = Hook(g, out last);
        var set = Next(f, ref last, "var.set", "all");
        f.Link(Node(f, "var.get", "others"), "value", set, "value");
        each = Next(f, ref last, "list.add").Set("item", 4);
        f.Link(set, "value", each, "list");
        using (var on = world.Run(g, on =>
               {
                   WithList(on);
                   ulong second = 2;
                   on.Set("others", &second);
               }))
            Check(World.Get<ulong>(on, "all") == 1 && World.Lists is [[2, 3, 4], [2, 3]], $"a list set: {World.Get<ulong>(on, "all")}, {string.Join(" | ", World.Lists.Select(list => string.Join(" ", list)))}");

        g = Graph();
        f = Hook(g, out last);
        Next(f, ref last, "flow.for_each");
        Check(GraphCompiler.Compile(g, world.Api).Problems is [{ } none] && none.Message.Contains("no list"), "without a list");
        var engineWithout = new Catalog(ApiDescription.Parse("{}"), g);
        Check(!engineWithout.Entries(f).Any(e => e.Kind.StartsWith("list.") || e.Kind == "flow.for_each"), "nor offered where there are none");
    }

    /// <summary>The id of a file is text in a graph's file, with a scheme before it or without, and its bytes in the code.</summary>
    void IdsOfFilesTest()
    {
        var api = ApiDescription.Parse("""
            { "handle": "thing", "functions": [ { "name": "Sound.play", "params": [ { "name": "sound", "type": "FileId", "endings": ["wav", "ogg"] } ] } ], "hooks": [ { "name": "run" } ],
              "types": [ { "name": "thing", "kind": "int", "size": 8, "alignment": 8, "bits": 64 }, { "name": "ulong", "kind": "int", "size": 8, "alignment": 8, "bits": 64 }, { "name": "Uuid", "kind": "record", "size": 16, "alignment": 8, "fields": [ { "name": "A", "type": "ulong", "offset": 0 }, { "name": "B", "type": "ulong", "offset": 8 } ] },
                         { "name": "FileId", "kind": "record", "size": 16, "alignment": 8, "fields": [ { "name": "Uuid", "type": "Uuid", "offset": 0 } ] } ] }
            """);
        const string Id = "0197c0de-1234-7abc-8def-0123456789ab";
        byte[]? Made(JsonNode? sound, out CompileResult made)
        {
            var g = Graph();
            var f = Hook(g, out var last);
            var play = Next(f, ref last, "call", "Sound.play");
            if (sound != null) play.Values["sound"] = sound;
            var look = new Catalog(api, g).Look(f, play).Inputs[1];
            Check(look.CanBeSet && look.Endings.SequenceEqual(["wav", "ogg"]), "which files fit");
            made = GraphCompiler.Compile(g, api);
            return made.Image;
        }
        byte[] bytes = Convert.FromHexString(Id.Replace("-", ""));
        foreach (string text in new[] { "uid://" + Id, Id }) Check(Made(text, out _).AsSpan().IndexOf(bytes) >= 0, text);
        Check(Made("", out _) != null && Made(null, out _) != null, "none");
        Check(Made("door.wav", out var wrong) == null && wrong.Problems is [{ Pin: "sound" } problem] && problem.Message.Contains("not a FileId"), "what is no id");
    }

    /// <summary>What the engine's description says of its fields and files: which are its own, what a handle is of, and a field's own
    /// title.</summary>
    void MarksOfTheEngineTest()
    {
        var api = ApiDescription.Parse("""
            { "handle": "thing", "functions": [ { "name": "Pictures.Load", "params": [], "result": "thing", "result_kind": "Picture" }, { "name": "Pictures.Draw", "params": [ { "name": "picture", "type": "thing" } ] } ],
              "types": [ { "name": "thing", "kind": "int", "size": 8, "alignment": 8, "bits": 64 }, { "name": "int", "kind": "int", "size": 4, "alignment": 4, "bits": 32, "signed": true },
                         { "name": "Paint", "kind": "record", "size": 8, "alignment": 4, "fields": [ { "name": "Coats", "type": "int", "offset": 0 }, { "name": "Drips", "type": "int", "offset": 4, "hidden": true } ] } ],
              "components": [ { "name": "Paint", "type": "Paint" } ],
              "classes": [ { "name": "Shed.Door", "type": "Shed.Door", "script": true, "node": { "group": "Doors", "icon": "doorOpen" },
                             "methods": [ { "name": "Open", "params": [] }, { "name": "get_Strength", "params": [], "result": "int" }, { "name": "get_Mood", "params": [], "result": "int" } ],
                             "fields": [ { "name": "Strength", "type": "int", "node": { "title": "How strong" } }, { "name": "Mood", "type": "int", "node": { "icon": "heart" } } ] } ] }
            """);
        var g = Graph();
        var f = Hook(g, out _);
        var catalog = new Catalog(api, g);
        Check(catalog.Look(f, Node(f, "call", "Pictures.Load")).Outputs.Single(s => s.Name == "value").Kind == "Picture", "what a function gives a handle of");
        var entries = catalog.Entries(f).ToList();
        Check(entries.Where(e => e.Kind == "component.get").Select(e => e.Title).SequenceEqual(["Coats"]), "none for what is the engine's own");
        string scripts = string.Join(", ", entries.Where(e => e.Origin == NodeOrigin.Script).Select(e => $"{e.Title} ({e.Category}, {e.Icon})"));
        Check(scripts == "Door.Open (Doors, doorOpen), How strong (Doors, doorOpen), Door.Mood (Doors, heart)", scripts);
        var ends = catalog.Entries(f, new(Node(f, "self").Id, "value"), true).Select(e => e.Title).ToList();
        Check(ends.IndexOf("Door.Open") is >= 0 and var own && own < ends.IndexOf("Draw") && ends.IndexOf("Paint coats") < ends.IndexOf("Draw"), "first what is of the thing: " + string.Join(", ", ends));
    }

    void NamesInWordsTest()
    {
        foreach (var (name, words) in new[]
        {
            ("PlayOneShot", "Play one shot"), ("play_one_shot", "Play one shot"), ("Sound.PlayOneShot", "Play one shot"), ("SetFPS", "Set FPS"), ("PathsAFrame", "Paths a frame"), ("OffsetX", "Offset X"),
            ("JointA", "Joint A"), ("Ev100", "Ev 100"), ("AHand", "A hand"),
        })
            Check(Catalog.InWords(name) == words, $"{name}: {Catalog.InWords(name)}");
        var api = ApiDescription.Parse("""{ "events": [ { "name": "LayerCame" }, { "name": "Fluxion.Animator.StateEntered" }, { "name": "Animator.IKPass" }, { "name": "Knocked", "node": { "title": "Has knocked" } } ] }""");
        string titles = string.Join(", ", new Catalog(api, Graph()).Beginnings().Select(b => b.Title));
        Check(titles == "Layer came, Animator state entered, Animator IK pass, Has knocked", titles);
    }

    /// <summary>Many graphs at once with one description, each the same as alone.</summary>
    void OnManyThreadsTest()
    {
        const int Graphs = 200;
        var api = ApiDescription.Parse("""
            { "handle": "ulong", "functions": [ { "name": "keep", "params": [ { "name": "x", "type": "float" } ] } ], "hooks": [ { "name": "run" } ],
              "nodes": [ { "kind": "engine.half", "of": ["float"], "in": [ { "name": "a" } ], "out": [ { "name": "value" } ], "is": "a / 2" } ] }
            """);
        GraphFile Made(int seed)
        {
            var g = Graph(("v", "float"));
            var f = Hook(g, out var last);
            for (int i = 0; i < 10 + seed % 7; i++) f.Link(Node(f, "engine.half").Set("a", seed + i), "value", Next(f, ref last, "call", "keep"), "x");
            return g;
        }
        var images = new byte[Graphs][];
        System.Threading.Tasks.Parallel.For(0, Graphs, i => images[i] = GraphCompiler.Compile(Made(i), api).Image!);
        Check(Enumerable.Range(0, Graphs).All(i => images[i].AsSpan().SequenceEqual(GraphCompiler.Compile(Made(i), api).Image)), "the same as one after another");
    }
}
