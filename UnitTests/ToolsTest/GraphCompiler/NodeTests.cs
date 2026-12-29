// SPDX-License-Identifier: MIT OR Apache-2.0
// The kinds of nodes as rows: what each comes to when it runs, those that choose
// where the run goes, rows and writers of a plugin's, what is wrong with a row
// told, and what the engine's marks make of its functions.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Fluxion.Graph;
using Fluxion.Graph.Compiler;
using Fluxion.Reflect;
using Fluxion.Scripting;

sealed unsafe partial class SoundTests
{
    /// <summary>The kinds that were compiled and run by the tests here.</summary>
    readonly HashSet<string> tried = [];

    /// <summary>A kind, the type it works in, what its inputs are given, and what comes of it as text.</summary>
    static readonly string[] Values =
    [
        "math.add float a=1.5 b=2 = 3.5", "math.add int a=1.5 b=2 = 3", "math.add Point a=[1,2] b=[3,4] = (4,_6)", "math.sub double a=0.1 b=0.2 = -0.1",
        "math.mul long a=5000000000 b=3 = 15000000000", "math.mul Point a=[1,2] b=[3,4] = (3,_8)", "math.div float a=1 b=4 = 0.25", "math.div int a=7 b=2 = 3",
        "math.min byte a=200 b=9 = 9", "math.min Point a=[1,5] b=[3,4] = (1,_4)", "math.max float a=1 b=4 = 4", "math.max ulong a=1 b=18446744073709551615 = 18446744073709551615",
        "math.mod int a=-7 b=3 = -1", "math.mod float a=5.5 b=2 = 1.5", "math.neg float a=2 = -2", "math.neg Point a=[1,-2] = (-1,_2)", "math.abs int a=-3 = 3", "math.abs Point a=[1,-2] = (1,_2)",
        "math.sqrt float a=16 = 4", "math.floor float a=-1.5 = -2", "math.floor int a=5 = 5", "math.ceil float a=1.2 = 2", "math.round float a=2.5 = 3", "math.round double a=-2.4 = -2",
        "math.round int a=5 = 5", "math.scale float a=3 b=0.5 = 1.5", "math.scale int a=10 b=0.5 = 5", "math.scale double a=1 b=0.1 = 0.1", "math.scale Point a=[1,2] b=2 = (2,_4)",
        "math.dot Point a=[1,2] b=[3,4] = 11", "math.length Point a=[3,4] = 5", "math.length float a=-3 = 3", "math.length double a=-0.1 = 0.1",
        "math.distance Point a=[1,1] b=[4,5] = 5", "math.distance float a=1 b=-2 = 3", "math.normalize Point a=[0,5] = (0,_1)", "math.normalize Point a=[0,0] = (0,_0)",
        "math.sign float a=-0.5 = -1", "math.sign float a=0 = 0", "math.sign ulong a=18446744073709551615 = 1", "math.sign sbyte a=-3 = -1", "math.sign Point a=[2,-3] = (1,_-1)",
        "math.lerp float a=2 b=4 t=0.25 = 2.5", "math.lerp Point a=[0,2] b=[2,4] t=0.5 = (1,_3)", "math.lerp double a=0 b=1 t=0.1 = 0.1",
        "math.clamp int value=9 low=1 high=5 = 5", "math.clamp float value=-9 low=1 high=5 = 1", "math.clamp Point value=[3,9] low=[4,4] high=[8,8] = (4,_8)",
        "math.wrap float value=7 low=1 high=5 = 3", "math.wrap float value=-1 low=0 high=5 = 4", "math.wrap float value=3 low=2 high=2 = 2", "math.wrap float value=7 low=5 high=1 = 3",
        "math.remap float value=5 from_low=0 from_high=10 to_low=100 to_high=200 = 150", "math.remap float value=5 from_low=3 from_high=3 to_low=7 to_high=9 = 7",
        "math.move_towards float value=1 to=5 step=1.5 = 2.5", "math.move_towards float value=1 to=0.5 step=1.5 = 0.5", "math.move_towards Point value=[0,0] to=[6,8] step=5 = (3,_4)",
        "math.move_towards Point value=[1,1] to=[1,1] step=0 = (1,_1)",
        "math.smooth_step float value=0.5 low=0 high=2 = 0.15625", "math.smooth_step float value=9 low=0 high=2 = 1", "math.smooth_step float value=1 low=2 high=2 = 0", "math.smooth_step float value=2 low=2 high=2 = 1",
        "math.pow float a=3 b=2 = 9", "math.exp double a=0 = 1", "math.log double a=1 = 0",
        "angle.sin double angle=0.5 = 0.479425538604203", "angle.cos float angle=0 = 1", "angle.tan double angle=0.5 = 0.5463024898437905", "angle.asin float sine=0 = 0", "angle.asin double sine=7 = 1.5707963267948966",
        "angle.acos float cosine=1 = 0", "angle.atan float tangent=0 = 0", "angle.of double x=0 y=2 = 1.5707963267948966", "angle.difference float from=0.5 to=0.25 = -0.25",
        "angle.difference double from=0.25 to=6.283185307179586 = -0.25", "angle.to_degrees double radians=3.141592653589793 = 180", "angle.to_radians double degrees=180 = 3.141592653589793",
        "compare.eq float a=1 b=1 = true", "compare.eq Byte1 a=Many b=Many = true", "compare.eq Point a=[1,2] b=[1,3] = false", "compare.ne Point a=[1,2] b=[1,3] = true", "compare.eq text a=door b=door = true",
        "compare.ne text a=door b=doors = true", "compare.eq bool a=true b=false = false", "compare.ne int a=1 b=2 = true", "compare.lt ulong a=1 b=18446744073709551615 = true", "compare.le int a=2 b=2 = true",
        "compare.gt float a=1 b=2 = false", "compare.ge double a=2 b=2 = true", "compare.between int value=5 low=1 high=5 = true", "compare.between float value=5.5 low=1 high=5 = false",
        "compare.near float a=1 b=1.005 = true", "compare.near Point a=[0,0] b=[3,4] within=4.9 = false",
        "logic.and _ a=true b=false = false", "logic.or _ a=true b=false = true", "logic.xor _ a=true b=true = false", "logic.not _ a=false = true",
        "logic.pick text condition=true yes=door no=wall = door", "logic.pick Point condition=false yes=[1,2] no=[3,4] = (3,_4)", "logic.pick Byte1 condition=true yes=One no=None = One",
        "thing.there _ of=3 = true", "literal float value=2.5 = 2.5", "literal Short2 value=High = High", "literal text value=door = door",
        "convert int a=2.75 = 2", "convert text a=2.75 = 2.75", "convert bool a=3 = true",
    ];

