// SPDX-License-Identifier: MIT OR Apache-2.0
// One function to code: its frame, its instructions, and the nodes that run in
// their order. What the values are worked out by is in FunctionValues.cs, the
// marks for who watches in FunctionMarks.cs, what is told besides problems in
// FunctionWarnings.cs.
using System.Text.Json.Nodes;

namespace Fluxion.Graph.Compiler;

/// <summary>A place in the frame: in its constants, or in its values after them.</summary>
readonly record struct Slot(int Offset, bool Const)
{
    public Slot At(int bytes) => this with { Offset = Offset + bytes };
}

/// <summary>A value in the frame. One that <paramref name="Changes"/> is written again by another node: a local, or what a
/// node that runs gave.</summary>
readonly record struct Val(Slot Slot, TypeInfo Type, bool Changes = false);

/// <summary>What an instruction works with: a place in the frame, a place in the code, or a number.</summary>
readonly struct Operand
{
    public Slot? Slot { get; private init; }
    public Label? Label { get; private init; }
    public uint Number { get; private init; }

    public static implicit operator Operand(Val v) => new() { Slot = v.Slot };
    public static implicit operator Operand(Slot s) => new() { Slot = s };
    public static implicit operator Operand(Label l) => new() { Label = l };
    public static implicit operator Operand(uint number) => new() { Number = number };
    public static implicit operator Operand(int number) => new() { Number = checked((uint)number) };
}

sealed class Label
{
    public int Pc = -1;
    public readonly List<int> Patches = [];
}

/// <summary>Where a run goes when it reaches a pin no link leaves: a jump back to <paramref name="Within"/>, the sequence or
/// loop it is in, or a return. <paramref name="Outer"/> is where that one goes on in turn, <paramref name="Leave"/> where a loop
/// goes on that is left.</summary>
sealed record Cont(int Id, Label? Target, uint Within = 0, Cont? Outer = null, Label? Leave = null)
{
    /// <summary>What a return from inside of it has to do first.</summary>
    public Action? Close { get; init; }
}

/// <param name="keepsValues">Values that many read and nothing changes are worked out once, on the way to all who read them.
/// That is only for a function that is very large without it: it works them out though the run may come to none of those.</param>
sealed partial class FunctionCompiler(Module m, Function f, uint index, CompileResult told, bool keepsValues = false)
{
    /// <summary>The most words of code a function may come to. Nodes reached from both ways of many sequences or loops, one
    /// within the other, are made once for each way, which doubles with every one of them.</summary>
    const int MostCode = 1 << 19;
    /// <summary>How often one node may be written out, where all sequences and loops together do not have more ways: what doubles
    /// with each of them is told long before it comes to the most code.</summary>
    const int MostTimesWritten = 1 << 12;
    /// <summary>From this many words on code that is mostly values is made with those kept that can be.</summary>
    const int ManyWords = 1 << 16;
    /// <summary>The most bytes of values a function may have at once: the VM takes no larger frame.</summary>
    const int MostValues = 1 << 18;
    /// <summary>How often a node is gone over once a problem was found: on some ways to it more may be wrong than on others, but no
    /// code is kept, so not on each of thousands.</summary>
    const int MostTimesInVain = 8;
    const int MostParams = Module.MostParams;

    readonly Catalog cat = m.Catalog;
    readonly ApiDescription api = m.Catalog.Api;
    readonly FunctionIndex nodes = new(f);
    FunctionFlow? flow;
    readonly List<uint> code = [];
    readonly List<int> valueOperands = [];
    readonly List<byte> constants = [];
    readonly Dictionary<(string Bytes, ulong Few, int Size, int Align), int> constantAt = [];
    int valueSize;
    readonly Dictionary<End, Val> outputs = [], memo = [];
    readonly Dictionary<(uint, string, int), Label> labels = new(f.Nodes.Count);
    readonly Dictionary<string, Val> locals = [];
    /// <summary>What is left to compile, the next on top: a node's ways on are put here and not gone into, so a run of
    /// thousands of nodes needs no deeper stack than one of two.</summary>
    readonly Stack<Action> left = new();
    readonly HashSet<(uint, string?, Link?, string)> tellings = [];
    readonly HashSet<Link> toldWires = [];
    readonly HashSet<uint> toldNodes = [];
    readonly Dictionary<uint, int> inVain = [], written = [];
    uint node, lineNode;
    int conts = 1;
    TypeInfo? result;
    /// <summary>Whether what the function is called by is not known, so its Start gives what cannot be said.</summary>
    bool unknownStart;

