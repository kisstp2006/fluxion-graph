// SPDX-License-Identifier: MIT OR Apache-2.0
// What a node of a graph is, by the row of its kind and what it names: its
// sockets and their types. The compiler and the editor both ask this, so a pin
// the editor draws is one the compiler reads. What the editor shows besides is
// in CatalogLooks.cs, and what it offers to put on the sheet in CatalogOffers.cs.
using System.Text;
using System.Text.Json;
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

/// <summary>A piece of a text's pattern: text as it is, or the value of the input with this name, with so many digits behind
/// the point.</summary>
readonly record struct PatternPiece(string Text, string Name = "", int? Digits = null);

public sealed partial class Catalog(ApiDescription api, GraphFile file, NodeSet? nodes = null)
{
    /// <summary>The most ways a node has whose number of them is set on it.</summary>
    const int MostWays = 16;

    public ApiDescription Api { get; } = api;
    public GraphFile File { get; } = file;
    /// <summary>The kinds there are: the library's or those given, and the engine's.</summary>
    public NodeSet Nodes { get; } = api.NodesWith(nodes ?? NodeSet.BuiltIn);

    Function? indexed;
    FunctionIndex? index;

    /// <summary>Answers what is asked of <paramref name="f"/> from an index made now, until <see cref="Forget"/>: for who
    /// asks about many nodes and changes none meanwhile, as the compiler does.</summary>
    public void Index(Function f) => (indexed, index) = (f, new(f));

    public void Forget() => (indexed, index) = (null, null);

    FunctionIndex? IndexOf(Function f) => ReferenceEquals(f, indexed) ? index : null;
    Node? NodeIn(Function f, uint id) => IndexOf(f) is { } i ? i.Node(id) : f.Node(id);
    Link? Into(Function f, uint node, string pin) => IndexOf(f) is { } i ? i.Into(node, pin) : f.Into(node, pin);
    Link? OutOf(Function f, uint node, string pin) => IndexOf(f) is { } i ? i.OutOf(node, pin) : f.OutOf(node, pin);

    // ------------------------------------------------------------------ wires

    /// <summary>The wire that feeds an input, the first where there are more: one that brings a value, or a run. What a function
    /// takes may be called "in" as the socket of the run is, in a file made before that name was refused.</summary>
    internal Link? WireInto(Function f, Node n, string pin, bool isRun = false)
    {
        var first = Into(f, n.Id, pin);
        return first == null || !IsShared(f, n, pin, false) ? first : WireOf(f, l => l.To == new End(n.Id, pin), isRun);
    }

    /// <summary>The wire the run goes on along from an output.</summary>
    internal Link? WireFrom(Function f, Node n, string pin)
    {
        var first = OutOf(f, n.Id, pin);
        return first == null || !IsShared(f, n, pin, true) ? first : WireOf(f, l => l.From == new End(n.Id, pin), true);
    }

    Link? WireOf(Function f, Predicate<Link> isThere, bool isRun)
    {
        foreach (var l in f.Links)
            if (isThere(l) && (PinsOf(f, l) is (not { Exec: false }, not { Exec: false })) == isRun) return l;
        return null;
    }

    bool IsShared(Function f, Node n, string pin, bool output) => Socket(n, pin, output) is { Type: SocketType.Run } && FindPin(f, n, pin, output, false) != null;

    /// <summary>The sockets a wire joins. Of two that share a name it is the one that goes with the wire's other end, and that of
    /// the run where both do.</summary>
    internal (Pin? Leaves, Pin? Enters) PinsOf(Function f, Link l)
    {
        var (from, to) = (NodeIn(f, l.From.Node), NodeIn(f, l.To.Node));
        var leaves = from == null ? null : FindPin(f, from, l.From.Pin, true);
        var enters = to == null ? null : FindPin(f, to, l.To.Pin, false);
        if (leaves is { Exec: true } && enters is { Exec: false }) leaves = FindPin(f, from!, l.From.Pin, true, false) ?? leaves;
        if (leaves is { Exec: false } && enters is { Exec: true }) enters = FindPin(f, to!, l.To.Pin, false, false) ?? enters;
        return (leaves, enters);
    }