    /// <summary>Each row that gives a value, with its inputs set on it and with its inputs brought by wires.</summary>
    void EachValueTest()
    {
        var wrong = new List<string>();
        foreach (string line in Values)
        {
            var words = line.Split(' ');
            int end = Array.IndexOf(words, "=");
            string type = words[1] == "_" ? "" : TypeCalled(words[1]);
            var given = words[2..end].Select(w => w.Split('=')).Select(w => (Pin: w[0], Value: JsonOf(w[1]))).ToList();
            string want = words[end + 1].Replace('_', ' ');
            string set = ValueOf(words[0], type, given, false), wired = ValueOf(words[0], type, given, true);
            if (set != want || wired != want) wrong.Add($"{line}: {set} and by wires {wired}");
        }
        Check(wrong.Count == 0, string.Join("; ", wrong));
    }

    /// <summary>A type by the name C# has for it, as the engine calls it.</summary>
    string TypeCalled(string name) => name == "text" ? world.Text : world.Api.Type(name) != null ? name : throw new Exception("no type " + name);

    static JsonNode JsonOf(string written)
    {
        try { return JsonNode.Parse(written)!; }
        catch (JsonException) { return JsonValue.Create(written); }
    }

    string ValueOf(string kind, string type, List<(string Pin, JsonNode Value)> given, bool byWires)
    {
        var g = Graph();
        var f = Hook(g, out var last);
        var n = Node(f, kind, type: type);
        var catalog = new Catalog(world.Api, g);
        foreach (var (pin, value) in given)
        {
            if (!byWires || kind is "literal")
            {
                n.Set(pin, value.DeepClone());
                continue;
            }
            string of = catalog.FindPin(f, n, pin, false)!.Value.Type;
            if (of.Length == 0 || of == world.Api.Float && type == world.Api.Double) of = type == world.Api.Double ? type : world.Api.Float;
            g.Variables.Add(new() { Name = pin, Type = of, Default = value.DeepClone() });
            f.Link(Node(f, "var.get", pin), "value", n, pin);
        }
        if (byWires && kind is not ("literal" or "convert")) n.Type = "";
        f.Link(AsText(f, n, catalog.Pins(f, n).First(p => p.Output).Name), "value", Next(f, ref last, "call", "keep_text"), "text");
        return DoneBy(g).Single();
    }

    Node AsText(Function f, Node n, string pin = "value")
    {
        var text = Node(f, "convert", type: world.Text);
        f.Link(n, pin, text, "a");
        return text;
    }

    /// <summary>What a graph's "run" keeps, called so many times on one thing with a tick after each.</summary>
    List<string> DoneBy(GraphFile g, int times = 1, double seconds = 0, NodeSet? nodes = null, ApiDescription? api = null)
    {
        foreach (var n in g.Functions.SelectMany(f => f.Nodes)) tried.Add(n.Kind);
        var compiled = GraphCompiler.Compile(GraphFile.Parse(g.Write()), api ?? world.Api, nodes: nodes);
        Check(compiled.Image != null, $"{g.Functions[0].Nodes.Last().Kind} compiles: {Said(compiled)}");
        using var on = world.Vm.CreateInstance(world.Load(compiled.Image!), World.Own);
        world.Kept.Clear();
        for (int i = 0; i < times; i++)
        {
            RunOf(on);
            world.Vm.Tick(seconds);
        }
        return [.. world.Kept];
    }

    void RunOf(GraphInstance on)
    {
        var status = world.Host.CallHook(on.Module, world.RunHook, (void*)on.Pointer);
        Check(status == ScriptingStatus.Ok, "run: " + string.Join("; ", world.Host.Diagnostics(on.Module).Select(d => d.Message)));
    }

    /// <summary>A node on a way that keeps this word.</summary>
    static Node Word(Function f, Node from, string pin, string word)
    {
        var keep = Node(f, "call", "keep_text").Set("text", word);
        f.Link(from, pin, keep, "in");
        return keep;
    }

    string Done(GraphFile g, int times = 1, double seconds = 0) => string.Join(" ", DoneBy(g, times, seconds));

    // ------------------------------------------------------------------ where the run goes

    void ChooseTest()
    {
        string By(string type, JsonNode value, JsonArray? cases, params string[] ways)
        {
            var g = Graph();
            var f = Hook(g, out var last);
            var choose = Next(f, ref last, "flow.choose");
            choose.Type = type;
            choose.Set("value", value);
            if (cases != null) choose.Set("cases", cases);
            foreach (string way in ways) Word(f, choose, way, way);
            return Done(g);
        }
        Check(By("Byte1", "One", null, "None", "One", "Many", "else") == "One" && By("Byte1", 77, null, "None", "One", "Many", "else") == "else", "by an enum's names");
        Check(By("Byte1", "Many", ["Many"], "Many", "else") == "Many" && By("Byte1", "One", ["Many"], "Many", "else") == "else", "by some of them");
        Check(By("int", 7, [1, "7"], "1", "7", "else") == "7" && By("int", 8, [1, 7], "1", "7", "else") == "else", "by a number");
        Check(By(world.Text, "door", ["wall", "door"], "wall", "door", "else") == "door" && By(world.Text, "Door", ["wall", "door"], "wall", "door") == "", "by a text");

        // By what is wired to it, its pins are the enum's, one after another.
        var g = Graph(("mood", "SByte1"));
        var f = Hook(g, out var last);
        var choose = Next(f, ref last, "flow.choose");
        f.Link(Node(f, "var.get", "mood"), "value", choose, "value");
        var catalog = new Catalog(world.Api, g);
        Check(string.Join(" ", catalog.Pins(f, choose).Where(p => p.Output).Select(p => p.Name)) == string.Join(" ", world.Api.Type("SByte1")!.Members.Select(m => m.Name)) + " else", "a way for each name");
        choose.Set("cases", new JsonArray("Up", "Sideways"));
        Check(Said(GraphCompiler.Compile(g, world.Api)).Contains("\"Sideways\" is not a SByte1"), "a name that is gone");
        choose.Set("cases", new JsonArray("Up", "Up"));
        Check(Said(GraphCompiler.Compile(g, world.Api)).Contains("two ways for Up"), "one case twice");
    }