    public string Name => f.Name;
    public Catalog Catalog => cat;

    CompileError Error(FormattableString words) => new(node, words);
    TypeInfo Type(string name) => m.Type(name, node);

    /// <summary>A problem, told once however often the node is compiled.</summary>
    void Tell(uint at, FormattableString words, string? pin = null, Link? wire = null, Repair repair = Repair.None, string? newName = null)
    {
        if (wire is { } l) toldWires.Add(l);
        toldNodes.Add(at);
        var problem = Problem.Of(f.Name, at, words) with { Pin = pin, Wire = wire, Repair = repair, NewName = newName };
        if (tellings.Add((at, pin, wire, problem.Message))) told.Problems.Add(problem);
    }

    /// <summary>A type by its name, or an unknown one when there is none: the problem is told, and compiling goes on.</summary>
    TypeInfo TypeOrTell(string name, string of)
    {
        try { return Type(name); }
        catch (CompileError e)
        {
            Tell(0, $"{of}: {e.Words}");
            return Module.Unknown;
        }
    }

    /// <summary>The function's code, or null: its problems, all that were found, are in the result.</summary>
    public FunctionImage? Compile()
    {
        cat.Index(f);
        try { return CompileIndexed(); }
        catch (CompileError e) { Tell(e.Node, e.Words); }
        // A fault of the compiler's own, or a graph of a kind nobody thought of: told as the graph's problems are.
        catch (Exception e) when (e is not OutOfMemoryException) { Tell(node, $"the compiler cannot make this: {e.Message}"); }
        finally { cat.Forget(); }
        return null;
    }

    FunctionImage? CompileIndexed()
    {
        var (problems, lines) = (told.Problems.Count, m.Image.Lines.Count);
        uint ev = ImageFormat.None;
        if (f.Kind == FunctionKind.Hook && !api.Hooks.ContainsKey(f.Name))
        {
            Tell(0, $"the engine has no hook called {f.Name}");
            unknownStart = true;
        }
        if (f.Kind == FunctionKind.Handler)
        {
            if (api.Event(f.Event) is { } e) ev = m.Import(ImportKind.Event, e.Name, e.Payload);
            else
            {
                Tell(0, $"the engine has no event called {f.Event}");
                unknownStart = true;
            }
        }
        if (cat.File.Functions.Count(g => g.Name == f.Name) > 1) Tell(0, $"two functions called {f.Name}");
        foreach (var same in f.Nodes.GroupBy(n => n.Id).Where(g => g.Count() > 1 || g.Key == 0))
            Tell(same.Key, same.Key == 0 ? (FormattableString)$"a node with the number 0, which none may have" : $"{same.Count()} nodes with the number {same.Key}", repair: Repair.GiveNewNumber);
        var ps = cat.Params(f);
        if (ps.Count > MostParams) Tell(0, $"takes {ps.Count} values, more than the {MostParams} a call can give");
        string res = cat.Result(f);
        result = res.Length > 0 ? TypeOrTell(res, "what it gives") : null;
        var entries = f.Nodes.Where(n => n.Kind == "entry").ToList();
        if (entries.Count != 1)
        {
            if (!unknownStart) Tell(0, entries.Count == 0 ? (FormattableString)$"no Start node" : $"more than one Start node");
            return null;
        }
        flow = new(cat, f, nodes, entries[0]);
        var slots = new List<Val>();
        var named = new List<ParamImage>();
        foreach (var p in ps)
        {
            var v = Alloc(TypeOrTell(p.Type, p.Name));
            slots.Add(v);
            if (v.Type != Module.Unknown)
                try { named.Add(m.Told(p)); }
                catch (CompileError e) { Tell(0, $"{p.Name}: {e.Words}"); }
            if (!outputs.TryAdd(new(entries[0].Id, p.Name), v)) Tell(0, $"takes two values called {p.Name}");
        }
        LayLocals();
        TellRings();

        // All of them may share one end.
        mostTimesWritten = Math.Max(MostTimesWritten, 2 * flow.Reached.Sum(visit => cat.Pins(f, visit.Node).Count(p => p.Output && p.Exec)));
        left.Push(() => Run(entries[0].Id, new Cont(0, null)));
        while (left.TryPop(out var next) && !IsTooLarge && !RepeatsValues)
        {
            try { next(); }
            // Of a step after a node's own: at the end of a way, or once a loop is over.
            catch (CompileError e) { Tell(e.Node, e.Words); }
            RepeatsValues = !keepsValues && code.Count > ManyWords && flow.CanKeep && AreMostlyValues && told.Problems.Count == problems;
        }
        if (RepeatsValues)
        {
            m.Image.Lines.RemoveRange(lines, m.Image.Lines.Count - lines);
            return null;
        }
        // The values go after the constants: their operands move by as much.
        int shift = (constants.Count + 15) & ~15;
        int frame = shift + (valueSize + 15 & ~15);
        if (IsTooLarge || frame > MostValues) TellOfSize(frame);
        if (told.Problems.Count > problems) return null;

        foreach (var l in labels.Values)
            if (l.Pc < 0 && l.Patches.Count > 0) throw new InvalidOperationException("a jump to nowhere");
        foreach (int i in valueOperands) code[i] += (uint)shift;
        WriteSockets(shift);
        uint flags = f.Kind switch
        {
            FunctionKind.Handler => ImageFormat.FunctionHandler,
            FunctionKind.Function when f.Connectable => ImageFormat.FunctionConnectable,
            _ => 0,
        };
        return new(f.Name, Module.Signature(ps.Select(p => p.Type), res), flags, ev, [.. code], (uint)frame, [.. constants],
                   [.. slots.Select(s => ((uint)(s.Slot.Offset + shift), (uint)s.Type.Size))], (uint)(result?.Size ?? 0)) { Named = named };
    }

