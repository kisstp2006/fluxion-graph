// SPDX-License-Identifier: MIT OR Apache-2.0
// The values a function works out: what an input is given, a pure node, math in
// each type, a value turned into another type, and a call.
//
// The VM works in 32 and 64 bits. A smaller whole number, and an unsigned one of
// 32, is widened to what holds each of its values before it is worked with, and
// of the outcome its own bytes are taken, so it wraps as it would in its size.
using System.Text.Json.Nodes;

namespace Fluxion.Graph.Compiler;

/// <summary>What the VM works in: a bool, or numbers of these bits.</summary>
enum Sc { None, I32, I64, F32, F64, B }

sealed partial class FunctionCompiler
{
    // ------------------------------------------------------------------ types

    /// <summary>What a value of a type is worked with in; None for what is no number and no bool.</summary>
    static Sc Class(TypeInfo t) => (t.Kind, t.Size) switch
    {
        (TypeKind.Bool, 1) => Sc.B,
        (TypeKind.Float, 4) => Sc.F32,
        (TypeKind.Float, 8) => Sc.F64,
        _ when !t.IsWhole => Sc.None,
        (_, 8) => Sc.I64,
        (_, 4) => t.IsSigned ? Sc.I32 : Sc.I64,
        _ => Sc.I32,
    };

    static int SizeOf(Sc c) => c is Sc.I64 or Sc.F64 ? 8 : c == Sc.B ? 1 : 4;

    /// <summary>How many floats a vector has: a record of 2 to 4 of them back to back; 0 for any other type.</summary>
    static int Floats(TypeInfo t, ApiDescription api)
    {
        if (t.Kind != TypeKind.Record || t.Fields.Count is < 2 or > 4 || t.Size != 4 * t.Fields.Count) return 0;
        for (int i = 0; i < t.Fields.Count; i++)
            if (t.Fields[i].Offset != 4 * i || api.Type(t.Fields[i].Type) is not { Kind: TypeKind.Float, Size: 4 }) return 0;
        return t.Fields.Count;
    }

    TypeInfo ScalarType(Sc c) => Type(c switch { Sc.B => api.Bool, Sc.I32 => api.Int, Sc.I64 => api.Long, Sc.F32 => api.Float, _ => api.Double });

    /// <summary>A whole number as a constant.</summary>
    Val Whole(Sc c, long number)
    {
        var bytes = BitConverter.GetBytes(number)[..SizeOf(c)];
        return new(Constant(bytes, bytes.Length), ScalarType(c));
    }

    Val Zero(Sc c) => new(Constant(new byte[SizeOf(c)], SizeOf(c)), ScalarType(c));

    /// <summary>A number as the VM works with it: as it is, or widened.</summary>
    Val Worked(Val v)
    {
        var t = v.Type;
        Sc c = Class(t);
        if (!t.IsWhole || t.Size == SizeOf(c)) return v;
        int spare = 64 - 8 * t.Size;
        if (v.Slot.Const && !v.Changes)
        {
            long bits = 0;
            for (int i = 0; i < t.Size; i++) bits |= (long)constants[v.Slot.Offset + i] << (8 * i);
            return Whole(c, t.IsSigned ? bits << spare >> spare : bits);
        }
        var d = Alloc(ScalarType(c));
        Move(d, Zero(c));
        if (t.IsSigned)
        {
            // Its bytes at the top, then divided down: the VM has no shift, and what is divided off is all zeros.
            int up = 4 - t.Size;
            Move(new(d.Slot.At(up), t), v);
            Op(Graph.Op.DivI32, d, d, Whole(Sc.I32, 1 << (8 * up)));
        }
        else Move(new(d.Slot, t), v);
        return d;
    }

