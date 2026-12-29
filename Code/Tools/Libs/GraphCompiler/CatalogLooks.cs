// SPDX-License-Identifier: MIT OR Apache-2.0
// What an editor shows of a node: its title, its sign and its sockets in words.
using System.Text;
using System.Text.Json.Nodes;

namespace Fluxion.Graph.Compiler;

/// <summary>Where a node comes from.</summary>
public enum NodeOrigin
{
    /// <summary>It is this library's.</summary>
    Library,
    /// <summary>The engine's or a plugin's.</summary>
    Engine,
    /// <summary>Of a script class of the game's own.</summary>
    Script,
    /// <summary>Of the graph itself: its values and its functions.</summary>
    Graph,
}

/// <summary>A node as an editor shows it.</summary>
/// <param name="Id">What it is called by in lists of words, as "flow.branch": its kind, or for a call the whole name of the
/// engine's function.</param>
/// <param name="Title">In English. Where the words of <paramref name="Id"/> say it otherwise, they put
/// <see cref="Member"/> and <see cref="Type"/> in the place of "{member}" and "{type}".</param>
public sealed record NodeLook(string Id, string Title)
{
    /// <summary>Whether there is such a node. One there is not, a newer version's or that of a plugin that is off, has the
    /// sockets its wires and values name.</summary>
    public bool IsKnown { get; init; } = true;
    /// <summary>What it names, by its name now, as <see cref="Node.Member"/> has it; "" for one that names nothing.</summary>
    public string Names { get; init; } = "";
    /// <summary>What it names and the type it is of, in words; "" for one that does not.</summary>
    public string Member { get; init; } = "";
    public string Type { get; init; } = "";
    /// <summary>What it is drawn as, with nothing else; "" for a node with a header.</summary>
    public string Symbol { get; init; } = "";
    public string Group { get; init; } = "";
    /// <summary>Which of the colours nodes have: event, flow, value, logic, math, call or other.</summary>
    public string Family { get; init; } = "";
    public string Icon { get; init; } = "";
    /// <summary>What else it is searched by.</summary>
    public string Words { get; init; } = "";
    public string Doc { get; init; } = "";
    /// <summary>One of those a graph begins with.</summary>
    public bool Common { get; init; }
    /// <summary>Whether it runs; one that does not is worked out where its value is wanted.</summary>
    public bool Runs { get; init; }
    public NodeOrigin Origin { get; init; }
    public IReadOnlyList<SocketLook> Inputs { get; init; } = [];
    public IReadOnlyList<SocketLook> Outputs { get; init; } = [];
    /// <summary>What else is set on it. Its sockets are others when these are: it is to be asked for again then.</summary>
    public IReadOnlyList<NodeSetting> Settings { get; init; } = [];
}

/// <summary>A socket as an editor shows it.</summary>
/// <param name="Name">What the file calls it; it stays the same whatever its title is.</param>
/// <param name="Type">The type of its value; "" for a run, and for one that takes any.</param>
/// <param name="IsRun">The run goes in or on.</param>
public sealed record SocketLook(string Name, string Title, string Type, bool IsRun)
{
    /// <summary>For a handle to an asset, the asset's kind, as "sound".</summary>
    public string Kind { get; init; } = "";
    /// <summary>For the id of a file, the endings such a file may have, as "wav"; none where any will do.</summary>
    public IReadOnlyList<string> Endings { get; init; } = [];
    /// <summary>What an input is while nothing is wired to it or set on it.</summary>
    public JsonNode? Default { get; init; }
    /// <summary>The values there are to choose from, as they are written in the file: an enum's names.</summary>
    public IReadOnlyList<string> Choices { get; init; } = [];
    /// <summary>Whether a value can be written on the node. A thing or a list is only wired.</summary>
    public bool CanBeSet { get; init; }
    /// <summary>Without a wire it is the thing the graph is on.</summary>
    public bool IsSelf { get; init; }
    public string Doc { get; init; } = "";
}

public sealed partial class Catalog
{
    /// <summary>What a node is titled on the canvas.</summary>
    public string Title(Node n) => Nodes.Find(n.Kind) is not { } row ? n.Kind : row.Symbol.Length > 0 ? row.Symbol : TitleOf(row, n.Member, n.Type);