    void LeavingLoopsTest()
    {
        // for 0..9: a sequence within the loop, whose first way leaves at 5 and skips the odd ones: 0 2 4, each with its second way.
        var g = Graph();
        var f = Hook(g, out var last);
        var loop = Next(f, ref last, "flow.for").Set("from", 0).Set("to", 10);
        Node Asked(string kind, object pin, int number, Node from, string way)
        {
            var is_ = Node(f, kind).Set("b", number);
            f.Link(loop, "index", is_, "a");
            var branch = Node(f, "flow.branch");
            f.Link(is_, "value", branch, "condition");
            f.Link(from, way, branch, "in");
            return branch;
        }
        var steps = Node(f, "flow.sequence");
        f.Link(loop, "body", steps, "in");
        var ends = Asked("compare.eq", "a", 5, steps, "0");
        f.Link(ends, "true", Node(f, "flow.break"), "in");
        var half = Node(f, "math.mod").Set("b", 2);
        f.Link(loop, "index", half, "a");
        var odd = Node(f, "compare.eq").Set("b", 1);
        f.Link(half, "value", odd, "a");
        var skips = Node(f, "flow.branch");
        f.Link(odd, "value", skips, "condition");
        f.Link(ends, "false", skips, "in");
        f.Link(skips, "true", Node(f, "flow.continue"), "in");
        var keep = Node(f, "call", "keep");
        f.Link(loop, "index", keep, "x");
        f.Link(steps, "1", keep, "in");
        Word(f, loop, "then", "end");
        Check(Done(g) == "0 2 4 end", "left, and turned: " + string.Join(" ", world.Kept));

        // One within the other: the inner one only is left; the outer goes on for ever until it is left itself.
        g = Graph(("count", "int"));
        f = Hook(g, out last);
        var outer = Next(f, ref last, "flow.while").Set("condition", true);
        var both = Node(f, "flow.sequence").Set("x", 0);
        both.Member = "3";
        f.Link(outer, "body", both, "in");
        var inner = Node(f, "flow.while").Set("condition", true);
        f.Link(both, "0", inner, "in");
        f.Link(inner, "body", Node(f, "flow.break"), "in");
        var more = Node(f, "var.set", "count");
        var sum = Node(f, "math.add").Set("b", 1);
        f.Link(Node(f, "var.get", "count"), "value", sum, "a");
        f.Link(sum, "value", more, "value");
        f.Link(both, "1", more, "in");
        var enough = Node(f, "compare.ge").Set("b", 3);
        f.Link(Node(f, "var.get", "count"), "value", enough, "a");
        var leaves = Node(f, "flow.branch");
        f.Link(enough, "value", leaves, "condition");
        f.Link(both, "2", leaves, "in");
        var leave = Node(f, "flow.break");
        f.Link(leaves, "true", leave, "in");
        Word(f, outer, "then", "out");
        var compiled = GraphCompiler.Compile(g, world.Api);
        Check(Done(g) == "out" && compiled.Warnings.Count == 0, "the loop it is in: " + string.Join("; ", compiled.Warnings));

        // Without the outer one's, that never ends, and the inner one's does not make it.
        f.Links.RemoveAll(l => l.To.Node == leave.Id);
        compiled = GraphCompiler.Compile(g, world.Api);
        Check(compiled.Warnings.Any(w => w.Node == outer.Id && w.Message.Contains("never ends")), "a loop left by another's: " + string.Join("; ", compiled.Warnings));

        g = Graph();
        f = Hook(g, out last);
        _ = Next(f, ref last, "flow.break");
        Check(Said(GraphCompiler.Compile(g, world.Api)) == "run, node 2: it is in no loop", "in no loop");
    }

    void KeepingTest()
    {
        // Once, and again after a reset, which the third way of a "one after another" is.
        var g = Graph();
        var f = Hook(g, out var last);
        var turn = Next(f, ref last, "flow.in_turn");
        turn.Member = "3";
        var once = Node(f, "flow.once");
        f.Link(turn, "0", once, "in");
        f.Link(turn, "1", once, "in");
        f.Link(turn, "2", once, "reset");
        Word(f, once, "then", "first");
        Word(f, once, "otherwise", "later");
        Check(Done(g, 7) == "first later first later first", "once, and one after another: " + string.Join(" ", world.Kept));

        // One after another begun again.
        g = Graph(("reset", "bool"));
        f = Hook(g, out last);
        var branch = Next(f, ref last, "flow.branch");
        f.Link(Node(f, "var.get", "reset"), "value", branch, "condition");
        turn = Node(f, "flow.in_turn");
        f.Link(branch, "true", turn, "reset");
        f.Link(branch, "false", turn, "in");
        Word(f, turn, "0", "a");
        Word(f, turn, "1", "b");
        tried.Add("flow.in_turn");
        byte[] image = GraphCompiler.Compile(g, world.Api).Image!;
        ulong module = world.Load(image);
        using var on = world.Vm.CreateInstance(module, World.Own);
        world.Kept.Clear();
        void Turned(bool isReset)
        {
            on.Set("reset", &isReset);
            RunOf(on);
        }
        Turned(false);
        Turned(true);
        Turned(false);
        Check(string.Join(" ", world.Kept) == "a a", "from the first way again: " + string.Join(" ", world.Kept));
        // Over a reload it goes on where it was, though the graph has another variable before it.
        g.Variables.Insert(0, new() { Name = "more", Type = "long" });
        Check(world.Host.Reload(module, GraphCompiler.Compile(g, world.Api).Image!) == ScriptingStatus.Ok, "reloads");
        Turned(false);
        Check(string.Join(" ", world.Kept) == "a a b", "and over a reload: " + string.Join(" ", world.Kept));
        fixed (byte* p = image)
        {
            var header = (ImageHeader*)p;
            Check(header->Variables.Count == 2, "it keeps one");
        }
    }

