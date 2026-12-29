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
    internal static Sc Class(TypeInfo t) => (t.Kind, t.Size) switch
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
    internal static int Floats(TypeInfo t, ApiDescription api)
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
        // A handle is a number in the VM, but none to a graph.
        if (Class(v.Type) == Sc.None || b == Sc.None || cat.IsHandle(v.Type.Name) || cat.IsHandle(to.Name)) throw Error($"a {v.Type.Name} cannot go where a {to.Name} is wanted");
        // Little-endian: the low bytes, which a smaller or as large a whole number keeps, are where the number is.
        if (v.Type.IsWhole && to.IsWhole && to.Size <= v.Type.Size) return v with { Type = to };
        v = Worked(v);
        Sc a = Class(v.Type);
        if (a == b && !to.IsWhole) return v with { Type = to };
        if (b == Sc.B)
        {
            var d = Alloc(to);
            Op(OpOf("ne", a), d, v, Zero(a));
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
        Op(OpOf(from switch { Sc.I32 => "i32to", Sc.I64 => "i64to", Sc.F32 => "f32to", Sc.F64 => "f64to", _ => "bto" }, to), d, v);
        return d;
    }

    /// <summary>What a float became in the VM's own size, brought within a smaller or an unsigned one: the nearest it has.
    /// An unsigned number of 64 bits goes up to what a signed one does.</summary>
    Val Clamped(Val v, TypeInfo to)
    {
        Sc c = Class(to);
        int bits = 8 * to.Size;
        if (to.IsSigned ? to.Size < SizeOf(c) : true) Op(OpOf("max", c), v, v, Whole(c, to.IsSigned ? -(1L << bits - 1) : 0));
        if (to.Size < SizeOf(c)) Op(OpOf("min", c), v, v, Whole(c, (1L << (to.IsSigned ? bits - 1 : bits)) - 1));
        return v with { Type = to };
    }

    // ------------------------------------------------------------------ values

    /// <summary>What stands in for a value that could not be worked out: its problem is told, and no code is kept.</summary>
    Val Broken(TypeInfo? type = null) => Alloc(type ?? Module.Unknown);

    /// <summary>What an input is given: its link's value or the value set on it, else <paramref name="unset"/>, as type
    /// (or its pin's). What is wrong with it is told here, at the pin, and the node's other inputs go on.</summary>
    Val Input(Node n, string pin, TypeInfo? want, JsonNode? unset = null)
    {
        var wire = cat.WireInto(f, n, pin);
        int before = code.Count;
        try
        {
            if (wire is { } l)
            {
                WorkOutBefore(l.From);
                var v = Value(l.From);
                return Given(n, pin, want == null ? v : Cast(v, want));
            }
            var t = want ?? (cat.FindPin(f, n, pin, false, false)?.Type is { Length: > 0 } pt ? Type(pt) : Type(api.Float));
            return t == Module.Unknown ? Broken() : Given(n, pin, Constant(t, n.Values.GetValueOrDefault(pin) ?? unset ?? cat.Socket(n, pin, false)?.Default));
        }
        catch (CompileError e)
        {
            Tell(e.Node, e.Words, pin, wire, wire != null ? Repair.TakeOffWire : n.Values.ContainsKey(pin) ? Repair.PutBackValue : Repair.None);
            return Broken(want);
        }
        finally
        {
            // Those of a value's own inputs are counted with whose they are.
            if (n == running && code.Count - before is var words)
            {
                wordsOfValues += words;
                if (words > mostWords) (mostWords, mostWordsAt) = (words, n.Id);
            }
        }
    }

    /// <summary>The values that are worked out once for all who read them, by where they are kept.</summary>
    readonly Dictionary<End, Val> kept = [];

    void KeepValues(IReadOnlyList<Node> values)
    {
        foreach (var n in values)
            foreach (var p in cat.Pins(f, n))
            {
                var output = new End(n.Id, p.Name);
                if (!p.Output || !nodes.Leaving(n.Id).Any(l => l.From == output)) continue;
                // The node this is written at may be written out more than once: each time anew, to the same place.
                bool hasPlace = kept.Remove(output, out var place);
                WorkOutBefore(output);
                var v = Value(output);
                if (!hasPlace) place = Alloc(v.Type);
                Move(place, v);
                kept[output] = place;
            }
    }

    /// <summary>One for all: while an output is worked out, others are, on top of what is left of it.</summary>
    readonly Stack<(End Output, bool Ready)> toWorkOut = new();

    /// <summary>The value nodes an output is worked out from, those they need first: so none asks for one that asks for
    /// another, thousands deep.</summary>
    void WorkOutBefore(End output)
    {
        var open = toWorkOut;
        int bottom = open.Count;
        open.Push((output, false));
        while (open.Count > bottom)
        {
            var at = open.Pop();
            if (nodes.Node(at.Output.Node) is not { } n || n.Kind == "local.get" || !cat.IsPure(f, n) || memo.ContainsKey(at.Output) || kept.ContainsKey(at.Output) || flow!.IsInRing(n)) continue;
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
        if (memo.TryGetValue(e, out var known) || kept.TryGetValue(e, out known)) return known;
        if (outputs.TryGetValue(e, out var given)) return given;
        if (Fault(n) is { } fault)
        {
            Tell(n.Id, fault);
            return Broken();
        }
        if (n.Kind == "entry" && unknownStart || flow!.IsInRing(n)) return Broken();
        if ((cat.FindPin(f, n, e.Pin, true, false) ?? cat.FindPin(f, n, e.Pin, true)) is not { } pin) throw Error($"a wire from \"{e.Pin}\", which node {n.Id} does not have");
        if (pin.Exec) throw Error($"a wire from \"{e.Pin}\", which is where node {n.Id} runs on and no value");
        if (n.Kind == "local.get")
        {
            SeenAgain(n, e.Pin, Local(n));
            return Local(n);
        }
        // Read on a way its node is not on: a zero, set when a call starts.
        if (!cat.IsPure(f, n)) return Output(n, e.Pin, Type(pin.Type));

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

    Val Read((int Index, int Offset, TypeInfo Type) variable)
    {
        var d = Alloc(variable.Type);
        if (m.HoldsText(d.Type)) Op(Graph.Op.InText, d, variable.Index);
        else if (d.Type.Size > 0) Op(Graph.Op.In, d, variable.Offset, d.Type.Size);
        return d;
    }

    void Write((int Index, int Offset, TypeInfo Type) variable, Val v)
    {
        if (m.HoldsText(variable.Type)) Op(Graph.Op.OutText, variable.Index, v);
        else if (variable.Type.Size > 0) Op(Graph.Op.Out, variable.Offset, v, variable.Type.Size);
    }

    Val Pure(Node n, string pin)
    {
        switch (n.Kind)
        {
            case "var.get": return Read(m.Variables[n.Member]);
            case "literal": return Constant(Type(n.Type.Length > 0 ? n.Type : api.Float), n.Values.GetValueOrDefault("value"));
            case "self": return Self();
            case "convert":
            {
                var (v, t) = (Input(n, "a", null), Type(n.Type));
                return t.Kind == TypeKind.String ? TextOf(v, null) : Cast(v, t);
            }
            case "reroute": return cat.WireInto(f, n, "in") != null ? Input(n, "in", null) : throw Error($"a reroute nothing feeds");
            case "make":
            {
                var t = Type(n.Type);
                if (t.Kind != TypeKind.Record) throw Error($"{t.Name} has no fields to make it of");
                if (t.Fields.All(fl => cat.WireInto(f, n, fl.Name) == null))
                    return Constant(t, new JsonObject(t.Fields.Select(fl => KeyValuePair.Create(fl.Name, n.Values.GetValueOrDefault(fl.Name)?.DeepClone()))));
                var d = Alloc(t);
                // What lies between its fields, and in those a graph does not see, is zero.
                Move(d, new(Constant(new byte[t.Size], t.Alignment), t));
                foreach (var fl in t.Fields)
                {
                    var ft = Type(fl.Type);
                    Move(new(d.Slot.At(fl.Offset), ft), Input(n, fl.Name, ft, fl.Default));
                }
                return d;
            }
            case "break":
            {
                var t = Type(n.Type);
                var v = Input(n, "value", t);
                var field = t.Fields.Find(fl => fl.Name == pin);
                return v with { Slot = v.Slot.At(field!.Offset), Type = Type(field.Type) };
            }
            case "call": return Call(n) ?? throw Error($"{n.Member} gives nothing");
            case "component.get":
            {
                var field = api.Field(n.Member)!.Value;
                var of = Of(n);
                var d = Alloc(Type(field.Type));
                Op(Graph.Op.GetF, Import(field), of, d);
                return d;
            }
            case "script.get": return CallOf(api.FieldOfScript(n.Member)!.Getter, [ThingOf(n)]) ?? throw Error($"{n.Member} gives nothing");
            case "list.count" or "list.at" or "list.has":
            {
                var list = ListOf(n);
                List<Val> given = [Input(n, "list", Type(list.Type))];
                if (n.Kind == "list.at") given.Add(Input(n, "index", Type(api.Int)));
                if (n.Kind == "list.has") given.Add(Input(n, "item", Type(list.Item)));
                string name = list.Function(n.Kind switch { "list.count" => ListInfo.Count, "list.at" => ListInfo.At, _ => ListInfo.Has });
                return Cast(CallOf(name, given) ?? throw Error($"{name} gives nothing"), Type(pin == "value" && n.Kind == "list.at" ? list.Item : n.Kind == "list.has" ? api.Bool : api.Int));
            }
            case "component.has":
            {
                var of = Of(n);
                var d = Alloc(Type(api.Bool));
                Op(Graph.Op.HasC, ImportComponent(n), of, d);
                return d;
            }
            case "text.join":
                return Joined(Catalog.PatternOf(n).Select(piece =>
                    piece.Name.Length == 0 ? Constant(TextType(), piece.Text) :
                    cat.WireInto(f, n, piece.Name) != null ? TextOf(Input(n, piece.Name, null), piece.Digits) :
                    cat.IsSetting(n, piece.Name) ? Constant(TextType(), "") : Input(n, piece.Name, TextType())).ToList());
        }
        var row = cat.Nodes.Find(n.Kind)!;
        if (row.Formula != null) return Formulated(n, row);
        return WrittenBy(row, () =>
        {
            var given = WriterOf(row).Value(new(this, n, ""), pin).Val;
            return cat.FindPin(f, n, pin, true) is { Type.Length: > 0 } of ? Cast(given, Type(of.Type)) : given;
        });
    }

    Val Self()
    {
        var d = Alloc(Type(api.Handle));
        if (d.Type.Size != 8) throw Error($"a handle that is not 8 bytes");
        Op(Graph.Op.Self, d);
        return d;
    }

    /// <summary>The thing whose component a node is about; without a wire what SELF gives, which the VM knows by itself.</summary>
    Operand Of(Node n)
    {
        var handle = Type(api.Handle);
        if (handle.Size != 8) throw Error($"a handle that is not 8 bytes");
        return cat.WireInto(f, n, Catalog.Of) != null ? Input(n, Catalog.Of, handle) : ImageFormat.None;
    }

    /// <summary>The same as a value, for a call.</summary>
    Val ThingOf(Node n) => cat.WireInto(f, n, Catalog.Of) != null ? Input(n, Catalog.Of, Type(api.Handle)) : Given(n, Catalog.Of, Self());

    uint Import(ComponentField field) => m.Import(ImportKind.Field, field.Component.Name, field.Path + ":" + field.Type);
    uint ImportComponent(Node n) => m.Import(ImportKind.Component, api.Component(n.Member)!.Name, "");

    /// <summary>A call of the engine's or the graph's: its arguments, then the call; its result's slot, if it gives one.</summary>
    Val? Call(Node n)
    {
        var (ps, res) = cat.Callee(n);
        if (ps.Count > MostParams) throw Error($"{n.Member} takes {ps.Count} values, more than the {MostParams} a call can give");
        // A parameter left unset is given the default the API or the graph's function describes.
        var args = ps.Select(p => IsOwnThing(n, p.Name) ? Given(n, p.Name, Self()) : Input(n, p.Name, Type(p.Type), p.Default)).ToList();
        Val? r = null;
        bool runs = !cat.IsPure(f, n);
        if (res.Length > 0) r = runs ? Output(n, "value", Type(res)) : Alloc(Type(res));
        if (r is { } to)
            for (int i = 0; i < args.Count; i++)
                if (Overlap(args[i], to))
                {
                    // Given what it gave before: a copy, for the engine may write its result while it still reads.
                    var copy = Alloc(args[i].Type);
                    Move(copy, args[i]);
                    args[i] = copy;
                }
        if (runs) Ran(n);
        if (n.Kind == "graph.call") CallTo(Graph.Op.CallG, (uint)cat.File.Functions.FindIndex(g => g.Name == n.Member), args, r);
        else CallEngine(api.Function(n.Member)!, args, r);
        if (runs && r is { } gave) Seen(n, "value", gave);
        return r;
    }

    /// <summary>Whether a method is told of no thing, neither by a wire nor by a value: it is of the one the graph is on.</summary>
    bool IsOwnThing(Node n, string pin) => pin == Catalog.OfMethod && cat.WireInto(f, n, pin) == null && !n.Values.ContainsKey(pin) && cat.IsSelfUnlessWired(n, pin);

    static bool Overlap(Val a, Val b) =>
        a.Slot.Const == b.Slot.Const && a.Slot.Offset < b.Slot.Offset + b.Type.Size && b.Slot.Offset < a.Slot.Offset + a.Type.Size;

    /// <summary>The slot an action's output goes in, one for all the ways the action is compiled for. Where it may be read
    /// though the action has not run, it is among the constants, so a call starts with it zero.</summary>
    Val Output(Node n, string pin, TypeInfo t)
    {
        var output = new End(n.Id, pin);
        if (outputs.TryGetValue(output, out var v)) return v;
        // What a writer leaves out, on one of its ways or on all, nobody knows.
        bool isByWriter = cat.Nodes.Find(n.Kind) is { Formula: null, Writer: not NodeKind.OfCompiler };
        v = isByWriter || flow!.MayBeReadUnset(output) ? new(Constant(new byte[t.Size], t.Alignment, shared: false), t) : Alloc(t);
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
