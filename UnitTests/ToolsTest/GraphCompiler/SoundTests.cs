// SPDX-License-Identifier: MIT OR Apache-2.0
// The compiler on graphs a hand, a merge or an accident could make: rings,
// thousands of nodes in a row, broken files, numbers of every size, all that is
// wrong told at once, and graphs put together at random. Nothing may end the
// process, and what compiles must load, run and say what C# says.
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Fluxion.Graph;
using Fluxion.Graph.Compiler;
using Fluxion.Reflect;
using Fluxion.Scripting;

sealed unsafe partial class SoundTests(World world)
{
    int checks;

    /// <summary>Every test by its name; with names given, only those.</summary>
    public static int RunAll(World world, string[] only)
    {
        var tests = new SoundTests(world);
        var wrong = new List<string>();
        foreach (var method in typeof(SoundTests).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
        {
            if (!method.Name.EndsWith("Test") || only.Length > 0 && !only.Contains(method.Name)) continue;
            world.Kept.Clear();
            var watch = Stopwatch.StartNew();
            // One that fails hides none of the others.
            try { method.CreateDelegate<Action>(tests)(); }
            catch (Exception e) { wrong.Add($"{method.Name}: {e.Message}\n{e.StackTrace}"); }
            if (only.Length > 0) Console.WriteLine($"{method.Name}: {watch.ElapsedMilliseconds} ms");
        }
        if (wrong.Count > 0) throw new Exception(string.Join("\n\n", wrong));
        return tests.checks;
    }

    void Check(bool condition, string what)
    {
        checks++;
        if (!condition) throw new Exception("check failed: " + what);
    }

    static Node Node(Function f, string kind, string member = "", string type = "")
    {
        var n = f.Put(kind);
        n.Member = member;
        n.Type = type;
        return n;
    }

    static GraphFile Graph(params (string Name, string Type)[] variables) =>
        new() { Name = "test", Variables = [.. variables.Select(v => new Variable { Name = v.Name, Type = v.Type })] };

    static Function Hook(GraphFile g, out Node start, string name = "run")
    {
        var f = new Function { Name = name, Kind = FunctionKind.Hook };
        g.Functions.Add(f);
        start = f.Put("entry");
        return f;
    }

    /// <summary>A node run after <paramref name="last"/>, which it takes the place of.</summary>
    static Node Next(Function f, ref Node last, string kind, string member = "")
    {
        var n = Node(f, kind, member);
        f.Link(last, "then", n, "in");
        return last = n;
    }

    static string Said(CompileResult result) => string.Join("; ", result.Problems);

    // ------------------------------------------------------------------ rings and long rows

    void RingOfValuesTest()
    {
        var g = Graph(("total", "float"));
        var f = Hook(g, out var last);
        var (a, b) = (Node(f, "math.add"), Node(f, "math.add"));
        f.Link(a, "value", b, "a");
        f.Link(b, "value", a, "a");
        var outside = Node(f, "math.neg");
        f.Link(b, "value", outside, "a");
        f.Link(outside, "value", Next(f, ref last, "var.set", "total"), "value");
        var problems = GraphCompiler.Compile(g, world.Api).Problems;
        Check(problems.Select(p => p.Node).Order().SequenceEqual([a.Id, b.Id]) && problems.All(p => p.Message.Contains("wait for each other")),
              "each node of a ring told, and no other: " + string.Join("; ", problems));

        g = Graph(("total", "float"));
        f = Hook(g, out last);
        var self = Node(f, "reroute");
        f.Link(self, "value", self, "in");
        f.Link(self, "value", Next(f, ref last, "var.set", "total"), "value");
        problems = GraphCompiler.Compile(g, world.Api).Problems;
        Check(problems.Count == 1 && problems[0].Node == self.Id, "a node that waits for itself: " + string.Join("; ", problems));
        var catalog = new Catalog(world.Api, g);
        foreach (var n in f.Nodes) catalog.Pins(f, n);
    }

    /// <summary>On a thread with room for a few hundred calls, so what is built of calls within calls shows.</summary>
    static void OnSmallStack(Action act)
    {
        const int SmallStack = 256 * 1024;
        Exception? thrown = null;
        var thread = new Thread(() =>
        {
            try { act(); }
            catch (Exception e) { thrown = e; }
        }, SmallStack);
        thread.Start();
        thread.Join();
        if (thrown != null) throw new Exception(thrown.Message, thrown);
    }

    const int LongRow = 5000;

    void LongRowOfActionsTest()
    {
        var g = Graph(("total", "int"));
        var f = Hook(g, out var last);
        for (int i = 0; i < LongRow; i++)
        {
            var one = Node(f, "math.add").Set("b", 1);
            f.Link(Node(f, "var.get", "total"), "value", one, "a");
            f.Link(one, "value", Next(f, ref last, "var.set", "total"), "value");
        }
        byte[] image = [];
        OnSmallStack(() => image = GraphCompiler.Compile(g, world.Api).Image!);
        Check(image != null, "a long row compiles");
        Check(World.Get<int>(world.Run(g), "total") == LongRow, "a long row of actions runs to its end");
    }

    void LongRowOfValuesTest()
    {
        var g = Graph(("total", "int"));
        var f = Hook(g, out var last);
        const int Large = 16_777_217;   // The first whole number a float does not hold.
        var value = Node(f, "literal", type: "int").Set("value", Large);
        for (int i = 0; i < LongRow; i++)
        {
            var one = Node(f, "math.add").Set("b", 1);
            f.Link(value, "value", one, "a");
            value = one;
        }
        f.Link(value, "value", Next(f, ref last, "var.set", "total"), "value");
        OnSmallStack(() => Check(GraphCompiler.Compile(g, world.Api).Image != null, "a long row of values compiles"));
        int total = World.Get<int>(world.Run(g), "total");
        Check(total == Large + LongRow, $"a long row of values keeps its type to the end: {total}");
        var catalog = new Catalog(world.Api, g);
        OnSmallStack(() => Check(catalog.OutputType(f, new(value.Id, "value")) == "int", "the catalog says the type of the last"));
    }

    /// <summary>Each way into a sequence's rest makes its code once more: forty in a row would be 2^40 times.</summary>
    void NodesWithinNodesTest()
    {
        var g = Graph();
        var f = Hook(g, out var last);
        var sequence = Node(f, "flow.sequence");
        f.Link(last, "then", sequence, "in");
        for (int i = 0; i < 40; i++)
        {
            var next = Node(f, "flow.sequence");
            f.Link(sequence, "0", next, "in");
            f.Link(sequence, "1", next, "in");
            sequence = next;
        }
        var watch = Stopwatch.StartNew();
        var result = GraphCompiler.Compile(g, world.Api);
        Check(result.Image == null && result.Problems.Any(p => p.Message.Contains("too large")) && watch.ElapsedMilliseconds < 10_000,
              $"code without bounds is refused: {Said(result)}, {watch.ElapsedMilliseconds} ms");
    }

    /// <summary>More values than a call of the VM's may hold is a problem of the graph, not of who loads it.</summary>
    void MoreValuesThanACallHoldsTest()
    {
        const int Rows = 40_000;   // Of 8 bytes each: past the 256 KiB of a call.
        var g = Graph(("total", "double"));
        var f = Hook(g, out var last);
        for (int i = 0; i < Rows; i++) f.Link(Node(f, "var.get", "total"), "value", Next(f, ref last, "var.set", "total"), "value");
        var result = GraphCompiler.Compile(g, world.Api);
        Check(result.Image == null && result.Problems.Count == 1 && result.Problems[0].Message.Contains("function of its own"), "refused: " + Said(result));
    }

    /// <summary>A wire from inside a loop back to where the loop begins is told as what it is; a way round by hand is none.</summary>
    void LoopWithinItselfTest()
    {
        foreach (var (kind, way, fault) in new[] { ("flow.while", "body", true), ("flow.for", "body", true), ("flow.sequence", "0", true), ("flow.sequence", "1", false) })
        {
            var g = Graph(("on", "bool"));
            var f = Hook(g, out var last);
            var loop = Next(f, ref last, kind);
            var inside = Node(f, "call", "give");
            f.Link(loop, way, inside, "in");
            f.Link(inside, "then", loop, "in");
            var result = GraphCompiler.Compile(g, world.Api);
            Check(fault ? result.Problems.Count == 1 && result.Problems[0] is { Repair: Repair.TakeOffWire } p && p.Node == inside.Id : result.Image != null,
                  $"{kind} within itself: {Said(result)}");
        }
    }

    // ------------------------------------------------------------------ what a node gives

    /// <summary>A value read where the node that gives it was not run is empty, whatever the stack held before.</summary>
    void ValueOfANodeNotRunTest()
    {
        var g = Graph(("go", "bool"), ("number", "int"));
        var f = Hook(g, out var start);
        var branch = Node(f, "flow.branch");
        f.Link(start, "then", branch, "in");
        f.Link(Node(f, "var.get", "go"), "value", branch, "condition");
        var (text, number) = (Node(f, "call", "give_text").Set("id", 3), Node(f, "call", "give").Set("x", 5));
        f.Link(branch, "true", text, "in");
        f.Link(text, "then", number, "in");
        var keep = Node(f, "call", "keep_text");
        f.Link(number, "then", keep, "in");
        f.Link(branch, "false", keep, "in");
        f.Link(text, "value", keep, "text");
        var last = keep;
        f.Link(number, "value", Next(f, ref last, "var.set", "number"), "value");

        // Leaves the stack full of a number no pointer and no count is.
        var dirty = Hook(g, out last, "dirty");
        var big = Node(dirty, "convert", type: "long");
        dirty.Link(Node(dirty, "literal", type: "long").Set("value", 0x5151515151515151), "value", big, "a");
        for (int i = 0; i < 20; i++)
        {
            var sum = Node(dirty, "math.add", type: "long").Set("b", 0);
            dirty.Link(big, "value", sum, "a");
            dirty.Link(sum, "value", Next(dirty, ref last, "local.set", "big"), "value");
        }
        dirty.Locals.Add(new() { Name = "big", Type = "long" });

        var on = world.Vm.CreateInstance(world.Load(GraphCompiler.Compile(g, world.Api).Image!));
        world.Host.CallHook(on.Module, world.DirtyHook, (void*)on.Pointer);
        Check(world.Host.CallHook(on.Module, world.RunHook, (void*)on.Pointer) == ScriptingStatus.Ok, "ran without the nodes");
        Check(world.Kept.SequenceEqual([""]) && World.Get<int>(on, "number") == 0, $"empty: \"{world.Kept[0]}\" {World.Get<int>(on, "number")}");
        byte yes = 1;
        on.Set("go", &yes);
        world.Host.CallHook(on.Module, world.RunHook, (void*)on.Pointer);
        Check(world.Kept[^1] == "text 3" && World.Get<int>(on, "number") == 5, "and what they gave once they ran");
    }

    /// <summary>What a set gives is what was set then, though what it was read from has changed since.</summary>
    void ValueThatWasSetTest()
    {
        var g = Graph(("first", "int"), ("later", "int"));
        var f = Hook(g, out var last);
        f.Locals.Add(new() { Name = "here", Type = "int", Default = 3 });
        var set = Next(f, ref last, "var.set", "first");
        f.Link(Node(f, "local.get", "here"), "value", set, "value");
        Next(f, ref last, "local.set", "here").Set("value", 8);
        f.Link(set, "value", Next(f, ref last, "var.set", "later"), "value");
        Check(World.Get<int>(world.Run(g), "later") == 3, "a set's value after its source changed");
    }

    /// <summary>A node fed by what it gave itself: a call, and a loop's end.</summary>
    void NodeFedByItselfTest()
    {
        var g = Graph(("point", "Point"), ("turns", "int"));
        var f = Hook(g, out var last);
        var set = Next(f, ref last, "local.set", "at");
        f.Locals.Add(new() { Name = "at", Type = "Point" });
        f.Link(Node(f, "make", type: "Point").Set("X", 1).Set("Y", 2), "value", set, "value");
        var loop = Next(f, ref last, "flow.for").Set("from", 0).Set("to", 2);
        var turn = Node(f, "call", "turn");
        f.Link(loop, "body", turn, "in");
        f.Link(turn, "value", turn, "point");
        var keep = Next(f, ref last, "var.set", "point");
        f.Link(turn, "value", keep, "value");
        var again = Next(f, ref last, "flow.for").Set("from", -3);
        f.Link(again, "index", again, "to");
        var count = Node(f, "var.set", "turns");
        f.Link(again, "index", count, "value");
        f.Link(again, "body", count, "in");
        var on = world.Run(g);
        var point = World.Get<Point>(on, "point");
        Check(point.X == 0 && point.Y == 0 && World.Get<int>(on, "turns") == -1, $"to the index it had, nought; nothing turned is nothing: {point.X} {point.Y} {World.Get<int>(on, "turns")}");

        // Turned from (1, 2), then twice from itself.
        g = Graph(("point", "Point"));
        f = Hook(g, out var start);
        var first = Node(f, "call", "turn").Set("point", new JsonArray(1, 2));
        f.Link(start, "then", first, "in");
        var rest = Node(f, "call", "turn");
        f.Link(first, "value", rest, "point");
        f.Link(first, "then", rest, "in");
        var store = Node(f, "var.set", "point");
        f.Link(rest, "then", store, "in");
        f.Link(rest, "value", store, "value");
        point = World.Get<Point>(world.Run(g), "point");
        Check(point.X == -1 && point.Y == -2, $"turned twice: {point.X} {point.Y}");
    }

    // ------------------------------------------------------------------ numbers

    static readonly string[] Comparisons = ["eq", "ne", "lt", "le", "gt", "ge"];
    static readonly string[] Sums = ["add", "sub", "mul", "div", "mod", "min", "max"];

    /// <summary>Whole numbers and enums of every size compared, added and turned into the others, as C# does it.</summary>
    void NumbersOfEverySizeTest()
    {
        Numbers<byte>("byte", [0, 1, 127, 128, 200, 255]);
        Numbers<sbyte>("sbyte", [-128, -5, -1, 1, 5, 127]);
        Numbers<short>("short", [-32768, -3000, -1, 1, 3000, 32767]);
        Numbers<ushort>("ushort", [0, 1, 32768, 60000, 65535]);
        Numbers<int>("int", [int.MinValue, -7, -1, 1, 16_777_217, int.MaxValue]);
        Numbers<uint>("uint", [0, 1, 2147483648, 4000000000, uint.MaxValue]);
        Numbers<long>("long", [long.MinValue, -5000000000, -1, 1, 5000000000, long.MaxValue]);
        Numbers<ulong>("ulong", [0, 1, 5000000000, 1L << 62]);
        Numbers<byte>("Byte1", [0, 1, 200, 255]);
        Numbers<sbyte>("SByte1", [-5, -1, 1, 5]);
        Numbers<short>("Short2", [-3000, -1, 1, 3000]);
        Numbers<ushort>("UShort2", [1, 60000]);
        Numbers<int>("Int4", [-1, 1]);
        Numbers<uint>("UInt4", [1, 4000000000]);
        Numbers<long>("Long8", [-5000000000, 5000000000]);
    }

    void Numbers<T>(string type, T[] values) where T : unmanaged, IBinaryInteger<T>, IMinMaxValue<T>
    {
        var g = Graph([("a", type), ("b", type), .. Comparisons.Select(op => (op, "bool")), .. Sums.Select(op => (op, type)),
                       ("f", "float"), ("d", "double"), ("i", "int"), ("l", "long"), ("y", "byte"), ("s", "sbyte"), ("u", "uint"), ("t", "bool"),
                       ("back", type), ("same", "bool")]);
        var f = Hook(g, out var last);
        Node Get(string name) => Node(f, "var.get", name);
        foreach (var op in Comparisons.Select(op => "compare." + op).Concat(Sums.Select(op => "math." + op)))
        {
            var n = Node(f, op);
            f.Link(Get("a"), "value", n, "a");
            f.Link(Get("b"), "value", n, "b");
            f.Link(n, "value", Next(f, ref last, "var.set", op[(op.IndexOf('.') + 1)..]), "value");
        }
        foreach (var to in new[] { "f", "d", "i", "l", "y", "s", "u", "t" }) f.Link(Get("a"), "value", Next(f, ref last, "var.set", to), "value");
        f.Link(Get("d"), "value", Next(f, ref last, "var.set", "back"), "value");
        // Against a number written on the node.
        var same = Node(f, "compare.eq").Set("b", JsonNode.Parse(values[^1].ToString(null, CultureInfo.InvariantCulture)));
        f.Link(Get("a"), "value", same, "a");
        f.Link(same, "value", Next(f, ref last, "var.set", "same"), "value");

        var compiled = GraphCompiler.Compile(g, world.Api);
        Check(compiled.Image != null, $"{type} compiles: {Said(compiled)}");
        var on = world.Vm.CreateInstance(world.Load(compiled.Image!));
        foreach (var a in values)
            foreach (var b in values.Where(b => b != T.Zero))
            {
                var (x, y) = (a, b);
                on.Set("a", &x);
                on.Set("b", &y);
                Check(world.Host.CallHook(on.Module, world.RunHook, (void*)on.Pointer) == ScriptingStatus.Ok, "ran");
                bool Bool(string name) => World.Get<bool>(on, name);
                T Of(string name) => World.Get<T>(on, name);
                string what = $"{type} {a} and {b}";
                Check(Bool("eq") == (a == b) && Bool("ne") == (a != b) && Bool("lt") == (a < b) && Bool("le") == (a <= b) &&
                      Bool("gt") == (a > b) && Bool("ge") == (a >= b), what + " compared");
                Check(Of("add") == unchecked(a + b) && Of("sub") == unchecked(a - b) && Of("mul") == unchecked(a * b), what + " added and multiplied");
                var (wide, by) = (Int128.CreateChecked(a), Int128.CreateChecked(b));
                Check(Of("div") == T.CreateTruncating(wide / by) && Of("mod") == T.CreateTruncating(wide % by), $"{what} divided: {Of("div")} {Of("mod")}");
                Check(Of("min") == T.Min(a, b) && Of("max") == T.Max(a, b), what + " the smaller and the larger");
                Check(World.Get<float>(on, "f") == float.CreateChecked(a) && World.Get<double>(on, "d") == double.CreateChecked(a), what + " as a float");
                Check(World.Get<int>(on, "i") == int.CreateTruncating(a) && World.Get<long>(on, "l") == long.CreateTruncating(a) &&
                      World.Get<byte>(on, "y") == byte.CreateTruncating(a) && World.Get<sbyte>(on, "s") == sbyte.CreateTruncating(a) &&
                      World.Get<uint>(on, "u") == uint.CreateTruncating(a), what + " as other whole numbers");
                Check(Bool("t") == (a != T.Zero) && Bool("same") == (a == values[^1]), what + " as yes or no");
                Check(Of("back") == T.CreateSaturating(double.CreateChecked(a)), $"{what} back from a double: {Of("back")}");
            }
    }

    /// <summary>A number no whole number of the size holds goes to the nearest it does, as the machine does with an int.</summary>
    void FloatsIntoSmallNumbersTest()
    {
        var g = Graph(("from", "float"), ("y", "byte"), ("s", "sbyte"), ("h", "short"), ("u", "uint"), ("t", "bool"));
        var f = Hook(g, out var last);
        foreach (var to in new[] { "y", "s", "h", "u", "t" }) f.Link(Node(f, "var.get", "from"), "value", Next(f, ref last, "var.set", to), "value");
        foreach (float x in new[] { 0, 0.5f, 12.9f, -1.5f, 300, -300, 1e6f, -1e6f, 3e9f, 1e20f, float.NaN })
        {
            var on = world.Run(g, i => { float v = x; i.Set("from", &v); });
            Check(World.Get<byte>(on, "y") == byte.CreateSaturating(x) && World.Get<sbyte>(on, "s") == sbyte.CreateSaturating(x) &&
                  World.Get<short>(on, "h") == short.CreateSaturating(x) && World.Get<uint>(on, "u") == uint.CreateSaturating(x) &&
                  World.Get<bool>(on, "t") == (x != 0), $"{x}: {World.Get<byte>(on, "y")} {World.Get<sbyte>(on, "s")} {World.Get<uint>(on, "u")} {World.Get<bool>(on, "t")}");
        }
    }

    // ------------------------------------------------------------------ files and values that are broken

    /// <summary>How many of them are no graphs at all.</summary>
    const int NoGraphs = 9;

    static readonly string[] BrokenFiles =
    [
        "", "[", "null", "[]", "3", "{}", """{"fluxion_graph":"2"}""", """{"fluxion_graph":1}""", """{"fluxion_graph":99999999999}""",
        File("", """{"from":{"node":1,"pin":"then"}}"""), File("", """{"to":{"node":1,"pin":"in"}}"""), File("", "3"), File("", "null"),
        File("", """{"from":3,"to":{"node":1,"pin":"in"}}"""), File("", """{"from":{"pin":"a"},"to":{"node":1,"pin":"in"}}"""),
        File("", """{"from":{"node":-1,"pin":"a"},"to":{"node":1,"pin":"in"}}"""), File("", """{"from":{"node":1},"to":{"node":1,"pin":"in"}}"""),
        File("""{"kind":"entry"}""", ""), File("""{"id":"1","kind":"entry"}""", ""), File("""{"id":1.5,"kind":"entry"}""", ""), File("7", ""),
        File("""{"id":1}""", ""), File("""{"id":1,"kind":5}""", ""), File("""{"id":1,"kind":"entry","at":["a",1]}""", ""), File("""{"id":1,"kind":"entry","at":7}""", ""),
        File("""{"id":1,"kind":"entry","values":[1]}""", ""), File("""{"id":1,"kind":"entry","values":{"a":"\ud800"}}""", ""), File("""{"id":1,"kind":"\ud800"}""", ""),
        File("""{"id":1,"kind":"entry","values":{"a":{"x":1,"x":2}}}""", ""), File("""{"id":1,"kind":"entry","values":{"\udc00":1}}""", ""),
        """{"fluxion_graph":2,"functions":{"name":"run"}}""", """{"fluxion_graph":2,"functions":[7]}""", """{"fluxion_graph":2,"variables":["x"]}""",
        """{"fluxion_graph":2,"variables":[{"name":3,"type":"int"}]}""", """{"fluxion_graph":2,"variables":[{"name":"a","type":"int","exported":"yes"}]}""",
        """{"fluxion_graph":2,"functions":[{"name":"run","comments":[{"at":[1],"text":"x"}]}]}""", """{"fluxion_graph":2,"functions":[{"name":"run","comments":[4]}]}""",
        """{"fluxion_graph":2,"functions":[{"name":"run","kind":"hok"}]}""",
        """{"fluxion_graph":2,"functions":[{"name":"run","params":[3]}]}""",
    ];

    static string File(string nodes, string links) =>
        $$"""{"fluxion_graph":2,"functions":[{"name":"run","kind":"hook","nodes":[{{nodes}}],"links":[{{links}}]}]}""";

    /// <summary>Text that is no graph is said by one kind of exception and no other. What is wrong in one that is, is told as a
    /// problem at its node, and all the rest of the file is read.</summary>
    void BrokenFilesTest()
    {
        for (int i = 0; i < BrokenFiles.Length; i++)
        {
            string json = BrokenFiles[i], said = "nothing";
            GraphFile? file = null;
            try { file = GraphFile.Parse(json); }
            catch (Exception e) { said = e is GraphFormatException ? "" : $"{e.GetType().Name}: {e.Message}"; }
            if (i < NoGraphs) Check(said.Length == 0, $"{json} said {said}");
            else
            {
                Check(file != null, $"{json} said {said}");
                var result = GraphCompiler.Compile(file!, world.Api);
                Check(result.Image == null && result.Problems.Count > 0 && file!.Faults.SequenceEqual(result.Problems.Take(file.Faults.Count)), $"{json}: {Said(result)}");
            }
        }
        var linkless = GraphFile.Parse(BrokenFiles[NoGraphs]);
        Check(linkless.Faults is [{ Function: "run", Node: 1, IsWarning: false } fault] && fault.Message.Contains("link 1") && fault.Message.Contains("\"to\""), "says where: " + string.Join("; ", linkless.Faults));

        var file2 = GraphFile.Parse(File("""{"id":1,"kind":"entry"},{"id":2,"kind":"var.get","at":"here","member":7,"values":{"a":1}},7,{"id":3,"kind":"self"}""",
            """{"from":{"node":1,"pin":"then"},"to":{"node":3,"pin":"in"}},{"from":{"node":3},"to":{"node":2,"pin":"in"}}"""));
        var f = file2.Functions[0];
        Check(f.Nodes.Count == 3 && f.Links.Count == 1 && f.Node(2)!.Values.ContainsKey("a"), "the rest is read");
        Check(string.Join("| ", file2.Faults.Select(p => $"{p.Function} {p.Node}")) == "run 2| run 2| run 0| run 2", string.Join("; ", file2.Faults));
        try { GraphFile.Parse("{\n  \"fluxion_graph\": 2,\n  oops }"); }
        catch (GraphFormatException e) { Check(e is { Line: 3, Column: 3 }, $"the place in the text: {e.Line}, {e.Column}"); }
    }

    /// <summary>What the compiler says when it meets what it was not made for: no graph is to make it say so.</summary>
    const string OwnFault = "the compiler cannot make this";

    /// <summary>A file with every part of it, its text broken at each place in turn.</summary>
    void FilesCutAndChangedTest()
    {
        var g = Graph(("total", "float"));
        g.Variables[0].Default = 1.5;
        var f = Hook(g, out var last);
        f.Params.Add(new("speed", "float"));
        f.Locals.Add(new() { Name = "here", Type = "Point", Default = new JsonArray(1, 2) });
        f.Comments.Add(new() { Text = "note", At = (1, 2), Size = (3, 4) });
        Next(f, ref last, "var.set", "total").Set("value", 3);
        string whole = g.Write(indented: false);
        int read = 0;
        var random = new Random(4);
        string[] instead = ["null", "3", "-1", "\"x\"", "[]", "{}", "true", "1e400", "4294967295"];
        for (int i = 0; i < 4000; i++)
        {
            int from = random.Next(whole.Length), length = random.Next(1, 12);
            string text = i % 3 == 0 ? whole[..from] : i % 3 == 1 ? whole.Remove(from, Math.Min(length, whole.Length - from)) : Swapped(whole, random, instead);
            GraphFile file;
            try { file = GraphFile.Parse(text); }
            catch (GraphFormatException) { continue; }
            read++;
            var result = GraphCompiler.Compile(file, world.Api);
            Check(result.Problems.Count + result.Warnings.Count > 0 || result.Image != null, "it says something of " + text);
            Check(!Said(result).Contains(OwnFault), Said(result));
        }
        Check(read > 1000, $"enough of them are read: {read}");
    }

    /// <summary>One value of the text, whatever it is, put out for another.</summary>
    static string Swapped(string json, Random random, string[] instead)
    {
        var root = JsonNode.Parse(json)!;
        var at = root;
        while (true)
        {
            var children = at is JsonObject o ? o.Select(p => p.Key as object).ToList() : at is JsonArray a ? [.. Enumerable.Range(0, a.Count).Cast<object>()] : [];
            if (children.Count == 0) return json;
            var key = children[random.Next(children.Count)];
            var child = key is string name ? at![name] : at![(int)key];
            if (child is JsonObject or JsonArray && random.Next(4) != 0)
            {
                at = child;
                continue;
            }
            var other = JsonNode.Parse(instead[random.Next(instead.Length)]);
            if (key is string named) at[named] = other;
            else at[(int)key] = other;
            return root.ToJsonString();
        }
    }

    /// <summary>A value that is not of its pin's type is a problem at its node, whatever it is.</summary>
    void ValuesOfTheWrongKindTest()
    {
        JsonNode?[] wrong = ["high", new JsonArray(1, 2), new JsonObject(), double.NaN, double.PositiveInfinity, 5_000_000_000];
        foreach (var value in wrong)
        {
            var g = Graph(("count", "int"));
            var f = Hook(g, out var last);
            var set = Next(f, ref last, "var.set", "count").Set("value", value?.DeepClone());
            var result = GraphCompiler.Compile(g, world.Api);
            Check(result.Image == null && result.Problems.Count == 1 && result.Problems[0].Node == set.Id, $"refused at its node: {Said(result)}");
        }
        var variable = Graph(("count", "byte"), ("point", "Point"));
        variable.Variables[0].Default = 256;
        variable.Variables[1].Default = new JsonArray(1, "x");
        var said = GraphCompiler.Compile(variable, world.Api);
        Check(said.Image == null && said.Problems.Count == 2 && said.Problems[0].Message.Contains("count") && said.Problems[1].Message.Contains("point"),
              "and at its variable: " + Said(said));

        // What does fit: bits of an unsigned number written as a negative one, a large one whole, an enum by its name.
        var fits = Graph(("bits", "uint"), ("large", "ulong"), ("kind", "Byte1"));
        fits.Variables[0].Default = -1;
        fits.Variables[1].Default = 18446744073709551615;
        fits.Variables[2].Default = "Many";
        Hook(fits, out _);
        var on = world.Run(fits);
        Check(World.Get<uint>(on, "bits") == uint.MaxValue && World.Get<ulong>(on, "large") == ulong.MaxValue && World.Get<Byte1>(on, "kind") == Byte1.Many,
              "numbers that fit are kept whole");
    }

    // ------------------------------------------------------------------ all that is wrong at once

    /// <summary>Every problem of every function in one go, each at its node and pin, and none that only follows from another.</summary>
    void AllProblemsAtOnceTest()
    {
        var g = Graph(("total", "int"), ("odd", "nothing"));
        g.Variables.Add(new() { Name = "total", Type = "int" });
        var f = Hook(g, out var last);
        var gone = Next(f, ref last, "call", "gone");
        var set = Next(f, ref last, "var.set", "total");
        f.Link(gone, "value", set, "value");
        var keep = Next(f, ref last, "call", "keep");
        f.Link(Node(f, "literal", type: "Point"), "value", keep, "x");
        var add = Node(f, "call", "add").Set("a", "one").Set("b", new JsonArray());
        var sum = Next(f, ref last, "var.set", "total");
        f.Link(add, "value", sum, "value");
        var plugin = Next(f, ref last, "plugin.thing");
        var emit = Next(f, ref last, "event.emit", "gone");
        var other = Hook(g, out last, "ask");
        var back = Node(other, "return");
        other.Link(last, "then", back, "in");
        var from = Node(other, "call", "give");
        other.Links.Add(new(new(from.Id, "was"), new(back.Id, "value")));
        g.Functions.Add(new() { Name = "nohook", Kind = FunctionKind.Hook });
        g.Functions.Add(new() { Name = "empty" });
        var twice = Hook(g, out _, "dirty");
        twice.Nodes.Add(new() { Id = 1, Kind = "self" });

        var problems = GraphCompiler.Compile(g, world.Api).Problems;
        string said = string.Join("\n", problems);
        bool At(string function, uint node, string words, string? pin = null) =>
            problems.Count(p => p.Function == function && p.Node == node && p.Message.Contains(words) && (pin == null || p.Pin == pin)) == 1;
        Check(At("", 0, "odd") && At("", 0, "two variables called total"), "the variables:\n" + said);
        Check(problems.Where(p => p.Function == "").All(p => p.Subject is { Kind: SubjectKind.Variable } subject && p.Message.Contains(subject.Name)) && problems.All(p => p.Function == "" || p.Subject == null), "with the variable each is about:\n" + said);
        Check(At("run", gone.Id, "gone") && At("run", keep.Id, "Point", "x") && At("run", add.Id, "one", "a") && At("run", add.Id, "[]", "b") &&
              At("run", plugin.Id, "plugin.thing") && At("run", emit.Id, "gone"), "a function, past each problem:\n" + said);
        Check(At("ask", back.Id, "was", "value") && problems.Single(p => p.Function == "ask") is { Repair: Repair.TakeOffWire, Wire.From.Pin: "was" }, "with the wire to take off:\n" + said);
        Check(At("nohook", 0, "no hook") && At("empty", 0, "no Start") && problems.Single(p => p.Function == "dirty") is { Node: 1, Repair: Repair.GiveNewNumber },
              "the others:\n" + said);
        var wrong = problems.Single(p => p.Node == keep.Id).Words!;
        Check(wrong.Format == "a {0} cannot go where a {1} is wanted" && wrong.GetArgument(0) is "Point" && problems.All(p => p.Words != null),
              "what it names apart from the words: " + wrong.Format);
        Check(problems.Count == 12, "and no more:\n" + said);
    }

    void WarningsTest()
    {
        var g = Graph(("total", "int"));
        var f = Hook(g, out var last);
        var set = Next(f, ref last, "var.set", "total").Set("value", 1);
        var (alone, unread, unknown) = (Node(f, "call", "give"), Node(f, "math.add"), Node(f, "plugin.thing"));
        f.Link(alone, "value", set, "value");
        f.Link(alone, "value", unread, "a");
        f.Link(unread, "value", set, "speed");
        f.Link(unread, "value", set, "value");
        f.Links.Add(new(new(99, "value"), new(unread.Id, "b")));
        var (one, two) = (Node(f, "math.neg"), Node(f, "math.neg"));
        f.Link(one, "value", two, "a");
        f.Link(two, "value", one, "a");
        var result = GraphCompiler.Compile(g, world.Api);
        var warnings = result.Warnings;
        string said = string.Join("\n", warnings);
        bool At(uint node, string words) => warnings.Count(p => p.Function == "run" && p.Node == node && p.Message.Contains(words)) == 1;
        Check(result.Image != null, "none of it keeps the graph from running: " + Said(result));
        Check(At(alone.Id, "stays empty") && At(unknown.Id, "plugin.thing"), "nodes the run does not reach:\n" + said);
        Check(At(set.Id, "speed") && At(set.Id, "the first only is read") && At(unread.Id, "node 99"), "wires that join nothing:\n" + said);
        Check(At(one.Id, "wait for each other") && At(two.Id, "wait for each other") && warnings.Count == 7, "a ring nothing wants, and no more:\n" + said);
        Check(warnings.Where(w => w.Wire != null).All(w => w.Repair == Repair.TakeOffWire && f.Links.Contains(w.Wire!.Value)), "the wires to take off");
    }

    /// <summary>Where a call waits is said of each function that it is in: the node that waits, and those that called.</summary>
    void WaitsAreFoundTest()
    {
        var g = Graph();
        var pause = new Function { Name = "pause" };
        var start = pause.Put("entry");
        var wait = Next(pause, ref start, "flow.wait").Set("seconds", 1);
        g.Functions.Add(pause);
        var f = Hook(g, out var last);
        var both = Next(f, ref last, "flow.sequence");
        Node own = Node(f, "flow.wait").Set("seconds", 2), calls = Node(f, "graph.call", "pause");
        f.Link(both, "0", own, "in");
        f.Link(own, "then", calls, "in");
        var on = world.Run(g);
        var places = new GraphPlace[4];
        string Waits() => string.Join(" ", places.Take(on.Waits(places)).Select(place => $"{g.Functions[(int)place.Function].Name}:{place.Node}"));
        Check(Waits() == $"run:{own.Id}", "a wait of its own: " + Waits());
        world.Vm.Tick(2.5);
        Check(Waits() == $"pause:{wait.Id} run:{calls.Id}", "one in a function that it called: " + Waits());
        Check(on.Waits([]) == 2 && on.Waits(places.AsSpan(0, 1)) == 2 && places[0].Node == wait.Id, "how many there are, whatever there is room for");
        world.Vm.Tick(1.5);
        Check(on.Waits(places) == 0, "none once it went on");
        on.Dispose();
    }

    /// <summary>Loops without an end are warned of, those with one are not; and who waits is known through calls.</summary>
    void LoopsAndWaitsTest()
    {
        var g = Graph(("on", "bool"));
        List<Problem> Warned(Action<Function, Node> build, string hook = "run")
        {
            g.Functions.Clear();
            var pause = new Function { Name = "pause", Result = "int" };
            var start = pause.Put("entry");
            Next(pause, ref start, "flow.wait").Set("seconds", 1);
            g.Functions.Add(pause);
            var f = Hook(g, out var last, hook);
            build(f, last);
            var result = GraphCompiler.Compile(g, world.Api);
            Check(result.Image != null && result.Waiting.Contains("pause"), "compiles: " + Said(result));
            return result.Warnings;
        }
        var warned = Warned((f, last) => Next(f, ref last, "flow.while").Set("condition", true));
        Check(warned.Count == 1 && warned[0].Message.Contains("never ends"), "for ever");
        warned = Warned((f, last) =>
        {
            var loop = Next(f, ref last, "flow.while").Set("condition", true);
            f.Link(loop, "body", Node(f, "graph.call", "pause"), "in");
        });
        Check(warned.Count == 0, "for ever with a wait: " + string.Join("; ", warned));
        warned = Warned((f, last) =>
        {
            var loop = Next(f, ref last, "flow.while");
            f.Link(Node(f, "var.get", "on"), "value", loop, "condition");
        });
        Check(warned.Count == 0, "while something is so");
        warned = Warned((f, last) =>
        {
            var first = Next(f, ref last, "call", "give");
            var second = Next(f, ref last, "call", "give");
            f.Link(second, "then", first, "in");
        });
        Check(warned.Count == 1 && warned[0].Message.Contains("never ends"), "a wire back to where it came from");
        warned = Warned((f, last) => Next(f, ref last, "graph.call", "pause"), "ask");
        Check(warned.Count == 0, "a hook that could give a value, but gives none, may wait: " + string.Join("; ", warned));
        uint given = 0;
        warned = Warned((f, last) =>
        {
            var branch = Next(f, ref last, "flow.branch");
            f.Link(branch, "true", Node(f, "return"), "in");
            var pause = Node(f, "graph.call", "pause");
            f.Link(branch, "false", pause, "in");
        }, "ask");
        Check(warned.Count == 0, "a hook that gives its value without a wait: " + string.Join("; ", warned));
        warned = Warned((f, last) =>
        {
            Next(f, ref last, "graph.call", "pause");
            given = Next(f, ref last, "return").Id;
        }, "ask");
        Check(warned is [{ } late] && late.Node == given && late.Message.Contains("does not wait"), "a hook that gives its value after a wait: " + string.Join("; ", warned));
    }

    /// <summary>The next frame, a condition asked in each, an event that comes or does not, a function that takes time.</summary>
    void WaysToWaitTest()
    {
        var g = Graph(("open", "bool"), ("by", "float"), ("step", "int"), ("note", world.Text));
        var f = Hook(g, out var last);
        void Step(int n) => Next(f, ref last, "var.set", "step").Set("value", n);
        Next(f, ref last, "flow.next_frame");
        Step(1);
        f.Link(Node(f, "var.get", "open"), "value", Next(f, ref last, "flow.wait_until"), "condition");
        Step(2);
        var loaded = Next(f, ref last, "call", "load").Set("id", 3);
        f.Link(loaded, "value", Next(f, ref last, "var.set", "note"), "value");
        Next(f, ref last, "call", "rest");
        Step(3);
        // The first time it comes, the second it is too late.
        var hits = Next(f, ref last, "flow.sequence");
        for (int i = 0; i < 2; i++)
        {
            var hit = Node(f, "event.wait", "hit");
            if (i == 1) hit.Set("seconds", 0.5);
            f.Link(hits, i.ToString(), hit, "in");
            Node came = Node(f, "var.set", "by"), late = Node(f, "var.set", "step").Set("value", 4);
            f.Link(hit, "came", came, "in");
            f.Link(hit, "payload", came, "value");
            f.Link(hit, "late", late, "in");
        }
        var compiled = GraphCompiler.Compile(g, world.Api);
        Check(compiled.Waiting.Contains("run") && compiled.Warnings.Count == 0, "it waits: " + string.Join("; ", compiled.Warnings));

        var on = world.Run(g);
        int At() => World.Get<int>(on, "step");
        Check(At() == 0 && world.Vm.Tick(0) == 1 && At() == 1, "the next frame");
        Check(world.Vm.Tick(1) == 1 && world.Vm.Tick(1) == 1 && At() == 1, "until it is so");
        bool open = true;
        on.Set("open", &open);
        Check(world.Vm.Tick(0) == 1 && At() == 2 && world.Vm.Tick(100) == 0, "it is so, and what takes time is not done");
        Check(world.FinishLoad("a file") && At() == 2 && world.Vm.Tick(0) == 1 && World.Get<ReflectStr>(on, "note").ToString() == "a file" && At() == 2, "done, with its text");
        Check(world.Vm.Finish(World.Unfinished[0]) && !world.Vm.Finish(World.Unfinished[0]) && world.Vm.Tick(0) == 1 && At() == 3, "one that gives nothing");
        World.Unfinished.Clear();
        float by = 2.5f;
        Check(world.Vm.Tick(1e6) == 0, "an event without a limit");
        world.Events.Emit(world.HitEvent, &by);
        Check(world.Vm.Tick(0) == 1 && World.Get<float>(on, "by") == 2.5f && At() == 3, "it came");
        Check(world.Vm.Tick(0.4) == 0 && world.Vm.Tick(0.2) == 1 && At() == 4 && world.Vm.Waiting == 0, "it is too late");
        Check(string.Join(",", world.Vm.EventsWaitedFor(on.Module)) == "hit", "the events it waits for");
        on.Dispose();

        // One already so, in a loop without end, still lets each frame pass.
        g = Graph(("step", "int"));
        f = Hook(g, out last);
        var loop = Next(f, ref last, "flow.while").Set("condition", true);
        f.Link(loop, "body", Node(f, "flow.wait_until").Set("condition", true), "in");
        on = world.Run(g);
        Check(world.Vm.Tick(0) == 1 && world.Vm.Waiting == 1, "one that is so already");
        on.Dispose();
        Check(world.Vm.Waiting == 0, "it goes with its instance");

        // What it waits for fails: an error at the node.
        g = Graph(("step", "int"));
        f = Hook(g, out last);
        var fails = Next(f, ref last, "call", "rest");
        on = world.Run(g);
        Check(world.Vm.Fail(World.Unfinished[0], "no disk") && world.Host.Diagnostics(on.Module) is [.., { Message: "no disk" } said] && said.Line == fails.Id, "it failed");
        World.Unfinished.Clear();
        on.Dispose();
    }

    /// <summary>Two worlds, one of them standing still, from C#.</summary>
    void ClocksTest()
    {
        var g = Graph(("step", "int"));
        var f = Hook(g, out var last);
        Next(f, ref last, "flow.wait").Set("seconds", 1);
        Next(f, ref last, "var.set", "step").Set("value", 1);
        ulong module = world.Load(GraphCompiler.Compile(g, world.Api).Image!);
        using GraphClock first = world.Vm.CreateClock(), second = world.Vm.CreateClock();
        GraphInstance Start(GraphClock? clock, object? owner = null)
        {
            var on = world.Vm.CreateInstance(module, clock: clock);
            on.Owner = owner;
            world.Host.CallHook(module, world.RunHook, (void*)on.Pointer);
            return on;
        }
        using GraphInstance a = Start(first, "a"), b = Start(second), own = Start(null);
        Check(first.Tick(0.6) == 0 && second.Tick(0.6) == 0 && world.Vm.Tick(0.6) == 0, "each its own time");
        Check(second.Tick(0.6) == 1 && World.Get<int>(b, "step") == 1 && World.Get<int>(a, "step") == 0, "the one that is over");
        Check(first.Tick(9, on => (string?)on.Owner != "a") == 0 && first.Tick(0.3, on => on == a) == 0 && first.Tick(0.2, _ => true) == 1, "one that stands still");
        first.BeginFrame();
        using var next = Start(first);
        Check(first.Tick(5) == 0 && first.Tick(5) == 1, "what began in the frame");
        using var throws = Start(first);
        string said = "";
        try { first.Tick(5, _ => throw new InvalidOperationException("asked")); }
        catch (InvalidOperationException e) { said = e.Message; }
        Check(said == "asked" && first.Tick(5, _ => true) == 1, "what it throws comes out, and nothing went on");
        world.Vm.Tick(1);

        // What it asks as the time may be another clock's than that of its waits.
        g = Graph(("step", "int"));
        f = Hook(g, out last);
        Next(f, ref last, "flow.every").Set("seconds", 3.0);
        var more = Node(f, "math.add").Set("b", 1);
        f.Link(Node(f, "var.get", "step"), "value", more, "a");
        f.Link(more, "value", Next(f, ref last, "var.set", "step"), "value");
        module = world.Load(GraphCompiler.Compile(g, world.Api).Image!);
        using var often = Start(first);
        int After(double seconds)
        {
            first.Tick(seconds);
            world.Host.CallHook(module, world.RunHook, (void*)often.Pointer);
            return World.Get<int>(often, "step");
        }
        Check(After(0) == 1 && After(2) == 1, "every three seconds, at once and later");
        often.SetTime(second);
        Check(After(20) == 1 && second.Tick(0.9) == 0 && After(0) == 1, "it goes on from what it said, by the other");
        second.Tick(0.2);
        Check(After(0) == 2, "until its rest has passed");
    }

    /// <summary>The code begins with other values: a variable that holds what it began with has the new one, unless it was to keep that.</summary>
    void NewInitialValuesTest()
    {
        byte[] Image(int step, string note, int count)
        {
            var g = new GraphFile { Name = "door" };
            g.Variables.Add(new Variable { Name = "note", Type = "ReflectStr", Default = note });
            g.Variables.Add(new Variable { Name = "step", Type = "int", Default = step });
            g.Variables.Add(new Variable { Name = "count", Type = "int", Default = count });
            if (count > 2) g.Variables.Insert(0, new Variable { Name = "extra", Type = "int", Default = 9 });
            Hook(g, out _);
            return GraphCompiler.Compile(g, world.Api).Image!;
        }
        ulong module = world.Load(Image(0, "hello", 1));
        using GraphInstance never = world.Vm.CreateInstance(module), changed = world.Vm.CreateInstance(module), kept = world.Vm.CreateInstance(module);
        string Has(GraphInstance on) => $"{World.Get<int>(on, "step")} {World.Get<ReflectStr>(on, "note")} {World.Get<int>(on, "count")}";
        var seven = 7;
        changed.Set("step", &seven);
        kept.Keep("step");
        kept.Keep("note");
        kept.Keep("count");
        kept.Keep("count", false);
        Check(kept.Keeps("step") && kept.Keeps("note") && !kept.Keeps("count") && !never.Keeps("step") && !never.Keeps("gone"), "which are kept");
        Check(world.Host.Reload(module, Image(1, "good day", 2)) == ScriptingStatus.Ok, "reloaded");
        Check((Has(never), Has(changed), Has(kept)) == ("1 good day 2", "7 good day 2", "0 hello 2"), $"{Has(never)}, {Has(changed)}, {Has(kept)}");
        Check(kept.Keeps("step") && !kept.AtInitial("step") && never.AtInitial("note"), "still kept");
        Check(world.Host.Reload(module, Image(0, "", 3)) == ScriptingStatus.Ok, "and again, with one before them");
        Check((Has(never), Has(changed), Has(kept)) == ("0  3", "7  3", "0 hello 3") && kept.Keeps("note") && !kept.Keeps("extra"), $"{Has(never)}, {Has(changed)}, {Has(kept)}");
        kept.Keep("step", false);
        Check(world.Host.Reload(module, Image(4, "bye", 3)) == ScriptingStatus.Ok, "a third time");
        Check((Has(never), Has(changed), Has(kept)) == ("4 bye 3", "7 bye 3", "4 hello 3"), $"{Has(never)}, {Has(changed)}, {Has(kept)}");
    }

    /// <summary>What the graph is on, in an engine none of whose functions takes a handle.</summary>
    void SelfWithoutAFunctionThatTakesItTest()
    {
        var g = Graph(("who", world.Api.Handle));
        var f = Hook(g, out var last);
        f.Link(Node(f, "self"), "value", Next(f, ref last, "var.set", "who"), "value");
        var on = world.Run(g);
        Check(World.Get<ulong>(on, "who") == World.Own, "itself");
        on.Dispose();
    }

    /// <summary>Texts in a row are text too: a variable keeps its own.</summary>
    void ArrayOfTextTest()
    {
        string pair = world.Api.Events["pair"].Payload;
        var g = Graph(("kept", pair));
        var f = Hook(g, out var last);
        var wait = Next(f, ref last, "event.wait", "pair");
        var set = Node(f, "var.set", "kept");
        f.Link(wait, "came", set, "in");
        f.Link(wait, "payload", set, "value");
        var on = world.Run(g);
        var letters = stackalloc byte[4] { (byte)'a', (byte)'b', (byte)'c', (byte)'d' };
        var given = stackalloc ReflectStr[2] { new(letters, 1), new(letters + 1, 3) };
        on.Hear(world.PairEvent, given);
        new Span<byte>(letters, 4).Fill((byte)'x');
        world.Vm.Tick(0);
        var kept = (ReflectStr*)on.Variable("kept")!.Value.Address;
        Check(kept[0].ToString() == "a" && kept[1].ToString() == "bcd", $"{kept[0]} {kept[1]}");
        on.Dispose();
    }

    /// <summary>Who calls from outside is told of the result once it is there.</summary>
    void ResultAfterAWaitTest()
    {
        var g = Graph(("step", "int"));
        var f = new Function { Name = "later", Kind = FunctionKind.Function, Result = "int" };
        g.Functions.Add(f);
        var last = f.Put("entry");
        Next(f, ref last, "flow.next_frame");
        Next(f, ref last, "return").Set("value", 42);
        ulong module = world.Load(GraphCompiler.Compile(g, world.Api).Image!);
        var on = world.Vm.CreateInstance(module);
        List<(GraphOutcome, int)> ends = [];
        void Ended(GraphOutcome how, nint result) => ends.Add((how, result == 0 ? 0 : *(int*)result));
        int now = 7;
        Check(on.Call(world.Host.Entry(module, "later"), null, &now, Ended) == GraphOutcome.Waits && now == 0 && ends.Count == 0, "nothing yet");
        Check(world.Vm.Tick(0) == 1 && ends is [(GraphOutcome.Returned, 42)], "then the result");
        on.Call(world.Host.Entry(module, "later"), null, &now, Ended);
        on.Dispose();
        Check(ends is [_, (GraphOutcome.Cancelled, 0)], "or that it never comes");
    }

    /// <summary>What a newer editor wrote is in the file still when an older one has written it.</summary>
    void WhatIsNotKnownIsKeptTest()
    {
        const string File = """
            {"fluxion_graph":2,"name":"door","variables":[{"name":"speed","type":"float","hints":{"range":[0,1]}}],
             "functions":[{"name":"open","kind":"function","params":[{"name":"by","type":"int","default":4}],
               "nodes":[{"id":4294967295,"kind":"entry","at":[0,0],"glow":2}],"links":[],
               "comments":[{"at":[0,0],"size":[1,1],"text":"x","color":"call"}],"next_id":7,"connectable":true}],
             "messages":[{"name":"Opened"}]}
            """;
        var file = GraphFile.Parse(File);
        var written = JsonNode.Parse(file.Write())!;
        var f = written["functions"]![0]!;
        Check(written["messages"]![0]!["name"]!.GetValue<string>() == "Opened" && written["variables"]![0]!["hints"]!["range"]![1]!.GetValue<int>() == 1 &&
              f["connectable"]!.GetValue<bool>() && f["nodes"]![0]!["glow"]!.GetValue<int>() == 2 && f["comments"]![0]!["color"]!.GetValue<string>() == "call" &&
              f["params"]![0]!["default"]!.GetValue<int>() == 4, written.ToJsonString());
        Check(file.Functions[0].Connectable && file.Messages[0].Name == "Opened" && file.Variables[0].Hints!["range"]![1]!.GetValue<int>() == 1 && file.Functions[0].Comments[0].Color == "call",
              "and what is known of it is read");
        Check(f["next_id"] == null, "the number the next node was to have is read and written no more");
        // Any number, but none that a node has: hardly ever the same in two branches of a project.
        var (one, two) = (new Function(), new Function());
        for (int i = 0; i < 100; i++) (one.Add("self"), two.Add("self")).ToString();
        Check(one.Nodes.Concat(two.Nodes).Select(n => n.Id).Distinct().Count() == 200 && one.Nodes.All(n => n.Id is > 0 and < 1u << 31), "numbers of their own");

        // And what a function takes is given its default where a call leaves it unset.
        var g = Graph(("by", "int"));
        var open = new Function { Name = "open", Params = [new("by", "int", 4)] };
        var last = open.Put("entry");
        var start = last;
        open.Link(start, "by", Next(open, ref last, "var.set", "by"), "value");
        g.Functions.Add(open);
        Hook(g, out last);
        Next(g.Functions[1], ref last, "graph.call", "open");
        Check(World.Get<int>(world.Run(g), "by") == 4, "a function's own default");
    }

    // ------------------------------------------------------------------ graphs put together at random

    /// <summary>Nodes of every kind wired as they fit and as they do not. None may end the compiler; each that compiles must
    /// be one the VM takes, and runs, twice over, without harm.</summary>
    void GraphsAtRandomTest()
    {
        const int Graphs = 700;
        int compiled = 0, wentOn = 0, told = 0;
        void Read(GraphMark mark)
        {
            told++;
            for (int i = 0; i < mark.Count; i++)
                if (mark.Value(i) is var value && !mark.Pin(i).IsEmpty) ReadAll(value.Type, value.Address);
        }
        world.Vm.Marked += Read;
        world.Vm.Budget = 500;   // Many of them have loops without an end.
        for (int seed = 0; seed < Graphs; seed++)
        {
            var g = AtRandom(new Random(seed));
            CompileResult result;
            try { result = GraphCompiler.Compile(g, world.Api, watched: seed % 2 == 0); }
            catch (Exception e) { throw new Exception($"graph {seed}: {e}"); }
            Check(result.Image != null == (result.Problems.Count == 0), "an image or a problem");
            if (result.Image == null) continue;
            compiled++;
            ulong module;
            try { module = world.Load(result.Image); }
            catch (Exception e) { throw new Exception($"graph {seed}: {e.Message}"); }
            var on = world.Vm.CreateInstance(module, World.Own);
            on.Watched = true;
            World.LampOf(World.Own, seed % 3 != 0);
            int answer;
            for (int i = 0; i < 2; i++)
            {
                world.Host.CallHook(module, world.RunHook, (void*)on.Pointer);
                world.Host.CallHook(module, world.AskHook, (void*)on.Pointer, null, &answer);
            }
            // What it waits for comes, or does not, in some order.
            for (int i = 0; i < 4 && world.Vm.Waiting > 0; i++)
            {
                float by = i;
                Label label = new() { Id = i };
                world.Events.Emit(world.HitEvent, &by);
                on.Hear(world.NamedEvent, &label);
                foreach (ulong number in World.Unfinished)
                    if ((number + (ulong)seed) % 3 != 0) world.Vm.Finish(number);
                World.Unfinished.Clear();
                wentOn += world.Vm.Tick(i);
            }
            on.Dispose();
            Check(world.Vm.Waiting == 0, "its waits go with it");
            world.Host.Unload(module);
        }
        world.Vm.Marked -= Read;
        Check(wentOn > Graphs / 10, $"enough of them wait: {wentOn}");
        Check(told > Graphs, $"enough of them are told: {told}");
        world.Vm.Budget = World.Budget;
        Check(compiled > Graphs / 10, $"enough of them compile: {compiled} of {Graphs}");
    }

    GraphFile AtRandom(Random random)
    {
        T Any<T>(IReadOnlyList<T> of) => of[random.Next(of.Count)];
        var types = world.Api.Types.Values.Where(t => t.Kind is TypeKind.Int or TypeKind.Enum or TypeKind.Float or TypeKind.Bool or TypeKind.String or TypeKind.Record)
                         .Select(t => t.Name).Append("Point").Append("float").Append("int").Append(world.Text).ToList();
        var g = Graph([.. Enumerable.Range(0, 4).Select(i => ($"v{i}", Any(types)))]);
        bool wild = random.Next(4) == 0;
        foreach (var name in new[] { "run", "ask", "own" })
        {
            var f = new Function { Name = name, Kind = name == "own" ? FunctionKind.Function : FunctionKind.Hook };
            if (name == "own") (f.Params, f.Result) = ([new("p", Any(types)), new("q", Any(types))], Any(types));
            f.Locals.Add(new() { Name = "l", Type = Any(types) });
            g.Functions.Add(f);
        }
        var catalog = new Catalog(world.Api, g);
        foreach (var f in g.Functions)
        {
            f.Put("entry");
            var entries = catalog.Entries(f).ToList();
            for (int i = random.Next(2, 25); i > 0; i--)
            {
                var e = Any(entries);
                var n = Node(f, e.Kind, e.Member, e.Type);
                if (e.Kind.StartsWith("math.") && random.Next(2) == 0) n.Type = Any(types);
                foreach (var setting in NodeSet.BuiltIn.Find(e.Kind)!.Settings)
                    if (setting.Type == "ways") n.Member = random.Next(1, 5).ToString();
                    else if (setting.Type == "pattern") n.Set("pattern", Any<string>(["{a}", "{a:2} and {b} {a}", "no names", "{"]));
                    else if (random.Next(3) == 0) n.Set("cases", Any<JsonArray>([new(1, 2), new("One", "Many"), new("else"), []]));
                if (random.Next(12) == 0) (n.Kind, n.Type) = (Any<string>(["reroute", "flow.reroute", "convert"]), n.Type.Length > 0 ? n.Type : Any(types));
            }
            // Each input from an output that fits it, or from any; the run mostly on to a node not reached yet.
            var pins = f.Nodes.SelectMany(n => catalog.Pins(f, n).Select(p => (n.Id, Pin: p))).ToList();
            foreach (var (id, pin) in pins)
            {
                if (pin.Output != pin.Exec || random.Next(5) == 0) continue;
                var fit = pins.Where(o => o.Pin.Output != pin.Output && o.Pin.Exec == pin.Exec && (wild || pin.Exec || catalog.Fits(o.Pin.Type, pin.Type) && o.Id < id)).ToList();
                if (fit.Count == 0) continue;
                var (other, at) = Any(fit);
                f.Links.Add(pin.Output ? new(new(id, pin.Name), new(other, at.Name)) : new(new(other, at.Name), new(id, pin.Name)));
            }
        }
        return g;
    }

    // ------------------------------------------------------------------ speed

    /// <summary>Told, not checked, and only when asked for by name: the time a graph of two thousand nodes takes.</summary>
    void SpeedOfCompilingTest()
    {
        const int Rows = 500, Times = 40;   // Four nodes a row.
        if (!Environment.GetCommandLineArgs().Contains(nameof(SpeedOfCompilingTest))) return;
        var g = Graph(("total", "float"));
        var f = Hook(g, out var last);
        for (int i = 0; i < Rows; i++)
        {
            var sum = Node(f, "math.add").Set("b", i);
            var call = Node(f, "call", "add").Set("b", 2);
            f.Link(Node(f, "var.get", "total"), "value", sum, "a");
            f.Link(sum, "value", call, "a");
            f.Link(call, "value", Next(f, ref last, "var.set", "total"), "value");
        }
        string text = g.Write();
        foreach (var (what, act) in new (string, Action)[] { ("compile", () => GraphCompiler.Compile(g, world.Api)), ("read", () => GraphFile.Parse(text)) })
        {
            var times = new double[Times];
            for (int i = 0; i < Times; i++)
            {
                var watch = Stopwatch.StartNew();
                act();
                times[i] = watch.Elapsed.TotalMilliseconds;
            }
            Array.Sort(times);
            Console.WriteLine($"{f.Nodes.Count} nodes, {what}: {times[0]:0.00} ms the fastest, {times[Times / 2]:0.00} ms in the middle");
        }
    }

    /// <summary>Told, not checked, and only when asked for by name: a frame's tick of a world where ten thousand calls wait
    /// and none is due.</summary>
    void SpeedOfWaitingTest()
    {
        const int Waits = 10_000, Times = 2000;
        if (!Environment.GetCommandLineArgs().Contains(nameof(SpeedOfWaitingTest))) return;
        var g = Graph(("step", "int"));
        var f = Hook(g, out var last);
        Next(f, ref last, "flow.wait").Set("seconds", 1e9);
        ulong module = world.Load(GraphCompiler.Compile(g, world.Api).Image!);
        using var clock = world.Vm.CreateClock();
        var instances = new GraphInstance[Waits];
        for (int i = 0; i < Waits; i++)
        {
            instances[i] = world.Vm.CreateInstance(module, clock: clock);
            world.Host.CallHook(module, world.RunHook, (void*)instances[i].Pointer);
        }
        foreach (var (what, mayRun) in new (string, Func<GraphInstance, bool>?)[] { ("nobody asked", null), ("each asked for", on => on.Owner == null) })
        {
            var times = new double[Times];
            for (int i = 0; i < Times; i++)
            {
                var watch = Stopwatch.StartNew();
                clock.Tick(0.01, mayRun);
                times[i] = watch.Elapsed.TotalMilliseconds;
            }
            Array.Sort(times);
            Console.WriteLine($"{Waits} waits, {what}: {times[0]:0.000} ms the fastest, {times[Times / 2]:0.000} ms in the middle");
        }
        foreach (var on in instances) on.Dispose();
    }
}