    void EveryTest()
    {
        var g = Graph();
        var f = Hook(g, out var last);
        var every = Next(f, ref last, "flow.every").Set("seconds", 0.5);
        Word(f, every, "then", "x");
        Word(f, every, "otherwise", "-");
        Check(Done(g, 9, 0.25) == "x - x - x - x - x", "each half a second: " + string.Join(" ", world.Kept));
        // Later than it was due, it makes up for it; a turn missed as a whole it does not.
        Check(Done(g, 7, 0.375) == "x - x x x - x", "late by a little each time: " + string.Join(" ", world.Kept));
        Check(Done(g, 3, 5) == "x x x", "seldom asked");
        every.Values.Remove("seconds");
        Check(Done(g, 5, 0.5) == "x - x - x", "each second, when nothing is set");

        g = Graph();
        f = Hook(g, out last);
        var turn = Next(f, ref last, "flow.in_turn");
        every = Node(f, "flow.every").Set("seconds", 100);
        f.Link(turn, "0", every, "in");
        f.Link(turn, "1", every, "reset");
        Word(f, every, "then", "x");
        Check(Done(g, 5, 1) == "x x x", "reset: " + string.Join(" ", world.Kept));
    }

    void ChanceTest()
    {
        const int Times = 600;
        var g = Graph();
        var f = Hook(g, out var last);
        var any = Next(f, ref last, "flow.at_random");
        any.Member = "3";
        for (int i = 0; i < 3; i++) Word(f, any, i.ToString(), i.ToString());
        world.Vm.Seed = 5;
        var kept = DoneBy(g, Times);
        Check(kept.Count == Times && kept.GroupBy(k => k).All(way => way.Count() is > 140 and < 260) && kept.Distinct().Count() == 3, "each way about as often");
        world.Vm.Seed = 5;
        Check(kept.SequenceEqual(DoneBy(g, Times)), "the same after the same seed");

        g = Graph();
        f = Hook(g, out last);
        var number = Next(f, ref last, "random.whole").Set("from", 3).Set("to", 5);
        var real = Next(f, ref last, "random.number").Set("from", -2).Set("to", 2);
        // Read twice, it is the same number.
        for (int i = 0; i < 2; i++) f.Link(AsText(f, number), "value", Next(f, ref last, "call", "keep_text"), "text");
        f.Link(AsText(f, real), "value", Next(f, ref last, "call", "keep_text"), "text");
        kept = DoneBy(g, Times);
        var numbers = Enumerable.Range(0, Times).Select(i => (First: int.Parse(kept[3 * i]), Second: int.Parse(kept[3 * i + 1]), Real: float.Parse(kept[3 * i + 2], CultureInfo.InvariantCulture))).ToList();
        Check(numbers.All(n => n.First == n.Second && n.Real is >= -2 and < 2) && numbers.Select(n => n.First).Distinct().Order().SequenceEqual([3, 4, 5]), "from 3 to 5, each once worked out");
        number.Set("from", 5).Set("to", 3);
        Check(DoneBy(g, 200).Where((_, i) => i % 3 == 0).Distinct().Order().SequenceEqual(["3", "4", "5"]), "from the larger one: " + string.Join(" ", world.Kept.Where((_, i) => i % 3 == 0).Distinct()));
        Check(numbers.Max(n => n.Real) > 1.8 && numbers.Min(n => n.Real) < -1.8, "from the one to the other");
    }

    void IsThereTest()
    {
        var g = Graph(("who", world.Api.Handle));
        var f = Hook(g, out var last);
        var there = Node(f, "thing.there");
        f.Link(Node(f, "var.get", "who"), "value", there, "of");
        f.Link(AsText(f, there), "value", Next(f, ref last, "call", "keep_text"), "text");
        f.Link(AsText(f, Node(f, "thing.there")), "value", Next(f, ref last, "call", "keep_text"), "text");
        var on = new List<string>();
        foreach (ulong gone in new ulong[] { 3, World.Own })
        {
            world.Vm.IsThere = thing => thing != gone;
            foreach (ulong who in new ulong[] { 0, 3 })
            {
                g.Variable("who")!.Default = who;
                on.Add(Done(g));
            }
        }
        world.Vm.IsThere = null;
        Check(on.SequenceEqual(["false true", "false true", "false false", "true false"]), string.Join(", ", on));
    }

    void JoinTextsTest()
    {
        var g = GraphOf(("time", "float", 1.26), ("name", world.Text, "Ana"), ("mood", "SByte1", "Up"), ("at", "Point", new JsonArray(1, 2.5)));
        var f = Hook(g, out var last);
        var join = Node(f, "text.join").Set("pattern", "{name}: {time:1} s, {{mood}} {mood} {at} {name}{ {word} {number} {nothing}");
        foreach (string pin in new[] { "time", "name", "mood", "at" }) f.Link(Node(f, "var.get", pin), "value", join, pin);
        join.Set("word", "door").Set("number", 12);
        f.Link(join, "value", Next(f, ref last, "call", "keep_text"), "text");
        Check(string.Join(" ", new Catalog(world.Api, g).Pins(f, join).Select(p => p.Name)) == "name time mood at word number nothing value", "a socket for each name, once");
        string said = DoneBy(g).Single();
        Check(said == "Ana: 1.3 s, {mood} Up (1, 2.5) Ana{ door 12 ", said);

        // More pieces than the machine joins at once, none, and only one.
        foreach (int count in new[] { 0, 1, 31, 32, 33, 70 })
        {
            join.Set("pattern", string.Concat(Enumerable.Repeat("a{name}", count)));
            Check(DoneBy(g).Single() == string.Concat(Enumerable.Repeat("aAna", count)), $"{count} names");
        }
        join.Set("pattern", "just {}so {");
        Check(DoneBy(g).Single() == "just {}so {", "no names");
    }

