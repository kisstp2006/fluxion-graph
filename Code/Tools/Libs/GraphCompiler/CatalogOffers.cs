// SPDX-License-Identifier: MIT OR Apache-2.0
// What an editor offers to put on the sheet: every node there is, or those that
// go at the end of a wire, those that suit it best first.
namespace Fluxion.Graph.Compiler;

/// <summary>How well a node goes at the end of a wire; the better, the lower.</summary>
public enum Suits
{
    /// <summary>A socket of it is of the wire's type, or the run goes on along the wire.</summary>
    Well,
    /// <summary>The number the wire brings becomes one of another kind.</summary>
    Converted,
    /// <summary>It takes anything.</summary>
    Anyhow,
}

/// <summary>What the palette offers: a node of kind naming member, of type.</summary>
public readonly record struct Entry(string Category, string Title, string Kind, string Member = "", string Type = "", string Doc = "")
{
    /// <summary>What it is called by in lists of words: see <see cref="NodeLook.Id"/>.</summary>
    public string Id { get; init; } = "";
    /// <summary>Which of the colours nodes have; see <see cref="NodeLook.Family"/>.</summary>
    public string Family { get; init; } = "";
    public string Icon { get; init; } = "";
    /// <summary>What else it is searched by.</summary>
    public string Words { get; init; } = "";
    /// <summary>One of those a graph begins with.</summary>
    public bool Common { get; init; }
    public NodeOrigin Origin { get; init; }
    /// <summary>What it names and is of, in words, for a title in another language.</summary>
    public string MemberInWords { get; init; } = "";
    public string TypeInWords { get; init; } = "";
    /// <summary>For the end of a wire: the socket of it the wire goes to, and how well.</summary>
    public string Pin { get; init; } = "";
    public Suits Suits { get; init; }

    /// <summary>The node it is, to be put in a function.</summary>
    public Node Make(Function f, float x, float y) => new() { Id = f.NewId(), Kind = Kind, Member = Member, Type = Type, At = (x, y) };
}

/// <summary>What a function of a graph can begin with: a hook of the engine's or one of its events.</summary>
/// <param name="Name">The hook's name, or the event's.</param>
public sealed record Beginning(FunctionKind Kind, string Name, string Title, string Doc)
{
    public string Id { get; init; } = "";
    public string Group { get; init; } = "";
    public string Icon { get; init; } = "";
    public string Words { get; init; } = "";
    public bool Common { get; init; }
    /// <summary>The graph has one already. A hook it can have only once.</summary>
    public bool IsThere { get; init; }
}

/// <summary>Rows that are offered for the same things, and what they are offered as; null for what each graph has its own of.</summary>
readonly record struct OfferedRows(List<NodeKind> Rows, List<Entry>? Known);

public sealed partial class Catalog
{
    /// <summary>Everything the palette offers in a function.</summary>
    public IEnumerable<Entry> Entries(Function f)
    {
        foreach (var (rows, known) in Api.OffersOf(Nodes, FindOffers))
            foreach (var e in known ?? Offered(f, rows)) yield return e;
    }

    /// <summary>The rows in groups, and what is offered of each group that is the same in every graph.</summary>
    List<OfferedRows> FindOffers()
    {
        var offers = new List<OfferedRows>();
        var kinds = Nodes.Kinds;
        for (int i = 0; i < kinds.Count;)
        {
            // Rows offered for the same things, one after another, are offered together for each of them.
            var together = new List<NodeKind> { kinds[i++] };
            while (i < kinds.Count && together[0].For != OfferedFor.Itself && SameThings(kinds[i].For) == SameThings(together[0].For)) together.Add(kinds[i++]);
            bool isOfTheGraph = together[0].For is OfferedFor.Variables or OfferedFor.Locals or OfferedFor.GraphFunctions or OfferedFor.Messages;
            offers.Add(new(together, isOfTheGraph ? null : [.. Offered(new(), together)]));
        }
        return offers;
    }

    static OfferedFor SameThings(OfferedFor what) => what switch
    {
        OfferedFor.Fields or OfferedFor.FieldsToSet => OfferedFor.Components,
        OfferedFor.ScriptFieldsToSet => OfferedFor.ScriptFields,
        OfferedFor.Sends => OfferedFor.Events,
        _ => what,
    };

