// SPDX-License-Identifier: MIT OR Apache-2.0
// What a node of a graph is, by the row of its kind and what it names: its
// sockets, their types, its title and where the palette lists it. The compiler
// and the editor both ask this, so a pin the editor draws is one the compiler
// reads.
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

/// <summary>What the palette offers: a node of kind naming member, of type.</summary>
public readonly record struct Entry(string Category, string Title, string Kind, string Member = "", string Type = "", string Doc = "")
{
    public string Icon { get; init; } = "";
    /// <summary>What else it is searched by.</summary>
    public string Words { get; init; } = "";
    /// <summary>One of those a graph begins with.</summary>
    public bool Common { get; init; }
}

/// <summary>A piece of a text's pattern: text as it is, or the value of the input with this name, with so many digits behind
/// the point.</summary>
readonly record struct PatternPiece(string Text, string Name = "", int? Digits = null);

public sealed class Catalog(ApiDescription api, GraphFile file, NodeSet? nodes = null)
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

    // ------------------------------------------------------------------ kinds

    /// <summary>A kind there is: one there is not - a newer one's, a missing plugin's - is kept, but has no pins of its own.</summary>
    public bool IsKnown(string kind) => Nodes.Find(kind) != null;

    /// <summary>A node with no run pins, worked out where its value is wanted.</summary>
    public bool IsPure(Node n) => Nodes.Find(n.Kind) is { } row && IsPure(row, n);

    bool IsPure(NodeKind row, Node n) => row.For == OfferedFor.Functions ? Api.Function(n.Member)?.Pure ?? false : !row.Runs;

    /// <summary>A node an editor may draw as its symbol alone: math, a comparison, logic.</summary>
    public bool IsOperator(string kind) => Nodes.Find(kind) is { Symbol.Length: > 0 };

    /// <summary>What colours a node's header.</summary>
    public string CategoryOf(string kind) => Nodes.Find(kind)?.Colour ?? "Other";

    /// <summary>The input of a component's node that says whose it is: what no wire feeds is the thing the graph is on.</summary>
    public const string Of = "of";

    /// <summary>Whether an input no wire feeds is the thing the graph is on, whatever value is set on it.</summary>
    public bool IsSelfUnlessWired(Node n, string pin) => Socket(n, pin, false) is { IsSelf: true };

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
        var pins = new List<Pin>();
        if (Nodes.Find(n.Kind) is not { } row) return pins;
        bool isPure = IsPure(row, n);
        foreach (var s in row.In) Add(s, false);
        foreach (var s in row.Out) Add(s, true);
        return pins;

        void Add(NodeSocket s, bool output)
        {
            bool isRun = s.Type == SocketType.Run;
            if (isRun && isPure) return;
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

    /// <summary>A pattern in its pieces: "{name}", "{name:2}", and "{{" for a "{". One that is not closed is
    /// text.</summary>
    internal static List<PatternPiece> PatternOf(Node n)
    {
        string pattern = n.Values.GetValueOrDefault("pattern") is { } set ? Module.TextOf(set) : "";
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

    // ------------------------------------------------------------------ the palette

    /// <summary>What a node is titled on the canvas.</summary>
    public string Title(Node n) => Nodes.Find(n.Kind) is not { } row ? n.Kind : row.Symbol.Length > 0 ? row.Symbol : TitleOf(row, n.Member, n.Type);

    string TitleOf(NodeKind row, string member, string type)
    {
        string named = row.For switch
        {
            OfferedFor.Functions => Api.Function(member) is { } fn ? fn.Node.Title.Length > 0 ? fn.Node.Title : InWords(fn.Name) : InWords(member),
            OfferedFor.Events => Api.Event(member)?.Node.Title is { Length: > 0 } title ? title : member,
            OfferedFor.Components => Api.Component(member)?.Node.Title is { Length: > 0 } title ? title : member,
            _ => member,
        };
        return row.Title.Replace("{member}", named).Replace("{type}", type);
    }

    /// <summary>A name as words: "PlayOneShot", "play_one_shot" and "Sound.PlayOneShot" are "Play one shot"; "SetFPS" is "Set
    /// FPS".</summary>
    public static string InWords(string name)
    {
        name = name[(name.LastIndexOf('.') + 1)..];
        var words = new StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            bool isLarge = char.IsUpper(c), isNextSmall = i + 1 < name.Length && char.IsLower(name[i + 1]);
            bool begins = i > 0 && (isLarge && (char.IsLower(name[i - 1]) || isNextSmall) || char.IsDigit(c) && !char.IsDigit(name[i - 1]));
            if (c == '_' || begins && words.Length > 0 && words[^1] != ' ')
            {
                if (words.Length > 0 && words[^1] != ' ') words.Append(' ');
                if (c == '_') continue;
            }
            // A word of capitals is left as it is.
            words.Append(words.Length == 0 ? char.ToUpperInvariant(c) : isLarge && isNextSmall ? char.ToLowerInvariant(c) : c);
        }
        return words.ToString();
    }

    /// <summary>Everything the palette offers in a function.</summary>
    public IEnumerable<Entry> Entries(Function f)
    {
        var kinds = Nodes.Kinds;
        for (int i = 0; i < kinds.Count;)
        {
            // Rows offered for the same things, one after another, are offered together for each of them.
            var together = new List<NodeKind> { kinds[i++] };
            while (i < kinds.Count && together[0].For != OfferedFor.Itself && Family(kinds[i].For) == Family(together[0].For)) together.Add(kinds[i++]);
            foreach (var e in Offered(f, together)) yield return e;
        }
    }

    static OfferedFor Family(OfferedFor what) => what is OfferedFor.Fields or OfferedFor.FieldsToSet ? OfferedFor.Components : what;

    IEnumerable<Entry> Offered(Function f, List<NodeKind> rows) => Family(rows[0].For) switch
    {
        OfferedFor.Nothing => [],
        OfferedFor.Itself => [EntryOf(rows[0])],
        OfferedFor.Variables => File.Variables.SelectMany(v => rows.Select(row => EntryOf(row, v.Name, doc: v.Doc))),
        OfferedFor.Locals => f.Locals.SelectMany(v => rows.Select(row => EntryOf(row, v.Name, doc: v.Doc))),
        OfferedFor.Values => ValueTypes().SelectMany(t => rows.Select(row => EntryOf(row, type: t))),
        OfferedFor.Conversions => new[] { Api.Bool, Api.Int, Api.Float, Api.Text }.Where(t => t.Length > 0).SelectMany(t => rows.Select(row => EntryOf(row, type: t))),
        OfferedFor.Records => Api.Types.Values.Where(t => t.Kind == TypeKind.Record && t.Fields.Count > 0).SelectMany(t => rows.Select(row => EntryOf(row, type: t.Name))),
        OfferedFor.Functions => Api.AllFunctions().SelectMany(fn => rows.Select(row => Marked(EntryOf(row, fn.Name, doc: fn.Doc, group: fn.Class), fn.Node))),
        OfferedFor.GraphFunctions => File.Functions.Where(g => g.Kind == FunctionKind.Function).SelectMany(g => rows.Select(row => EntryOf(row, g.Name, doc: g.Doc))),
        OfferedFor.Events => Api.Events.Values.SelectMany(e => rows.Select(row => Marked(EntryOf(row, e.Name, doc: e.Doc), e.Node))),
        _ => Api.Components.Values.SelectMany(c => OfComponent(c, rows)),
    };

    /// <summary>What a literal may be of.</summary>
    IEnumerable<string> ValueTypes() =>
        new[] { Api.Bool, Api.Int, Api.Float, Api.Text }.Where(t => t.Length > 0).Concat(Api.Types.Values.Where(t => t.Kind == TypeKind.Enum && t.IsWhole).Select(t => t.Name));

    IEnumerable<Entry> OfComponent(ComponentInfo c, List<NodeKind> rows)
    {
        foreach (var field in Api.FieldsOf(c))
            foreach (var row in rows)
                if (row.For == OfferedFor.Fields || row.For == OfferedFor.FieldsToSet && field.CanSet) yield return Marked(EntryOf(row, c.Name + "." + field.Path, group: c.Name), c.Node);
        foreach (var row in rows)
            if (row.For == OfferedFor.Components) yield return Marked(EntryOf(row, c.Name, doc: c.Doc, group: c.Name), c.Node);
    }

    Entry EntryOf(NodeKind row, string member = "", string type = "", string doc = "", string group = "") =>
        new(group.Length > 0 ? group : row.Group, TitleOf(row, member, type), row.Kind, member, type, doc.Length > 0 ? doc : row.Doc) { Icon = row.Icon, Words = row.Words, Common = row.Common };

    static Entry Marked(Entry e, NodeMark mark) => e with
    {
        Category = mark.Group.Length > 0 ? mark.Group : e.Category, Icon = mark.Icon.Length > 0 ? mark.Icon : e.Icon,
        Words = mark.Words.Length > 0 ? $"{e.Words} {mark.Words}".Trim() : e.Words, Common = mark.Common || e.Common,
    };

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

    /// <summary>A call's parameters and result: an engine function's or one of the graph's.</summary>
    public (List<Param> Params, string Result) Callee(Node n)
    {
        if (n.Kind == "graph.call")
            return File.Function(n.Member) is { } g ? (Params(g), Result(g)) : ([], "");
        return Api.Function(n.Member) is { } fn ? ([.. fn.Params.Select(p => new Param(p.Name, p.Type, p.Default))], fn.Result) : ([], "");
    }

    string MemberType(Function f, Node n) => Nodes.Find(n.Kind)?.For switch
    {
        OfferedFor.Variables => File.Variable(n.Member)?.Type ?? "",
        OfferedFor.Locals => f.Locals.Find(l => l.Name == n.Member)?.Type ?? "",
        OfferedFor.Fields or OfferedFor.FieldsToSet => Api.Field(n.Member)?.Type ?? "",
        _ => "",
    };

    // ------------------------------------------------------------------ types

    /// <summary>The type of the value an output gives; "" if nothing says yet.</summary>
    public string OutputType(Function f, End output) => NodeIn(f, output.Node) is { } n ? OutputType(f, n, output.Pin) : "";

    string OutputType(Function f, Node n, string pin)
    {
        if (Nodes.Find(n.Kind) is not { } row) return "";
        if (Socket(row, pin, true) is { } s) return s.Type == SocketType.Run ? "" : TypeOf(f, n, s);
        foreach (var p in Pins(f, n))
            if (p.Output && !p.Exec && p.Name == pin) return p.Type;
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
            if (Socket(fromRow, l.From.Pin, true) is not { Type: SocketType.Working }) type = OutputType(f, from, l.From.Pin);
            else if (from.Type.Length > 0) type = from.Type;
            else if (!known.TryGetValue(from, out type))
            {
                if (!asked.Add(from)) continue;
                // Asked again once that one's is known.
                at.Next--;
                open.Push(new(from, fromRow));
                continue;
            }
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
        if (at.Row.Kind == "reroute") return "";
        return at.Row.Of[0] is "whole" or "enum" ? Api.Int : at.Row.Of[0] == "text" && Api.Text.Length > 0 ? Api.Text : at.Row.Of[0] == "bool" ? Api.Bool : Api.Float;
    }

    static bool IsNumber(TypeInfo t) => t.IsWhole || t.Kind == TypeKind.Float && t.Size is 4 or 8;

    /// <summary>Whether a node of the kind works in this type.</summary>
    internal bool Takes(NodeKind row, string type) => Api.Type(type) is { } t && row.Of.Any(of => of switch
    {
        "any" => true,
        "number" => IsNumber(t),
        "whole" => t.Kind == TypeKind.Int && t.IsWhole,
        "enum" => t.Kind == TypeKind.Enum && t.IsWhole,
        "float" => t.Kind == TypeKind.Float && IsNumber(t),
        "vector" => FunctionCompiler.Floats(t, Api) > 0,
        "bool" => t.Kind == TypeKind.Bool,
        _ => t.Kind == TypeKind.String,
    });

    /// <summary>Whether a value of type from may go into a pin of type to: the same, or numbers the compiler converts.</summary>
    public bool Fits(string from, string to)
    {
        if (from == to || from.Length == 0 || to.Length == 0) return true;
        static bool Number(TypeInfo? t) => t is { Kind: TypeKind.Bool or TypeKind.Int or TypeKind.Float };
        return Number(Api.Type(from)) && Number(Api.Type(to));
    }

    /// <summary>What an input left unset is given, as the API, the graph's function or the kind's row says it, or null.</summary>
    public JsonNode? DescribedDefault(Node n, string pin) =>
        n.Kind is "call" or "graph.call" ? Callee(n).Params.Find(p => p.Name == pin).Default : Socket(n, pin, false)?.Default;

    /// <summary>What an input no link feeds starts as in the editor: a number, a bool, an enum's name for nought, or an array of a
    /// record's.</summary>
    public static JsonNode? DefaultValue(TypeInfo? t) => t?.Kind switch
    {
        TypeKind.Bool => JsonValue.Create(false),
        TypeKind.Int or TypeKind.Float => JsonValue.Create(0),
        TypeKind.Enum when t.Members.Count > 0 => t.Members.Find(m => m.Value == 0).Name is { } none ? JsonValue.Create(none) : JsonValue.Create(0),
        TypeKind.String => JsonValue.Create(""),
        TypeKind.Record => new JsonArray([.. t.Fields.Select(_ => (JsonNode?)JsonValue.Create(0))]),
        _ => null,
    };
}