    // ------------------------------------------------------------------ size

    int mostTimesWritten;
    /// <summary>The node that is written out more often than any should be.</summary>
    uint? writtenTooOften;
    /// <summary>The words of code that values came to, the most of them one input did, and the node it is of.</summary>
    int wordsOfValues, mostWords;
    uint mostWordsAt;

    /// <summary>It was not compiled to its end, for most of it is values worked out anew for each who reads them, and some of
    /// those can be kept.</summary>
    public bool RepeatsValues { get; private set; }

    bool IsTooLarge => writtenTooOften != null || code.Count > MostCode;
    bool AreMostlyValues => writtenTooOften == null && wordsOfValues > code.Count / 2;

    void TellOfSize(int frame)
    {
        if (writtenTooOften is { } often)
            Tell(often, $"the code becomes too large: many sequences or loops lie one within the other and lead to this node, which is written out for each way to it. Put it in a function of its own");
        else if (AreMostlyValues)
            Tell(mostWordsAt, $"the code becomes too large: most of it is values, which are worked out again for each node that reads them, as this one does. Keep in a local value what many read");
        else if (code.Count > MostCode) Tell(0, $"the code becomes too large. Put part of it in a function of its own");
        else Tell(0, $"holds {frame} bytes of values, more than the {MostValues} a call may have. Put part of it in a function of its own");
    }

    void LayLocals()
    {
        foreach (var l in f.Locals)
        {
            if (locals.ContainsKey(l.Name))
            {
                Tell(0, $"two locals called {l.Name}");
                continue;
            }
            var t = TypeOrTell(l.Type, $"local {l.Name}");
            var texts = new List<(int At, string Text)>();
            byte[] initial = new byte[t.Size];
            try { initial = m.Bytes(t, l.Default, texts); }
            catch (CompileError e) { Tell(0, $"local {l.Name}: {e.Words}"); }
            var local = locals[l.Name] = new(Constant(initial, t.Alignment, shared: false), t, Changes: true);
            // Its text, set as each call starts: the constants it starts as leave it empty.
            foreach (var (at, s) in texts) Text(local.Slot.At(at), s);
        }
    }

    static readonly FormattableString Ringed = $"these nodes wait for each other: what they give is worked out from itself";

    void TellRings()
    {
        foreach (var n in f.Nodes)
            if (flow!.IsInRing(n) && flow.IsWanted(n)) Tell(n.Id, Ringed);
    }

    // ------------------------------------------------------------------ frame

