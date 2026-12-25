// SPDX-License-Identifier: MIT OR Apache-2.0
// What each kind of node is: its pins, their types, its title and where the
// palette lists it. The compiler and the editor both ask this, so a pin the
// editor draws is one the compiler reads.
using System.Text.Json.Nodes;

namespace Fluxion.Graph.Compiler;

/// <summary>A pin: a run going in or on (<see cref="Exec"/>), or a value of a type ("" while nothing links it to one).</summary>
public readonly record struct Pin(string Name, bool Output, bool Exec, string Type = "")
{
    public static Pin RunIn(string name = "in") => new(name, false, true);
    public static Pin RunOut(string name = "then") => new(name, true, true);
    public static Pin In(string name, string type) => new(name, false, false, type);
    public static Pin Out(string name, string type) => new(name, true, false, type);
}

/// <summary>What the palette offers: a node of kind naming member, of type.</summary>
public readonly record struct Entry(string Category, string Title, string Kind, string Member = "", string Type = "", string Doc = "");

public sealed class Catalog(ApiDescription api, GraphFile file)
{
    public ApiDescription Api { get; } = api;
    public GraphFile File { get; } = file;

    Function? indexed;
    FunctionIndex? index;

    /// <summary>Answers what is asked of <paramref name="f"/> from an index made now, until <see cref="Forget"/>: for who
    /// asks about many nodes and changes none meanwhile, as the compiler does.</summary>
    public void Index(Function f) => (indexed, index) = (f, new(f));

    public void Forget() => (indexed, index) = (null, null);

    FunctionIndex? IndexOf(Function f) => ReferenceEquals(f, indexed) ? index : null;
    Node? NodeIn(Function f, uint id) => IndexOf(f) is { } i ? i.Node(id) : f.Node(id);
    Link? Into(Function f, uint node, string pin) => IndexOf(f) is { } i ? i.Into(node, pin) : f.Into(node, pin);

    static readonly string[] Binary = ["add", "sub", "mul", "div", "min", "max", "mod"];
    static readonly string[] Unary = ["neg", "abs", "sqrt", "floor", "ceil"];
    static readonly string[] Compares = ["eq", "ne", "lt", "le", "gt", "ge"];
    static readonly Dictionary<string, string> Symbols = new()
    {
        ["add"] = "+", ["sub"] = "−", ["mul"] = "×", ["div"] = "÷", ["mod"] = "%", ["eq"] = "==", ["ne"] = "!=",
        ["lt"] = "<", ["le"] = "<=", ["gt"] = ">", ["ge"] = ">=", ["and"] = "and", ["or"] = "or", ["xor"] = "xor", ["not"] = "not",
    };

    /// <summary>A node with no run pins, worked out where its value is wanted.</summary>
    public bool IsPure(Node n) => n.Kind switch
    {
        "var.get" or "local.get" or "literal" or "self" or "convert" or "make" or "break" or "reroute" or "component.get" or "component.has" => true,
        "call" => Api.Function(n.Member)?.Pure ?? false,
        _ => IsOperator(n.Kind),
    };

    static readonly HashSet<string> Kinds =
    [
        "entry", "return", "var.get", "var.set", "local.get", "local.set", "literal", "self", "convert", "make", "break", "reroute",
        "flow.reroute", "flow.branch", "flow.sequence", "flow.while", "flow.for", "flow.wait", "flow.next_frame", "flow.wait_until",
        "call", "graph.call", "event.emit", "event.wait",
        "component.get", "component.set", "component.has", "component.add", "component.remove",
        "logic.and", "logic.or", "logic.xor", "logic.not", .. Binary.Concat(Unary).Concat(["scale", "dot", "length"]).Select(o => "math." + o),
        .. Compares.Select(o => "compare." + o),
    ];

    /// <summary>A kind this catalog has: one it does not - a newer one's, a missing plugin's - is kept, but has no pins of its own.</summary>
    public static bool IsKnown(string kind) => Kinds.Contains(kind);

    /// <summary>Math, a comparison or logic: a node an editor may draw as its symbol alone.</summary>
    public static bool IsOperator(string kind) => IsKnown(kind) && (kind.StartsWith("math.") || kind.StartsWith("compare.") || kind.StartsWith("logic."));

    /// <summary>The input of a component's node that says whose it is: what no wire feeds is the thing the graph is on.</summary>
    public const string Of = "of";