    IEnumerable<Entry> Offered(Function f, List<NodeKind> rows)
    {
        IEnumerable<Entry> Each(IEnumerable<string> names) => names.SelectMany(name => rows.Select(row => EntryOf(f, row, name)));
        IEnumerable<Entry> EachType(IEnumerable<string> types) => types.SelectMany(type => rows.Select(row => EntryOf(f, row, type: type)));
        return SameThings(rows[0].For) switch
        {
            OfferedFor.Nothing => [],
            // What works in a list is of no use where the engine has none.
            OfferedFor.Itself => rows[0].Of is ["list"] && Api.Lists.Count == 0 ? [] : [EntryOf(f, rows[0])],
            OfferedFor.Variables => Each(File.Variables.Select(v => v.Name)),
            OfferedFor.Locals => Each(f.Locals.Select(l => l.Name)),
            OfferedFor.Values => EachType(ValueTypes()),
            OfferedFor.Conversions => EachType(new[] { Api.Bool, Api.Int, Api.Float, Api.Text }.Where(t => t.Length > 0)),
            OfferedFor.Records => EachType(Api.Types.Values.Where(t => t.Kind == TypeKind.Record && t.Fields.Count > 0).Select(t => t.Name)),
            OfferedFor.Functions => Each(Api.AllFunctions().Where(Api.IsOffered).Select(fn => fn.Name)),
            OfferedFor.GraphFunctions => Each(File.Functions.Where(g => g.Kind == FunctionKind.Function).Select(g => g.Name)),
            OfferedFor.Messages => Each(File.Messages.Select(m => m.Name)),
            OfferedFor.Events => Api.Events.Values.SelectMany(e => rows.Where(row => row.For != OfferedFor.Sends || e.Send.Length > 0).Select(row => EntryOf(f, row, e.Name))),
            OfferedFor.ScriptFields => Api.Classes.Values.SelectMany(c => c.Fields).SelectMany(field =>
                rows.Where(row => row.For == OfferedFor.ScriptFields || field.CanSet).Select(row => EntryOf(f, row, field.FullName))),
            _ => Api.Components.Values.SelectMany(c => OfComponent(f, c, rows)),
        };
    }

    /// <summary>What a literal may be of.</summary>
    IEnumerable<string> ValueTypes() =>
        new[] { Api.Bool, Api.Int, Api.Float, Api.Text }.Where(t => t.Length > 0).Concat(Api.Types.Values.Where(t => t.Kind == TypeKind.Enum && t.IsWhole).Select(t => t.Name));

    IEnumerable<Entry> OfComponent(Function f, ComponentInfo c, List<NodeKind> rows)
    {
        foreach (var field in Api.FieldsOf(c))
            foreach (var row in rows)
                if (row.For == OfferedFor.Fields || row.For == OfferedFor.FieldsToSet && field.CanSet) yield return EntryOf(f, row, field.FullName);
        foreach (var row in rows)
            if (row.For == OfferedFor.Components) yield return EntryOf(f, row, c.Name);
    }

    Entry EntryOf(Function f, NodeKind row, string member = "", string type = "")
    {
        var mark = MarkOf(row, member);
        return new(GroupOf(row, member), TitleOf(row, member, type), row.Kind, member, type, DocOf(f, row, member))
        {
            Id = IdOf(row, member), Family = row.Colour.ToLowerInvariant(), Icon = mark.Icon.Length > 0 ? mark.Icon : row.Icon,
            Words = mark.Words.Length > 0 ? $"{row.Words} {mark.Words}".Trim() : row.Words, Common = mark.Common || row.Common, Origin = OriginOf(row, member),
            MemberInWords = member.Length > 0 ? MemberInWords(row, member) : "", TypeInWords = TypeInWords(type),
        };
    }

    // ------------------------------------------------------------------ at the end of a wire