    static int AlignOf(TypeInfo t) => Math.Clamp(Math.Max(t.Alignment, t.Size >= 8 ? 8 : t.Size >= 4 ? 4 : 1), 1, 16);

    Val Alloc(TypeInfo t)
    {
        int a = AlignOf(t);
        valueSize = (valueSize + a - 1) & -a;
        var v = new Val(new(valueSize, false), t);
        valueSize += Math.Max(t.Size, 1);
        return v;
    }

    /// <summary>Bytes in the constants, shared with an equal one unless they are a local's, which code changes.</summary>
    Slot Constant(byte[] bytes, int align, bool shared = true)
    {
        // Nearly all are a number: no text is made to look for one.
        ulong few = 0;
        if (bytes.Length <= sizeof(ulong))
            foreach (byte b in bytes) few = few << 8 | b;
        var key = (bytes.Length <= sizeof(ulong) ? "" : Convert.ToHexString(bytes), few, bytes.Length, align);
        if (shared && constantAt.TryGetValue(key, out int at)) return new(at, true);
        align = Math.Clamp(Math.Max(align, bytes.Length >= 8 ? 8 : bytes.Length >= 4 ? 4 : 1), 1, 16);
        while (constants.Count % align != 0) constants.Add(0);
        at = constants.Count;
        constants.AddRange(bytes.Length == 0 ? [0] : bytes);
        if (shared) constantAt[key] = at;
        return new(at, true);
    }

    /// <summary>A value set on a pin: a constant, or one with its text pointed at in the image's strings by TEXT
    /// instructions.</summary>
    Val Constant(TypeInfo t, JsonNode? v)
    {
        var texts = new List<(int At, string Text)>();
        var bytes = m.Bytes(t, v, texts, node);
        if (!m.HoldsText(t)) return new(Constant(bytes, t.Alignment), t);
        var d = Alloc(t);
        if (t.Kind == TypeKind.String && texts.Count == 0) texts.Add((0, ""));
        if (t.Kind != TypeKind.String) Move(d, new(Constant(bytes, t.Alignment), t));
        foreach (var (at, s) in texts) Text(d.Slot.At(at), s);
        return d;
    }

    void Text(Slot at, string text)
    {
        var (offset, length) = m.Image.Text(text);
        Op(Graph.Op.Text, at, offset, length);
    }

    // ------------------------------------------------------------------ code

    void Line()
    {
        if (node == lineNode) return;
        m.Image.Lines.Add((index, (uint)code.Count, node));
        lineNode = node;
    }

    /// <summary>The operations that are there for each of the VM's numbers, by their name without it: "add" and F32.</summary>
    static readonly Dictionary<(string Name, Sc Of), Op> OpsOf =
        (from op in Enum.GetValues<Op>()
         from of in Enum.GetValues<Sc>()
         where op.ToString().EndsWith(of.ToString())
         select (Key: (op.ToString()[..^of.ToString().Length].ToLowerInvariant(), of), op)).ToDictionary(x => x.Key, x => x.op);

    static Op OpOf(string name, Sc of) => OpsOf[(name, of)];

    void Op(Op op, params ReadOnlySpan<Operand> operands)
    {
        Line();
        code.Add((uint)op);
        foreach (var o in operands)
        {
            if (o.Slot is { } slot)
            {
                if (!slot.Const) valueOperands.Add(code.Count);
                code.Add((uint)slot.Offset);
            }
            else if (o.Label is { } label)
            {
                if (label.Pc < 0) label.Patches.Add(code.Count);
                code.Add((uint)Math.Max(label.Pc, 0));
            }
            else code.Add(o.Number);
        }
    }

    void Bind(Label l)
    {
        l.Pc = code.Count;
        foreach (int p in l.Patches) code[p] = (uint)l.Pc;
        l.Patches.Clear();
        lineNode = uint.MaxValue;
    }

    /// <summary>A slot's place in the whole frame mod 16, for the alignment a move needs.</summary>
    static bool Aligned(Slot s, int a) => s.Offset % a == 0;

    void Move(Val dst, Val src)
    {
        int n = dst.Type.Size;
        if (dst.Slot == src.Slot || n == 0) return;
        if (n == 4 && Aligned(dst.Slot, 4) && Aligned(src.Slot, 4)) Op(Graph.Op.Mov4, dst, src);
        else if (n == 8 && Aligned(dst.Slot, 8) && Aligned(src.Slot, 8)) Op(Graph.Op.Mov8, dst, src);
        else Op(Graph.Op.MovN, dst, src, n);
    }