    /// <summary>A call that never ends, as one that writes a score each frame, holds the text it still needs and no more.</summary>
    void TextOfAnEndlessCallTest()
    {
        const int Frames = 20_000, Most = 20 << 20;
        var g = GraphOf(("score", "int", 0), ("shown", world.Text, ""), ("before", world.Text, ""));
        var f = Hook(g, out var last);
        f.Locals.Add(new() { Name = "kept", Type = world.Text });
        var loop = Next(f, ref last, "flow.while").Set("condition", true);
        var more = Node(f, "math.add").Set("b", 1);
        f.Link(Node(f, "var.get", "score"), "value", more, "a");
        var count = Node(f, "var.set", "score");
        f.Link(loop, "body", count, "in");
        f.Link(more, "value", count, "value");
        last = count;
        // The text of the frame before is read after the wait.
        f.Link(Node(f, "local.get", "kept"), "value", Next(f, ref last, "var.set", "before"), "value");
        var join = Node(f, "text.join").Set("pattern", "{score} points");
        f.Link(Node(f, "var.get", "score"), "value", join, "score");
        var keep = Next(f, ref last, "local.set", "kept");
        f.Link(join, "value", keep, "value");
        f.Link(keep, "value", Next(f, ref last, "var.set", "shown"), "value");
        Next(f, ref last, "flow.next_frame");
        using var on = world.Run(g);
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        long before = process.PrivateMemorySize64;
        for (int i = 0; i < Frames; i++) world.Vm.Tick(0.01);
        process.Refresh();
        long grown = process.PrivateMemorySize64 - before;
        Check(World.Get<ReflectStr>(on, "shown").ToString() == $"{Frames + 1} points" && World.Get<ReflectStr>(on, "before").ToString() == $"{Frames} points", "the texts of two frames");
        Check(grown < Most, $"{grown >> 10} KB more after {Frames} frames");
    }

    static GraphFile GraphOf(params (string Name, string Type, JsonNode Default)[] variables) =>
        new() { Name = "test", Variables = [.. variables.Select(v => new Variable { Name = v.Name, Type = v.Type, Default = v.Default })] };

    /// <summary>What a node works in by its wires: the first type it takes, and a float for numbers it does not.</summary>
    void WorkingTypesTest()
    {
        string TypeOf(string kind, params string[] wired)
        {
            var g = Graph([.. wired.Select((t, i) => ($"v{i}", t))]);
            var f = Hook(g, out _);
            var n = Node(f, kind);
            var catalog = new Catalog(world.Api, g);
            var pins = catalog.Pins(f, n).Where(p => !p.Output && !p.Exec).ToList();
            for (int i = 0; i < wired.Length; i++) f.Link(Node(f, "var.get", $"v{i}"), "value", n, pins[i].Name);
            return catalog.WorkingType(f, n);
        }
        Check(TypeOf("math.add") == "float" && TypeOf("math.add", "int", "float") == "int" && TypeOf("math.add", "Point") == "Point", "add");
        Check(TypeOf("math.lerp", "int", "double") == "double" && TypeOf("math.lerp", "int", "int") == "float" && TypeOf("math.sqrt", "int") == "float", "what works in fractions only");
        Check(TypeOf("flow.choose") == "int" && TypeOf("flow.choose", "Byte1") == "Byte1" && TypeOf("logic.pick", "bool", world.Text) == world.Text, "choose and pick");
        Check(TypeOf("math.add", world.Text, "int") == "int" && TypeOf("math.add", world.Text) == world.Text, "a text is no number");

        var g = Graph(("name", world.Text));
        var f = Hook(g, out var last);
        var sum = Node(f, "math.add");
        f.Link(Node(f, "var.get", "name"), "value", sum, "a");
        f.Link(sum, "value", Next(f, ref last, "call", "keep"), "x");
        Check(Said(GraphCompiler.Compile(g, world.Api)).Contains($"Add does not work on a {world.Text}"), Said(GraphCompiler.Compile(g, world.Api)));
    }

    // ------------------------------------------------------------------ a plugin's

    const string PluginNodes = """
        { "nodes": [
          { "kind": "test.average", "title": "Average", "group": "Test", "icon": "star", "words": "mean", "common": true, "doc": "Half way.", "of": ["float", "vector"],
            "in": [ { "name": "a" }, { "name": "b" } ], "out": [ { "name": "value" } ], "is": "(a + b) / 2" },
          { "kind": "test.countdown", "title": "Count down", "group": "Test", "writer": "countdown",
            "in": [ { "name": "in", "type": "run" }, { "name": "from", "type": "int", "default": 3 }, { "name": "stop_at", "type": "int", "default": -100 } ],
            "out": [ { "name": "body", "type": "run", "loops": true }, { "name": "number", "type": "int" }, { "name": "then", "type": "run" } ] },
          { "kind": "test.given", "title": "Given", "group": "Test", "writer": "given", "of": ["any"], "in": [ { "name": "x" } ],
            "out": [ { "name": "text", "type": "text" }, { "name": "twice", "type": "double" } ] },
          { "kind": "test.silent", "title": "Silent", "group": "Test", "writer": "silent", "in": [ { "name": "in", "type": "run" } ],
            "out": [ { "name": "then", "type": "run" }, { "name": "never", "type": "int" }, { "name": "room", "type": "int" } ] },
          { "kind": "test.lost", "title": "Lost", "group": "Test", "writer": "nobody", "in": [ { "name": "in", "type": "run" } ] },
          { "kind": "test.wrong", "title": "Wrong", "group": "Test", "writer": "wrong", "settings": [ { "name": "ways", "type": "ways" } ], "in": [ { "name": "in", "type": "run" } ], "out": [ { "name": "then", "type": "run" } ] }
        ] }
        """;

    /// <summary>A loop of a plugin's own, that calls the engine in each turn.</summary>
    sealed class Countdown : INodeWriter
    {
        public string Name => "countdown";

        public IEnumerable<NodeWay> Run(NodeCode code)
        {
            string whole = code.Catalog.Api.Int;
            var (from, stop) = (code.Input("from"), code.Input("stop_at"));
            code.Began();
            var number = code.Room(whole);
            code.Copy(number, from);
            var (head, turn, done) = (new NodeLabel(), new NodeLabel(), new NodeLabel());
            code.Place(head);
            code.JumpUnless(code.WorkOut("number > 0 && number != stop", null, ("number", number), ("stop", stop)), done);
            code.Give("number", code.Call("give", number)!.Value);
            yield return new NodeWay("body", Back: turn, Leave: done);
            code.Place(turn);
            code.Copy(number, code.WorkOut("number - 1", null, ("number", number)));
            code.Jump(head);
            code.Place(done);
            yield return "then";
        }
    }

    sealed class Given : INodeWriter
    {
        public string Name => "given";

        public NodeValue Value(NodeCode code, string output) =>
            output == "text" ? code.WorkOut("text(x)", null, ("x", code.Input("x"))) : code.WorkOut("x * 2", null, ("x", code.Input("x")));
    }

