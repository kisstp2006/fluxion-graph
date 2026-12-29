// SPDX-License-Identifier: MIT OR Apache-2.0
// The nodes whose row says what their code is: by a formula, or by a writer,
// which reaches the function through NodeCode.
using System.Text.Json.Nodes;

namespace Fluxion.Graph.Compiler;

sealed partial class FunctionCompiler
{
    /// <summary>What a row's formula gives for what the node's inputs are given.</summary>
    Val Formulated(Node n, NodeKind row)
    {
        bool inDoubles = row.Working.Count > 0 && api.Type(cat.WorkingType(f, n)) is { Kind: TypeKind.Float, Size: 8 };
        // In a node that works in doubles no value beside them is rounded to a float.
        TypeInfo TypeOf(NodeSocket s) => Type(s.Type == SocketType.Float && inDoubles ? api.Double : cat.FindPin(f, n, s.Name, row.Out.Contains(s), false)!.Value.Type);

        var names = new Dictionary<string, Val>();
        foreach (var s in row.In)
            if (s.Type != SocketType.Run) names[s.Name] = s.IsSelf && cat.WireInto(f, n, s.Name) == null ? Self() : Input(n, s.Name, TypeOf(s));
        if (row.Runs) Ran(n);
        return WorkOut(row.Formula!, names, TypeOf(row.Out.First(s => s.Type != SocketType.Run)));
    }

    /// <summary>A node that runs and gives what its formula comes to, as its socket's type wherever it is read.</summary>
    void Formulate(Node n, NodeKind row)
    {
        string gives = row.Out.First(s => s.Type != SocketType.Run).Name;
        Give(n, gives, Cast(Formulated(n, row), Type(cat.FindPin(f, n, gives, true, false)!.Value.Type)));
    }

    INodeWriter WriterOf(NodeKind row) => cat.Nodes.Writer(row.Writer) ?? throw Error($"nothing here writes the code of {row.Kind}: \"{row.Writer}\" is not there");

    /// <summary>What a writer does, its faults told at the node: no plugin's ends the compiler.</summary>
    T WrittenBy<T>(NodeKind row, Func<T> write)
    {
        try { return write(); }
        catch (Exception e) when (e is not CompileError) { throw Error($"\"{row.Writer}\" cannot write its code: {e.Message}"); }
    }

    /// <summary>A node by its writer, up to its first way on; the rest is written when that way is.</summary>
    void Write(Node n, NodeKind row, string entered, Cont k)
    {
        var writer = WriterOf(row);
        var code = new NodeCode(this, n, entered);
        var ways = WrittenBy(row, () => writer.Run(code).GetEnumerator());
        GoOn();

        void GoOn()
        {
            if (!WrittenBy(row, ways.MoveNext))
            {
                if (code.Labels.Any(label => label.Pc < 0)) throw Error($"\"{row.Writer}\" cannot write its code: it jumps to a place it never comes to");
                return;
            }
            var way = ways.Current;
            var inner = k;
            if (way.Leave != null && way.Back == null) throw Error($"\"{row.Writer}\" cannot write its code: a loop's body with nowhere to go back to");
            if (way.Back != null) inner = new(conts++, code.LabelOf(way.Back), n.Id, k, way.Leave == null ? null : code.LabelOf(way.Leave));
            Then(() =>
            {
                if (way.Output is { } output) Chain(n, output, inner);
                else End(inner);
            }, Resume);
        }

        void Resume()
        {
            node = n.Id;
            // What was worked out along the way is not there on this one.
            memo.Clear();
            Begin(n);
            try { GoOn(); }
            catch (CompileError e) { Tell(e.Node, e.Words); }
        }
    }

    // ------------------------------------------------------------------ for NodeCode

    internal string WorkingType(Node n) => cat.WorkingType(f, n);

    internal Val InputOf(Node n, string pin, string? type)
    {
        if (cat.FindPin(f, n, pin, false, false) is not { } of) throw Error($"it has no input \"{pin}\"");
        if (cat.WireInto(f, n, pin) == null && cat.IsSelfUnlessWired(n, pin)) return Self();
        return Input(n, pin, (type ?? of.Type) is { Length: > 0 } name ? Type(name) : null);
    }

    internal void Gave(Node n, string pin, Val v)
    {
        if (cat.FindPin(f, n, pin, true, false) is not { } of) throw Error($"it has no output \"{pin}\"");
        if (of.Type.Length > 0) v = Cast(v, Type(of.Type));
        Seen(n, pin, v);
        // Always copied: a writer may give one output in several places, and go past some.
        if (flow!.IsRead(new(n.Id, pin))) Move(Output(n, pin, v.Type), v);
    }

    internal Val ConstantOf(string type, JsonNode? value) => Constant(Type(type), value);

    internal Val WorkOut(Formula formula, Dictionary<string, Val> names, string? type) => WorkOut(formula, names, type == null ? null : Type(type));

    internal Val RoomOf(string type)
    {
        var t = Type(type);
        var room = Alloc(t) with { Changes = true };
        Move(room, new(Constant(new byte[t.Size], t.Alignment), t));
        return room;
    }

    internal void Copy(Val to, Val from) => Move(to, Cast(from, to.Type));

    string KeptName(Node n, string name) => $"{f.Name}.{n.Id}.{name}";

    internal Val Kept(Node n, string name, string type, JsonNode? first) => Read(m.Kept(KeptName(n, name), Type(type), first));

    internal void Keep(Node n, string name, Val v) => Write(m.Kept(KeptName(n, name), v.Type, null), v);

    internal void Place(Label label)
    {
        if (label.Pc >= 0) throw new InvalidOperationException("a label that has its place");
        Bind(label);
        memo.Clear();
    }

    internal void Jump(Label label) => Op(Graph.Op.Jmp, label);

    internal void Jump(Label label, Val condition, bool when) => Op(when ? Graph.Op.Jt : Graph.Op.Jf, Cast(condition, Type(api.Bool)), label);

    internal Val? CallOf(string name, IReadOnlyList<Val> given)
    {
        var fn = api.Function(name) ?? throw Error($"the engine has no function called {name}");
        if (given.Count != fn.Params.Count) throw Error($"{name} takes {fn.Params.Count} values, not {given.Count}");
        var args = given.Select((v, i) => Cast(v, Type(fn.Params[i].Type))).ToList();
        Val? r = fn.Result.Length > 0 ? Alloc(Type(fn.Result)) : null;
        CallEngine(fn, args, r);
        return r;
    }

    void CallEngine(FunctionInfo fn, List<Val> args, Val? r)
    {
        if (fn.TakesTime && running != null) waiting.Add(running);
        CallTo(fn.TakesTime ? Graph.Op.Await : Graph.Op.Call, m.Import(ImportKind.Function, fn.Name, Module.Signature(fn.Params.Select(p => p.Type), fn.Result)), args, r);
    }

    void CallTo(Op op, uint target, List<Val> args, Val? r) =>
        Op(op, [target, r is { Type.Size: > 0 } given ? given : ImageFormat.None, args.Count, .. args]);
}