    /// <summary>Back to who called, with <paramref name="v"/> for a function that gives something.</summary>
    void Return(Val? v)
    {
        if (v is { Type.Size: > 0 } given) Op(Graph.Op.Ret, given);
        else Op(Graph.Op.Ret, ImageFormat.None);
    }

    // ------------------------------------------------------------------ runs

    /// <summary>What comes next, in this order, before all that was left already.</summary>
    void Then(params ReadOnlySpan<Action> steps)
    {
        for (int i = steps.Length - 1; i >= 0; i--) left.Push(steps[i]);
    }

    /// <summary>On from an output run pin: the node it links to, or k.</summary>
    void Chain(Node n, string pin, Cont k)
    {
        (node, running) = (n.Id, n);
        if (cat.WireFrom(f, n, pin) is { } l)
        {
            if (nodes.Node(l.To.Node) is not { } to) Tell(n.Id, $"a wire to node {l.To.Node}, which is gone", pin, l, Repair.TakeOffWire);
            else if (IsWithin(to.Id, k) && !cat.StartsOver(to, l.To.Pin)) Tell(n.Id, $"a wire back to node {l.To.Node} from inside of it: it would lie within itself without end. A loop and a sequence go on by themselves where the run ends", pin, l, Repair.TakeOffWire);
            else
            {
                Took(l);
                Run(l.To.Node, k, l.To.Pin);
            }
        }
        else End(k);
    }

    /// <summary>The run ends here: back to where the loop or the sequence it is in goes on, or to who called.</summary>
    void End(Cont k)
    {
        if (k.Target != null) Op(Graph.Op.Jmp, k.Target);
        else Return(result == null ? null : Constant(result, null));
    }

    /// <summary>Whether k is of a way inside the sequence or loop with this number.</summary>
    static bool IsWithin(uint id, Cont? k)
    {
        for (; k?.Target != null; k = k.Outer)
            if (k.Within == id) return true;
        return false;
    }

    void Run(uint id, Cont k, string pin = "")
    {
        var n = nodes.Node(id)!;
        string entered = EnteredBy(n, pin);
        if (labels.TryGetValue((id, entered, k.Id), out var there))
        {
            Op(Graph.Op.Jmp, there);
            return;
        }
        if (toldNodes.Count > 0 && (inVain[id] = inVain.GetValueOrDefault(id) + 1) > MostTimesInVain) return;
        var here = labels[(id, entered, k.Id)] = new Label();
        Bind(here);
        node = id;
        if ((written[id] = written.GetValueOrDefault(id) + 1) > mostTimesWritten) writtenTooOften = id;
        memo.Clear();
        Begin(n);
        var visit = new Visit(n, cat.StartsOver(n, entered));
        try
        {
            if (keepsValues) KeepValues(flow!.KeptFrom(visit));
            Action(n, entered, k);
        }
        catch (CompileError e)
        {
            // Told, and on along every way there is, for what else is wrong.
            Tell(e.Node, e.Words);
            foreach (var (to, isStartedOver) in flow!.After(visit)) Then(() => Run(to.Id, k, isStartedOver ? cat.StartingOver(to) : ""));
        }
    }

    /// <summary>The input the run comes in by: the one named, or the first where the node has none of that name.</summary>
    string EnteredBy(Node n, string pin)
    {
        string first = "";
        foreach (var s in cat.Nodes.Find(n.Kind)?.In ?? [])
        {
            if (s.Type != SocketType.Run) continue;
            if (s.Name == pin) return pin;
            if (first.Length == 0) first = s.Name;
        }
        return first;
    }