    /// <summary>One that goes past where it would give what it could, and gives a room it put nothing in.</summary>
    sealed class Silent : INodeWriter
    {
        public string Name => "silent";

        public IEnumerable<NodeWay> Run(NodeCode code)
        {
            code.Began();
            code.Give("room", code.Room(code.Catalog.Api.Int));
            var past = new NodeLabel();
            code.JumpIf(code.Constant(code.Catalog.Api.Bool, true), past);
            code.Give("never", code.Constant(code.Catalog.Api.Int, 7));
            code.Place(past);
            yield return "then";
        }
    }

    /// <summary>Every way a writer can be wrong, by the number of ways set on its node.</summary>
    sealed class Wrong : INodeWriter
    {
        public string Name => "wrong";

        public IEnumerable<NodeWay> Run(NodeCode code)
        {
            switch (Catalog.WaysOf(code.Node))
            {
                case 1: throw new ArgumentException("no idea");
                case 2: code.Jump(new()); break;
                case 3: code.Input("nothing"); break;
                case 4: code.WorkOut("1 +", null); break;
                case 5: code.Call("give"); break;
                case 6: yield return new NodeWay("then", Leave: new()); break;
                case 7: yield return "then"; throw code.Problem($"later");
            }
        }
    }

    void PluginNodesTest()
    {
        var nodes = NodeSet.BuiltIn.With(PluginNodes, new Countdown(), new Given(), new Wrong(), new Silent());
        var g = GraphOf(("three", "float", 3));
        var f = Hook(g, out var last);
        var down = Next(f, ref last, "test.countdown").Set("from", 9).Set("stop_at", 0);
        var stop = Node(f, "compare.lt").Set("b", 7);
        f.Link(down, "number", stop, "a");
        var branch = Node(f, "flow.branch");
        f.Link(stop, "value", branch, "condition");
        f.Link(down, "body", branch, "in");
        f.Link(branch, "true", Node(f, "flow.break"), "in");
        var keep = Node(f, "call", "keep");
        f.Link(down, "number", keep, "x");
        f.Link(branch, "false", keep, "in");
        var half = Node(f, "test.average").Set("b", 4);
        f.Link(Node(f, "var.get", "three"), "value", half, "a");
        f.Link(half, "value", Next(f, ref last, "call", "keep"), "x");
        var given = Node(f, "test.given");
        f.Link(half, "value", given, "x");
        f.Link(given, "text", Next(f, ref last, "call", "keep_text"), "text");
        f.Link(given, "twice", Next(f, ref last, "call", "keep"), "x");
        Check(string.Join(" ", DoneBy(g, nodes: nodes)) == "9 8 7 3.5 3.5 7", string.Join(" ", world.Kept));
        down.Values.Clear();
        Check(DoneBy(g, nodes: nodes).Count == 3, "three down, of which none is kept");
        // The frame is where another call's was, whose values lie there still.
        var empty = Graph();
        var h = Hook(empty, out var end);
        var silent = Next(h, ref end, "test.silent");
        h.Link(silent, "never", Next(h, ref end, "call", "keep"), "x");
        h.Link(silent, "room", Next(h, ref end, "call", "keep"), "x");
        Check(string.Join(" ", DoneBy(empty, 2, nodes: nodes)) == "0 0 0 0", "nothing until it is given: " + string.Join(" ", world.Kept));
        var catalog = new Catalog(world.Api, g, nodes);
        Check(catalog.Entries(f).Single(e => e.Kind == "test.average") is { Category: "Test", Title: "Average", Icon: "star", Words: "mean", Common: true, Doc: "Half way." }, "in the palette");
        Check(!NodeSet.BuiltIn.Kinds.Any(k => k.Kind == "test.average") && Said(GraphCompiler.Compile(g, world.Api)).Contains("does not know: test.average"), "the library's own stay as they were");

        // One in place of the library's.
        var other = NodeSet.BuiltIn.With("""{ "nodes": [ { "kind": "math.add", "of": ["number"], "in": [ { "name": "a" }, { "name": "b" } ], "out": [ { "name": "value" } ], "is": "a + b + 100" } ] }""");
        Check(other.Kinds.Count == NodeSet.BuiltIn.Kinds.Count && other.Find("math.add")!.Title == "", "in its place");

        foreach (var (member, says) in new[]
        {
            ("1", "\"wrong\" cannot write its code: no idea"), ("2", "a place it never comes to"), ("3", "it has no input \"nothing\""), ("4", "it ends too soon"), ("5", "give takes 1 values, not 0"),
            ("6", "nowhere to go back to"), ("7", "later"),
        })
        {
            g = Graph();
            f = Hook(g, out last);
            Next(f, ref last, "test.wrong").Member = member;
            Check(Said(GraphCompiler.Compile(g, world.Api, nodes: nodes)) is var said && said.StartsWith("run, node 2: ") && said.Contains(says), said);
        }
        last.Kind = "test.lost";
        Check(Said(GraphCompiler.Compile(g, world.Api, nodes: nodes)).Contains("\"nobody\" is not there"), "a writer that is missing");
    }

