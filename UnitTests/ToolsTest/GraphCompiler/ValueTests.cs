// SPDX-License-Identifier: MIT OR Apache-2.0
// Graphs made by chance, each of which means something: run by the VM and by
// PlainRun, which must come to the same values, and be told the same.
using System.Globalization;
using System.Text.Json.Nodes;
using Fluxion.Graph;
using Fluxion.Graph.Compiler;
using Fluxion.Reflect;
using Fluxion.Scripting;

/// <summary>Makes a graph by chance that compiles: first the nodes that run, then a value for each of their inputs, of nodes that
/// may read what any of those that run gave.</summary>
sealed class GraphByChance
{
    /// <summary>The most nodes that run in a function, how deep ways lie one within the other, and values.</summary>
    const int MostRunning = 22, DeepestWays = 4, DeepestValues = 4;

    static readonly string[] All = [.. Plain.Numbers, "bool", Plain.PointType, Plain.TextType];

    readonly Random random;
    readonly string textName;
    public readonly GraphFile File = new();
    /// <summary>The type each node works in, where its kind does not say.</summary>
    public readonly Dictionary<Node, string> Works = [];

    Function f = null!;
    /// <summary>Of the function that is made: its nodes that run, those of them all of whose ways are made, and the values.</summary>
    readonly List<Node> running = [], startable = [];
    readonly List<(Node Node, bool IsForLoops)> finished = [];
    readonly List<(End Output, string Type)> given = [], values = [];

    public GraphByChance(int seed, string textName)
    {
        (random, this.textName) = (new(seed), textName);
        foreach (string type in All)
            for (int i = random.Next(1, 3); i > 0; i--) File.Variables.Add(new() { Name = $"v{File.Variables.Count}", Type = Named(type), Default = Chance(3) ? null : Constant(type) });
        for (int i = random.Next(3); i > 0; i--)
        {
            var own = new Function { Name = $"f{File.Functions.Count}", Result = Chance(4) ? "" : Named(Any(All)) };
            for (int k = random.Next(4); k > 0; k--) AddParam(own, $"p{k}");
            Fill(own);
        }
        Fill(new Function { Name = "run", Kind = FunctionKind.Hook });
    }

    void AddParam(Function own, string name)
    {
        string type = Any(All);
        own.Params.Add(new(name, Named(type), Chance(2) ? null : Constant(type)));
    }

    string Named(string type) => type == Plain.TextType ? textName : type;
    string TypeOf(string name) => name == textName ? Plain.TextType : name;
    bool Chance(int oneIn) => random.Next(oneIn) == 0;
    T Any<T>(IReadOnlyList<T> of) => of[random.Next(of.Count)];

    Node Make(string kind, string member = "", string type = "")
    {
        var n = f.Put(kind);
        (n.Member, n.Type) = (member, Named(type));
        return n;
    }

    // ------------------------------------------------------------------ the run

    void Fill(Function function)
    {
        f = function;
        running.Clear();
        startable.Clear();
        finished.Clear();
        given.Clear();
        values.Clear();
        foreach (string type in new[] { Any(All), Any(All), Any(All) }) f.Locals.Add(new() { Name = $"l{f.Locals.Count}", Type = Named(type), Default = Chance(2) ? null : Constant(type) });
        var entry = Make("entry");
        foreach (var p in f.Params) given.Add((new(entry.Id, p.Name), TypeOf(p.Type)));
        GoOn(entry, "then", 0, false);
        // All that run are there by now, for a value may be read that is given on another way, or not yet.
        foreach (var n in running.ToList()) GiveInputs(n);
        File.Functions.Add(f);
    }

