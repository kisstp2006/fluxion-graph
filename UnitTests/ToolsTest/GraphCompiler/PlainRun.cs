// SPDX-License-Identifier: MIT OR Apache-2.0
// What a graph does, worked out in the plainest way there is: node by node along
// the run, and each value anew where it is read. It is slow and knows nothing of
// the compiler, so that the two can be compared.
using System.Globalization;
using System.Text.Json.Nodes;
using Fluxion.Graph.Compiler;

/// <summary>A whole number was divided by nought, which ends the call.</summary>
sealed class DividedByNought : Exception;

/// <summary>Numbers of each type as C# has them, and what becomes of one that is turned into another type.</summary>
static class Plain
{
    public const string TextType = "text", PointType = "Point";
    public static readonly string[] Whole = ["sbyte", "byte", "short", "ushort", "int", "uint", "long", "ulong"], Fractions = ["float", "double"];
    public static readonly string[] Numbers = [.. Whole, .. Fractions];

    public static object Zero(string type) => type switch { TextType => "", PointType => new Point(), "bool" => false, _ => FromLong(0, type) };

    public static bool IsWhole(string type) => Whole.Contains(type);
    static bool IsSigned(string type) => type is "sbyte" or "short" or "int" or "long";
    static int Bits(string type) => type switch { "sbyte" or "byte" => 8, "short" or "ushort" => 16, "int" or "uint" => 32, _ => 64 };

    /// <summary>The smallest and the largest a type has; of an unsigned one of 64 bits what a signed one has.</summary>
    static (long Least, long Most) Ends(string type) =>
        IsSigned(type) ? (-1L << Bits(type) - 1, ~(-1L << Bits(type) - 1)) : (0, Bits(type) == 64 ? long.MaxValue : (1L << Bits(type)) - 1);

    static long ToLong(object v) => v is ulong large ? unchecked((long)large) : Convert.ToInt64(v);

    /// <summary>The low bits of a number, as many as the type has.</summary>
    static object FromLong(long v, string type) => unchecked(type switch
    {
        "sbyte" => (sbyte)v, "byte" => (byte)v, "short" => (short)v, "ushort" => (ushort)v, "int" => (int)v, "uint" => (uint)v, "long" => v, "ulong" => (ulong)v,
        "float" => (float)v, _ => (object)(double)v,
    });

    static double ToDouble(object v) => v switch { float single => single, double exact => exact, _ => ToLong(v) };

    public static object Turned(object v, string type)
    {
        if (v is string or Point) return v;
        if (v is bool yes) return type == "bool" ? v : FromLong(yes ? 1 : 0, type);
        bool isFraction = v is float or double;
        if (type == "bool") return isFraction ? ToDouble(v) != 0 : ToLong(v) != 0;
        if (!isFraction) return FromLong(ToLong(v), type);
        if (type == "float") return v is float ? v : (float)(double)v;
        if (type == "double") return ToDouble(v);
        var (number, ends) = (ToDouble(v), Ends(type));
        return FromLong(double.IsNaN(number) ? 0 : number <= ends.Least ? ends.Least : number >= ends.Most ? ends.Most : (long)number, type);
    }

    /// <summary>A value as a graph's file has it.</summary>
    public static object Of(JsonNode? json, string type)
    {
        if (json == null) return Zero(type);
        string text = json.ToJsonString();
        return type switch
        {
            TextType => json.GetValue<string>(),
            PointType => new Point { X = (float)Of(json[0], "float"), Y = (float)Of(json[1], "float") },
            "bool" => json.GetValue<bool>(),
            "ulong" => ulong.Parse(text, CultureInfo.InvariantCulture),
            "float" => (float)double.Parse(text, CultureInfo.InvariantCulture),
            "double" => double.Parse(text, CultureInfo.InvariantCulture),
            _ => FromLong(long.Parse(text, CultureInfo.InvariantCulture), type),
        };
    }

    public static string InWords(object v) => v switch { Point at => $"({at.X}, {at.Y})", IFormattable number => number.ToString(null, CultureInfo.InvariantCulture), _ => v.ToString()! };

    /// <summary>What the way of a case is called.</summary>
    public static string WayOf(JsonNode of) => of is JsonValue text && text.TryGetValue(out string? name) ? name : of.ToJsonString();

