// SPDX-License-Identifier: MIT OR Apache-2.0
// A graph to the VM's image. A node that runs (a call, a set, a branch) is
// compiled where the run reaches it, once per way on from it; a pure node
// (math, a get, a literal) where a value of its is wanted, once per node
// that runs. A value an action gives stays in its slot, so a node run later
// reads it. A function's frame is its constants - locals among them, so the
// copy that starts a call sets them - then its values; each instruction's
// node goes in the line table, which is what an error names.
using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fluxion.Graph.Compiler;

/// <summary>What is wrong, and the node it is wrong at (0: the function as a whole).</summary>
public readonly record struct Problem(string Function, uint Node, string Message)
{
    public override string ToString() => Node == 0 ? $"{Function}: {Message}" : $"{Function}, node {Node}: {Message}";
}

public sealed class CompileResult
{
    /// <summary>The image the VM loads; null if there were problems.</summary>
    public byte[]? Image;
    public List<Problem> Problems = [];
}

public static class GraphCompiler
{
    /// <param name="trace">Put a NODE instruction before each node that runs, for an editor to light it up as it runs.</param>
    public static CompileResult Compile(GraphFile file, ApiDescription api, bool trace = false)
    {
        var result = new CompileResult();
        var m = new Module(new Catalog(api, file), trace);
        try { m.Lay(); }
        catch (CompileError e) { result.Problems.Add(new("", e.Node, e.Message)); }
        for (int i = 0; i < file.Functions.Count; i++)
        {
            var f = file.Functions[i];
            try { m.Image.Functions.Add(new FunctionCompiler(m, f, (uint)i).Compile()); }
            catch (CompileError e) { result.Problems.Add(new(f.Name, e.Node, e.Message)); }
        }
        if (result.Problems.Count == 0) result.Image = m.Image.Write();
        return result;
    }
}

sealed class CompileError(uint node, string message) : Exception(message)
{
    public uint Node { get; } = node;
}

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

enum Sc { None, I32, I64, F32, F64, B }

/// <summary>What the functions share: the catalog, the variables' layout, the imports.</summary>
sealed class Module(Catalog catalog, bool trace)
{
    public readonly Catalog Catalog = catalog;
    public readonly bool Trace = trace;
    public readonly ImageWriter Image = new();
    public readonly Dictionary<string, (int Index, int Offset, TypeInfo Type)> Variables = [];
    readonly Dictionary<(ImportKind, string), uint> imports = [];

    public ApiDescription Api => Catalog.Api;

    public TypeInfo Type(string name, uint node = 0) =>
        Api.Type(name) ?? throw new CompileError(node, name.Length == 0 ? "a value of no type" : $"a type the engine does not have: {name}");

    public void Lay()
    {
        int size = 0, align = 1;
        var names = new HashSet<string>();
        foreach (var v in Catalog.File.Variables)
        {
            if (!names.Add(v.Name)) throw new CompileError(0, $"two variables called {v.Name}");
            var t = Type(v.Type);
            int a = Math.Clamp(t.Alignment, 1, 16);
            size = (size + a - 1) & -a;
            Variables[v.Name] = (Image.Variables.Count, size, t);
            // Its text named where it goes, in the strings: the VM copies it for each instance.
            byte[]? initial = null;
            if (v.Default != null)
            {
                var texts = new List<(int At, string Text)>();
                initial = Bytes(t, v.Default, texts);
                foreach (var (at, s) in texts)
                {
                    var (offset, length) = Image.Text(s);
                    BinaryPrimitives.WriteUInt32LittleEndian(initial.AsSpan(at), offset);
                    BinaryPrimitives.WriteUInt32LittleEndian(initial.AsSpan(at + 4), length);
                }
            }
            Image.Variables.Add(new(v.Name, t.Name, (uint)size, (uint)t.Size, initial, v.Exported));
            size += t.Size;
            align = Math.Max(align, a);
        }
        Image.InstanceSize = (uint)((size + align - 1) & -align);
        Image.InstanceAlign = (uint)align;
    }