    /// <summary>Whether an input no wire feeds is the thing the graph is on, whatever value is set on it.</summary>
    public static bool IsSelfUnlessWired(Node n, string pin) => pin == Of && n.Kind.StartsWith("component.");

    /// <summary>The node's pins, inputs and outputs, in the order it shows them; none for a kind it does not know.</summary>
    public List<Pin> Pins(Function f, Node n)
    {
        if (IndexOf(f) is not { } i) return FindPins(f, n);
        return i.Pins.TryGetValue(n, out var known) ? known : i.Pins[n] = FindPins(f, n);
    }

    List<Pin> FindPins(Function f, Node n)
    {
        var p = new List<Pin>();
        string op = n.Kind[(n.Kind.IndexOf('.') + 1)..], t;
        switch (n.Kind)
        {
            case "entry":
                p.Add(Pin.RunOut());
                foreach (var x in Params(f)) p.Add(Pin.Out(x.Name, x.Type));
                break;
            case "return":
                p.Add(Pin.RunIn());
                if (Result(f).Length > 0) p.Add(Pin.In("value", Result(f)));
                break;
            case "var.get" or "local.get":
                p.Add(Pin.Out("value", StoreType(f, n)));
                break;
            case "var.set" or "local.set":
                t = StoreType(f, n);
                p.AddRange([Pin.RunIn(), Pin.In("value", t), Pin.RunOut(), Pin.Out("value", t)]);
                break;
            case "literal":
                p.Add(Pin.Out("value", n.Type.Length > 0 ? n.Type : Api.Float));
                break;
            case "self":
                p.Add(Pin.Out("value", Api.Handle));
                break;
            case "convert":
                p.AddRange([Pin.In("a", ""), Pin.Out("value", n.Type)]);
                break;
            case "make" or "break":
                bool make = n.Kind == "make";
                if (!make) p.Add(Pin.In("value", n.Type));
                foreach (var fl in Api.Type(n.Type)?.Fields ?? []) p.Add(new(fl.Name, !make, false, fl.Type));
                if (make) p.Add(Pin.Out("value", n.Type));
                break;
            case "reroute":
                p.AddRange([Pin.In("in", ""), Pin.Out("value", OutputType(f, new(n.Id, "value")))]);
                break;
            case "flow.reroute":
                p.AddRange([Pin.RunIn(), Pin.RunOut()]);
                break;
            case "flow.branch":
                p.AddRange([Pin.RunIn(), Pin.In("condition", Api.Bool), Pin.RunOut("true"), Pin.RunOut("false")]);
                break;
            case "flow.sequence":
                p.Add(Pin.RunIn());
                for (int i = 0; i < SequenceCount(n); i++) p.Add(Pin.RunOut(i.ToString()));
                break;
            case "flow.while":
                p.AddRange([Pin.RunIn(), Pin.In("condition", Api.Bool), Pin.RunOut("body"), Pin.RunOut("then")]);
                break;
            case "flow.for":
                p.AddRange([Pin.RunIn(), Pin.In("from", Api.Int), Pin.In("to", Api.Int), Pin.RunOut("body"), Pin.Out("index", Api.Int), Pin.RunOut("then")]);
                break;
            case "flow.wait":
                p.AddRange([Pin.RunIn(), Pin.In("seconds", Api.Float), Pin.RunOut()]);
                break;
            case "flow.next_frame":
                p.AddRange([Pin.RunIn(), Pin.RunOut()]);
                break;
            case "flow.wait_until":
                p.AddRange([Pin.RunIn(), Pin.In("condition", Api.Bool), Pin.RunOut()]);
                break;
            case "call" or "graph.call":
                var (ps, result) = Callee(n);
                bool pure = IsPure(n);
                if (!pure) p.Add(Pin.RunIn());
                foreach (var x in ps) p.Add(Pin.In(x.Name, x.Type));
                if (!pure) p.Add(Pin.RunOut());
                if (result.Length > 0) p.Add(Pin.Out("value", result));
                break;
            case "event.emit":
                p.Add(Pin.RunIn());
                if (Api.Events.TryGetValue(n.Member, out var ev) && ev.Payload.Length > 0) p.Add(Pin.In("payload", ev.Payload));
                p.Add(Pin.RunOut());
                break;
            case "event.wait":
                p.AddRange([Pin.RunIn(), Pin.In("seconds", Api.Float), Pin.RunOut("came"), Pin.RunOut("late")]);
                if (Api.Events.TryGetValue(n.Member, out var awaited) && awaited.Payload.Length > 0) p.Add(Pin.Out("payload", awaited.Payload));
                break;
            case "component.get":
                p.AddRange([Pin.In(Of, Api.Handle), Pin.Out("value", FieldType(n))]);
                break;
            case "component.set":
                p.AddRange([Pin.RunIn(), Pin.In(Of, Api.Handle), Pin.In("value", FieldType(n)), Pin.RunOut(), Pin.Out("value", FieldType(n))]);
                break;
            case "component.has":
                p.AddRange([Pin.In(Of, Api.Handle), Pin.Out("value", Api.Bool)]);
                break;
            case "component.add" or "component.remove":
                p.AddRange([Pin.RunIn(), Pin.In(Of, Api.Handle), Pin.RunOut()]);
                break;
            default:
                if (!IsOperator(n.Kind)) break;
                t = OutputType(f, new(n.Id, "value"));
                if (n.Kind.StartsWith("compare."))
                {
                    string operand = OperandType(f, n);
                    p.AddRange([Pin.In("a", operand), Pin.In("b", operand), Pin.Out("value", Api.Bool)]);
                }
                else if (n.Kind == "logic.not") p.AddRange([Pin.In("a", Api.Bool), Pin.Out("value", Api.Bool)]);
                else if (n.Kind.StartsWith("logic.")) p.AddRange([Pin.In("a", Api.Bool), Pin.In("b", Api.Bool), Pin.Out("value", Api.Bool)]);
                else if (op is "scale") p.AddRange([Pin.In("a", t), Pin.In("b", Api.Float), Pin.Out("value", t)]);
                else if (op is "dot") p.AddRange([Pin.In("a", OperandType(f, n)), Pin.In("b", OperandType(f, n)), Pin.Out("value", Api.Float)]);
                else if (op is "length") p.AddRange([Pin.In("a", OperandType(f, n)), Pin.Out("value", Api.Float)]);
                else if (Unary.Contains(op)) p.AddRange([Pin.In("a", t), Pin.Out("value", t)]);
                else if (Binary.Contains(op)) p.AddRange([Pin.In("a", t), Pin.In("b", t), Pin.Out("value", t)]);
                break;
        }
        return p;
    }