    void Action(Node n, string entered, Cont k)
    {
        if (Fault(n) is { } fault) throw Error(fault);
        switch (n.Kind)
        {
            case "entry" or "flow.reroute":
                Ran(n);
                foreach (var p in cat.Pins(f, n))
                    if (p.Output && !p.Exec) Seen(n, p.Name, outputs[new(n.Id, p.Name)]);
                Then(() => Chain(n, "then", k));
                break;
            case "return":
            {
                Val? v = result == null ? null : Input(n, "value", result);
                Ran(n);
                for (var within = k; within != null; within = within.Outer) within.Close?.Invoke();
                Return(v);
                break;
            }
            case "var.set":
            {
                var variable = m.Variables[n.Member];
                var v = Input(n, "value", variable.Type);
                Ran(n);
                if (api.List(variable.Type.Name)?.Function(ListInfo.Fill) is { } fill && api.Function(fill) != null)
                {
                    var own = Read(variable);
                    CallOf(fill, [own, v]);
                    v = own;
                }
                else Write(variable, v);
                Give(n, "value", v);
                Then(() => Chain(n, "then", k));
                break;
            }
            case "local.set":
            {
                var l = Local(n);
                var v = Input(n, "value", l.Type);
                Ran(n);
                Move(l, v);
                Give(n, "value", v);
                Then(() => Chain(n, "then", k));
                break;
            }
            case "call" or "graph.call":
                Call(n);
                Then(() => Chain(n, "then", k));
                break;
            case "component.set":
            {
                var field = api.Field(n.Member)!.Value;
                var t = Type(field.Type);
                var of = Of(n);
                var v = Input(n, "value", t, cat.DescribedDefault(n, "value"));
                Ran(n);
                Op(Graph.Op.SetF, Import(field), of, v);
                Give(n, "value", v);
                Then(() => Chain(n, "then", k));
                break;
            }
            case "script.set":
            {
                var field = api.FieldOfScript(n.Member)!;
                var of = ThingOf(n);
                var v = Input(n, "value", Type(field.Type));
                Ran(n);
                CallOf(field.Setter, [of, v]);
                Give(n, "value", v);
                Then(() => Chain(n, "then", k));
                break;
            }
            case "send":
            {
                var e = api.Event(n.Member)!;
                List<Val> given = [ThingOf(n)];
                if (e.Payload.Length > 0) given.Add(Input(n, "payload", Type(e.Payload)));
                Ran(n);
                CallOf(e.Send, given);
                Then(() => Chain(n, "then", k));
                break;
            }
            case "list.add" or "list.remove":
            {
                var list = ListOf(n);
                var (of, item) = (Input(n, "list", Type(list.Type)), Input(n, "item", Type(list.Item)));
                Ran(n);
                var had = CallOf(list.Function(n.Kind == "list.add" ? ListInfo.Add : ListInfo.Remove), [of, item]);
                if (n.Kind == "list.remove" && had is { } was) Give(n, "value", Cast(was, Type(api.Bool)));
                Then(() => Chain(n, "then", k));
                break;
            }
            case "component.add" or "component.remove":
            {
                var of = Of(n);
                Ran(n);
                Op(n.Kind == "component.add" ? Graph.Op.AddC : Graph.Op.DropC, ImportComponent(n), of);
                Then(() => Chain(n, "then", k));
                break;
            }
            case "message.say":
            {
                int message = cat.File.Messages.FindIndex(message => message.Name == n.Member);
                var given = cat.Callee(n).Params.Select(p => Input(n, p.Name, Type(p.Type), p.Default)).ToList();
                Ran(n);
                Op(Graph.Op.Say, [message, given.Count, .. given]);
                Then(() => Chain(n, "then", k));
                break;
            }
            case "event.emit":
            {
                var e = api.Event(n.Member)!;
                uint im = m.Import(ImportKind.Event, e.Name, e.Payload);
                Operand payload = e.Payload.Length > 0 ? Input(n, "payload", Type(e.Payload)) : ImageFormat.None;
                Ran(n);
                Op(Graph.Op.Emit, im, payload);
                Then(() => Chain(n, "then", k));
                break;
            }
            case "flow.wait":
            {
                var seconds = Input(n, "seconds", Type(api.Float));
                Ran(n);
                Op(Graph.Op.Wait, seconds);
                Then(() => Chain(n, "then", k));
                break;
            }
            case "flow.next_frame":
                Ran(n);
                Op(Graph.Op.Wait, Whole(Sc.F32, 0));
                Then(() => Chain(n, "then", k));
                break;
            case "flow.wait_until":
            {
                // A frame first: one that is so already, in a loop, would never let the game go on.
                var again = new Label();
                Ran(n);
                Bind(again);
                Op(Graph.Op.Wait, Whole(Sc.F32, 0));
                var condition = Input(n, "condition", Type(api.Bool));
                Ran(n);
                Op(Graph.Op.Jf, condition, again);
                Then(() => Chain(n, "then", k));
                break;
            }
            case "event.wait":
            {
                var e = api.Event(n.Member)!;
                uint im = m.Import(ImportKind.Event, e.Name, e.Payload);
                bool limited = cat.WireInto(f, n, "seconds") != null || n.Values.GetValueOrDefault("seconds") != null;
                Operand seconds = limited ? Input(n, "seconds", Type(api.Float)) : ImageFormat.None;
                Val? payload = flow!.IsRead(new(n.Id, "payload")) || m.Watched && e.Payload.Length > 0 ? Output(n, "payload", Type(e.Payload)) : null;
                var (came, late) = (Alloc(Type(api.Bool)), new Label());
                Ran(n);
                Op(Graph.Op.Hear, im, seconds, came, payload is { } into ? into : ImageFormat.None);
                Op(Graph.Op.Jf, came, late);
                if (payload is { } heard) Seen(n, "payload", heard);
                Then(() => Chain(n, "came", k),
                     () => { Bind(late); Chain(n, "late", k); });
                break;
            }
            case "flow.branch":
            {
                var no = new Label();
                var condition = Input(n, "condition", Type(api.Bool));
                Ran(n);
                Op(Graph.Op.Jf, condition, no);
                Then(() => Chain(n, "true", k),
                     () => { Bind(no); Chain(n, "false", k); });
                break;
            }
            case "flow.sequence":
            {
                // Each way but the last comes back to where the next begins.
                Ran(n);
                int count = Catalog.WaysOf(n);
                void Way(int i, Label? here)
                {
                    if (here != null) Bind(here);
                    if (i + 1 == count)
                    {
                        Then(() => Chain(n, i.ToString(), k));
                        return;
                    }
                    var next = new Label();
                    Then(() => Chain(n, i.ToString(), new Cont(conts++, next, n.Id, k)), () => Way(i + 1, next));
                }
                Way(0, null);
                break;
            }
            case "flow.while":
            {
                var (head, exit) = (new Label(), new Label());
                Bind(head);
                var condition = Input(n, "condition", Type(api.Bool));
                Ran(n);
                Op(Graph.Op.Jf, condition, exit);
                Then(() => Chain(n, "body", new Cont(conts++, head, n.Id, k, exit)),
                     () => { Bind(exit); Chain(n, "then", k); });
                break;
            }
            case "flow.for":
            {
                var it = Type(api.Int);
                var (from, to) = (Input(n, "from", it), Input(n, "to", it));
                Ran(n);
                Count(n, k, from, to, null, null);
                break;
            }
            case "flow.for_each":
            {
                var list = ListOf(n);
                var of = Input(n, "list", Type(list.Type));
                Ran(n);
                // What the loop does to the list is no matter of its own.
                if (api.Function(list.Function(ListInfo.Taken)) != null) of = CallOf(list.Function(ListInfo.Taken), [of])!.Value;
                // Empty for who reads it after a loop without a turn.
                var item = Type(list.Item);
                if (flow!.IsRead(new(n.Id, "item"))) Move(Output(n, "item", item), new(Constant(new byte[item.Size], item.Alignment), item));
                var count = Cast(CallOf(list.Function(ListInfo.Count), [of])!.Value, Type(api.Int));
                Count(n, k, Whole(Sc.I32, 0), count, index => Give(n, "item", Cast(CallOf(list.Function(ListInfo.At), [of, index])!.Value, item)), () =>
                {
                    if (api.Function(list.Function(ListInfo.Done)) != null) CallOf(list.Function(ListInfo.Done), [of]);
                });
                break;
            }
            case "flow.break" or "flow.continue":
            {
                var loop = k;
                while (loop is { Leave: null }) loop = loop.Outer;
                if (loop == null) throw Error($"it is in no loop");
                Ran(n);
                Op(Graph.Op.Jmp, n.Kind == "flow.break" ? loop.Leave! : loop.Target!);
                break;
            }
            default:
            {
                var row = cat.Nodes.Find(n.Kind)!;
                if (!row.Runs) throw Error($"{n.Kind} gives a value; it does not run");
                if (row.Formula == null)
                {
                    Write(n, row, entered, k);
                    break;
                }
                Formulate(n, row);
                Then(() => Chain(n, "then", k));
                break;
            }
        }
    }