    Val Cast(Val v, TypeInfo to)
    {
        if (v.Type.Name == to.Name) return v;
        // What feeds this was told already, and so are types the engine does not have.
        if (v.Type == Module.Unknown || to == Module.Unknown) return Alloc(to);
        Sc b = Class(to);
        if (Class(v.Type) == Sc.None || b == Sc.None) throw Error($"a {v.Type.Name} cannot go where a {to.Name} is wanted");
        // Little-endian: the low bytes, which a smaller or as large a whole number keeps, are where the number is.
        if (v.Type.IsWhole && to.IsWhole && to.Size <= v.Type.Size) return v with { Type = to };
        v = Worked(v);
        Sc a = Class(v.Type);
        if (a == b && !to.IsWhole) return v with { Type = to };
        if (b == Sc.B)
        {
            var d = Alloc(to);
            Op(Enum.Parse<Op>("Ne" + a), d, v, Zero(a));
            return d;
        }
        if (a == Sc.B) (v, a) = (To(v, a, Sc.I32), Sc.I32);
        if (!to.IsWhole) return a == b ? v with { Type = to } : To(v, a, b) with { Type = to };
        if (a is Sc.F32 or Sc.F64) return Clamped(To(v, a, b), to);
        return (SizeOf(a) >= to.Size ? v : To(v, a, Sc.I64)) with { Type = to };
    }

    Val To(Val v, Sc from, Sc to)
    {
        var d = Alloc(ScalarType(to));
        Op(Enum.Parse<Op>($"{from}To{to}"), d, v);
        return d;
    }

    /// <summary>What a float became in the VM's own size, brought within a smaller or an unsigned one: the nearest it has.
    /// An unsigned number of 64 bits goes up to what a signed one does.</summary>
    Val Clamped(Val v, TypeInfo to)
    {
        Sc c = Class(to);
        int bits = 8 * to.Size;
        if (to.IsSigned ? to.Size < SizeOf(c) : true) Op(Enum.Parse<Op>("Max" + c), v, v, Whole(c, to.IsSigned ? -(1L << bits - 1) : 0));
        if (to.Size < SizeOf(c)) Op(Enum.Parse<Op>("Min" + c), v, v, Whole(c, (1L << (to.IsSigned ? bits - 1 : bits)) - 1));
        return v with { Type = to };
    }

    // ------------------------------------------------------------------ values

    /// <summary>What stands in for a value that could not be worked out: its problem is told, and no code is kept.</summary>
    Val Broken(TypeInfo? type = null) => Alloc(type ?? Module.Unknown);

    /// <summary>What an input is given: its link's value or the value set on it, else <paramref name="unset"/>, as type
    /// (or its pin's). What is wrong with it is told here, at the pin, and the node's other inputs go on.</summary>
    Val Input(Node n, string pin, TypeInfo? want, JsonNode? unset = null)
    {
        var wire = nodes.Into(n.Id, pin);
        try
        {
            if (wire is { } l)
            {
                WorkOutBefore(l.From);
                var v = Value(l.From);
                return Given(n, pin, want == null ? v : Cast(v, want));
            }
            var t = want ?? (cat.FindPin(f, n, pin, false)?.Type is { Length: > 0 } pt ? Type(pt) : Type(api.Float));
            return t == Module.Unknown ? Broken() : Given(n, pin, Constant(t, n.Values.GetValueOrDefault(pin) ?? unset));
        }
        catch (CompileError e)
        {
            Tell(e.Node, e.Words, pin, wire, wire == null ? Repair.None : Repair.TakeOffWire);
            return Broken(want);
        }
    }

    /// <summary>The value nodes an output is worked out from, those they need first: so none asks for one that asks for
    /// another, thousands deep.</summary>
    void WorkOutBefore(End output)
    {
        var open = new Stack<(End Output, bool Ready)>();
        open.Push((output, false));
        while (open.TryPop(out var at))
        {
            if (nodes.Node(at.Output.Node) is not { } n || n.Kind == "local.get" || !cat.IsPure(n) || memo.ContainsKey(at.Output) || flow!.IsInRing(n)) continue;
            if (at.Ready) Value(at.Output);
            else
            {
                open.Push((at.Output, true));
                foreach (var source in flow.Sources(n)) open.Push((source, false));
            }
        }
    }