    /// <summary>Whether two are the same to the bit; what is no number is one as good as another.</summary>
    public static bool AreSame(object a, object b) => (a, b) switch
    {
        (Point x, Point y) => AreSame(x.X, y.X) && AreSame(x.Y, y.Y),
        (float x, float y) => float.IsNaN(x) && float.IsNaN(y) || BitConverter.SingleToInt32Bits(x) == BitConverter.SingleToInt32Bits(y),
        (double x, double y) => double.IsNaN(x) && double.IsNaN(y) || BitConverter.DoubleToInt64Bits(x) == BitConverter.DoubleToInt64Bits(y),
        _ => a.Equals(b),
    };

    // ------------------------------------------------------------------ math

    /// <summary>What comes of two values of a type, in that type.</summary>
    public static object Two(string op, object a, object b, string type)
    {
        if (a is Point p && b is Point q) return new Point { X = (float)Two(op, p.X, q.X, "float"), Y = (float)Two(op, p.Y, q.Y, "float") };
        if (op == "min") return IsLess(a, b) ? a : b;
        if (op == "max") return IsLess(b, a) ? a : b;
        if (type == "float")
        {
            var (x, y) = ((float)a, (float)b);
            return op switch { "add" => x + y, "sub" => x - y, "mul" => x * y, "div" => x / y, _ => x % y };
        }
        if (type == "double")
        {
            var (x, y) = ((double)a, (double)b);
            return op switch { "add" => x + y, "sub" => x - y, "mul" => x * y, "div" => x / y, _ => x % y };
        }
        var (left, right) = (ToLong(a), ToLong(b));
        if (op is "div" or "mod" && right == 0) throw new DividedByNought();
        return FromLong(unchecked(op switch
        {
            "add" => left + right, "sub" => left - right, "mul" => left * right,
            "div" => right == -1 ? -left : left / right,
            _ => right == -1 ? 0 : left % right,
        }), type);
    }

    /// <summary>What comes of one value.</summary>
    public static object One(string op, object a, string type)
    {
        if (a is Point p) return new Point { X = (float)One(op, p.X, "float"), Y = (float)One(op, p.Y, "float") };
        if (op == "sign") return Turned((IsLess(Zero(type), a) ? 1 : 0) - (IsLess(a, Zero(type)) ? 1 : 0), type);
        if (a is float x) return op switch { "neg" => -x, "abs" => MathF.Abs(x), "floor" => MathF.Floor(x), "ceil" => MathF.Ceiling(x), "sqrt" => MathF.Sqrt(x), _ => MathF.Round(x, MidpointRounding.AwayFromZero) };
        if (a is double y) return op switch { "neg" => -y, "abs" => Math.Abs(y), "floor" => Math.Floor(y), "ceil" => Math.Ceiling(y), "sqrt" => Math.Sqrt(y), _ => Math.Round(y, MidpointRounding.AwayFromZero) };
        bool isTurned = op == "neg" || op == "abs" && IsSigned(type) && ToLong(a) < 0;
        return isTurned ? FromLong(unchecked(-ToLong(a)), type) : a;
    }

    public static bool IsLess(object a, object b) => (a, b) switch
    {
        (float x, float y) => x < y,
        (double x, double y) => x < y,
        (ulong x, ulong y) => x < y,
        _ => ToLong(a) < ToLong(b),
    };

    public static bool IsEqual(object a, object b) => (a, b) switch
    {
        (Point p, Point q) => p.X == q.X && p.Y == q.Y,
        (float x, float y) => x == y,
        (double x, double y) => x == y,
        _ => a.Equals(b),
    };

    public static float Dot(Point a, Point b) => 0f + a.X * b.X + a.Y * b.Y;

    /// <summary>How far two are apart.</summary>
    public static object Apart(object a, object b, string type) =>
        Two("sub", b, a, type) switch { Point way => MathF.Sqrt(Dot(way, way)), var way => One("abs", way, type) };
}

/// <summary>Runs a graph's functions. The type each node works in is told by who made the graph.</summary>
sealed class PlainRun
{
    enum Went { ToItsEnd, OutOfTheLoop, ToTheNextTurn, Back }

    sealed class Call(Function f, object[] given, Dictionary<string, object> locals)
    {
        public readonly Function Function = f;
        public readonly object[] Given = given;
        public readonly Dictionary<string, object> Locals = locals;
        /// <summary>What the nodes that ran in this call gave last.</summary>
        public readonly Dictionary<End, object> Outputs = [];
        public object? Result;
    }

    readonly GraphFile file;
    readonly Catalog catalog;
    readonly IReadOnlyDictionary<Node, string> works;
    /// <summary>For each function the wires by where they go to, and by where they come from.</summary>
    readonly Dictionary<Function, (Dictionary<End, End> Into, Dictionary<End, End> OutOf)> wires = [];
    /// <summary>What nodes keep from one call to the next.</summary>
    readonly Dictionary<Node, int> turns = [];
    readonly HashSet<Node> done = [];

