// SPDX-License-Identifier: MIT OR Apache-2.0
// One function to code: its frame, its instructions, and the nodes that run in
// their order. What the values are worked out by is in FunctionValues.cs.
using System.Text.Json.Nodes;

namespace Fluxion.Graph.Compiler;

/// <summary>A place in the frame: in its constants, or in its values after them.</summary>
readonly record struct Slot(int Offset, bool Const)
{
    public Slot At(int bytes) => this with { Offset = Offset + bytes };
}

readonly record struct Val(Slot Slot, TypeInfo Type);

sealed class Label
{
    public int Pc = -1;
    public readonly List<int> Patches = [];
}

/// <summary>Where a run goes when it reaches a pin no link leaves: a jump, or a return.</summary>
sealed record Cont(int Id, Label? Target);

sealed partial class FunctionCompiler(Module m, Function f, uint index)
{
    readonly Catalog cat = m.Catalog;
    readonly ApiDescription api = m.Catalog.Api;
    readonly List<uint> code = [];
    readonly List<int> valueOperands = [];
    readonly List<byte> constants = [];
    readonly Dictionary<string, int> constantAt = [];
    int valueSize;
    readonly Dictionary<(uint, string), Val> outputs = [], memo = [];
    readonly Dictionary<(uint, int), Label> labels = [];
    readonly Dictionary<string, Val> locals = [];
    uint node, lineNode;
    int conts = 1;
    TypeInfo? result;

    CompileError Error(string message) => new(node, message);
    TypeInfo Type(string name) => m.Type(name, node);