    // ------------------------------------------------------------------ kinds

    /// <summary>A kind there is: one there is not - a newer one's, a missing plugin's - is kept, but has no pins of its own.</summary>
    public bool IsKnown(string kind) => Nodes.Find(kind) != null;

    /// <summary>A node with no run pins, worked out where its value is wanted. A call of a function that has no effect is not
    /// one while a run is wired to it, as it is where the function had an effect when the graph was made: it runs where it
    /// stands.</summary>
    public bool IsPure(Function f, Node n) => Nodes.Find(n.Kind) is { } row && IsPure(f, row, n);

    bool IsPure(Function f, NodeKind row, Node n) => row.For == OfferedFor.Functions ? (Api.Function(n.Member)?.Pure ?? false) && !IsInRun(f, row, n) : !row.Runs;

    bool IsInRun(Function f, NodeKind row, Node n)
    {
        foreach (var s in row.In)
        {
            if (s.Type != SocketType.Run || Into(f, n.Id, s.Name) == null) continue;
            foreach (var l in f.Links)
                if (l.To == new End(n.Id, s.Name) && ComesFromRun(f, l)) return true;
        }
        return false;
    }

    /// <summary>Whether a wire leaves a socket of the run, by the row of the node there and not by its pins, which may hang on
    /// this very question for another call.</summary>
    bool ComesFromRun(Function f, Link l) => NodeIn(f, l.From.Node) is { } from && Nodes.Find(from.Kind) is { } row &&
        row.Out.Any(s => s.Type == SocketType.Run && (s.Each != SocketsFor.Itself || s.Name == l.From.Pin));

    /// <summary>Whether a value is the same all through a call, if those it is worked out from are, and may be worked out before
    /// anyone wants it: a whole number divided by nought would end the call. No text is: what is written of a thing may
    /// change.</summary>
    internal bool IsSteady(Function f, Node n)
    {
        var formula = Nodes.Find(n.Kind)?.Formula;
        if (formula == null ? n.Kind is not ("literal" or "self" or "make" or "break" or "convert" or "reroute") : formula.IsFickle) return false;
        foreach (var p in Pins(f, n))
            if (Api.Type(p.Type) is not { } t || Api.KeepsText(t) || formula is { Divides: true } && t.IsWhole) return false;
        return true;
    }

    /// <summary>A node an editor may draw as its symbol alone: math, a comparison, logic.</summary>
    public bool IsOperator(string kind) => Nodes.Find(kind) is { Symbol.Length: > 0 };

    /// <summary>Whether a run that comes in there only starts the node over, and goes no further.</summary>
    internal bool StartsOver(Node n, string pin) => Socket(n, pin, false) is { Ends: true };

    /// <summary>The input that starts it over.</summary>
    internal string StartingOver(Node n) => Nodes.Find(n.Kind)?.In.FirstOrDefault(s => s.Ends)?.Name ?? "";

    /// <summary>What colours a node's header.</summary>
    public string CategoryOf(string kind) => Nodes.Find(kind)?.Colour ?? "Other";

    /// <summary>The input of a component's or a script's node that says whose it is, and that of a method.</summary>
    public const string Of = "of", OfMethod = "self";

    /// <summary>Whether an input no wire feeds is the thing the graph is on, whatever value is set on it.</summary>
    public bool IsSelfUnlessWired(Node n, string pin) =>
        Socket(n, pin, false) is { IsSelf: true } ||
        n.Kind == "call" && Api.Function(n.Member) is { } function && IsOwnThing(function, pin);

    /// <summary>Whether what a function takes there is the thing the graph is on, unless it is told of another: what a method of a
    /// thing is of, and what the engine says is so.</summary>
    bool IsOwnThing(FunctionInfo function, string pin) =>
        pin == OfMethod && Api.Classes.GetValueOrDefault(function.Class) is { IsOfThings: true } || function.Params.Any(p => p.IsOwn && p.Name == pin);

    /// <summary>The row's socket of a name, if it has one with a name of its own.</summary>
    internal NodeSocket? Socket(Node n, string name, bool output) => Nodes.Find(n.Kind) is { } row ? Socket(row, name, output) : null;