    public readonly Dictionary<string, object> Variables = [];
    public readonly List<string> Kept = [];

    public PlainRun(GraphFile file, ApiDescription api, IReadOnlyDictionary<Node, string> works)
    {
        (this.file, this.works, catalog) = (file, works, new(api, file));
        foreach (var v in file.Variables) Variables[v.Name] = Plain.Of(v.Default, TypeOf(v.Type));
        foreach (var f in file.Functions)
        {
            var (into, outOf) = (new Dictionary<End, End>(), new Dictionary<End, End>());
            foreach (var l in f.Links)
            {
                into.TryAdd(l.To, l.From);
                outOf.TryAdd(l.From, l.To);
            }
            wires[f] = (into, outOf);
        }
    }

    string TypeOf(string type) => type == catalog.Api.Text ? Plain.TextType : type;

    public object? Run(Function f, params object[] given)
    {
        var call = new Call(f, given, f.Locals.ToDictionary(l => l.Name, l => Plain.Of(l.Default, TypeOf(l.Type))));
        Along(call, f.Nodes.Find(n => n.Kind == "entry")!, "then");
        return f.Result.Length == 0 ? null : call.Result ?? Plain.Zero(TypeOf(f.Result));
    }

    /// <summary>On along a way, to where it ends.</summary>
    Went Along(Call call, Node from, string way)
    {
        while (true)
        {
            if (!wires[call.Function].OutOf.TryGetValue(new(from.Id, way), out var to)) return Went.ToItsEnd;
            var n = call.Function.Node(to.Node)!;
            if (Step(call, n, to.Pin, out way) is { } went) return went;
            from = n;
        }
    }

    /// <summary>One node of the run, and the way on from it; or how the run went if it does not go on from there.</summary>
    Went? Step(Call call, Node n, string entered, out string way)
    {
        way = "then";
        void Gives(object v) => call.Outputs[new(n.Id, "value")] = v;
        switch (n.Kind)
        {
            case "var.set": Gives(Variables[n.Member] = Input(call, n, "value", works[n])); return null;
            case "local.set": Gives(call.Locals[n.Member] = Input(call, n, "value", works[n])); return null;
            case "call" when n.Member == "keep": Kept.Add(Plain.InWords(Input(call, n, "x", "float"))); return null;
            case "call" when n.Member == "keep_text": Kept.Add((string)Input(call, n, "text", Plain.TextType)); return null;
            case "call" when n.Member == "give": Gives(Input(call, n, "x", "int")); return null;
            case "call": Gives((float)Input(call, n, "a", "float") + (float)Input(call, n, "b", "float")); return null;
            case "graph.call":
            {
                var called = file.Function(n.Member)!;
                if (Run(called, [.. called.Params.Select(p => Input(call, n, p.Name, TypeOf(p.Type)))]) is { } result) Gives(result);
                return null;
            }
            case "return":
                if (call.Function.Result.Length > 0) call.Result = Input(call, n, "value", TypeOf(call.Function.Result));
                return Went.Back;
            case "flow.branch": way = (bool)Input(call, n, "condition", "bool") ? "true" : "false"; return null;
            case "flow.sequence":
                for (int i = 0; i < Catalog.WaysOf(n) - 1; i++)
                    if (Along(call, n, i.ToString()) is not Went.ToItsEnd and var went) return went;
                way = (Catalog.WaysOf(n) - 1).ToString();
                return null;
            case "flow.while":
                while ((bool)Input(call, n, "condition", "bool"))
                    if (Along(call, n, "body") is var went && went == Went.Back) return went;
                    else if (went == Went.OutOfTheLoop) break;
                return null;
            case "flow.for":
            {
                int end = (int)Input(call, n, "to", "int"), index = (int)Input(call, n, "from", "int");
                for (; ; index++)
                {
                    call.Outputs[new(n.Id, "index")] = index;
                    if (index >= end) return null;
                    if (Along(call, n, "body") is var went && went == Went.Back) return went;
                    else if (went == Went.OutOfTheLoop) return null;
                }
            }
            case "flow.break": return Went.OutOfTheLoop;
            case "flow.continue": return Went.ToTheNextTurn;
            case "flow.once":
                if (entered == "reset") { done.Remove(n); return Went.ToItsEnd; }
                if (!done.Add(n)) way = "otherwise";
                return null;
            case "flow.in_turn":
                if (entered == "reset") { turns.Remove(n); return Went.ToItsEnd; }
                way = turns.GetValueOrDefault(n).ToString();
                turns[n] = (turns.GetValueOrDefault(n) + 1) % Catalog.WaysOf(n);
                return null;
            case "flow.choose":
                var value = Input(call, n, "value", works[n]);
                way = n.Values["cases"]!.AsArray().FirstOrDefault(c => Plain.IsEqual(Plain.Of(c, works[n]), value)) is { } same ? Plain.WayOf(same) : "else";
                return null;
            default: throw new NotSupportedException(n.Kind);
        }
    }