    /// <summary>A way on from an output: to a new node, to one there is, or to nowhere. It is told whether a "Leave the loop" of a
    /// loop around it is along it.</summary>
    bool GoOn(Node from, string way, int depth, bool isInLoop)
    {
        if (startable.Count > 0 && Chance(12))
        {
            f.Link(from, way, Any(startable), "reset");
            return false;
        }
        var there = finished.Where(n => isInLoop || !n.IsForLoops).ToList();
        if (there.Count > 0 && Chance(9))
        {
            var (node, isForLoops) = Any(there);
            f.Link(from, way, node, "in");
            return isForLoops;
        }
        if (running.Count >= MostRunning || Chance(9)) return false;
        var n = Running(depth, isInLoop);
        f.Link(from, way, n, "in");
        running.Add(n);
        if (n.Kind is "flow.once" or "flow.in_turn") startable.Add(n);
        bool leaves = n.Kind is "flow.break" or "flow.continue";
        foreach (string on in WaysOf(n))
        {
            bool isBody = on == "body";
            var start = n;
            string pin = on;
            if (n.Kind == "flow.while" && isBody)
            {
                // Counted, so that it ends.
                start = Make("local.set", n.Member);
                Works[start] = "int";
                f.Link(n, "body", start, "in");
                f.Link(Counted(n.Member, "math.add", 1), "value", start, "value");
                pin = "then";
            }
            bool leavesThere = GoOn(start, pin, on == "then" ? depth : depth + 1, isInLoop || isBody);
            leaves |= leavesThere && !isBody;
        }
        finished.Add((n, leaves));
        return leaves;
    }

    /// <summary>What a loop counts in, with one more or compared with so many.</summary>
    Node Counted(string local, string kind, int number)
    {
        var (count, n) = (Make("local.get", local), Make(kind));
        Works[n] = "int";
        f.Link(count, "value", n, "a");
        return n.Set("b", number);
    }

    static IEnumerable<string> WaysOf(Node n) => n.Kind switch
    {
        "return" or "flow.break" or "flow.continue" => [],
        "flow.branch" => ["true", "false"],
        "flow.once" => ["then", "otherwise"],
        "flow.for" or "flow.while" => ["body", "then"],
        "flow.sequence" or "flow.in_turn" => Enumerable.Range(0, Catalog.WaysOf(n)).Select(i => i.ToString()),
        "flow.choose" => n.Values["cases"]!.AsArray().Select(c => Plain.WayOf(c!)).Append("else"),
        _ => ["then"],
    };

    Node Running(int depth, bool isInLoop)
    {
        if (depth < DeepestWays && Chance(2))
            switch (random.Next(7))
            {
                case 0 or 1: return Make("flow.branch");
                case 2: return Make("flow.sequence", random.Next(1, 4).ToString());
                case 3: return Make("flow.once");
                case 4: return Make("flow.in_turn", random.Next(1, 4).ToString());
                case 5: return Choose();
                default: return Loop();
            }
        if (isInLoop && Chance(8)) return Make(Chance(2) ? "flow.break" : "flow.continue");
        if (Chance(14)) return Make("return");
        switch (random.Next(9))
        {
            case 0: return Make("call", "keep");
            case 1: return Make("call", "keep_text");
            case 2: return Gives(Make("call", "give"), "int");
            // It has no effect, and runs where a run is wired to it.
            case 3: return Gives(Make("call", "add"), "float");
            case 4 when File.Functions.Count > 0:
                var called = Any(File.Functions);
                var call = Make("graph.call", called.Name);
                return called.Result.Length > 0 ? Gives(call, TypeOf(called.Result)) : call;
            case 5 or 6:
                var local = Any(f.Locals.Where(l => l.Name[0] == 'l').ToList());
                return Gives(Make("local.set", local.Name), TypeOf(local.Type));
            default:
                var variable = Any(File.Variables);
                return Gives(Make("var.set", variable.Name), TypeOf(variable.Type));
        }
    }

    Node Gives(Node n, string type)
    {
        Works[n] = type;
        given.Add((new(n.Id, "value"), type));
        return n;
    }

    Node Choose()
    {
        string type = Any((string[])[.. Plain.Whole, Plain.TextType]);
        var n = Make("flow.choose", type: type);
        Works[n] = type;
        var cases = type == Plain.TextType ? new JsonArray("", "a", "door") : new JsonArray(0, 1, 2);
        for (int i = random.Next(3); i > 0; i--) cases.RemoveAt(random.Next(cases.Count));
        return n.Set("cases", cases);
    }

    Node Loop()
    {
        if (Chance(2))
        {
            var turns = Make("flow.for");
            given.Add((new(turns.Id, "index"), "int"));
            return turns;
        }
        string count = $"c{f.Locals.Count}";
        f.Locals.Add(new() { Name = count, Type = "int" });
        return Make("flow.while", count);
    }

    // ------------------------------------------------------------------ values