    static NodeSocket? Socket(NodeKind row, string name, bool output)
    {
        foreach (var s in output ? row.Out : row.In)
            if (s.Name == name && s.Each == SocketsFor.Itself) return s;
        return null;
    }

    // ------------------------------------------------------------------ pins

    /// <summary>The node's pins, inputs and outputs, in the order it shows them; none for a kind it does not know.</summary>
    public List<Pin> Pins(Function f, Node n)
    {
        if (IndexOf(f) is not { } i) return FindPins(f, n);
        return i.Pins.TryGetValue(n, out var known) ? known : i.Pins[n] = FindPins(f, n);
    }

    List<Pin> FindPins(Function f, Node n)
    {
        if (Nodes.Find(n.Kind) is not { } row) return [];
        var pins = new List<Pin>(row.In.Count + row.Out.Count);
        bool isPure = IsPure(f, row, n);
        foreach (var s in row.In) Add(s, false);
        foreach (var s in row.Out) Add(s, true);
        return pins;

        void Add(NodeSocket s, bool output)
        {
            bool isRun = s.Type == SocketType.Run;
            if (isRun && isPure) return;
            if (s.Each == SocketsFor.Parameters)
            {
                foreach (var p in Callee(n).Params) pins.Add(new(p.Name, output, isRun, p.Type));
                return;
            }
            if (s.Each != SocketsFor.Itself)
            {
                foreach (var (name, type) in SocketsOf(f, n, s)) pins.Add(new(name, output, isRun, type));
                return;
            }
            string own = isRun ? "" : TypeOf(f, n, s);
            if (own.Length > 0 || !s.IsOptional) pins.Add(new(s.Name, output, isRun, own));
        }
    }

    IEnumerable<(string Name, string Type)> SocketsOf(Function f, Node n, NodeSocket s) => s.Each switch
    {
        SocketsFor.Ways => Enumerable.Range(0, WaysOf(n)).Select(i => (i.ToString(), "")),
        SocketsFor.Cases => CasesOf(n, WorkingType(f, n)).Select(c => (Module.TextOf(c), "")),
        SocketsFor.Names => PatternOf(n).Where(p => p.Name.Length > 0).Select(p => (p.Name, "")).Distinct(),
        SocketsFor.Fields => (Api.Type(n.Type)?.Fields ?? []).Select(field => (field.Name, field.Type)),
        SocketsFor.Parameters => Callee(n).Params.Select(p => (p.Name, p.Type)),
        _ => Params(f).Select(p => (p.Name, p.Type)),
    };

    string TypeOf(Function f, Node n, NodeSocket s) => s.Type switch
    {
        SocketType.Working => WorkingType(f, n),
        SocketType.Bool => Api.Bool,
        SocketType.Int => Api.Int,
        SocketType.Long => Api.Long,
        SocketType.Float => Api.Float,
        SocketType.Double => Api.Double,
        SocketType.Text => Api.Text,
        SocketType.Thing => Api.Handle,
        SocketType.Member => MemberType(f, n),
        SocketType.Item => Api.List(WorkingType(f, n))?.Item ?? "",
        SocketType.OwnType => n.Type.Length > 0 ? n.Type : n.Kind == "literal" ? Api.Float : "",
        SocketType.OwnResult => Result(f),
        SocketType.Result => Callee(n).Result,
        SocketType.Payload => Api.Event(n.Member)?.Payload ?? "",
        SocketType.Named => s.TypeName,
        _ => "",
    };

    public Pin? FindPin(Function f, Node n, string name, bool output)
    {
        foreach (var p in Pins(f, n))
            if (p.Name == name && p.Output == output) return p;
        return null;
    }

    /// <summary>The same where a socket of the run and one of a value share the name.</summary>
    internal Pin? FindPin(Function f, Node n, string name, bool output, bool isRun)
    {
        foreach (var p in Pins(f, n))
            if (p.Name == name && p.Output == output && p.Exec == isRun) return p;
        return null;
    }