    /// <summary>An output's value: an action's from its slot, a pure node's worked out here.</summary>
    Val Value(End e)
    {
        var n = nodes.Node(e.Node) ?? throw Error($"a wire from node {e.Node}, which is gone");
        if (memo.TryGetValue(e, out var known)) return known;
        if (outputs.TryGetValue(e, out var given)) return given;
        if (Fault(n) is { } fault)
        {
            Tell(n.Id, fault);
            return Broken();
        }
        if (n.Kind == "entry" && unknownStart || flow!.IsInRing(n)) return Broken();
        if (cat.FindPin(f, n, e.Pin, true) is not { } pin) throw Error($"a wire from \"{e.Pin}\", which node {n.Id} does not have");
        if (pin.Exec) throw Error($"a wire from \"{e.Pin}\", which is where node {n.Id} runs on and no value");
        if (n.Kind == "local.get")
        {
            SeenAgain(n, e.Pin, Local(n));
            return Local(n);
        }
        // Read on a way its node is not on: a zero, set when a call starts.
        if (!cat.IsPure(n)) return Output(n, e.Pin, Type(pin.Type));

        uint saved = node;
        node = n.Id;
        Val r;
        try
        {
            r = Pure(n, e.Pin);
            Seen(n, e.Pin, r);
        }
        catch (CompileError wrong)
        {
            Tell(wrong.Node, wrong.Words);
            r = Broken();
        }
        node = saved;
        return memo[e] = r;
    }

    Val Local(Node n) => locals[n.Member];

    (int Index, int Offset, TypeInfo Type) Variable(Node n) => m.Variables[n.Member];

    Val Pure(Node n, string pin)
    {
        switch (n.Kind)
        {
            case "var.get":
            {
                var (index, at, t) = Variable(n);
                var d = Alloc(t);
                if (m.HoldsText(t)) Op(Graph.Op.InText, d, index);
                else if (t.Size > 0) Op(Graph.Op.In, d, at, t.Size);
                return d;
            }
            case "literal": return Constant(Type(n.Type.Length > 0 ? n.Type : api.Float), n.Values.GetValueOrDefault("value"));
            case "self":
            {
                var d = Alloc(Type(api.Handle));
                if (d.Type.Size != 8) throw Error($"a handle that is not 8 bytes");
                Op(Graph.Op.Self, d);
                return d;
            }
            case "convert": return Cast(Input(n, "a", null), Type(n.Type));
            case "reroute": return nodes.Into(n.Id, "in") != null ? Input(n, "in", null) : throw Error($"a reroute nothing feeds");
            case "make":
            {
                var t = Type(n.Type);
                if (t.Kind != TypeKind.Record) throw Error($"{t.Name} has no fields to make it of");
                if (t.Fields.All(fl => nodes.Into(n.Id, fl.Name) == null))
                    return Constant(t, new JsonObject(t.Fields.Select(fl => KeyValuePair.Create(fl.Name, n.Values.GetValueOrDefault(fl.Name)?.DeepClone()))));
                var d = Alloc(t);
                // What lies between its fields, and in those a graph does not see, is zero.
                Move(d, new(Constant(new byte[t.Size], t.Alignment), t));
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
                var field = t.Fields.Find(fl => fl.Name == pin);
                return v with { Slot = v.Slot.At(field.Offset), Type = Type(field.Type) };
            }
            case "call": return Call(n) ?? throw Error($"{n.Member} gives nothing");
            case "component.get":
            {
                var field = api.Field(n.Member)!.Value;
                object of = Of(n);
                var d = Alloc(Type(field.Type));
                Op(Graph.Op.GetF, Import(field), of, d);
                return d;
            }
            case "component.has":
            {
                object of = Of(n);
                var d = Alloc(Type(api.Bool));
                Op(Graph.Op.HasC, m.Import(ImportKind.Component, n.Member, ""), of, d);
                return d;
            }
        }
        return Arithmetic(n);
    }

    /// <summary>The thing whose component a node is about; without a wire what SELF gives, which the VM knows by itself.</summary>
    object Of(Node n)
    {
        var handle = Type(api.Handle);
        if (handle.Size != 8) throw Error($"a handle that is not 8 bytes");
        return nodes.Into(n.Id, Catalog.Of) != null ? Input(n, Catalog.Of, handle) : ImageFormat.None;
    }