    public Pin? FindPin(Function f, Node n, string name, bool output)
    {
        foreach (var p in Pins(f, n))
            if (p.Name == name && p.Output == output) return p;
        return null;
    }

    /// <summary>What a node is titled on the canvas.</summary>
    public string Title(Node n)
    {
        string op = n.Kind[(n.Kind.IndexOf('.') + 1)..];
        return n.Kind switch
        {
            "entry" => "Start", "return" => "Return", "self" => "Self", "reroute" or "flow.reroute" => "",
            "var.get" or "local.get" => n.Member, "var.set" or "local.set" => "Set " + n.Member,
            "literal" => n.Type, "convert" => "To " + n.Type, "make" => "Make " + n.Type, "break" => "Break " + n.Type,
            "flow.branch" => "Branch", "flow.sequence" => "Sequence", "flow.while" => "While", "flow.for" => "For", "flow.wait" => "Wait",
            "flow.next_frame" => "Next frame", "flow.wait_until" => "Wait until", "event.wait" => "Wait for " + n.Member,
            "call" or "graph.call" => n.Member, "event.emit" => "Emit " + n.Member,
            "component.get" => n.Member, "component.set" => "Set " + n.Member, "component.has" => "Has " + n.Member,
            "component.add" => "Add " + n.Member, "component.remove" => "Take off " + n.Member,
            _ => Symbols.TryGetValue(op, out var s) ? s : char.ToUpperInvariant(op[0]) + op[1..],
        };
    }

    /// <summary>Where the palette lists a node and what colours its header.</summary>
    public static string CategoryOf(string kind) => kind switch
    {
        "entry" or "return" => "Event",
        "var.get" or "var.set" or "local.get" or "local.set" or "self" => "Variable",
        "literal" or "convert" or "make" or "break" => "Value",
        "call" or "graph.call" or "event.emit" or "event.wait" => "Call",
        _ when kind.StartsWith("component.") => "Component",
        _ => kind.StartsWith("flow.") ? "Flow" : kind.StartsWith("math.") ? "Math" : kind.StartsWith("compare.") || kind.StartsWith("logic.") ? "Logic" : "Other",
    };