    public uint Import(ImportKind kind, string name, string signature)
    {
        if (imports.TryGetValue((kind, name), out uint i)) return i;
        Image.Imports.Add(new(kind, name, signature));
        return imports[(kind, name)] = (uint)(Image.Imports.Count - 1);
    }

    /// <summary>Whether a value of <paramref name="t"/> is or has text: a pointer, which no constant can hold, and which a
    /// variable owns.</summary>
    public bool HoldsText(TypeInfo t) => t.Kind == TypeKind.String || t.Kind == TypeKind.Record && t.Fields.Any(field => HoldsText(Type(field.Type)));

    /// <summary>"a,b:r", as the VM checks an import's or a function's against the engine.</summary>
    public static string Signature(IEnumerable<string> types, string result) => string.Join(",", types) + ":" + result;

    /// <summary>A value of t as JSON gives it, laid out as t is: a number, a bool, an array or object of a record's fields.
    /// Text is left zero, and added to <paramref name="texts"/> with where it goes.</summary>
    public byte[] Bytes(TypeInfo t, JsonNode? v, List<(int At, string Text)> texts, uint node = 0)
    {
        var b = new byte[t.Size];
        Write(b, 0, t, v, texts, node);
        return b;
    }

    /// <summary>Text as a pin's or a variable's value gives it: a JSON string, or any other JSON as it is written.</summary>
    public static string TextOf(JsonNode v) => v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : v.ToJsonString();

    void Write(Span<byte> b, int at, TypeInfo t, JsonNode? v, List<(int At, string Text)> texts, uint node)
    {
        if (v == null) return;
        try
        {
            switch (t.Kind)
            {
                case TypeKind.Bool: b[0] = (byte)(Number(v) != 0 ? 1 : 0); break;
                case TypeKind.Int or TypeKind.Enum:
                    long l = long.TryParse(v.ToJsonString(), out var whole) ? whole : (long)Number(v);
                    for (int i = 0; i < t.Size; i++) b[i] = (byte)(l >> (8 * i));
                    break;
                case TypeKind.Float when t.Size == 4: BinaryPrimitives.WriteSingleLittleEndian(b, (float)Number(v)); break;
                case TypeKind.Float when t.Size == 8: BinaryPrimitives.WriteDoubleLittleEndian(b, Number(v)); break;
                case TypeKind.String: texts.Add((at, TextOf(v))); break;
                case TypeKind.Record:
                    for (int i = 0; i < t.Fields.Count; i++)
                    {
                        var fl = t.Fields[i];
                        var x = v is JsonArray a ? (i < a.Count ? a[i] : null) : v is JsonObject o ? o[fl.Name] : null;
                        var ft = Type(fl.Type, node);
                        Write(b.Slice(fl.Offset, ft.Size), at + fl.Offset, ft, x, texts, node);
                    }
                    break;
            }
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException)
        {
            throw new CompileError(node, $"{v.ToJsonString()} is not a {t.Name}");
        }
    }

    static double Number(JsonNode v) => v.GetValueKind() switch
    {
        JsonValueKind.True => 1,
        JsonValueKind.False => 0,
        JsonValueKind.Number => double.Parse(v.ToJsonString(), CultureInfo.InvariantCulture),
        _ => throw new FormatException(),
    };
}