    public FunctionImage Compile()
    {
        var ps = cat.Params(f);
        string res = cat.Result(f);
        uint ev = ImageFormat.None;
        switch (f.Kind)
        {
            case FunctionKind.Hook when !api.Hooks.ContainsKey(f.Name):
                throw Error($"the engine has no hook called {f.Name}");
            case FunctionKind.Handler:
                if (!api.Events.TryGetValue(f.Event, out var e)) throw Error($"the engine has no event called {f.Event}");
                ev = m.Import(ImportKind.Event, e.Name, e.Payload);
                break;
        }
        if (m.Catalog.File.Functions.Count(g => g.Name == f.Name) > 1) throw Error($"two functions called {f.Name}");
        result = res.Length > 0 ? Type(res) : null;
        var entries = f.Nodes.Where(n => n.Kind == "entry").ToList();
        if (entries.Count != 1) throw Error(entries.Count == 0 ? "no Start node" : "more than one Start node");
        var slots = new List<Val>();
        foreach (var p in ps)
        {
            var v = Alloc(Type(p.Type));
            slots.Add(v);
            outputs[(entries[0].Id, p.Name)] = v;
        }
        foreach (var l in f.Locals)
        {
            if (locals.ContainsKey(l.Name)) throw Error($"two locals called {l.Name}");
            var t = Type(l.Type);
            var texts = new List<(int At, string Text)>();
            var local = locals[l.Name] = new(Constant(m.Bytes(t, l.Default, texts), t.Alignment, shared: false), t);
            // Its text, set as each call starts: the constants it starts as leave it empty.
            foreach (var (at, s) in texts) Text(local.Slot.At(at), s);
        }
        Run(entries[0].Id, new Cont(0, null));
        foreach (var l in labels.Values)
            if (l.Pc < 0 && l.Patches.Count > 0) throw new CompileError(0, "a jump to nowhere");
        // The values go after the constants: their operands move by as much.
        int shift = (constants.Count + 15) & ~15;
        foreach (int i in valueOperands) code[i] += (uint)shift;
        return new(f.Name, Module.Signature(ps.Select(p => p.Type), res), f.Kind == FunctionKind.Handler ? ImageFormat.FunctionHandler : 0, ev,
                   [.. code], (uint)(shift + ((valueSize + 15) & ~15)), [.. constants],
                   [.. slots.Select(s => ((uint)(s.Slot.Offset + shift), (uint)s.Type.Size))], (uint)(result?.Size ?? 0));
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
        string key = Convert.ToHexString(bytes) + "/" + align;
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

    void Op(Op op, params ReadOnlySpan<object> operands)
    {
        Line();
        code.Add((uint)op);
        foreach (var o in operands)
            switch (o)
            {
                case Val v: Operand(v.Slot); break;
                case Slot s: Operand(s); break;
                case Label l:
                    if (l.Pc < 0) l.Patches.Add(code.Count);
                    code.Add((uint)Math.Max(l.Pc, 0));
                    break;
                default: code.Add(Convert.ToUInt32(o)); break;
            }
    }

    void Operand(Slot s)
    {
        if (!s.Const) valueOperands.Add(code.Count);
        code.Add((uint)s.Offset);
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
        if (dst.Slot == src.Slot) return;
        int n = dst.Type.Size;
        if (n == 4 && Aligned(dst.Slot, 4) && Aligned(src.Slot, 4)) Op(Graph.Op.Mov4, dst, src);
        else if (n == 8 && Aligned(dst.Slot, 8) && Aligned(src.Slot, 8)) Op(Graph.Op.Mov8, dst, src);
        else Op(Graph.Op.MovN, dst, src, n);
    }

    void Return()
    {
        if (result == null) Op(Graph.Op.Ret, ImageFormat.None);
        else Op(Graph.Op.Ret, Constant(result, null));
    }

    // ------------------------------------------------------------------ runs

    /// <summary>On from an output run pin: the node it links to, or k.</summary>
    void Chain(Node n, string pin, Cont k)
    {
        if (f.OutOf(n.Id, pin) is { } l) Run(l.To.Node, k);
        else if (k.Target != null) Op(Graph.Op.Jmp, k.Target);
        else Return();
    }

    void Run(uint id, Cont k)
    {
        if (labels.TryGetValue((id, k.Id), out var there))
        {
            Op(Graph.Op.Jmp, there);
            return;
        }
        var here = labels[(id, k.Id)] = new Label();
        Bind(here);
        var n = NodeOf(id);
        uint saved = node;
        node = id;
        memo.Clear();
        if (m.Trace) Op(Graph.Op.Node, id);
        Action(n, k);
        node = saved;
    }

    void Action(Node n, Cont k)
    {
        switch (n.Kind)
        {
            case "entry" or "flow.reroute":
                Chain(n, "then", k);
                break;
            case "return":
                if (result == null) Op(Graph.Op.Ret, ImageFormat.None);
                else Op(Graph.Op.Ret, Input(n, "value", result));
                break;
            case "var.set":
            {
                var (index, at, t) = Variable(n);
                var v = Input(n, "value", t);
                if (m.HoldsText(t)) Op(Graph.Op.OutText, index, v);
                else Op(Graph.Op.Out, at, v, t.Size);
                Give(n, "value", v);
                Chain(n, "then", k);
                break;
            }
            case "local.set":
            {
                var l = Local(n);
                var v = Input(n, "value", l.Type);
                Move(l, v);
                Give(n, "value", v);
                Chain(n, "then", k);
                break;
            }
            case "call" or "graph.call":
                Call(n);
                Chain(n, "then", k);
                break;
            case "event.emit":
            {
                if (!api.Events.TryGetValue(n.Member, out var e)) throw Error($"the engine has no event called {n.Member}");
                uint im = m.Import(ImportKind.Event, e.Name, e.Payload);
                if (e.Payload.Length > 0) Op(Graph.Op.Emit, im, Input(n, "payload", Type(e.Payload)));
                else Op(Graph.Op.Emit, im, ImageFormat.None);
                Chain(n, "then", k);
                break;
            }
            case "flow.wait":
                Op(Graph.Op.Wait, Input(n, "seconds", Type(api.Float)));
                Chain(n, "then", k);
                break;
            case "flow.branch":
            {
                var no = new Label();
                Op(Graph.Op.Jf, Input(n, "condition", Type(api.Bool)), no);
                Chain(n, "true", k);
                Bind(no);
                Chain(n, "false", k);
                break;
            }
            case "flow.sequence":
            {
                int count = Catalog.SequenceCount(n);
                var next = Enumerable.Range(0, count).Select(_ => new Label()).ToArray();
                for (int i = 0; i < count; i++)
                {
                    if (i > 0) Bind(next[i]);
                    Chain(n, i.ToString(), i + 1 < count ? new Cont(conts++, next[i + 1]) : k);
                }
                break;
            }
            case "flow.while":
            {
                var (head, exit) = (new Label(), new Label());
                Bind(head);
                memo.Clear();
                Op(Graph.Op.Jf, Input(n, "condition", Type(api.Bool)), exit);
                Chain(n, "body", new Cont(conts++, head));
                Bind(exit);
                Chain(n, "then", k);
                break;
            }
            case "flow.for":
            {
                var it = Type(api.Int);
                if (Class(it) != Sc.I32) throw Error($"a loop's index is {it.Name}, not a 32-bit integer");
                var (from, to) = (Input(n, "from", it), Input(n, "to", it));
                var index = Output(n, "index", it);
                var end = Alloc(it);
                Move(index, from);
                Move(end, to);
                var (head, step, exit) = (new Label(), new Label(), new Label());
                Bind(head);
                var more = Alloc(Type(api.Bool));
                Op(Graph.Op.LtI32, more, index, end);
                Op(Graph.Op.Jf, more, exit);
                Chain(n, "body", new Cont(conts++, step));
                Bind(step);
                Op(Graph.Op.AddI32, index, index, Constant(it, JsonValue.Create(1)));
                Op(Graph.Op.Jmp, head);
                Bind(exit);
                Chain(n, "then", k);
                break;
            }
            default:
                throw Error(cat.IsPure(n) ? $"{n.Kind} gives a value; it does not run" : $"a node of a kind this compiler does not know: {n.Kind}");
        }
    }
}