    void GiveInputs(Node n)
    {
        switch (n.Kind)
        {
            case "var.set" or "local.set" or "flow.choose": Give(n, "value", Works[n], DeepestValues); break;
            case "return" when f.Result.Length > 0: Give(n, "value", TypeOf(f.Result), DeepestValues); break;
            case "call" when n.Member == "add": Give(n, "a", "float", DeepestValues); Give(n, "b", "float", DeepestValues); break;
            case "call": Give(n, n.Member == "keep_text" ? "text" : "x", n.Member switch { "keep_text" => Plain.TextType, "give" => "int", _ => "float" }, DeepestValues); break;
            case "graph.call": foreach (var p in File.Function(n.Member)!.Params) Give(n, p.Name, TypeOf(p.Type), DeepestValues); break;
            case "flow.branch": Give(n, "condition", "bool", DeepestValues); break;
            // From few numbers, so that it ends.
            case "flow.for": n.Set("from", random.Next(-1, 2)).Set("to", random.Next(0, 4)); break;
            // Its member says which local counts.
            case "flow.while": f.Link(Counted(n.Member, "compare.lt", random.Next(4)), "value", n, "condition"); break;
        }
    }

    /// <summary>A value for an input: none, one set on it, or a wire, from a node of the same type or of one that becomes it.</summary>
    void Give(Node n, string pin, string type, int depth, bool isWired = false, bool isExact = false)
    {
        if (!isWired && Chance(8)) return;
        if (!isWired && (depth == 0 || Chance(3)))
        {
            n.Set(pin, Constant(type));
            return;
        }
        string from = isExact || type is Plain.TextType or Plain.PointType || Chance(2) ? type : Any((string[])[.. Plain.Numbers, "bool"]);
        var output = Value(from, depth);
        f.Links.Add(new(output, new(n.Id, pin)));
    }

    End Value(string type, int depth)
    {
        var there = given.Concat(values).Where(v => v.Type == type).Select(v => v.Output).ToList();
        if (there.Count > 0 && Chance(3)) return Any(there);
        var (n, pin) = depth <= 1 || Chance(4) ? (Simple(type), "value") : Worked(type, depth - 1);
        var output = new End(n.Id, pin);
        values.Add((output, type));
        return output;
    }

    Node Simple(string type)
    {
        var variables = File.Variables.Where(v => v.Type == Named(type)).ToList();
        var locals = f.Locals.Where(l => l.Type == Named(type)).ToList();
        if (locals.Count > 0 && Chance(3)) return Make("local.get", Any(locals).Name);
        if (variables.Count > 0 && !Chance(4)) return Make("var.get", Any(variables).Name);
        var n = Make("literal", type: type).Set("value", Constant(type));
        Works[n] = type;
        return n;
    }