    /// <summary>What can go at the end of a wire that is drawn from <paramref name="wire"/>, an output or an input of a node of
    /// <paramref name="f"/>: those that suit it best first, among them the graph's own first, then those a graph begins with,
    /// then what is of the thing the wire is of.
    /// All of them where the node or its socket is not there.</summary>
    public List<Entry> Entries(Function f, End wire, bool fromOutput)
    {
        if (NodeIn(f, wire.Node) is not { } n || FindPin(f, n, wire.Pin, fromOutput) is not { } pin) return [.. Entries(f)];
        var ends = new List<Entry>();
        foreach (var e in Entries(f))
            if (Ending(f, e, n, pin) is { } end) ends.Add(end);
        // In the palette's order where nothing else tells them apart.
        return [.. ends.OrderBy(e => e.Suits).ThenBy(Place)];

        int Place(Entry e) => e switch
        {
            { Origin: NodeOrigin.Graph } => 0,
            { Common: true } => 1,
            { Pin: Of } => 2,
            { Pin: OfMethod } when Api.Function(e.Member) is { } fn && Api.Classes.GetValueOrDefault(fn.Class) is { IsOfThings: true } => 2,
            // A record of many values that takes this as one of them.
            { Kind: "make" } when fromOutput => 4,
            _ => 3,
        };
    }

    /// <summary>An entry as the other end of a wire from a pin of <paramref name="n"/>, if it has a socket for it.</summary>
    Entry? Ending(Function f, Entry e, Node n, Pin pin)
    {
        // A number no node has: what is wired to it is nothing.
        var other = new Node { Id = uint.MaxValue, Kind = e.Kind, Member = e.Member, Type = e.Type };
        var row = Nodes.Find(e.Kind)!;
        if (pin.Exec)
        {
            var runs = FindPins(f, other).Where(p => p.Exec && p.Output != pin.Output).Select(p => p.Name).ToList();
            return runs.Count == 0 ? null : e with { Pin = runs.Contains("then") ? "then" : runs[0] };
        }
        if (row.For == OfferedFor.Conversions && pin.Output && pin.Type.Length > 0 && !Becomes(pin.Type, e.Type)) return null;
        Entry? best = null;
        foreach (var s in pin.Output ? row.In : row.Out)
        {
            if (s.Type == SocketType.Run) continue;
            foreach (var (name, type) in s.Each != SocketsFor.Itself ? SocketsOf(f, other, s) : [(s.Name, TypeOf(f, other, s))])
            {
                if (s.IsOptional && type.Length == 0) continue;
                if (SuitsBetween(pin, n, row, s, type, out string made) is not { } suits || best is { } b && b.Suits <= suits) continue;
                best = e with { Pin = name, Suits = suits, Type = made.Length > 0 ? made : e.Type };
            }
        }
        return best;
    }

    /// <summary>How well a socket goes with a pin, null for not at all, and the type its node must be set to for it.</summary>
    Suits? SuitsBetween(Pin pin, Node n, NodeKind row, NodeSocket s, string type, out string made)
    {
        made = "";
        string wanted = pin.Type;
        // An input that works in what is wired to it, and has nothing yet, takes what its node does.
        var open = !pin.Output && n.Type.Length == 0 && Socket(n, pin.Name, false) is { Type: SocketType.Working } ? Nodes.Find(n.Kind) : null;
        if (wanted.Length == 0 && open == null) return Suits.Anyhow;
        switch (s.Each == SocketsFor.Itself ? s.Type : SocketType.Named)
        {
            case SocketType.Working:
                if (wanted.Length == 0) return Suits.Anyhow;
                if (Takes(row, wanted) && (!IsHandle(wanted) || row.Of.Any(of => of is "thing" or "list" or "any")))
                {
                    // The type comes to it by the wire where that brings one; where the wire takes it, it is set.
                    if (!pin.Output && type != wanted) made = wanted;
                    return row.Of.Contains("any") ? Suits.Anyhow : Suits.Well;
                }
                if (!Takes(row, type) || !Fits(wanted, type)) return null;
                // A number becomes what a node of numbers works in by itself; for all else that is to be set.
                if (!row.Of.Any(of => of is "float" or "number") || !IsNumber(Api.Type(wanted)!)) made = type;
                return Suits.Converted;
            case SocketType.Item:
                foreach (var list in Api.Lists.Values)
                    if (list.Item == wanted) made = list.Type;
                return made.Length > 0 ? Suits.Well : null;
        }
        if (type.Length == 0) return Suits.Anyhow;
        if (type == wanted || open != null && Takes(open, type)) return Suits.Well;
        return wanted.Length > 0 && Fits(wanted, type) ? Suits.Converted : null;
    }