    /// <summary>How many ways a node has whose number of them is set on it, as its member.</summary>
    public static int WaysOf(Node n) => int.TryParse(n.Member, out int count) ? Math.Clamp(count, 1, MostWays) : 2;

    /// <summary>The cases set on a node, or those its enum has.</summary>
    public IEnumerable<JsonNode> CasesOf(Node n, string type)
    {
        var t = Api.Type(type);
        if (n.Values.GetValueOrDefault("cases") is not JsonArray cases) return t?.Kind == TypeKind.Enum ? t.Members.Select(m => (JsonNode)JsonValue.Create(m.Name)) : [];
        // A number an editor kept as it was typed.
        return cases.OfType<JsonNode>().Select(c => t?.Kind == TypeKind.Int && c.GetValueKind() == JsonValueKind.String && long.TryParse(c.GetValue<string>(), out long number) ? number : c);
    }

    /// <summary>The pattern of a text no other is set for: one value, so that a new node has a socket.</summary>
    internal const string UsualPattern = "{value}";

    /// <summary>A pattern in its pieces: "{name}", "{name:2}", and "{{" for a "{". One that is not closed is
    /// text.</summary>
    internal static List<PatternPiece> PatternOf(Node n)
    {
        string pattern = n.Values.GetValueOrDefault("pattern") is { } set ? Module.TextOf(set) : UsualPattern;
        var pieces = new List<PatternPiece>();
        var text = new StringBuilder();
        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            if (c is '{' or '}' && i + 1 < pattern.Length && pattern[i + 1] == c) i++;
            else if (c == '{' && pattern.IndexOfAny(['{', '}'], i + 1) is > 0 and var end && pattern[end] == '}' && pattern[(i + 1)..end].Split(':') is var parts && parts[0].Trim() is { Length: > 0 } name)
            {
                if (text.Length > 0) pieces.Add(new(text.ToString()));
                text.Clear();
                pieces.Add(new("", name, parts.Length > 1 && int.TryParse(parts[1], out int digits) ? digits : null));
                i = end;
                continue;
            }
            text.Append(c);
        }
        if (text.Length > 0) pieces.Add(new(text.ToString()));
        return pieces;
    }

    // ------------------------------------------------------------------ what a node names

    /// <summary>What a function takes: a hook's from the API, a handler's payload, or its own.</summary>
    public List<Param> Params(Function f) => f.Kind switch
    {
        FunctionKind.Hook => Api.Hooks.TryGetValue(f.Name, out var h) ? [.. h.Params.Select(p => new Param(p.Name, p.Type))] : [],
        FunctionKind.Handler => Api.Event(f.Event) is { Payload.Length: > 0 } e ? [new("payload", e.Payload)] : [],
        _ => f.Params,
    };

    public string Result(Function f) => f.Kind switch
    {
        FunctionKind.Hook => Api.Hooks.TryGetValue(f.Name, out var h) ? h.Result : "",
        FunctionKind.Handler => "",
        _ => f.Result,
    };

    /// <summary>A call's parameters and result, an engine function's or one of the graph's, and a message's values.</summary>
    public (List<Param> Params, string Result) Callee(Node n)
    {
        if (n.Kind == "graph.call")
            return File.Function(n.Member) is { } g ? (Params(g), Result(g)) : ([], "");
        if (n.Kind == "message.say") return (File.Message(n.Member)?.Params ?? [], "");
        return Api.Function(n.Member) is { } fn ? (fn.Given, fn.Result) : ([], "");
    }

    /// <summary>What a node names, by the name it has now where the engine called it otherwise once.</summary>
    public string NowCalled(Node n) => Nodes.Find(n.Kind)?.For switch
    {
        OfferedFor.Functions => Api.Function(n.Member)?.Name,
        OfferedFor.Events or OfferedFor.Sends => Api.Event(n.Member)?.Name,
        OfferedFor.Components => Api.Component(n.Member)?.Name,
        OfferedFor.Fields or OfferedFor.FieldsToSet => Api.Field(n.Member)?.FullName,
        OfferedFor.ScriptFields or OfferedFor.ScriptFieldsToSet => Api.FieldOfScript(n.Member)?.FullName,
        _ => null,
    } ?? n.Member;

    string MemberType(Function f, Node n) => Nodes.Find(n.Kind)?.For switch
    {
        OfferedFor.Variables => File.Variable(n.Member)?.Type ?? "",
        OfferedFor.Locals => f.Locals.Find(l => l.Name == n.Member)?.Type ?? "",
        OfferedFor.Fields or OfferedFor.FieldsToSet => Api.Field(n.Member)?.Type ?? "",
        OfferedFor.ScriptFields or OfferedFor.ScriptFieldsToSet => Api.FieldOfScript(n.Member)?.Type ?? "",
        _ => "",
    };

    // ------------------------------------------------------------------ types

    /// <summary>The type of the value an output gives; "" if nothing says yet.</summary>
    public string OutputType(Function f, End output) => NodeIn(f, output.Node) is { } n ? OutputType(f, n, output.Pin) : "";

    string OutputType(Function f, Node n, string pin)
    {
        if (Nodes.Find(n.Kind) is not { } row) return "";
        if (Socket(row, pin, true) is { Type: not SocketType.Run } s) return TypeOf(f, n, s);
        // Not by its pins: those of a run may be the cases of a type that is asked for just now.
        foreach (var each in row.Out)
            if (each.Each != SocketsFor.Itself && each.Type != SocketType.Run)
                foreach (var (name, type) in SocketsOf(f, n, each))
                    if (name == pin) return type;
        return "";
    }

    /// <summary>A node whose type is asked for, and how far its inputs were gone through.</summary>
    sealed class Asking(Node node, NodeKind row)
    {
        public readonly Node Node = node;
        public readonly NodeKind Row = row;
        public int Next;
        /// <summary>The first type the node takes; the first it does not; whether all it does not are numbers.</summary>
        public string Found = "", Refused = "";
        public bool OnlyNumbers = true;
    }

    /// <summary>The type a node works in: the one set on it, or that of the first input whose wire brings one it takes. The
    /// nodes that leads back through are gone over in a list, not by calls within calls: there may be thousands in a row. A
    /// ring says nothing.</summary>
    public string WorkingType(Function f, Node n)
    {
        if (n.Type.Length > 0) return n.Type;
        if (Nodes.Find(n.Kind) is not { Working.Count: > 0 } row) return "";
        var known = IndexOf(f)?.Types ?? [];
        if (known.TryGetValue(n, out var type)) return type;
        var asked = new HashSet<Node> { n };
        var open = new Stack<Asking>();
        open.Push(new(n, row));
        while (open.TryPeek(out var at))
        {
            if (at.Found.Length > 0 || at.Next == at.Row.Working.Count)
            {
                known[at.Node] = Settled(at);
                open.Pop();
                continue;
            }
            var pin = at.Row.Working[at.Next++].Name;
            if (Into(f, at.Node.Id, pin) is not { } l || NodeIn(f, l.From.Node) is not { } from || Nodes.Find(from.Kind) is not { } fromRow) continue;
            var given = Socket(fromRow, l.From.Pin, true);
            if (given is not { Type: SocketType.Working or SocketType.Item }) type = OutputType(f, from, l.From.Pin);
            else if (from.Type.Length > 0) type = from.Type;
            else if (!known.TryGetValue(from, out type))
            {
                if (!asked.Add(from)) continue;
                // Asked again once that one's is known.
                at.Next--;
                open.Push(new(from, fromRow));
                continue;
            }
            if (given is { Type: SocketType.Item }) type = Api.List(type)?.Item ?? "";
            if (type.Length == 0) continue;
            if (Takes(at.Row, type)) at.Found = type;
            else
            {
                if (at.Refused.Length == 0) at.Refused = type;
                at.OnlyNumbers &= Api.Type(type) is { } t && IsNumber(t);
            }
        }
        return known[n];
    }

    /// <summary>What a node works in for what it found: numbers it does not take themselves become floats, and what cannot is
    /// for the compiler to tell.</summary>
    string Settled(Asking at)
    {
        if (at.Found.Length > 0) return at.Found;
        if (at.Refused.Length > 0 && !(at.OnlyNumbers && at.Row.Of.Any(of => of is "float" or "number"))) return at.Refused;
        if (at.Refused.Length > 0) return Api.Float;
        if (at.Row.Kind == "reroute" || at.Row.Of[0] == "list") return "";
        return at.Row.Of[0] switch
        {
            "whole" or "enum" => Api.Int,
            "bool" => Api.Bool,
            "text" when Api.Text.Length > 0 => Api.Text,
            "vector" when FirstVector.Length > 0 => FirstVector,
            _ => Api.Float,
        };
    }

    string? firstVector;
    string FirstVector => firstVector ??= Api.Types.Values.FirstOrDefault(t => FunctionCompiler.Floats(t, Api) > 0)?.Name ?? "";

    bool IsNumber(TypeInfo t) => (t.IsWhole || t.Kind == TypeKind.Float && t.Size is 4 or 8) && !IsHandle(t.Name);

    /// <summary>Whether a node of the kind works in this type.</summary>
    internal bool Takes(NodeKind row, string type) => Api.Type(type) is { } t && row.Of.Any(of => of switch
    {
        "any" => true,
        "number" => IsNumber(t),
        "whole" => t.Kind == TypeKind.Int && IsNumber(t),
        "enum" => t.Kind == TypeKind.Enum && t.IsWhole,
        "float" => t.Kind == TypeKind.Float && IsNumber(t),
        "vector" => FunctionCompiler.Floats(t, Api) > 0,
        "bool" => t.Kind == TypeKind.Bool,
        "thing" => IsHandle(type),
        "list" => Api.List(type) != null,
        _ => t.Kind == TypeKind.String,
    });

    /// <summary>Whether it is a handle, to a thing or to a list: a number in the VM, but none to work with.</summary>
    internal bool IsHandle(string type) => type.Length > 0 && type == Api.Handle || Api.List(type) != null;

    /// <summary>Whether a value of type from may go into a pin of type to: the same, or numbers the compiler converts.</summary>
    public bool Fits(string from, string to)
    {
        if (from == to || from.Length == 0 || to.Length == 0) return true;
        if (IsHandle(from) || IsHandle(to)) return false;
        static bool Number(TypeInfo? t) => t is { Kind: TypeKind.Bool or TypeKind.Int or TypeKind.Float };
        return Number(Api.Type(from)) && Number(Api.Type(to));
    }

    /// <summary>What an input left unset is given, as the API, the graph's function or the kind's row says it, or null: a copy,
    /// to be put in a graph.</summary>
    public JsonNode? DescribedDefault(Node n, string pin) => (n.Kind switch
    {
        "call" or "graph.call" or "message.say" => Callee(n).Params.Find(p => p.Name == pin).Default,
        "component.set" when pin == "value" => Api.Field(n.Member)?.Default,
        "make" => Api.Type(n.Type)?.Fields.Find(field => field.Name == pin)?.Default,
        _ => Socket(n, pin, false)?.Default,
    })?.DeepClone();

    /// <summary>Whether what is set on a node by this name is the node's own setting and no input's value: the pattern of a
    /// text.</summary>
    internal bool IsSetting(Node n, string name) => Nodes.Find(n.Kind) is { Settings.Count: > 0 } row && row.Settings.Any(s => s.Name == name);

    /// <summary>What an input no link feeds starts as in the editor: a number, a bool, an enum's name for nought, or an array of a
    /// record's, with what a new one has in them.</summary>
    public static JsonNode? DefaultValue(TypeInfo? t) => t?.Kind switch
    {
        TypeKind.Bool => JsonValue.Create(false),
        TypeKind.Int or TypeKind.Float => JsonValue.Create(0),
        TypeKind.Enum when t.Members.Count > 0 => t.Members.Find(m => m.Value == 0).Name is { } none ? JsonValue.Create(none) : JsonValue.Create(0),
        TypeKind.String => JsonValue.Create(""),
        TypeKind.Record => new JsonArray([.. t.Fields.Select(field => field.Default?.DeepClone() ?? JsonValue.Create(0))]),
        _ => null,
    };
}