    /// <summary>Everything the palette offers in a function.</summary>
    public IEnumerable<Entry> Entries(Function f)
    {
        foreach (var k in new[] { "branch", "sequence", "while", "for", "wait" }) yield return new("Flow", char.ToUpperInvariant(k[0]) + k[1..], "flow." + k);
        yield return new("Flow", "Next frame", "flow.next_frame", Doc: "Goes on in the next frame.");
        yield return new("Flow", "Wait until", "flow.wait_until", Doc: "Asks in each frame, from the next one, and goes on when the condition is so.");
        yield return new("Flow", "Return", "return");
        foreach (var op in Binary.Concat(Unary).Concat(["scale", "dot", "length"])) yield return new("Math", op, "math." + op);
        foreach (var op in Compares) yield return new("Logic", Symbols[op], "compare." + op);
        foreach (var op in new[] { "and", "or", "xor", "not" }) yield return new("Logic", op, "logic." + op);
        foreach (var t in new[] { Api.Bool, Api.Int, Api.Float }) yield return new("Value", t, "literal", Type: t);
        foreach (var t in Api.Types.Values.Where(t => t.Kind == TypeKind.Record && t.Fields.Count > 0))
        {
            yield return new("Value", "Make " + t.Name, "make", Type: t.Name);
            yield return new("Value", "Break " + t.Name, "break", Type: t.Name);
        }
        yield return new("Variable", "Self", "self");
        foreach (var v in File.Variables)
        {
            yield return new("Variable", v.Name, "var.get", v.Name, Doc: v.Doc);
            yield return new("Variable", "Set " + v.Name, "var.set", v.Name, Doc: v.Doc);
        }
        foreach (var v in f.Locals)
        {
            yield return new("Variable", v.Name, "local.get", v.Name, Doc: v.Doc);
            yield return new("Variable", "Set " + v.Name, "local.set", v.Name, Doc: v.Doc);
        }
        foreach (var fn in Api.AllFunctions()) yield return new(fn.Class.Length > 0 ? fn.Class : "Engine", fn.Name, "call", fn.Name, Doc: fn.Doc);
        foreach (var c in Api.Components.Values)
        {
            foreach (var field in Api.FieldsOf(c))
            {
                string name = c.Name + "." + field.Path;
                yield return new(c.Name, name, "component.get", name);
                if (field.CanSet) yield return new(c.Name, "Set " + name, "component.set", name);
            }
            yield return new(c.Name, "Has " + c.Name, "component.has", c.Name, Doc: c.Doc);
            yield return new(c.Name, "Add " + c.Name, "component.add", c.Name, Doc: c.Doc);
            yield return new(c.Name, "Take off " + c.Name, "component.remove", c.Name, Doc: c.Doc);
        }
        foreach (var g in File.Functions.Where(g => g.Kind == FunctionKind.Function)) yield return new("Graph", g.Name, "graph.call", g.Name, Doc: g.Doc);
        foreach (var e in Api.Events.Values)
        {
            yield return new("Event", "Emit " + e.Name, "event.emit", e.Name, Doc: e.Doc);
            yield return new("Event", "Wait for " + e.Name, "event.wait", e.Name, Doc: e.Doc);
        }
    }

    /// <summary>What a function takes: a hook's from the API, a handler's payload, or its own.</summary>
    public List<Param> Params(Function f) => f.Kind switch
    {
        FunctionKind.Hook => Api.Hooks.TryGetValue(f.Name, out var h) ? [.. h.Params.Select(p => new Param(p.Name, p.Type))] : [],
        FunctionKind.Handler => Api.Events.TryGetValue(f.Event, out var e) && e.Payload.Length > 0 ? [new("payload", e.Payload)] : [],
        _ => f.Params,
    };

    public string Result(Function f) => f.Kind switch
    {
        FunctionKind.Hook => Api.Hooks.TryGetValue(f.Name, out var h) ? h.Result : "",
        FunctionKind.Handler => "",
        _ => f.Result,
    };

    /// <summary>A call's parameters and result: an engine function's or one of the graph's.</summary>
    public (List<Param> Params, string Result) Callee(Node n)
    {
        if (n.Kind == "graph.call")
            return File.Function(n.Member) is { } g ? (Params(g), Result(g)) : ([], "");
        return Api.Function(n.Member) is { } fn ? ([.. fn.Params.Select(p => new Param(p.Name, p.Type, p.Default))], fn.Result) : ([], "");
    }

    public static int SequenceCount(Node n) => int.TryParse(n.Member, out int c) ? Math.Clamp(c, 1, 16) : 2;

