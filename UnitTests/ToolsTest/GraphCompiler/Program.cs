// SPDX-License-Identifier: MIT OR Apache-2.0
// The compiler end to end: an engine API given from C#, a graph built
// through the model, written and read back as JSON, compiled, loaded into
// the VM through the scripting host and run - hooks, a loop, a handler, a
// call of its own, a wait, a method on its object, vectors, an error at its
// node, marks and a reload; then text kept in variables, a record's field
// and a local. Run with `zig build test-managed`.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Fluxion.Graph;
using Fluxion.Graph.Compiler;
using Fluxion.Reflect;
using Fluxion.Scripting;

#pragma warning disable CS0649 // written through reflection

struct Body
{
    public float Health;
}

struct Vec2
{
    public float X, Y;
}

struct Tag
{
    public int Id;
    public ReflectStr Name;
}

static unsafe class Program
{
    static int checks;
    static readonly List<float> logged = [];
    static ScriptHandles handles = null!;
    static uint entityClass;

    static void Check(bool condition, string what)
    {
        checks++;
        if (!condition) throw new Exception("check failed: " + what);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Add(void* context, void** args, void* result) => *(float*)result = *(float*)args[0] + *(float*)args[1];

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Log(void* context, void** args, void* result) => logged.Add(*(float*)args[0]);

    /// <summary>Its text's UTF-8 bytes, counted, and the text kept to be read.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Measure(void* context, void** args, void* result)
    {
        var text = (ReflectStr*)args[0];
        measured.Add(text->ToString());
        *(float*)result = text->Length;
    }

    static readonly List<string> measured = [];

    /// <summary>"n" and the number, in one room each call writes again, as the engine's text results are.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void NameOf(void* context, void** args, void* result)
    {
        const int RoomSize = 16;
        if (room == null) room = (byte*)NativeMemory.Alloc(RoomSize);
        int length = Encoding.UTF8.GetBytes($"n{*(int*)args[0]}", new Span<byte>(room, RoomSize));
        *(ReflectStr*)result = new ReflectStr(room, (nuint)length);
    }

    static byte* room;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Heal(void* context, void** args, void* result)
    {
        var b = (Body*)handles.Get(*(ulong*)args[0], entityClass);
        if (b == null)
        {
            FluxionScripting.Raise(1, "a dead entity");
            return;
        }
        *(float*)result = b->Health += *(float*)args[1];
    }

    static Node Node(Function f, string kind, string member = "", string type = "")
    {
        var n = f.Put(kind);
        n.Member = member;
        n.Type = type;
        return n;
    }

    static Function Hook(GraphFile g, string name, out Node start)
    {
        var f = new Function { Name = name, Kind = FunctionKind.Hook };
        g.Functions.Add(f);
        start = f.Put("entry");
        return f;
    }

    /// <summary>The graph the test runs, version 2 with one more variable.</summary>
    static GraphFile Mover(int version, out uint divide)
    {
        var g = new GraphFile { Name = "mover", Doc = "moves, counts, waits" };
        g.Variables.Add(new() { Name = "total", Type = "float", Default = 1.5 });
        g.Variables.Add(new() { Name = "count", Type = "int" });
        g.Variables.Add(new() { Name = "pos", Type = "Vec2", Default = new JsonArray(1, 2), Exported = true });
        if (version == 2) g.Variables.Insert(0, new() { Name = "extra", Type = "long", Default = 9 });

        // update(dt): total = add(total, dt); acc = 0+1+2; log(acc); if total > 2, emit hit(total).
        var u = Hook(g, "update", out var start);
        u.Locals.Add(new() { Name = "acc", Type = "float" });
        var total = Node(u, "var.get", "total");
        var add = Node(u, "call", "add");
        var set = Node(u, "var.set", "total");
        u.Link(total, "value", add, "a");
        u.Link(start, "dt", add, "b");
        u.Link(add, "value", set, "value");
        u.Link(start, "then", set, "in");
        var loop = Node(u, "flow.for").Set("from", 0).Set("to", 3);
        u.Link(set, "then", loop, "in");
        var acc = Node(u, "local.get", "acc");
        var sum = Node(u, "math.add");
        var accSet = Node(u, "local.set", "acc");
        u.Link(acc, "value", sum, "a");
        u.Link(loop, "index", sum, "b");
        u.Link(sum, "value", accSet, "value");
        u.Link(loop, "body", accSet, "in");
        var log = Node(u, "call", "log");
        u.Link(loop, "then", log, "in");
        u.Link(acc, "value", log, "x");
        var more = Node(u, "compare.gt").Set("b", 2);
        u.Link(set, "value", more, "a");
        var branch = Node(u, "flow.branch");
        u.Link(log, "then", branch, "in");
        u.Link(more, "value", branch, "condition");
        var emit = Node(u, "event.emit", "hit");
        u.Link(branch, "true", emit, "in");
        u.Link(set, "value", emit, "payload");

        // on hit: count = count + 1.
        var h = new Function { Name = "on_hit", Kind = FunctionKind.Handler, Event = "hit" };
        g.Functions.Add(h);
        var hs = h.Put("entry");
        var count = Node(h, "var.get", "count");
        var inc = Node(h, "math.add").Set("b", 1);
        var countSet = Node(h, "var.set", "count");
        h.Link(count, "value", inc, "a");
        h.Link(inc, "value", countSet, "value");
        h.Link(hs, "then", countSet, "in");

        // twice(x) = x * 2, a function of its own.
        var tw = new Function { Name = "twice", Params = [new("x", "float")], Result = "float" };
        g.Functions.Add(tw);
        var ts = tw.Put("entry");
        var mul = Node(tw, "math.mul").Set("b", 2);
        var ret = Node(tw, "return");
        tw.Link(ts, "x", mul, "a");
        tw.Link(mul, "value", ret, "value");
        tw.Link(ts, "then", ret, "in");

        // score() -> int: twice(count).
        var sc = Hook(g, "score", out var ss);
        var call = Node(sc, "graph.call", "twice");
        var sret = Node(sc, "return");
        sc.Link(Node(sc, "var.get", "count"), "value", call, "x");
        sc.Link(ss, "then", call, "in");
        sc.Link(call, "then", sret, "in");
        sc.Link(call, "value", sret, "value");

        // ready(): wait half a second, then count = 100.
        var rd = Hook(g, "ready", out var rs);
        var wait = Node(rd, "flow.wait").Set("seconds", 0.5);
        var hundred = Node(rd, "var.set", "count").Set("value", 100);
        rd.Link(rs, "then", wait, "in");
        rd.Link(wait, "then", hundred, "in");

        // touch(): log(self.heal()), its amount the API's default, 5.
        var to = Hook(g, "touch", out var tos);
        var heal = Node(to, "call", "Entity.heal");
        var tlog = Node(to, "call", "log");
        to.Link(Node(to, "self"), "value", heal, "self");
        to.Link(tos, "then", heal, "in");
        to.Link(heal, "then", tlog, "in");
        to.Link(heal, "value", tlog, "x");

        // move(): pos = pos + Vec2(1, 1) * 2; log(length(pos)).
        var mv = Hook(g, "move", out var ms);
        var one = Node(mv, "make", type: "Vec2").Set("X", 1).Set("Y", 1);
        var scale = Node(mv, "math.scale").Set("b", 2);
        var shift = Node(mv, "math.add");
        var posSet = Node(mv, "var.set", "pos");
        var len = Node(mv, "math.length");
        var mlog = Node(mv, "call", "log");
        mv.Link(one, "value", scale, "a");
        mv.Link(Node(mv, "var.get", "pos"), "value", shift, "a");
        mv.Link(scale, "value", shift, "b");
        mv.Link(shift, "value", posSet, "value");
        mv.Link(ms, "then", posSet, "in");
        mv.Link(posSet, "value", len, "a");
        mv.Link(posSet, "then", mlog, "in");
        mv.Link(len, "value", mlog, "x");

        // greet(): log(measure("héllo")), then log(measure("")), the second text left unset.
        var gr = Hook(g, "greet", out var gs);
        var hello = Node(gr, "call", "measure").Set("text", "héllo");
        var glog = Node(gr, "call", "log");
        var empty = Node(gr, "call", "measure");
        var elog = Node(gr, "call", "log");
        gr.Link(gs, "then", hello, "in");
        gr.Link(hello, "then", glog, "in");
        gr.Link(hello, "value", glog, "x");
        gr.Link(glog, "then", empty, "in");
        gr.Link(empty, "then", elog, "in");
        gr.Link(empty, "value", elog, "x");

        // boom(): count = count / 0.
        var bm = Hook(g, "boom", out var bs);
        var div = Node(bm, "math.div").Set("b", 0);
        var bset = Node(bm, "var.set", "count");
        bm.Link(Node(bm, "var.get", "count"), "value", div, "a");
        bm.Link(div, "value", bset, "value");
        bm.Link(bs, "then", bset, "in");
        divide = div.Id;
        return g;
    }

    /// <summary>A graph keeping text: in a variable, a record's field and a local, given to it and waited on. Version 2
    /// puts a variable before them.</summary>
    static GraphFile Wordy(int version, string text)
    {
        var g = new GraphFile { Name = "wordy" };
        if (version == 2) g.Variables.Add(new() { Name = "first", Type = "int", Default = 4 });
        g.Variables.Add(new() { Name = "greeting", Type = text, Default = "hello", Exported = true });
        g.Variables.Add(new() { Name = "tag", Type = "Tag", Default = new JsonObject { ["Id"] = 7, ["Name"] = "seven" } });

        // pair() -> text: greeting = name(1); return name(2), the first kept though the engine wrote the second where it was.
        var pa = Hook(g, "pair", out var ps);
        var first = Node(pa, "call", "name").Set("id", 1);
        var set = Node(pa, "var.set", "greeting");
        var second = Node(pa, "call", "name").Set("id", 2);
        var ret = Node(pa, "return");
        pa.Link(ps, "then", first, "in");
        pa.Link(first, "then", set, "in");
        pa.Link(first, "value", set, "value");
        pa.Link(set, "then", second, "in");
        pa.Link(second, "then", ret, "in");
        pa.Link(second, "value", ret, "value");

        // rename(name): tag = Tag(8, name); measure(word), a local whose text starts as "local".
        var rn = Hook(g, "rename", out var rs);
        rn.Locals.Add(new() { Name = "word", Type = text, Default = "local" });
        var make = Node(rn, "make", type: "Tag").Set("Id", 8);
        var tagSet = Node(rn, "var.set", "tag");
        var measure = Node(rn, "call", "measure");
        rn.Link(rs, "name", make, "Name");
        rn.Link(make, "value", tagSet, "value");
        rn.Link(rs, "then", tagSet, "in");
        rn.Link(tagSet, "then", measure, "in");
        rn.Link(Node(rn, "local.get", "word"), "value", measure, "text");

        // later(name): wait a second, then greeting = name.
        var lt = Hook(g, "later", out var ls);
        var wait = Node(lt, "flow.wait").Set("seconds", 1);
        var late = Node(lt, "var.set", "greeting");
        lt.Link(ls, "then", wait, "in");
        lt.Link(wait, "then", late, "in");
        lt.Link(ls, "name", late, "value");

        // made(): tag = Tag(2, "made"), a record with text made of constants.
        var md = Hook(g, "made", out var mds);
        var made = Node(md, "make", type: "Tag").Set("Id", 2).Set("Name", "made");
        var madeSet = Node(md, "var.set", "tag");
        md.Link(made, "value", madeSet, "value");
        md.Link(mds, "then", madeSet, "in");
        return g;
    }

    static int Main(string[] only)
    {
        using (var world = new World()) checks += SaidTests.RunAll(world) + LifeTests.RunAll();
        using (var world = new World()) checks += SoundTests.RunAll(world, only);
        if (only.Length > 0) return 0;

        // The engine's API, from C#.
        using var types = new Registry();
        types.AddClrTypes();
        var f32 = types.Of<float>();
        var i32 = types.Of<int>();
        var vec2 = types.Record<Vec2>("Vec2");
        using var api = new ScriptApi(types);
        api.AddFunction(new ScriptFunction("add", &Add, f32, [f32, f32], ["a", "b"], "a + b", flags: ApiDescription.PureFlag));
        api.AddFunction(new ScriptFunction("log", &Log, default, [f32], ["x"]));
        var text = types.Of<ReflectStr>();
        api.AddFunction(new ScriptFunction("measure", &Measure, f32, [text], ["text"]));
        entityClass = api.AddClass("Entity", types.Record<Body>(), methods: new ScriptFunction("heal", &Heal, f32, [f32], ["amount"], defaults: [BitConverter.GetBytes(5f)]));
        uint hit = api.AddEvent("hit", f32);
        api.AddEvent("moved", vec2);
        uint update = api.AddHook("update", default, [f32], ["dt"]);
        uint score = api.AddHook("score", i32);
        uint ready = api.AddHook("ready"), touch = api.AddHook("touch"), move = api.AddHook("move"), boom = api.AddHook("boom"), greet = api.AddHook("greet");
        api.AddFunction(new ScriptFunction("name", &NameOf, text, [i32], ["id"]));
        api.AddEvent("tagged", types.Record<Tag>("Tag"));
        uint pair = api.AddHook("pair", text), rename = api.AddHook("rename", default, [text], ["name"]);
        uint later = api.AddHook("later", default, [text], ["name"]), made = api.AddHook("made");

        // Its description, as the editor and the compiler read it.
        var desc = ApiDescription.Parse(api.Describe());
        Check(desc.Function("add") is { Pure: true } && desc.Function("log") is { Pure: false }, "pure as flagged");
        Check(desc.Function("Entity.heal") is { } hl && hl.Params.Count == 2 && hl.Params[0].Type == desc.Handle, "a method takes the handle first");
        Check(desc.Function("Entity.heal")!.Params[1].Default?.GetValue<double>() == 5 && desc.Function("log")!.Params[0].Default == null, "a parameter's default");
        Check(desc.Function("add")!.Params[0] == new ParamInfo("a", "float"), "two parameters that say the same are the same");
        Check(desc.Type("Vec2") is { Kind: TypeKind.Record, Size: 8 } v && v.Fields.Count == 2 && v.Fields[1] == new FieldInfo("Y", "float", 4), "a record's fields");
        Check(desc.Hooks["score"].Result == "int" && desc.Events["hit"].Payload == "float" && desc.Float == "float" && desc.Int == "int", "hooks, events, scalars");

        // The graph, through JSON and back.
        var graph = Mover(1, out uint divide);
        string json = graph.Write();
        var read = GraphFile.Parse(json);
        Check(read.Write() == json && read.Functions.Count == graph.Functions.Count && read.Variable("pos")!.Exported, "the file round trip");
        var catalog = new Catalog(desc, read);
        var upd = read.Function("update")!;
        Check(catalog.Pins(upd, upd.Nodes[0]).Any(p => p.Name == "dt" && p.Type == "float" && p.Output), "the start gives the hook's parameters");
        Check(catalog.Pins(upd, upd.Node(3)!) is var addPins && !addPins.Any(p => p.Exec), "a pure call has no run pins");
        Check(catalog.Entries(upd).Any(e => e.Kind == "call" && e.Member == "Entity.heal" && e.Category == "Entity"), "the palette lists the methods");
        var healNode = read.Function("touch")!.Nodes.First(n => n.Member == "Entity.heal");
        Check(catalog.DescribedDefault(healNode, "amount")?.GetValue<double>() == 5 && catalog.DescribedDefault(healNode, "self") == null,
              "what an unset input is given, for the editor to show");

        var compiled = GraphCompiler.Compile(read, desc);
        Check(compiled.Image != null, "compiled: " + string.Join("; ", compiled.Problems));

        // Loaded into the VM through the host, on an entity.
        using var events = new ScriptEvents(api);
        var host = new ScriptHost(api, events);
        var vm = new GraphRuntime(host, "graph", [GraphFile.Extension]);
        Check(host.Load("res://mover.fxgraph", compiled.Image!, out ulong mover) == ScriptingStatus.Ok,
              "loaded: " + string.Join("; ", host.Diagnostics(mover).Select(d => d.Message)));
        handles = new ScriptHandles(api);
        var hero = (Body*)NativeMemory.AllocZeroed((nuint)sizeof(Body));
        hero->Health = 50;
        ulong heroHandle = handles.Create(entityClass, hero);
        var on = vm.CreateInstance(mover, heroHandle);
        float Float(string name) => *(float*)on.Variable(name)!.Value.Address;
        int Int(string name) => *(int*)on.Variable(name)!.Value.Address;
        Check(Float("total") == 1.5f && Int("count") == 0, "the variables start at their defaults");

        float dt = 0.25f;
        void** args = stackalloc void*[] { &dt };
        for (int i = 0; i < 3; i++) Check(host.CallHook(mover, update, (void*)on.Pointer, args) == ScriptingStatus.Ok, "update ran");
        Check(Float("total") == 2.25f && logged.SequenceEqual([3f, 3f, 3f]), $"the loop and the pure call: {Float("total")} {string.Join(",", logged)}");
        Check(Int("count") == 1, "the handler ran on the third, the one over 2");
        int points = 0;
        Check(host.CallHook(mover, score, (void*)on.Pointer, null, &points) == ScriptingStatus.Ok && points == 2, "a function of its own: " + points);

        Check(host.CallHook(mover, ready, (void*)on.Pointer) == ScriptingStatus.Ok && vm.Waiting == 1 && Int("count") == 1, "waiting");
        Check(vm.Tick(0.3) == 0 && vm.Tick(0.3) == 1 && vm.Waiting == 0 && Int("count") == 100, "went on after half a second");

        logged.Clear();
        Check(host.CallHook(mover, touch, (void*)on.Pointer) == ScriptingStatus.Ok && hero->Health == 55 && logged.SequenceEqual([55f]), "a method on self, given its default");
        Check(host.CallHook(mover, move, (void*)on.Pointer) == ScriptingStatus.Ok && logged[^1] == 5, "vectors: " + logged[^1]);
        var pos = *(Vec2*)on.Variable("pos")!.Value.Address;
        Check(pos.X == 3 && pos.Y == 4, "pos moved");

        logged.Clear();
        Check(host.CallHook(mover, greet, (void*)on.Pointer) == ScriptingStatus.Ok && measured.SequenceEqual(["héllo", ""]) && logged.SequenceEqual([6f, 0f]),
              $"text given to a call: {string.Join(",", measured)} {string.Join(",", logged)}");

        Check(host.CallHook(mover, boom, (void*)on.Pointer) == ScriptingStatus.Raised, "a division by zero raises");
        var ds = host.Diagnostics(mover);
        Check(ds.Length == 1 && ds[0].Line == divide && ds[0].Code == (int)GraphError.Divide && Int("count") == 100, $"at its node: {ds.FirstOrDefault()}");

        // Watched: the nodes light up as they run.
        var watched = GraphCompiler.Compile(read, desc, watched: true);
        Check(host.Reload(mover, watched.Image!) == ScriptingStatus.Ok, "reloaded with marks");
        var lit = new List<uint>();
        vm.Marked += mark => { if (mark.Kind == MarkKind.Ran) lit.Add(mark.Number); };
        host.CallHook(mover, score, (void*)on.Pointer, null, &points);
        Check(lit.Count == 0, "nobody watches it yet");
        on.Watched = true;
        host.CallHook(mover, score, (void*)on.Pointer, null, &points);
        var scoreFn = read.Function("score")!;
        Check(lit.Count == 5 && lit[0] == scoreFn.Nodes[0].Id && lit[^1] == scoreFn.Nodes[2].Id, "watched: " + string.Join(",", lit));

        // Reloaded with one more variable: the rest carried over by name.
        var v2 = GraphCompiler.Compile(Mover(2, out _), desc);
        Check(host.Reload(mover, v2.Image!) == ScriptingStatus.Ok, "reloaded");
        Check(Float("total") == 2.25f && Int("count") == 100 && *(long*)on.Variable("extra")!.Value.Address == 9, "migrated");

        // What the compiler refuses, at the node.
        var bad = Mover(1, out _);
        var bu = bad.Function("update")!;
        var nope = Node(bu, "call", "nope");
        bu.Link(bu.Nodes.First(n => n.Kind == "flow.branch"), "false", nope, "in");
        bad.Functions.Add(new Function { Name = "nohook", Kind = FunctionKind.Hook });
        var problems = GraphCompiler.Compile(bad, desc).Problems;
        Check(problems.Count == 2 && problems.Any(p => p.Function == "update" && p.Node == nope.Id && p.Message.Contains("nope")) &&
              problems.Any(p => p.Function == "nohook"), "problems: " + string.Join("; ", problems));

        // Text kept: the instance's own in its variables, the calls' own while they run and wait.
        string textType = desc.Types.Values.First(t => t.Kind == TypeKind.String).Name;
        var wordy = GraphCompiler.Compile(Wordy(1, textType), desc);
        Check(wordy.Image != null, "text compiled: " + string.Join("; ", wordy.Problems));
        Check(host.Load("res://wordy.fxgraph", wordy.Image!, out ulong words) == ScriptingStatus.Ok,
              "text loaded: " + string.Join("; ", host.Diagnostics(words).Select(d => d.Message)));
        var said = vm.CreateInstance(words);
        string Said(string name) => ((ReflectStr*)said.Variable(name)!.Value.Address)->ToString();
        Tag* Tagged() => (Tag*)said.Variable("tag")!.Value.Address;
        Check(Said("greeting") == "hello" && Tagged()->Id == 7 && Tagged()->Name.ToString() == "seven" && said.AtInitial("greeting") &&
              said.AtInitial("tag"), "text variables start at their defaults");
        ReflectStr returned;
        Check(host.CallHook(words, pair, (void*)said.Pointer, null, &returned) == ScriptingStatus.Ok && returned.ToString() == "n2" &&
              Said("greeting") == "n1" && !said.AtInitial("greeting"), $"two engine texts, each kept: {returned} {Said("greeting")}");
        var given = (byte*)NativeMemory.Alloc(16);
        var name = new ReflectStr(given, (nuint)Encoding.UTF8.GetBytes("renamed", new Span<byte>(given, 16)));
        void** named = stackalloc void*[] { &name };
        measured.Clear();
        Check(host.CallHook(words, rename, (void*)said.Pointer, named) == ScriptingStatus.Ok, "renamed");
        new Span<byte>(given, 16).Fill((byte)'x');
        Check(Tagged()->Id == 8 && Tagged()->Name.ToString() == "renamed" && measured.SequenceEqual(["local"]),
              $"given text kept in a record's field, a local's text: {Tagged()->Name} {string.Join(",", measured)}");
        name = new ReflectStr(given, (nuint)Encoding.UTF8.GetBytes("waiting", new Span<byte>(given, 16)));
        Check(host.CallHook(words, later, (void*)said.Pointer, named) == ScriptingStatus.Ok && vm.Waiting == 1, "waiting with text");
        new Span<byte>(given, 16).Fill((byte)'x');
        host.CallHook(words, pair, (void*)said.Pointer, null, &returned);
        Check(vm.Tick(1) == 1 && Said("greeting") == "waiting", "a wait keeps the text it was given: " + Said("greeting"));
        Check(host.CallHook(words, made, (void*)said.Pointer) == ScriptingStatus.Ok && Tagged()->Id == 2 && Tagged()->Name.ToString() == "made",
              "a record with text made of constants");
        fixed (byte* hello = "hello"u8)
        {
            var back = new ReflectStr(hello, 5);
            said.Set("greeting", &back);
        }
        Check(Said("greeting") == "hello" && said.AtInitial("greeting"), "set from outside, its text copied");
        Check(host.Reload(words, GraphCompiler.Compile(Wordy(2, textType), desc).Image!) == ScriptingStatus.Ok, "text reloaded");
        Check(Said("greeting") == "hello" && Tagged()->Name.ToString() == "made" && *(int*)said.Variable("first")!.Value.Address == 4,
              "text moved by name on a reload");
        said.Dispose();
        NativeMemory.Free(given);

        // The C# opcodes are the C core's.
        for (var op = Op.Nop; op < Op.Count; op++)
            Check(GraphRuntime.OpInfo(op).Name?.Replace("_", "") == op.ToString().Replace("To", "").ToUpperInvariant(), $"opcode {op}");
        Check(GraphRuntime.OpInfo(Op.Count).Name == null, "as many opcodes");

        // The instance, then the host, then the VM it runs on.
        on.Dispose();
        host.Dispose();
        vm.Dispose();
        handles.Dispose();
        NativeMemory.Free(hero);
        Console.WriteLine($"Fluxion.Graph.Compiler: {checks} checks passed");
        return 0;
    }
}