    uint Import(ComponentField field) => m.Import(ImportKind.Field, field.Component.Name, field.Path + ":" + field.Type);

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
        if (n.Kind.StartsWith("compare.")) return Compared(n, op, name);
        if (op is "dot" or "length") return Measured(n, op);
        var type = Type(cat.OutputType(f, new(n.Id, "value")));
        int floats = Floats(type, api);
        if (floats > 0)
        {
            var r = Alloc(type);
            var x = Input(n, "a", type);
            switch (op)
            {
                case "add" or "sub" or "mul" or "div": Op(Enum.Parse<Op>("V" + name), r, x, Input(n, "b", type), floats); break;
                case "scale": Op(Graph.Op.VScale, r, x, Input(n, "b", Type(api.Float)), floats); break;
                case "neg": Op(Graph.Op.VNeg, r, x, floats); break;
                default: throw Error($"{op} does not work on a vector");
            }
            return r;
        }
        return Class(type) switch
        {
            Sc.None or Sc.B => throw Error($"{op} does not work on a {type.Name}"),
            Sc.F32 or Sc.F64 => FloatMath(n, op, name, type),
            _ => WholeMath(n, op, name, type),
        };
    }

    Val Compared(Node n, string op, string name)
    {
        var t = Type(cat.OperandType(f, n));
        Sc c = Class(t);
        if (c == Sc.None || c == Sc.B && op is not ("eq" or "ne")) throw Error($"a {t.Name} cannot be compared that way");
        var (a, b) = (Worked(Input(n, "a", t)), Worked(Input(n, "b", t)));
        var d = Alloc(Type(api.Bool));
        if (c == Sc.B)
        {
            Op(Graph.Op.XorB, d, a, b);
            if (op == "eq") Op(Graph.Op.NotB, d, d);
            return d;
        }
        if (op is "gt" or "ge") (a, b, name) = (b, a, op == "gt" ? "Lt" : "Le");
        if (op is not ("eq" or "ne") && IsLargest(t)) (a, b) = (InOrder(a), InOrder(b));
        Op(Enum.Parse<Op>(name + c), d, a, b);
        return d;
    }

    /// <summary>An unsigned number of 64 bits: the one kind that is no smaller than what it is worked with in, and has other
    /// values. It is added, multiplied and compared as it should; divided and turned into a float only up to 2^63 - 1.</summary>
    static bool IsLargest(TypeInfo t) => t.IsWhole && t.Size == 8 && !t.IsSigned;

    /// <summary>An unsigned number of 64 bits moved to where the signed ones begin, so the two are in the same order.</summary>
    Val InOrder(Val v)
    {
        var d = Alloc(ScalarType(Sc.I64));
        Op(Graph.Op.AddI64, d, v, Whole(Sc.I64, long.MinValue));
        return d;
    }

    /// <summary>A vector's length, a number's distance from nought, or two vectors' dot product.</summary>
    Val Measured(Node n, string op)
    {
        var vt = Type(cat.OperandType(f, n));
        int k = Floats(vt, api);
        if (k == 0)
        {
            if (op != "length" || Class(vt) is not (Sc.F32 or Sc.F64)) throw Error($"{op} wants a vector, not a {vt.Name}");
            var l = Alloc(vt);
            Op(Enum.Parse<Op>("Abs" + Class(vt)), l, Input(n, "a", vt));
            return l;
        }
        var d = Alloc(Type(api.Float));
        if (op == "dot") Op(Graph.Op.VDot, d, Input(n, "a", vt), Input(n, "b", vt), k);
        else Op(Graph.Op.VLen, d, Input(n, "a", vt), k);
        return d;
    }

    Val FloatMath(Node n, string op, string name, TypeInfo t)
    {
        Sc c = Class(t);
        var r = Alloc(t);
        var x = Input(n, "a", t);
        switch (op)
        {
            case "add" or "sub" or "mul" or "div" or "min" or "max": Op(Enum.Parse<Op>(name + c), r, x, Input(n, "b", t)); break;
            case "scale": Op(Enum.Parse<Op>("Mul" + c), r, x, Input(n, "b", t)); break;
            case "neg" or "abs" or "sqrt" or "floor" or "ceil": Op(Enum.Parse<Op>(name + c), r, x); break;
            default: throw Error($"{op} does not work on a {t.Name}");
        }
        return r;
    }

    Val WholeMath(Node n, string op, string name, TypeInfo t)
    {
        Sc c = Class(t);
        if (op is "floor" or "ceil" || op == "abs" && !t.IsSigned) return Input(n, "a", t);
        if (op == "scale")
        {
            // By a float, so half of 10 is 5; a double holds every whole number of 53 bits.
            var number = Type(api.Double);
            var scaled = Alloc(number);
            Op(Graph.Op.MulF64, scaled, Cast(Input(n, "a", t), number), Cast(Input(n, "b", Type(api.Float)), number));
            return Cast(scaled, t);
        }
        var x = Worked(Input(n, "a", t));
        var r = Alloc(ScalarType(c));
        switch (op)
        {
            case "min" or "max" when IsLargest(t):
            {
                var y = Input(n, "b", t);
                var (first, done) = (Alloc(Type(api.Bool)), new Label());
                Op(Graph.Op.LtI64, first, InOrder(x), InOrder(y));
                Move(r, op == "min" ? x : y);
                Op(Graph.Op.Jt, first, done);
                Move(r, op == "min" ? y : x);
                Bind(done);
                break;
            }
            case "add" or "sub" or "mul" or "div" or "mod" or "min" or "max": Op(Enum.Parse<Op>(name + c), r, x, Worked(Input(n, "b", t))); break;
            case "neg": Op(Enum.Parse<Op>("Neg" + c), r, x); break;
            case "abs":
                Op(Enum.Parse<Op>("Neg" + c), r, x);
                Op(Enum.Parse<Op>("Max" + c), r, r, x);
                break;
            default: throw Error($"{op} does not work on a {t.Name}");
        }
        return r with { Type = t };
    }

    /// <summary>A call of the engine's or the graph's: its arguments, then the call; its result's slot, if it gives one.</summary>
    Val? Call(Node n)
    {
        var (ps, res) = cat.Callee(n);
        if (ps.Count > MostParams) throw Error($"{n.Member} takes {ps.Count} values, more than the {MostParams} a call can give");
        uint target;
        Op op;
        if (n.Kind == "graph.call") (target, op) = ((uint)cat.File.Functions.FindIndex(g => g.Name == n.Member), Graph.Op.CallG);
        else
        {
            var fn = api.Function(n.Member)!;
            (target, op) = (m.Import(ImportKind.Function, fn.Name, Module.Signature(fn.Params.Select(p => p.Type), fn.Result)), fn.TakesTime ? Graph.Op.Await : Graph.Op.Call);
        }
        // A parameter left unset is given the default the API or the graph's function describes.
        var args = ps.Select(p => Input(n, p.Name, Type(p.Type), p.Default)).ToList();
        Val? r = null;
        if (res.Length > 0) r = cat.IsPure(n) ? Alloc(Type(res)) : Output(n, "value", Type(res));
        if (r is { } to)
            for (int i = 0; i < args.Count; i++)
                if (Overlap(args[i], to))
                {
                    // Given what it gave before: a copy, for the engine may write its result while it still reads.
                    var copy = Alloc(args[i].Type);
                    Move(copy, args[i]);
                    args[i] = copy;
                }
        bool runs = !cat.IsPure(n);
        if (runs) Ran(n);
        Op(op, [target, r is { Type.Size: > 0 } given ? given : ImageFormat.None, ps.Count, .. args.Select(a => (object)a)]);
        if (runs && r is { } gave) Seen(n, "value", gave);
        return r;
    }

    static bool Overlap(Val a, Val b) =>
        a.Slot.Const == b.Slot.Const && a.Slot.Offset < b.Slot.Offset + b.Type.Size && b.Slot.Offset < a.Slot.Offset + a.Type.Size;

    /// <summary>The slot an action's output goes in, one for all the ways the action is compiled for. Where it may be read
    /// though the action has not run, it is among the constants, so a call starts with it zero.</summary>
    Val Output(Node n, string pin, TypeInfo t)
    {
        var output = new End(n.Id, pin);
        if (outputs.TryGetValue(output, out var v)) return v;
        v = flow!.MayBeReadUnset(output) ? new(Constant(new byte[t.Size], t.Alignment, shared: false), t) : Alloc(t);
        return outputs[output] = v with { Changes = true };
    }

    /// <summary>What an action gives is a value it had worked out: read from where it is, or copied if that may change, or if
    /// the output is read where the action has not run.</summary>
    void Give(Node n, string pin, Val v)
    {
        Seen(n, pin, v);
        var output = new End(n.Id, pin);
        if (!flow!.IsRead(output)) return;
        if (outputs.ContainsKey(output) || v.Changes || flow.MayBeReadUnset(output)) Move(Output(n, pin, v.Type), v);
        else outputs[output] = v with { Changes = true };
    }
}