    string FieldType(Node n) => Api.Field(n.Member)?.Type ?? "";

    string StoreType(Function f, Node n) =>
        (n.Kind.StartsWith("var.") ? File.Variable(n.Member) : f.Locals.Find(l => l.Name == n.Member))?.Type ?? "";

    /// <summary>The type of the value an output gives; "" if nothing says yet.</summary>
    public string OutputType(Function f, End output) => NodeIn(f, output.Node) is { } n ? OutputType(f, n, output.Pin) : "";

    string OutputType(Function f, Node n, string pin)
    {
        if (!IsKnown(n.Kind)) return "";
        if (n.Kind.StartsWith("compare.") || n.Kind.StartsWith("logic.")) return Api.Bool;
        if (n.Kind is "math.dot" or "math.length") return Api.Float;
        if (TakesItsInputsType(n)) return n.Type.Length > 0 ? n.Type : TypeOfInputs(f, n);
        foreach (var p in Pins(f, n))
            if (p.Output && !p.Exec && p.Name == pin) return p.Type;
        return "";
    }

    /// <summary>Math that gives what it is given, and a reroute: of the type of the first input whose link says one.</summary>
    static bool TakesItsInputsType(Node n) =>
        n.Kind == "reroute" || n.Kind.StartsWith("math.") && n.Kind is not ("math.dot" or "math.length") && IsKnown(n.Kind);

    static readonly string[] TypingPins = ["a", "b"], ReroutePins = ["in"];

    /// <summary>The type of a node that takes its inputs'. The nodes it leads back through are gone over in a list, not by
    /// calls within calls: there may be thousands in a row. A ring says nothing.</summary>
    string TypeOfInputs(Function f, Node n)
    {
        var known = IndexOf(f)?.Types ?? [];
        if (known.TryGetValue(n, out var type)) return type;
        var asked = new HashSet<Node> { n };
        var open = new Stack<(Node Node, int Pin)>();
        open.Push((n, 0));
        string found = "";
        while (open.TryPop(out var at))
        {
            var pins = at.Node.Kind == "reroute" ? ReroutePins : TypingPins;
            if (found.Length == 0 && at.Pin < pins.Length)
            {
                open.Push((at.Node, at.Pin + 1));
                if (Into(f, at.Node.Id, pins[at.Pin]) is not { } l || NodeIn(f, l.From.Node) is not { } from) continue;
                if (!TakesItsInputsType(from) || from.Type.Length > 0) found = OutputType(f, from, l.From.Pin);
                else if (known.TryGetValue(from, out var before)) found = before;
                else if (asked.Add(from)) open.Push((from, 0));
                continue;
            }
            // Math nothing says a type for is worked out in floats.
            if (found.Length == 0 && at.Node.Kind != "reroute") found = Api.Float;
            known[at.Node] = found;
        }
        return found;
    }

    /// <summary>The type a comparison, a dot or a length takes its operands in.</summary>
    public string OperandType(Function f, Node n)
    {
        if (n.Type.Length > 0) return n.Type;
        foreach (var pin in TypingPins)
            if (Into(f, n.Id, pin) is { } l && OutputType(f, l.From) is { Length: > 0 } t) return t;
        return Api.Float;
    }

    /// <summary>Whether a value of type from may go into a pin of type to: the same, or numbers the compiler converts.</summary>
    public bool Fits(string from, string to)
    {
        if (from == to || from.Length == 0 || to.Length == 0) return true;
        static bool Number(TypeInfo? t) => t is { Kind: TypeKind.Bool or TypeKind.Int or TypeKind.Float };
        return Number(Api.Type(from)) && Number(Api.Type(to));
    }

    /// <summary>What a call's input left unset is given, as the API or the graph's function describes it, or null.</summary>
    public JsonNode? DescribedDefault(Node n, string pin) =>
        n.Kind is "call" or "graph.call" ? Callee(n).Params.Find(p => p.Name == pin).Default : null;

    /// <summary>What an input no link feeds starts as in the editor: a number, a bool, or an array of a record's.</summary>
    public static JsonNode? DefaultValue(TypeInfo? t) => t?.Kind switch
    {
        TypeKind.Bool => JsonValue.Create(false),
        TypeKind.Int or TypeKind.Float => JsonValue.Create(0),
        TypeKind.String => JsonValue.Create(""),
        TypeKind.Record => new JsonArray([.. t.Fields.Select(_ => (JsonNode?)JsonValue.Create(0))]),
        _ => null,
    };
}