    /// <summary>A loop's body once for each number from the first up to the last, which is left out.</summary>
    /// <param name="begin">What each turn begins with.</param>
    /// <param name="close">What is done once the loop is over, whichever way it is left.</param>
    void Count(Node n, Cont k, Val from, Val to, Action<Val>? begin, Action? close)
    {
        var it = Type(api.Int);
        if (Class(it) != Sc.I32) throw Error($"a loop's index is {it.Name}, not a 32-bit integer");
        var index = Output(n, "index", it);
        var end = Alloc(it);
        // The end first: it may be read from the index this loop had before.
        Move(end, to);
        Move(index, from);
        var (head, step, exit) = (new Label(), new Label(), new Label());
        Bind(head);
        var more = Alloc(Type(api.Bool));
        Op(Graph.Op.LtI32, more, index, end);
        Op(Graph.Op.Jf, more, exit);
        begin?.Invoke(index);
        Seen(n, "index", index);
        Then(() => Chain(n, "body", new Cont(conts++, step, n.Id, k, exit) { Close = close }), () =>
        {
            (node, running) = (n.Id, n);
            Bind(step);
            Op(Graph.Op.AddI32, index, index, Whole(Sc.I32, 1));
            Op(Graph.Op.Jmp, head);
            Bind(exit);
            close?.Invoke();
            Chain(n, "then", k);
        });
    }