    void BrokenRowsTest()
    {
        const string Sockets = "\"in\": [ { \"name\": \"a\" } ], \"out\": [ { \"name\": \"value\" } ]";
        foreach (var (row, says) in new[]
        {
            ("{}", "without a kind"), ("5", "without a kind"), ("{ \"kind\": \"x\" }", "the node x: it is either"),
            ($"{{ \"kind\": \"x\", \"of\": [\"float\"], {Sockets}, \"is\": \"a\", \"writer\": \"w\" }}", "it is either"),
            ($"{{ \"kind\": \"x\", \"of\": [\"flat\"], {Sockets}, \"is\": \"a\" }}", "cannot be \"of\" flat"), ($"{{ \"kind\": \"x\", {Sockets}, \"is\": \"a\" }}", "\"a\" has no type"),
            ($"{{ \"kind\": \"x\", \"of\": [\"float\"], {Sockets}, \"is\": \"a\", \"titel\": \"X\" }}", "\"titel\", which it cannot have"),
            ("{ \"kind\": \"x\", \"in\": [ { \"name\": \"a\", \"type\": \"int\" }, { \"name\": \"a\", \"type\": \"int\" } ], \"writer\": \"w\" }", "two sockets called a"),
            ("{ \"kind\": \"x\", \"in\": [ { \"type\": \"int\" } ], \"writer\": \"w\" }", "a socket has a name"), ("{ \"kind\": \"x\", \"in\": [ { \"each\": \"moon\" } ], \"writer\": \"w\" }", "\"each\" cannot be \"moon\""),
            ("{ \"kind\": \"x\", \"out\": [ { \"name\": \"then\", \"type\": \"run\" } ], \"writer\": \"w\" }", "but not in"), ("{ \"kind\": \"x\", \"for\": \"5\", \"writer\": \"w\" }", "\"for\" cannot be \"5\""),
            ("{ \"kind\": \"x\", \"settings\": [ { \"name\": \"s\", \"type\": \"colour\" } ], \"writer\": \"w\" }", "a setting of the type"),
        })
            Check(FaultOf($"{{ \"nodes\": [ {row} ] }}") is var said && said.Contains(says), $"{row}: {said}");
        Check(FaultOf("{") .StartsWith("not a file of nodes"), "no JSON");
        foreach (var (formula, says) in new[]
        {
            ("", "it is either"), ("a +", "ends too soon"), ("b", "called b"), ("a a", "\"a\" is not expected"), ("(a", "\")\" is missing"), ("a ? 1", "\":\" is missing"), ("sine(a)", "no function sine"),
            ("min(a)", "takes 2 values, not 1"), ("x = a", "\";\" after"), ("a = 1; a", "a is there already"), ("1.2.3", "is no number"), ("a # 2", "\"#\" is not expected"),
            (new string('(', 5000) + "a", "too much lies"), (new string('-', 5000) + "a", "too much lies"), ("a = = 1", "is not expected"),
        })
            Check(FaultOf($"{{ \"nodes\": [ {{ \"kind\": \"x\", \"of\": [\"float\"], {Sockets}, \"is\": \"{formula}\" }} ] }}") is var said && said.Contains(says), $"{formula}: {said}");
    }

    static string FaultOf(string json)
    {
        try { return NodeSet.BuiltIn.With(json).ToString() ?? ""; }
        catch (FormatException e) { return e.Message; }
    }

    /// <summary>The rules of formulas that rows of the library's do not all use.</summary>
    void FormulasTest()
    {
        var wrong = new List<string>();
        foreach (var (formula, want) in new[]
        {
            ("1 + 2 * 3 - 4 / 2", "5"), ("-(2 + 3) * 2", "-10"), ("a * 0.5", "3.5"), ("a / 2", "3"), ("a / 2.0", "3"), ("a / 2.5", "2.8"), ("a % 4", "3"), ("7 % 4", "3"), ("b * a", "17.5"), ("a + b", "9.5"),
            ("p * 2", "(2, 4)"), ("2 * p", "(2, 4)"), ("p / 2", "(0.5, 1)"), ("p / b", "(0.4, 0.8)"), ("p + 1", "(2, 3)"), ("p + b", "(3.5, 4.5)"), ("b - p", "(1.5, 0.5)"), ("sqrt(p * p)", "(1, 2)"),
            ("yes ? 1 : 0.5", "1"), ("yes ? a : 0.5", "7"), ("no ? 1 : b", "2.5"), ("yes ? 1 : b", "1"), ("no ? a / 0 : 5", "5"), ("no && a / 0 == 1", "false"), ("yes || a / 0 == 1", "true"),
            ("yes && no || yes", "true"), ("!(yes && no)", "true"), ("1 < 2 && 2 >= 2", "true"), ("x = a + 1; y = x * x; y - x", "56"), ("int(b)", "2"), ("float(a) / 2", "3.5"), ("text(b)", "2.5"), ("sqrt(a + 9)", "4"),
            ("length(p - p) == 0", "true"), ("pow(2, 10)", "1024"), ("min(a, b)", "2.5"), ("long(a) * 1000000000", "7000000000"), ("double(pi) > 3.14159", "true"), ("sign(-b)", "-1"), ("no ? 1 : yes ? 2 : 3", "2"),
            ("1e3 + 1.5E-1", "1000.15"),
        })
        {
            var nodes = NodeSet.BuiltIn.With($$"""
                { "nodes": [ { "kind": "test.formula", "writer": "formula", "settings": [], "out": [ { "name": "value", "type": "text" } ] } ] }
                """, new Worked(formula));
            var g = GraphOf(("a", "int", 7), ("b", "float", 2.5), ("p", "Point", new JsonArray(1, 2)));
            var f = Hook(g, out var last);
            f.Link(Node(f, "test.formula"), "value", Next(f, ref last, "call", "keep_text"), "text");
            string said = DoneBy(g, nodes: nodes).Single();
            if (said != want) wrong.Add($"{formula}: {said}, not {want}");
        }
        Check(wrong.Count == 0, string.Join("; ", wrong));
    }

    sealed class Worked(string formula) : INodeWriter
    {
        public string Name => "formula";

        public NodeValue Value(NodeCode code, string output)
        {
            var api = code.Catalog.Api;
            return code.WorkOut("text(value)", null, ("value", code.WorkOut(formula, null, ("a", code.Constant(api.Int, 7)), ("b", code.Constant(api.Float, 2.5)),
                ("p", code.Constant("Point", new JsonArray(1, 2))), ("yes", code.Constant(api.Bool, true)), ("no", code.Constant(api.Bool, false)))));
        }
    }

    // ------------------------------------------------------------------ the engine's