    /// <summary>A node that works a value of this type out of others.</summary>
    (Node Node, string Pin) Worked(string type, int depth)
    {
        if (Chance(7))
        {
            var pick = Operator("logic.pick", type, depth, "yes", "no");
            Give(pick, "condition", "bool", depth);
            return (pick, "value");
        }
        switch (type)
        {
            case "bool":
            {
                if (Chance(3)) return (Chance(3) ? Logic("logic.not", depth, "a") : Logic(Any(["logic.and", "logic.or", "logic.xor"]), depth, "a", "b"), "value");
                if (Chance(4)) return (Operator(Any(["compare.eq", "compare.ne"]), Any(["bool", Plain.PointType, Plain.TextType]), depth, "a", "b"), "value");
                if (Chance(6)) return (Operator("compare.between", Any(Plain.Numbers), depth, "value", "low", "high"), "is");
                if (Chance(6)) return (Operator("compare.near", Any(["float", "double", Plain.PointType]), depth, "a", "b"), "is");
                return (Operator(Any(["compare.eq", "compare.ne", "compare.lt", "compare.le", "compare.gt", "compare.ge"]), Any(Plain.Numbers), depth, "a", "b"), "value");
            }
            case Plain.TextType:
            {
                var join = Make("text.join").Set("pattern", "<{a}|{b}>");
                Works[join] = Plain.TextType;
                foreach (string pin in new[] { "a", "b" }) Give(join, pin, Plain.TextType, depth);
                return (join, "value");
            }
            case Plain.PointType when Chance(3):
            {
                var made = Make("make", type: Plain.PointType);
                Give(made, "X", "float", depth);
                Give(made, "Y", "float", depth);
                return (made, "value");
            }
        }
        bool isPoint = type == Plain.PointType, isFraction = isPoint || !Plain.IsWhole(type);
        if (!isPoint && Chance(6))
        {
            var turned = Make("convert", type: type);
            Works[turned] = type;
            Give(turned, "a", type, depth, isWired: true);
            return (turned, "value");
        }
        if (type == "float" && Chance(5))
            switch (random.Next(4))
            {
                case 0: return (Operator("math.dot", Plain.PointType, depth, "a", "b"), "value");
                case 1: return (Operator("math.distance", Any(["float", "double", Plain.PointType]), depth, "a", "b"), "value");
                case 2:
                    var add = Make("call", "add");
                    Give(add, "a", "float", depth);
                    Give(add, "b", "float", depth);
                    return (add, "value");
                default:
                    var parted = Make("break", type: Plain.PointType);
                    Works[parted] = Plain.PointType;
                    Give(parted, "value", Plain.PointType, depth);
                    return (parted, Any(["X", "Y"]));
            }
        if (isFraction && Chance(6))
        {
            var mixed = Operator("math.lerp", type, depth, "a", "b");
            Give(mixed, "t", type == "double" ? type : "float", depth);
            return (mixed, "value");
        }
        if (Chance(8)) return (Operator("math.clamp", type, depth, "value", "low", "high"), "value");
        if (Chance(3)) return (Operator(Any(["math.neg", "math.abs", "math.floor", "math.ceil", "math.round", "math.sign", isFraction ? "math.sqrt" : "math.abs"]), type, depth, "a"), "value");
        return (Operator(Any(["math.add", "math.sub", "math.mul", "math.div", "math.mod", "math.min", "math.max"]), type, depth, "a", "b"), "value");
    }

    Node Logic(string kind, int depth, params string[] pins)
    {
        var n = Make(kind);
        Works[n] = "bool";
        foreach (string pin in pins) Give(n, pin, "bool", depth);
        return n;
    }

    /// <summary>A node that works in the type it is set to, or in that of the first input that has a wire.</summary>
    Node Operator(string kind, string type, int depth, params string[] pins)
    {
        bool isSet = Chance(2);
        var n = Make(kind, type: isSet ? type : "");
        Works[n] = type;
        for (int i = 0; i < pins.Length; i++) Give(n, pins[i], type, depth, isWired: i == 0 && !isSet, isExact: i == 0 && !isSet);
        return n;
    }

    // ------------------------------------------------------------------ constants

    JsonNode Constant(string type)
    {
        switch (type)
        {
            case Plain.TextType: return Any(["", "a", "b", "door", "größer"]);
            case Plain.PointType: return new JsonArray(Constant("float"), Constant("float"));
            case "bool": return Chance(2);
        }
        string number = type is "float" or "double" ? random.Next(8) switch
        {
            0 => "0", 1 => "1", 2 => "-0.5", 3 => "2.5", 4 => "3000000000", 5 => "-1e20",
            _ => (random.NextDouble() * 200 - 100).ToString("R", CultureInfo.InvariantCulture),
        } : Edge(type);
        return JsonNode.Parse(number)!;
    }

    /// <summary>A whole number of a type: small, any, or the last it has.</summary>
    string Edge(string type)
    {
        bool isUnsigned = type is "byte" or "ushort" or "uint" or "ulong";
        int bits = type switch { "sbyte" or "byte" => 8, "short" or "ushort" => 16, "int" or "uint" => 32, _ => 64 };
        var (least, most) = isUnsigned ? (Int128.Zero, (Int128.One << bits) - 1) : (-(Int128.One << bits - 1), (Int128.One << bits - 1) - 1);
        var number = random.Next(6) switch
        {
            0 => least, 1 => most, 2 => least + (Int128)(random.NextDouble() * (double)(most >> 1)),
            _ => (Int128)random.Next(isUnsigned ? 0 : -3, 6),
        };
        return number.ToString(CultureInfo.InvariantCulture);
    }
}