    /// <summary>The list a node works in.</summary>
    ListInfo ListOf(Node n) => api.List(cat.WorkingType(f, n)) ?? throw Error($"no list is wired to it");

    readonly Dictionary<Node, FormattableString?> faults = new(f.Nodes.Count);

    /// <summary>What is wrong with a node by what it names, whatever its pins are given; null for nothing.</summary>
    FormattableString? Fault(Node n) => faults.TryGetValue(n, out var known) ? known : faults[n] = FindFault(n);

    FormattableString? FindFault(Node n) => n.Kind switch
    {
        _ when !cat.IsKnown(n.Kind) => $"a node of a kind this compiler does not know: {n.Kind}",
        _ when cat.Nodes.Find(n.Kind) is { Of.Count: > 0 } row && cat.WorkingType(f, n) is { Length: > 0 } type && api.Type(type) != null && !cat.Takes(row, type) =>
            $"{(row.Title.Length > 0 ? row.Title : row.Kind)} does not work on a {type}",
        _ when cat.Nodes.Find(n.Kind) is { Of: ["list"] } && cat.WireInto(f, n, "list") == null => $"no list is wired to it",
        "call" when api.Function(n.Member) == null => $"the engine has no function called {n.Member}",
        "graph.call" when cat.File.Function(n.Member) == null => $"the graph has no function called {n.Member}",
        "graph.call" when cat.File.Function(n.Member)!.Kind != FunctionKind.Function => $"{n.Member} is the engine's to call",
        "message.say" when cat.File.Message(n.Member) == null => $"the graph has no message called {n.Member}",
        "send" when api.Event(n.Member) is { Send: "" } => $"{n.Member} cannot be sent to one thing",
        "event.emit" or "event.wait" or "send" when api.Event(n.Member) == null => $"the engine has no event called {n.Member}",
        "var.get" or "var.set" when !m.Variables.ContainsKey(n.Member) => $"no variable called {n.Member}",
        "local.get" or "local.set" when !locals.ContainsKey(n.Member) => $"no local called {n.Member}",
        "component.get" or "component.set" => FieldFault(n),
        "script.get" or "script.set" when api.FieldOfScript(n.Member) == null => $"no script has a value called {n.Member}",
        "script.set" when !api.FieldOfScript(n.Member)!.CanSet => $"{n.Member} can only be read",
        "component.has" or "component.add" or "component.remove" when api.Component(n.Member) == null => $"the engine has no component called {n.Member}",
        _ => null,
    };

    FormattableString? FieldFault(Node n) => api.Field(n.Member) switch
    {
        null when !api.Components.Keys.Any(name => n.Member.StartsWith(name + ".")) => $"the engine has no component with a field called {n.Member}",
        null => $"no component has a field called {n.Member} that a graph can hold",
        { CanSet: false } when n.Kind == "component.set" => $"{n.Member} can only be read",
        _ => null,
    };
}