    object Input(Call call, Node n, string pin, string type)
    {
        if (wires[call.Function].Into.TryGetValue(new(n.Id, pin), out var from)) return Plain.Turned(Value(call, from), type);
        return Plain.Of(n.Values.GetValueOrDefault(pin) ?? catalog.DescribedDefault(n, pin), type);
    }

    object Value(Call call, End output)
    {
        var n = call.Function.Node(output.Node)!;
        if (n.Kind == "entry") return call.Given[call.Function.Params.FindIndex(p => p.Name == output.Pin)];
        if (wires[call.Function].Into.ContainsKey(new(n.Id, "in")) || n.Kind is "var.set" or "local.set" or "graph.call" or "flow.for" || n is { Kind: "call", Member: "give" })
            return call.Outputs.GetValueOrDefault(output) ?? Plain.Zero(TypeOf(catalog.OutputType(call.Function, output)));
        string type = works.GetValueOrDefault(n, "");
        object In(string pin) => Input(call, n, pin, type);
        // What is beside the values of a node that works in doubles is one too.
        object Beside(string pin) => Input(call, n, pin, type == "double" ? type : "float");
        string op = n.Kind[(n.Kind.IndexOf('.') + 1)..];
        switch (n.Kind)
        {
            case "literal": return In("value");
            case "var.get": return Variables[n.Member];
            case "local.get": return call.Locals[n.Member];
            case "call": return (float)Input(call, n, "a", "float") + (float)Input(call, n, "b", "float");
            case "convert": return Input(call, n, "a", type);
            case "make": return new Point { X = (float)Input(call, n, "X", "float"), Y = (float)Input(call, n, "Y", "float") };
            case "break": return (Point)In("value") is var at && output.Pin == "X" ? at.X : at.Y;
            case "text.join": return $"<{In("a")}|{In("b")}>";
            case "math.add" or "math.sub" or "math.mul" or "math.div" or "math.mod" or "math.min" or "math.max": return Plain.Two(op, In("a"), In("b"), type);
            case "math.neg" or "math.abs" or "math.floor" or "math.ceil" or "math.round" or "math.sqrt" or "math.sign": return Plain.One(op, In("a"), type);
            case "math.clamp": return Plain.Two("min", Plain.Two("max", In("value"), In("low"), type), In("high"), type);
            case "math.dot": return Plain.Dot((Point)In("a"), (Point)In("b"));
            case "math.distance": return Plain.Turned(Plain.Apart(In("a"), In("b"), type), "float");
            case "math.lerp":
            {
                var (a, way, part) = (In("a"), Plain.Two("sub", In("b"), In("a"), type), Beside("t"));
                return Plain.Two("add", a, Plain.Two("mul", way, type == Plain.PointType ? new Point { X = (float)part, Y = (float)part } : part, type), type);
            }
            case "compare.eq": return Plain.IsEqual(In("a"), In("b"));
            case "compare.ne": return !Plain.IsEqual(In("a"), In("b"));
            case "compare.lt": return Plain.IsLess(In("a"), In("b"));
            case "compare.gt": return Plain.IsLess(In("b"), In("a"));
            case "compare.le": return IsAtMost(In("a"), In("b"));
            case "compare.ge": return IsAtMost(In("b"), In("a"));
            case "compare.between": return IsAtMost(In("low"), In("value")) & IsAtMost(In("value"), In("high"));
            case "compare.near": return IsAtMost(Plain.Apart(In("a"), In("b"), type), Beside("within"));
            case "logic.and": return (bool)In("a") & (bool)In("b");
            case "logic.or": return (bool)In("a") | (bool)In("b");
            case "logic.xor": return (bool)In("a") ^ (bool)In("b");
            case "logic.not": return !(bool)In("a");
            case "logic.pick":
                var (yes, no) = (In("yes"), In("no"));
                return (bool)Input(call, n, "condition", "bool") ? yes : no;
            default: throw new NotSupportedException(n.Kind);
        }

        static bool IsAtMost(object a, object b) => Plain.IsLess(a, b) || Plain.IsEqual(a, b);
    }
}