    /// <summary>What the engine's own description says of its nodes: marks, names from before, and kinds of its plugins'.</summary>
    void MarksOfTheApiTest()
    {
        var api = ApiDescription.Parse("""
            { "handle": "ulong", "types": [ { "name": "ulong", "kind": "int", "size": 8, "alignment": 8, "bits": 64 } ],
              "functions": [
                { "name": "PlayOneShot", "former": ["PlaySound", "Beep"], "params": [ { "name": "volume", "type": "float" } ],
                  "node": { "title": "Play a sound", "group": "Sound", "icon": "volumeUp", "words": "audio noise", "common": true } },
                { "name": "set_FPS_limit" } ],
              "classes": [ { "name": "Door", "former": ["Gate"], "methods": [ { "name": "SwingOpen", "former": ["Open"], "doc": "Opens it." } ] } ],
              "components": [ { "name": "Light", "type": "Light", "former": ["Lamp"], "node": { "group": "Lights", "icon": "lightbulb" } } ],
              "events": [ { "name": "hit", "former": ["struck"], "node": { "title": "a hit" } } ], "hooks": [ { "name": "run" } ],
              "nodes": [ { "kind": "engine.half", "title": "Half", "group": "Sound", "of": ["float"], "in": [ { "name": "a" } ], "out": [ { "name": "value" } ], "is": "a / 2" } ] }
            """);
        var g = Graph();
        var f = Hook(g, out var last);
        var catalog = new Catalog(api, g);
        var entries = catalog.Entries(f).ToList();
        Check(entries.Single(e => e.Member == "PlayOneShot") is { Title: "Play a sound", Category: "Sound", Icon: "volumeUp", Words: "audio noise", Common: true, Id: "PlayOneShot", Family: "call" }, "a function marked");
        Check(entries.Single(e => e.Member == "Door.SwingOpen") is { Title: "Swing open", Category: "Door", Common: false, Doc: "Opens it." }, "a method without a mark");
        Check(entries.Single(e => e.Member == "set_FPS_limit").Title == "Set FPS limit", entries.Single(e => e.Member == "set_FPS_limit").Title);
        Check(entries.Where(e => e.Member == "Light").All(e => e is { Category: "Lights", Icon: "lightbulb" }) && entries.Any(e => e.Title == "Tell all graphs a hit"), "a component and an event");
        Check(entries.Any(e => e.Kind == "engine.half") && NodeSet.BuiltIn.Find("engine.half") == null, "a kind of the engine's");

        Next(f, ref last, "call", "Beep").Set("volume", 1);
        Next(f, ref last, "call", "Gate.Open");
        Next(f, ref last, "component.add", "Lamp");
        Next(f, ref last, "event.emit", "struck");
        var result = GraphCompiler.Compile(g, api);
        Check(result.Image != null && catalog.Title(f.Nodes[1]) == "Play a sound", Said(result));
        Check(f.Nodes.Skip(1).Select(node => catalog.Look(f, node).Names).SequenceEqual(["PlayOneShot", "Door.SwingOpen", "Light", "hit"]), "an editor is told the names of now");
        string image = System.Text.Encoding.Latin1.GetString(result.Image!);
        Check(new[] { "PlayOneShot", "Door.SwingOpen", "Light", "hit" }.All(image.Contains) && !new[] { "Beep", "Gate", "Lamp", "struck" }.Any(image.Contains), "by the names they have now");

        foreach (var (name, words) in new[] { ("give_text", "Give text"), ("GiveText", "Give text"), ("Sound.playOneShot", "Play one shot"), ("HTTPGet", "HTTP get"), ("move_2d", "Move 2d"), ("x", "X"), ("Move3D", "Move 3D") })
            Check(Catalog.InWords(name) == words, $"{name}: {Catalog.InWords(name)}");
        string fault = "";
        try { ApiDescription.Parse("""{ "nodes": [ { "kind": "x", "writer": "a", "is": "b" } ] }"""); }
        catch (FormatException e) { fault = e.Message; }
        Check(fault.Contains("the node x"), "a broken one is told by its name");
    }

    /// <summary>What the rest of the library's kinds do together, so that each was run here.</summary>
    void OtherKindsTest()
    {
        var g = Graph(("v", "Point"));
        g.Functions.Add(new() { Name = "own", Params = [new("n", "int")], Result = "int" });
        var own = g.Functions[0];
        var start = own.Put("entry");
        var gives = Node(own, "return");
        own.Link(start, "then", gives, "in");
        own.Link(start, "n", gives, "value");
        var f = Hook(g, out var last);
        f.Locals.Add(new() { Name = "l", Type = "float" });
        var make = Node(f, "make", type: "Point").Set("X", 1).Set("Y", 2);
        f.Link(make, "value", Next(f, ref last, "var.set", "v"), "value");
        var part = Node(f, "break", type: "Point");
        f.Link(Node(f, "var.get", "v"), "value", part, "value");
        var through = Node(f, "reroute");
        f.Link(part, "Y", through, "in");
        f.Link(through, "value", Next(f, ref last, "local.set", "l"), "value");
        Next(f, ref last, "flow.reroute");
        f.Link(Node(f, "local.get", "l"), "value", Next(f, ref last, "call", "keep"), "x");
        f.Link(Next(f, ref last, "graph.call", "own").Set("n", 8), "value", Next(f, ref last, "call", "keep"), "x");
        Next(f, ref last, "component.add", "Lamp");
        Next(f, ref last, "component.set", "Lamp.Energy").Set("value", 4);
        f.Link(Node(f, "component.get", "Lamp.Energy"), "value", Next(f, ref last, "call", "keep"), "x");
        f.Link(AsText(f, Node(f, "component.has", "Lamp")), "value", Next(f, ref last, "call", "keep_text"), "text");
        Next(f, ref last, "component.remove", "Lamp");
        f.Link(AsText(f, Node(f, "self")), "value", Next(f, ref last, "call", "keep_text"), "text");
        Next(f, ref last, "event.emit", "hit").Set("payload", 1);
        Next(f, ref last, "flow.next_frame");
        Next(f, ref last, "flow.wait").Set("seconds", 1);
        Next(f, ref last, "flow.wait_until").Set("condition", true);
        Next(f, ref last, "call", "keep_text").Set("text", "waited");
        var heard = Node(f, "event.wait", "hit").Set("seconds", 1);
        f.Link(last, "then", heard, "in");
        Word(f, heard, "late", "late");
        tried.UnionWith(g.Functions.SelectMany(x => x.Nodes).Select(n => n.Kind));
        using var on = world.Run(g);
        for (int i = 0; i < 6; i++) world.Vm.Tick(1);
        Check(string.Join(" ", world.Kept) == $"2 8 4 true {World.Own} waited late", string.Join(" ", world.Kept));

        if (Environment.GetCommandLineArgs().Any(a => a.EndsWith("Test"))) return;
        var missing = NodeSet.BuiltIn.Kinds.Select(k => k.Kind).Except(tried).ToList();
        Check(missing.Count == 0, "kinds no test runs: " + string.Join(", ", missing));
    }
}
