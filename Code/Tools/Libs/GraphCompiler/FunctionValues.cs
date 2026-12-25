// SPDX-License-Identifier: MIT OR Apache-2.0
// The values a function works out: what an input is given, a pure node, math in
// each type, a value turned into another type, and a call.
using System.Text.Json.Nodes;

namespace Fluxion.Graph.Compiler;

enum Sc { None, I32, I64, F32, F64, B }

sealed partial class FunctionCompiler
{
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
}