    string TitleOf(NodeKind row, string member, string type)
    {
        string named = MemberInWords(row, member);
        if (row.For is OfferedFor.FieldsToSet) named = Continued(named);
        string title = row.Title.Replace("{member}", named).Replace("{type}", TypeInWords(type));
        return title.Length > 0 && row.Title.StartsWith('{') && row.For is OfferedFor.Values ? char.ToUpperInvariant(title[0]) + title[1..] : title;
    }

    /// <summary>What a node names, in words: "Sound.play_one_shot" is "Play one shot", "Light3D.energy" is "Energy", whose
    /// component is the node's group. What a person of the project named is called as they did.</summary>
    string MemberInWords(NodeKind row, string member)
    {
        switch (row.For)
        {
            case OfferedFor.Functions:
                if (Api.Function(member) is not { } fn) return InWords(member);
                return fn.Node.Title.Length > 0 ? fn.Node.Title : IsScript(fn.Class) ? WithItsClass(fn.Name) : InWords(fn.Name);
            case OfferedFor.Events or OfferedFor.Sends: return Api.Event(member) is { Node.Title: { Length: > 0 } title } ? title : EventInWords(member);
            case OfferedFor.Components: return ComponentInWords(member);
            case OfferedFor.Fields or OfferedFor.FieldsToSet:
                return FieldInWords(row, member);
            case OfferedFor.ScriptFields or OfferedFor.ScriptFieldsToSet:
                return Api.FieldOfScript(member) is { } own ? own.Node.Title.Length > 0 ? own.Node.Title : WithItsClass(own.FullName) : member;
            default: return member;
        }
    }

    /// <summary>"Shed.Door.Open" without what the class lies in: "Door.Open".</summary>
    static string WithItsClass(string name) => string.Join('.', name.Split('.')[^2..]);

    /// <summary>"Animator.StateEntered" is "Animator state entered".</summary>
    static string EventInWords(string name) =>
        name.LastIndexOf('.') is > 0 and var dot ? $"{name[(name.LastIndexOf('.', dot - 1) + 1)..dot]} {PathInWords(name[(dot + 1)..])}" : InWords(name);

    string ComponentInWords(string name) => Api.Component(name) is { Node.Title: { Length: > 0 } title } ? title : name;

    static string PathInWords(string path) => string.Join(' ', path.Split('.').Select(part => Continued(InWords(part))));

    /// <summary>Words in the midst of others: "Energy" is "energy", and "FPS" stays.</summary>
    static string Continued(string words) => words.Length > 1 && !char.IsUpper(words[1]) ? char.ToLowerInvariant(words[0]) + words[1..] : words;

    bool IsScript(string owner) => Api.Classes.GetValueOrDefault(owner) is { IsScript: true };