    /// <summary>How well a wire goes from an output to an input, both of nodes that are there, beside the wires that come to the
    /// input's node already; null for not at all.</summary>
    public Suits? SuitsBetween(Function f, End from, End to)
    {
        if (NodeIn(f, from.Node) is not { } giver || NodeIn(f, to.Node) is not { } taker) return null;
        if (FindPin(f, giver, from.Pin, true) is not { } leaves || FindPin(f, taker, to.Pin, false) is not { } enters || leaves.Exec != enters.Exec) return null;
        if (leaves.Exec) return Suits.Well;
        if (leaves.Type.Length == 0) return Suits.Anyhow;
        var row = Nodes.Find(taker.Kind)!;
        if (taker.Type.Length == 0 && row.Working.Any(s => s.Name == to.Pin))
        {
            // What it works in may be another with this wire: the node by itself is asked, with values of the types that come to it.
            var alone = new Function { Nodes = [taker] };
            uint next = 0;
            foreach (var socket in row.Working)
            {
                string type = socket.Name == to.Pin ? leaves.Type : Into(f, to.Node, socket.Name) is { } wire ? OutputType(f, wire.From) : "";
                if (type.Length == 0) continue;
                if (++next == taker.Id) next++;
                alone.Nodes.Add(new() { Id = next, Kind = "literal", Type = type });
                alone.Links.Add(new(new(next, "value"), new(taker.Id, socket.Name)));
            }
            string works = WorkingType(alone, taker);
            if (works.Length > 0 && !Takes(row, works)) return null;
            enters = FindPin(alone, taker, to.Pin, false) ?? enters;
        }
        if (enters.Type.Length == 0) return Suits.Anyhow;
        return leaves.Type == enters.Type ? Suits.Well : Fits(leaves.Type, enters.Type) ? Suits.Converted : null;
    }

    /// <summary>The node that makes a value of one type into one of another, to be put between two that do not go together; null
    /// where there is none.</summary>
    public Entry? Between(Function f, string from, string to) =>
        Becomes(from, to) && Nodes.Find("convert") is { } row ? EntryOf(f, row, type: to) with { Pin = "a" } : null;

    /// <summary>Whether there is another value of the type to for one of the type from: numbers for numbers, and text for all.</summary>
    bool Becomes(string from, string to)
    {
        if (from == to || IsHandle(from) || IsHandle(to) || Api.Type(from) is not { } given || Api.Type(to) is not { } wanted) return false;
        if (wanted.Kind == TypeKind.String) return given.Kind is not (TypeKind.List or TypeKind.Map or TypeKind.Void);
        return FunctionCompiler.Class(given) != Sc.None && FunctionCompiler.Class(wanted) != Sc.None;
    }

    // ------------------------------------------------------------------ beginnings

    /// <summary>What calls a graph: the engine's hooks, then its events.</summary>
    public IEnumerable<Beginning> Beginnings()
    {
        bool Has(FunctionKind kind, string name) => File.Functions.Exists(f => f.Kind == kind && (kind == FunctionKind.Hook ? f.Name : f.Event) == name);
        Beginning Of(FunctionKind kind, string name, string title, string doc, NodeMark mark) => new(kind, name, mark.Title.Length > 0 ? mark.Title : title, doc)
        {
            Id = name, Group = mark.Group.Length > 0 ? mark.Group : "Events", Icon = mark.Icon.Length > 0 ? mark.Icon : "bell", Words = mark.Words, Common = mark.Common,
            IsThere = Has(kind, name),
        };
        foreach (var hook in Api.Hooks.Values) yield return Of(FunctionKind.Hook, hook.Name, InWords(hook.Name), hook.Doc, hook.Node);
        foreach (var e in Api.Events.Values) yield return Of(FunctionKind.Handler, e.Name, EventInWords(e.Name), e.Doc, e.Node);
    }
}