sealed class FunctionCompiler(Module m, Function f, uint index)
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

    // ------------------------------------------------------------------ types

    static Sc Class(TypeInfo t) => (t.Kind, t.Size) switch
    {
        (TypeKind.Bool, 1) => Sc.B,
        (TypeKind.Int or TypeKind.Enum, 4) => Sc.I32,
        (TypeKind.Int or TypeKind.Enum, 8) => Sc.I64,
        (TypeKind.Float, 4) => Sc.F32,
        (TypeKind.Float, 8) => Sc.F64,
        _ => Sc.None,
    };

    /// <summary>How many floats a vector has: a record of 2 to 4 of them back to back; 0 for any other type.</summary>
    static int Floats(TypeInfo t, ApiDescription api)
    {
        if (t.Kind != TypeKind.Record || t.Fields.Count is < 2 or > 4 || t.Size != 4 * t.Fields.Count) return 0;
        for (int i = 0; i < t.Fields.Count; i++)
            if (t.Fields[i].Offset != 4 * i || api.Type(t.Fields[i].Type) is not { Kind: TypeKind.Float, Size: 4 }) return 0;
        return t.Fields.Count;
    }

    TypeInfo ScalarType(Sc c) => Type(c switch { Sc.B => api.Bool, Sc.I32 => api.Int, Sc.I64 => api.Long, Sc.F32 => api.Float, _ => api.Double });

    Val Cast(Val v, TypeInfo to)
    {
        if (v.Type.Name == to.Name) return v;
        Sc a = Class(v.Type), b = Class(to);
        if (a == Sc.None || b == Sc.None) throw Error($"a {v.Type.Name} cannot go where a {to.Name} is wanted");
        if (a == b) return v with { Type = to };
        if (a == Sc.B || (b == Sc.B && a != Sc.I32))
        {
            v = To(v, a, Sc.I32, ScalarType(Sc.I32));
            a = Sc.I32;
            if (b == a) return v with { Type = to };
        }
        return To(v, a, b, to);
    }

    Val To(Val v, Sc from, Sc to, TypeInfo type)
    {
        var d = Alloc(type);
        Op(Enum.Parse<Op>($"{from}To{to}"), d, v);
        return d;
    }

    // ------------------------------------------------------------------ values

    Node NodeOf(uint id) => f.Node(id) ?? throw Error($"a link to node {id}, which is gone");

    /// <summary>What an input is given: its link's value or the value set on it, else <paramref name="unset"/>, as type
    /// (or its pin's).</summary>
    Val Input(Node n, string pin, TypeInfo? want, JsonNode? unset = null)
    {
        Val v;
        if (f.Into(n.Id, pin) is { } l) v = Value(l.From);
        else
        {
            var t = want ?? (cat.FindPin(f, n, pin, false)?.Type is { Length: > 0 } pt ? Type(pt) : Type(api.Float));
            v = Constant(t, n.Values.GetValueOrDefault(pin) ?? unset);
        }
        return want == null ? v : Cast(v, want);
    }

    /// <summary>An output's value: an action's from its slot, a pure node's worked out here.</summary>
    Val Value(End e)
    {
        var n = NodeOf(e.Node);
        if (!cat.IsPure(n))
        {
            if (outputs.TryGetValue((n.Id, e.Pin), out var v)) return v;
            // Read before its node runs: a zero, set when a call starts.
            var t = Type(cat.OutputType(f, e));
            return outputs[(n.Id, e.Pin)] = new(Constant(new byte[t.Size], t.Alignment, shared: false), t);
        }
        if (n.Kind == "local.get") return Local(n);
        if (memo.TryGetValue((n.Id, e.Pin), out var known)) return known;
        uint saved = node;
        node = n.Id;
        var r = Pure(n, e.Pin);
        node = saved;
        return memo[(n.Id, e.Pin)] = r;
    }

    Val Local(Node n) => locals.TryGetValue(n.Member, out var v) ? v : throw Error($"no local called {n.Member}");

    (int Index, int Offset, TypeInfo Type) Variable(Node n) => m.Variables.TryGetValue(n.Member, out var v) ? v : throw Error($"no variable called {n.Member}");

    Val Pure(Node n, string pin)
    {
        switch (n.Kind)
        {
            case "var.get":
            {
                var (index, at, t) = Variable(n);
                var d = Alloc(t);
                if (m.HoldsText(t)) Op(Graph.Op.InText, d, index);
                else Op(Graph.Op.In, d, at, t.Size);
                return d;
            }
            case "literal": return Constant(Type(n.Type.Length > 0 ? n.Type : api.Float), n.Values.GetValueOrDefault("value"));
            case "self":
            {
                var d = Alloc(Type(api.Handle));
                if (d.Type.Size != 8) throw Error("a handle that is not 8 bytes");
                Op(Graph.Op.Self, d);
                return d;
            }
            case "convert": return Cast(Input(n, "a", null), Type(n.Type));
            case "reroute": return f.Into(n.Id, "in") is { } l ? Value(l.From) : throw Error("a reroute nothing feeds");
            case "make":
            {
                var t = Type(n.Type);
                if (t.Kind != TypeKind.Record) throw Error($"{t.Name} has no fields to make it of");
                if (t.Fields.All(fl => f.Into(n.Id, fl.Name) == null))
                    return Constant(t, new JsonObject(t.Fields.Select(fl => KeyValuePair.Create(fl.Name, n.Values.GetValueOrDefault(fl.Name)?.DeepClone()))));
                var d = Alloc(t);
                foreach (var fl in t.Fields)
                {
                    var ft = Type(fl.Type);
                    Move(new(d.Slot.At(fl.Offset), ft), Input(n, fl.Name, ft));
                }
                return d;
            }
            case "break":
            {
                var t = Type(n.Type);
                var v = Input(n, "value", t);
                foreach (var fl in t.Fields)
                    if (fl.Name == pin) return new(v.Slot.At(fl.Offset), Type(fl.Type));
                throw Error($"{t.Name} has no field {pin}");
            }
            case "call": return Call(n) ?? throw Error($"{n.Member} gives nothing");
        }
        return Arithmetic(n);
    }

    Val Arithmetic(Node n)
    {
        string op = n.Kind[(n.Kind.IndexOf('.') + 1)..], name = char.ToUpperInvariant(op[0]) + op[1..];
        if (n.Kind.StartsWith("logic."))
        {
            var bt = Type(api.Bool);
            var d = Alloc(bt);
            if (op == "not") Op(Graph.Op.NotB, d, Input(n, "a", bt));
            else Op(Enum.Parse<Op>(name + "B"), d, Input(n, "a", bt), Input(n, "b", bt));
            return d;
        }
        if (n.Kind.StartsWith("compare."))
        {
            var t = Type(cat.OperandType(f, n));
            var (a, b) = (Input(n, "a", t), Input(n, "b", t));
            Sc c = Class(t);
            var d = Alloc(Type(api.Bool));
            if (c == Sc.B && op is "eq" or "ne")
            {
                Op(Graph.Op.XorB, d, a, b);
                if (op == "eq") Op(Graph.Op.NotB, d, d);
                return d;
            }
            if (c is Sc.None or Sc.B) throw Error($"a {t.Name} cannot be compared that way");
            if (op is "gt" or "ge") (a, b, name) = (b, a, op == "gt" ? "Lt" : "Le");
            Op(Enum.Parse<Op>(name + c), d, a, b);
            return d;
        }
        if (op is "dot" or "length")
        {
            var vt = Type(cat.OperandType(f, n));
            int k = Floats(vt, api);
            var d = Alloc(Type(api.Float));
            if (k == 0)
            {
                if (op != "length" || Class(vt) is not (Sc.F32 or Sc.F64)) throw Error($"{op} wants a vector, not a {vt.Name}");
                var l = Alloc(vt);
                Op(Enum.Parse<Op>("Abs" + Class(vt)), l, Input(n, "a", vt));
                return l;
            }
            if (op == "dot") Op(Graph.Op.VDot, d, Input(n, "a", vt), Input(n, "b", vt), k);
            else Op(Graph.Op.VLen, d, Input(n, "a", vt), k);
            return d;
        }
        var type = Type(cat.OutputType(f, new(n.Id, "value")));
        int floats = Floats(type, api);
        Sc sc = Class(type);
        var r = Alloc(type);
        var x = Input(n, "a", type);
        if (floats > 0)
        {
            switch (op)
            {
                case "add" or "sub" or "mul" or "div": Op(Enum.Parse<Op>("V" + name), r, x, Input(n, "b", type), floats); break;
                case "scale": Op(Graph.Op.VScale, r, x, Input(n, "b", Type(api.Float)), floats); break;
                case "neg": Op(Graph.Op.VNeg, r, x, floats); break;
                default: throw Error($"{op} does not work on a vector");
            }
            return r;
        }
        if (sc is Sc.None or Sc.B) throw Error($"{op} does not work on a {type.Name}");
        bool isFloat = sc is Sc.F32 or Sc.F64;
        switch (op)
        {
            case "add" or "sub" or "mul" or "div" or "min" or "max": Op(Enum.Parse<Op>(name + sc), r, x, Input(n, "b", type)); break;
            case "mod" when !isFloat: Op(Enum.Parse<Op>("Mod" + sc), r, x, Input(n, "b", type)); break;
            case "scale": Op(Enum.Parse<Op>("Mul" + sc), r, x, Input(n, "b", type)); break;
            case "neg": Op(Enum.Parse<Op>("Neg" + sc), r, x); break;
            case "abs" when !isFloat:
                Op(Enum.Parse<Op>("Neg" + sc), r, x);
                Op(Enum.Parse<Op>("Max" + sc), r, r, x);
                break;
            case "floor" or "ceil" when !isFloat: return x;
            case "abs" or "sqrt" or "floor" or "ceil" when isFloat: Op(Enum.Parse<Op>(name + sc), r, x); break;
            default: throw Error($"{op} does not work on a {type.Name}");
        }
        return r;
    }

    /// <summary>A call of the engine's or the graph's: its arguments, then the call; its result's slot, if it gives one.</summary>
    Val? Call(Node n)
    {
        var (ps, res) = cat.Callee(n);
        uint target;
        Op op;
        List<ParamInfo>? described = null;
        if (n.Kind == "graph.call")
        {
            int i = m.Catalog.File.Functions.FindIndex(g => g.Name == n.Member);
            if (i < 0) throw Error($"the graph has no function called {n.Member}");
            if (m.Catalog.File.Functions[i].Kind != FunctionKind.Function) throw Error($"{n.Member} is the engine's to call");
            (target, op) = ((uint)i, Graph.Op.CallG);
        }
        else
        {
            var fn = api.Function(n.Member) ?? throw Error($"the engine has no function called {n.Member}");
            (target, op) = (m.Import(ImportKind.Function, fn.Name, Module.Signature(fn.Params.Select(p => p.Type), fn.Result)), Graph.Op.Call);
            described = fn.Params;
        }
        // An engine function's parameter left unset is given the default the API describes.
        var args = ps.Select((p, i) => (object)Input(n, p.Name, Type(p.Type), described?[i].Default)).ToList();
        Val? r = null;
        if (res.Length > 0) r = cat.IsPure(n) ? Alloc(Type(res)) : Output(n, "value", Type(res));
        args.InsertRange(0, [target, r is { } rv ? rv : ImageFormat.None, ps.Count]);
        Op(op, [.. args]);
        return r;
    }

    /// <summary>The slot an action's output goes in: one a node read before it ran already has, or a new one.</summary>
    Val Output(Node n, string pin, TypeInfo t) => outputs.TryGetValue((n.Id, pin), out var v) ? v : outputs[(n.Id, pin)] = Alloc(t);

    /// <summary>An action's output as a value it worked out, moved into the slot a node read early if there is one.</summary>
    void Give(Node n, string pin, Val v)
    {
        if (outputs.TryGetValue((n.Id, pin), out var early)) Move(early, v);
        else outputs[(n.Id, pin)] = v;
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