    /// <summary>A type as a person says it: "number", "yes / no", "thing"; the engine's name for one that has no word.</summary>
    public string TypeInWords(string type) =>
        type.Length == 0 ? "" : type == Api.Handle ? "thing" : Api.List(type) is { Title: { Length: > 0 } title } ? title : Api.Type(type) switch
        {
            { Kind: TypeKind.Bool } => "yes / no",
            { Kind: TypeKind.String } => "text",
            { Kind: TypeKind.Float } => type == Api.Float ? "number" : "exact number",
            { Kind: TypeKind.Int } => type == Api.Int ? "whole number" : $"whole number ({type})",
            _ => type,
        };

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
            // A word of capitals is left as it is, but for the "a" of "PathsAFrame".
            bool isArticle = c == 'A' && begins && char.IsLower(name[i - 1]) && i + 2 < name.Length && char.IsLower(name[i + 2]);
            words.Append(words.Length == 0 ? char.ToUpperInvariant(c) : isLarge && isNextSmall || isArticle ? char.ToLowerInvariant(c) : c);
        }
        return words.ToString();
    }

    // ------------------------------------------------------------------ a node

    /// <summary>All an editor shows of a node. Who asks for many nodes of a function calls <see cref="Index"/> before.</summary>
    public NodeLook Look(Function f, Node n)
    {
        if (Nodes.Find(n.Kind) is not { } row) return LookOfUnknown(f, n);
        var (member, type) = (MemberInWords(row, n.Member), TypeInWords(n.Type));
        var mark = MarkOf(row, n.Member);
        var look = new NodeLook(IdOf(row, n.Member), TitleOf(row, n.Member, n.Type))
        {
            Names = NameNow(row, n.Member), Member = row.For == OfferedFor.Itself ? "" : member, Type = type, Symbol = row.Symbol, Group = GroupOf(row, n.Member), Family = row.Colour.ToLowerInvariant(),
            Icon = mark.Icon.Length > 0 ? mark.Icon : row.Icon, Words = $"{row.Words} {mark.Words}".Trim(), Doc = DocOf(f, row, n.Member), Common = mark.Common || row.Common,
            Runs = !IsPure(f, row, n), Origin = OriginOf(row, n.Member), Settings = row.Settings,
            Inputs = SocketsOf(f, n, row, mark, false), Outputs = SocketsOf(f, n, row, mark, true),
        };
        return n.Kind == "entry" ? OfStart(f, look) : look;
    }

    /// <summary>What a member is called in the engine now, that may have been called otherwise when the graph was made.</summary>
    string NameNow(NodeKind row, string member) => row.For switch
    {
        OfferedFor.Functions => Api.Function(member)?.Name,
        OfferedFor.Events or OfferedFor.Sends => Api.Event(member)?.Name,
        OfferedFor.Components => Api.Component(member)?.Name,
        OfferedFor.Fields or OfferedFor.FieldsToSet => Api.Field(member)?.FullName,
        OfferedFor.ScriptFields or OfferedFor.ScriptFieldsToSet => Api.FieldOfScript(member)?.FullName,
        _ => null,
    } ?? member;

    /// <summary>Where a function begins is titled as the function.</summary>
    NodeLook OfStart(Function f, NodeLook look)
    {
        if (f.Kind == FunctionKind.Function) return look with { Title = f.Name, Member = f.Name, Family = "call", Doc = f.Doc.Length > 0 ? f.Doc : look.Doc };
        var (title, doc) = f.Kind == FunctionKind.Handler ? (f.Name, Api.Event(f.Event)?.Doc)
            : (Api.Hooks.GetValueOrDefault(f.Name) is { Node.Title: { Length: > 0 } called } ? called : InWords(f.Name), Api.Hooks.GetValueOrDefault(f.Name)?.Doc);
        return look with { Title = title, Member = title, Doc = f.Doc.Length > 0 ? f.Doc : doc is { Length: > 0 } ? doc : look.Doc };
    }

    /// <summary>One of a kind that is not there, by what its wires and values name.</summary>
    NodeLook LookOfUnknown(Function f, Node n)
    {
        var (inputs, outputs) = (new List<SocketLook>(), new List<SocketLook>());
        void Add(List<SocketLook> to, string pin)
        {
            if (!to.Exists(s => s.Name == pin)) to.Add(new(pin, InWords(pin), "", false));
        }
        foreach (var l in f.Links)
        {
            if (l.To.Node == n.Id) Add(inputs, l.To.Pin);
            if (l.From.Node == n.Id) Add(outputs, l.From.Pin);
        }
        foreach (string pin in n.Values.Keys) Add(inputs, pin);
        return new(n.Kind, n.Kind) { IsKnown = false, Names = n.Member, Member = n.Member, Type = n.Type, Group = "Other", Family = "other", Inputs = inputs, Outputs = outputs };
    }

    List<SocketLook> SocketsOf(Function f, Node n, NodeKind row, NodeMark mark, bool output)
    {
        var looks = new List<SocketLook>();
        bool isPure = IsPure(f, row, n);
        foreach (var s in output ? row.Out : row.In)
        {
            bool isRun = s.Type == SocketType.Run;
            if (isRun && isPure) continue;
            if (s.Each != SocketsFor.Itself)
            {
                int place = 0;
                foreach (var (name, type) in SocketsOf(f, n, s))
                    looks.Add(LookOf(n, mark, name, TitleOf(f, n, s, name, ++place), type, isRun, output, s.Each == SocketsFor.Names) with { Kind = KindOf(n, s, name), Endings = ParamOf(n, s, name).Endings ?? [] });
                continue;
            }
            string own = isRun ? "" : TypeOf(f, n, s);
            if (own.Length == 0 && s.IsOptional) continue;
            string title = s.Title.Replace("{member}", MemberInWords(row, n.Member)).Replace("{field}", FieldInWords(row, n.Member)).Replace("{type}", TypeInWords(n.Type));
            looks.Add(LookOf(n, mark, s.Name, title, own, isRun, output, false) with { Doc = s.Doc, Kind = s.Type == SocketType.Member ? KindOf(row, n.Member) : s.Type == SocketType.Result && n.Kind == "call" ? Api.Function(n.Member)?.ResultKind ?? "" : "", Endings = s.Type == SocketType.Member ? EndingsOf(row, n.Member) : [] });
        }
        return looks;
    }

    SocketLook LookOf(Node n, NodeMark mark, string name, string title, string type, bool isRun, bool isOutput, bool takesText)
    {
        var look = new SocketLook(name, mark.Sockets.GetValueOrDefault(name) ?? title, type, isRun);
        if (isRun || isOutput) return look;
        var t = Api.Type(type);
        bool isSelf = IsSelfUnlessWired(n, name);
        return look with
        {
            IsSelf = isSelf, CanBeSet = !IsSetting(n, name) && (takesText || !isSelf && t != null && type != Api.Handle && Api.List(type) == null && CanBeWritten(t)),
            Default = DescribedDefault(n, name) ?? DefaultValue(t), Choices = t?.Kind == TypeKind.Enum ? [.. t.Members.Select(m => m.Name)] : [],
        };
    }

    /// <summary>Whether a person can write a value of a type: a number, a text, or a few of them.</summary>
    bool CanBeWritten(TypeInfo t) => t.Kind switch
    {
        TypeKind.Bool or TypeKind.Int or TypeKind.Float or TypeKind.Enum or TypeKind.String => true,
        TypeKind.Record => t.Fields.Count > 0 && t.Fields.All(field => field.Type != Api.Handle && Api.Type(field.Type) is { } of && CanBeWritten(of)),
        _ => false,
    };

    /// <summary>What one of the sockets is called that there are more of or fewer.</summary>
    string TitleOf(Function f, Node n, NodeSocket s, string name, int place) => s.Each switch
    {
        SocketsFor.Ways => place.ToString(),
        SocketsFor.Cases when name.Length == 0 => "Nothing",
        SocketsFor.Cases => Api.Type(WorkingType(f, n))?.Kind == TypeKind.Enum ? InWords(name) : name,
        SocketsFor.Names => name,
        // The graph's own are called what a person called them.
        SocketsFor.Parameters when n.Kind is "graph.call" or "message.say" => name,
        SocketsFor.OwnParameters when f.Kind == FunctionKind.Function => name,
        SocketsFor.OwnParameters when f.Kind == FunctionKind.Handler => Api.Event(f.Event)?.Node.Sockets.GetValueOrDefault(name) ?? "With",
        SocketsFor.OwnParameters => Api.Hooks.GetValueOrDefault(f.Name)?.Node.Sockets.GetValueOrDefault(name) ?? InWords(name),
        SocketsFor.Parameters when name == OfMethod => "Of",
        _ => InWords(name),
    };

    string FieldInWords(NodeKind row, string member) => row.For switch
    {
        OfferedFor.Fields or OfferedFor.FieldsToSet when Api.Field(member) is { } field => InWords(PathInWords(field.Path)),
        OfferedFor.ScriptFields or OfferedFor.ScriptFieldsToSet when Api.FieldOfScript(member) is { } field => field.Node.Title.Length > 0 ? field.Node.Title : InWords(field.Name),
        _ => member,
    };

    /// <summary>The kind of asset a parameter is a handle of, and the field a node names.</summary>
    string KindOf(Node n, NodeSocket s, string name) => ParamOf(n, s, name).Kind ?? "";

    ParamInfo ParamOf(Node n, NodeSocket s, string name) =>
        s.Each == SocketsFor.Parameters && n.Kind == "call" && Api.Function(n.Member) is { } fn ? fn.Params.Find(p => p.Name == name) : default;

    string KindOf(NodeKind row, string member) => row.For switch
    {
        OfferedFor.Fields or OfferedFor.FieldsToSet => Api.Field(member)?.Kind,
        OfferedFor.ScriptFields or OfferedFor.ScriptFieldsToSet => Api.FieldOfScript(member)?.Kind,
        _ => null,
    } ?? "";

    IReadOnlyList<string> EndingsOf(NodeKind row, string member) => row.For switch
    {
        OfferedFor.Fields or OfferedFor.FieldsToSet => Api.Field(member)?.Endings,
        OfferedFor.ScriptFields or OfferedFor.ScriptFieldsToSet => Api.FieldOfScript(member)?.Endings,
        _ => null,
    } ?? [];

    // ------------------------------------------------------------------ what is told of what it names

    static readonly NodeMark NoMark = new();

    NodeMark MarkOf(NodeKind row, string member) => row.For switch
    {
        OfferedFor.Functions => Api.Function(member) is { } fn ? fn.Node.Of(Api.Classes.GetValueOrDefault(fn.Class)) : null,
        OfferedFor.Events or OfferedFor.Sends => Api.Event(member)?.Node,
        OfferedFor.Components => Api.Component(member)?.Node,
        OfferedFor.Fields or OfferedFor.FieldsToSet => Api.Field(member)?.Component.Node,
        OfferedFor.ScriptFields or OfferedFor.ScriptFieldsToSet => Api.FieldOfScript(member) is { } field ? field.Node.Of(Api.Classes[field.Class]) : null,
        _ => null,
    } ?? NoMark;

    string IdOf(NodeKind row, string member) => row.For == OfferedFor.Functions && Api.Function(member) is { } fn ? fn.Name : row.Kind;

    string DocOf(Function f, NodeKind row, string member)
    {
        string? own = row.For switch
        {
            OfferedFor.Functions => Api.Function(member)?.Doc,
            OfferedFor.Events or OfferedFor.Sends => Api.Event(member)?.Doc,
            OfferedFor.Components => Api.Component(member)?.Doc,
            OfferedFor.ScriptFields or OfferedFor.ScriptFieldsToSet => Api.FieldOfScript(member)?.Doc,
            OfferedFor.Variables => File.Variable(member)?.Doc,
            OfferedFor.Locals => f.Locals.Find(l => l.Name == member)?.Doc,
            OfferedFor.GraphFunctions => File.Function(member)?.Doc,
            OfferedFor.Messages => File.Message(member)?.Doc,
            _ => null,
        };
        return own is { Length: > 0 } ? own : row.Doc;
    }

    string GroupOf(NodeKind row, string member)
    {
        if (MarkOf(row, member).Group is { Length: > 0 } marked) return marked;
        string? own = row.For switch
        {
            OfferedFor.Functions => Api.Function(member) is { Class.Length: > 0 } fn ? IsScript(fn.Class) ? YourScripts : fn.Class : null,
            OfferedFor.ScriptFields or OfferedFor.ScriptFieldsToSet => YourScripts,
            OfferedFor.Components => ComponentInWords(member),
            OfferedFor.Fields or OfferedFor.FieldsToSet => Api.Field(member) is { } field ? ComponentInWords(field.Component.Name) : null,
            _ => null,
        };
        return own ?? row.Group;
    }

    /// <summary>The group of what comes out of the game's own C#.</summary>
    public const string YourScripts = "Your C#";

    NodeOrigin OriginOf(NodeKind row, string member) => row.For switch
    {
        OfferedFor.Variables or OfferedFor.Locals or OfferedFor.GraphFunctions or OfferedFor.Messages => NodeOrigin.Graph,
        OfferedFor.ScriptFields or OfferedFor.ScriptFieldsToSet => NodeOrigin.Script,
        OfferedFor.Functions => Api.Function(member) is { } fn && IsScript(fn.Class) ? NodeOrigin.Script : NodeOrigin.Engine,
        OfferedFor.Components or OfferedFor.Fields or OfferedFor.FieldsToSet or OfferedFor.Events or OfferedFor.Sends => NodeOrigin.Engine,
        _ => NodeSet.BuiltIn.Find(row.Kind) == row ? NodeOrigin.Library : NodeOrigin.Engine,
    };
}