sealed unsafe partial class SoundTests
{
    void ValuesByChanceTest()
    {
        // A larger round where this test is asked for by its name, and with a number one graph of it.
        string[] arguments = Environment.GetCommandLineArgs();
        int graphs = arguments.Contains(nameof(ValuesByChanceTest)) ? 40_000 : 400;
        int only = int.TryParse(arguments[^1], out int number) ? number : -1;
        const int Calls = 3, MostBytes = 1 << 17;
        int ended = 0, kept = 0;
        for (int seed = Math.Max(only, 0); seed < (only < 0 ? graphs : only + 1); seed++)
        {
            var made = new GraphByChance(seed, world.Text);
            string Where() => $"graph {seed}: {made.File.Write(false)}";
            bool isReadByMany = seed % 200 == 0;
            if (isReadByMany) ReadByMany(made);
            var result = GraphCompiler.Compile(GraphFile.Parse(made.File.Write(false)), world.Api, watched: seed % 2 == 0);
            if (result.Image == null) throw new Exception($"{Said(result)} in {Where()}");
            if (isReadByMany) Check(result.Image.Length < MostBytes, $"what many read is kept: {result.Image.Length} bytes");
            ulong module = world.Load(result.Image);
            var on = world.Vm.CreateInstance(module, World.Own);
            on.Watched = seed % 4 == 0;
            var plain = new PlainRun(made.File, world.Api, made.Works);
            world.Kept.Clear();
            for (int call = 0; call < Calls; call++)
            {
                bool isEnded = false;
                try { plain.Run(made.File.Function("run")!); }
                catch (DividedByNought) { isEnded = true; }
                var status = world.Host.CallHook(module, world.RunHook, (void*)on.Pointer);
                if (status == ScriptingStatus.Ok == isEnded) throw new Exception($"call {call} is {status}, and {(isEnded ? "divides by nought" : "nothing is wrong")}, in {Where()}");
                if (!plain.Kept.SequenceEqual(world.Kept)) throw new Exception($"call {call} told {string.Join(" ", world.Kept)}, and not {string.Join(" ", plain.Kept)}, in {Where()}");
                foreach (var v in made.File.Variables)
                    if (ValueOf(on, v) is var value && !Plain.AreSame(value, plain.Variables[v.Name]))
                        throw new Exception($"call {call}: {v.Name}, a {v.Type}, is {Plain.InWords(value)}, and not {Plain.InWords(plain.Variables[v.Name])}, in {Where()}");
                if (!isEnded) continue;
                ended++;
                break;
            }
            kept += plain.Kept.Count;
            on.Dispose();
            world.Host.Unload(module);
        }
        if (only < 0) Check(ended > graphs / 50 && ended < graphs / 2 && kept > graphs, $"enough of them do something: {ended} of {graphs} divide by nought, {kept} values are told");
    }

    /// <summary>So much that is read by many that it is kept: the function is put together otherwise then.</summary>
    static void ReadByMany(GraphByChance made)
    {
        var f = made.File.Function("run")!;
        const int Sums = 200, Readers = 120;
        var start = f.Nodes.Find(n => n.Kind == "entry")!;
        var after = f.OutOf(start.Id, "then");
        if (after is { } wire) f.Links.Remove(wire);
        Node? sum = null;
        for (int i = 0; i < Sums; i++)
        {
            var next = Node(f, "math.add").Set("b", 0.5);
            made.Works[next] = "float";
            if (sum != null) f.Link(sum, "value", next, "a");
            sum = next;
        }
        for (int i = 0; i < Readers; i++) f.Link(sum!, "value", Next(f, ref start, "call", "keep"), "x");
        if (after is { } on) f.Links.Add(on with { From = new(start.Id, "then") });
    }

    object ValueOf(GraphInstance on, Variable v)
    {
        void* at = on.Variable(v.Name)!.Value.Address;
        return v.Type switch
        {
            "sbyte" => *(sbyte*)at, "byte" => *(byte*)at, "short" => *(short*)at, "ushort" => *(ushort*)at, "int" => *(int*)at, "uint" => *(uint*)at, "long" => *(long*)at,
            "ulong" => *(ulong*)at, "float" => *(float*)at, "double" => *(double*)at, "bool" => *(bool*)at, "Point" => *(Point*)at, _ => ((ReflectStr*)at)->ToString(),
        };
    }
}
