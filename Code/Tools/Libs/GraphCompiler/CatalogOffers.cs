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
        bool hasLoops = f.Nodes.Exists(n => Nodes.Find(n.Kind) is { } row && IsLoop(row));
        foreach (var (rows, known) in Api.OffersOf(Nodes, FindOffers))
            if (hasLoops || !rows[0].IsForLoops)
                foreach (var e in known ?? Offered(f, rows)) yield return e;
    }

    static bool IsLoop(NodeKind row) => row.Out.Any(s => s.Loops);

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
        // Hundreds are gone through, and the same is asked of the function for many of them.
        if (IndexOf(f) == null)
        {
            var before = (indexed, index);
            Index(f);
            try { return Entries(f, wire, fromOutput); }
            finally { (indexed, index) = before; }
        }
        if (NodeIn(f, wire.Node) is not { } n || FindPin(f, n, wire.Pin, fromOutput) is not { } pin) return [.. Entries(f)];
        var ends = new List<Entry>();
        var known = new Dictionary<string, Suits?>();
        Suits? Taken(string type) => known.TryGetValue(type, out var suits) ? suits : known[type] = Taking(f, n, pin.Name, type);
        bool? isInLoop = null;
        foreach (var e in Entries(f))
        {
            var row = Nodes.Find(e.Kind)!;
            if (row.IsForLoops && !(isInLoop ??= pin is { Exec: true, Output: true } && IsInLoop(f, n, pin.Name))) continue;
            if ((pin.Exec ? AlongRun(f, e, pin) : pin.Output ? Receiving(f, e, row, pin.Type) : Giving(f, e, row, pin.Type, Taken)) is { } end) ends.Add(end);
        }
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

    /// <summary>An entry as a node, with a number none has: what is wired to it is nothing.</summary>
    static Node Unwired(Entry e) => new() { Id = uint.MaxValue, Kind = e.Kind, Member = e.Member, Type = e.Type };

    IEnumerable<(string Name, string Type)> SocketsLike(Function f, Node n, NodeSocket s) => s.Each != SocketsFor.Itself ? SocketsOf(f, n, s) : [(s.Name, TypeOf(f, n, s))];

    /// <summary>An entry the run goes on to from an output, or comes from to an input, if it has a socket for that.</summary>
    Entry? AlongRun(Function f, Entry e, Pin pin)
    {
        var runs = FindPins(f, Unwired(e)).Where(p => p.Exec && p.Output != pin.Output).Select(p => p.Name).ToList();
        return runs.Count == 0 ? null : e with { Pin = runs.Contains("then") ? "then" : runs[0] };
    }

    /// <summary>An entry with the input of it that a value of this type goes to best, if it has one; "" for a value of which nothing
    /// says the type yet.</summary>
    Entry? Receiving(Function f, Entry e, NodeKind row, string given)
    {
        if (row.For == OfferedFor.Conversions && given.Length > 0 && !Becomes(given, e.Type)) return null;
        var other = Unwired(e);
        Entry? best = null;
        foreach (var s in row.In)
        {
            if (s.Type == SocketType.Run) continue;
            foreach (var (name, type) in SocketsLike(f, other, s))
            {
                if (s.IsOptional && type.Length == 0) continue;
                if (SuitsInput(row, s, type, given, out string made) is not { } suits || best is { } b && b.Suits <= suits) continue;
                best = e with { Pin = name, Suits = suits, Type = made.Length > 0 ? made : e.Type };
            }
        }
        return best;
    }

    /// <summary>How well a value goes into an input of a node that has no wires yet, null for not at all, and the type the node must
    /// be set to for it.</summary>
    Suits? SuitsInput(NodeKind row, NodeSocket s, string type, string given, out string made)
    {
        made = "";
        if (given.Length == 0) return Suits.Anyhow;
        switch (s.Each == SocketsFor.Itself ? s.Type : SocketType.Named)
        {
            case SocketType.Working:
                // The type comes to it by the wire.
                if (Takes(row, given)) return row.Of.Contains("any") ? Suits.Anyhow : Suits.Well;
                if (!Takes(row, type) || !Fits(given, type)) return null;
                // A number becomes what a node of numbers works in by itself; for all else that is to be set.
                if (!row.Of.Any(of => of is "float" or "number") || !IsNumber(Api.Type(given)!)) made = type;
                return Suits.Converted;
            case SocketType.Item:
                made = ListOf(given);
                return made.Length > 0 ? Suits.Well : null;
        }
        return type.Length == 0 ? Suits.Anyhow : type == given ? Suits.Well : Fits(given, type) ? Suits.Converted : null;
    }

    /// <summary>The type of a list of these.</summary>
    string ListOf(string item) => Api.Lists.Values.FirstOrDefault(list => list.Item == item)?.Type ?? "";

    /// <summary>An entry with the output of it that goes best to an input, if it has one.</summary>
    /// <param name="wanted">The type the input has now.</param>
    /// <param name="taken">How well a value of a type goes there.</param>
    Entry? Giving(Function f, Entry e, NodeKind row, string wanted, Func<string, Suits?> taken)
    {
        var other = Unwired(e);
        Entry? best = null;
        foreach (var s in row.Out)
        {
            if (s.Type == SocketType.Run) continue;
            foreach (var (name, own) in SocketsLike(f, other, s))
            {
                if (s.IsOptional && own.Length == 0) continue;
                // One that works in many types, or in lists of them, is set to what is wanted.
                var each = s.Each == SocketsFor.Itself ? s.Type : SocketType.Named;
                string made = wanted.Length == 0 ? "" : each == SocketType.Working && Takes(row, wanted) ? wanted : each == SocketType.Item ? ListOf(wanted) : "";
                string type = made.Length > 0 ? wanted : own;
                if (each == SocketType.Item && wanted.Length > 0 && made.Length == 0) continue;
                if ((type.Length == 0 ? Suits.Anyhow : taken(type)) is not { } suits) continue;
                if (each == SocketType.Working && row.Of.Contains("any")) suits = Suits.Anyhow;
                if (best is { } b && b.Suits <= suits) continue;
                best = e with { Pin = name, Suits = suits, Type = made.Length > 0 && type != own ? made : e.Type };
            }
        }
        return best;
    }

    /// <summary>Whether the run is inside of a loop on every way it comes to where it leaves a node by this output.</summary>
    bool IsInLoop(Function f, Node n, string pin)
    {
        var seen = new HashSet<(Node, bool)>();
        var open = new Stack<(Node Node, bool IsInside)>();
        var led = f.Links.Where(l => ComesFromRun(f, l)).Select(l => l.To.Node).ToHashSet();
        foreach (var first in f.Nodes)
            if (!led.Contains(first.Id)) open.Push((first, false));
        while (open.TryPop(out var at))
        {
            if (!seen.Add(at)) continue;
            foreach (var p in Pins(f, at.Node))
                if (p is { Exec: true, Output: true } && WireFrom(f, at.Node, p.Name) is { } l && NodeIn(f, l.To.Node) is { } next && !StartsOver(next, l.To.Pin))
                    open.Push((next, at.IsInside || IsBody(at.Node, p.Name)));
        }
        return IsBody(n, pin) || seen.Contains((n, true)) && !seen.Contains((n, false));

        bool IsBody(Node loop, string output) => Socket(loop, output, true) is { Loops: true };
    }

    /// <summary>How well a wire goes from an output to an input, both of nodes that are there, beside the wires that come to the
    /// input's node already; null for not at all.</summary>
    public Suits? SuitsBetween(Function f, End from, End to)
    {
        if (NodeIn(f, from.Node) is not { } giver || NodeIn(f, to.Node) is not { } taker) return null;
        if (FindPin(f, giver, from.Pin, true) is not { } leaves || FindPin(f, taker, to.Pin, false) is not { } enters || leaves.Exec != enters.Exec) return null;
        if (leaves.Exec) return Suits.Well;
        return leaves.Type.Length == 0 ? Suits.Anyhow : Taking(f, taker, to.Pin, leaves.Type);
    }

    /// <summary>How well a value of a type goes to an input of a node that is there; null for not at all, by itself or since with it
    /// the node would work in a type that others wired to it do not go with.</summary>
    Suits? Taking(Function f, Node taker, string pin, string given)
    {
        if (Nodes.Find(taker.Kind) is not { } row) return null;
        string TypeAt(Function of, string input) => FindPin(of, taker, input, false, false)?.Type ?? "";
        string enters = TypeAt(f, pin);
        if (taker.Type.Length == 0 && row.Working.Any(s => s.Name == pin))
        {
            // What it works in may be another with this wire: the node by itself is asked, with values of the types that come to it.
            var alone = new Function { Nodes = [taker] };
            var others = new List<(string Pin, string Given)>();
            uint next = 0;
            foreach (var p in Pins(f, taker))
            {
                if (p.Output || p.Exec) continue;
                string type = p.Name == pin ? given : WireInto(f, taker, p.Name) is { } wire ? OutputType(f, wire.From) : "";
                if (type.Length == 0) continue;
                if (p.Name != pin) others.Add((p.Name, type));
                if (++next == taker.Id) next++;
                alone.Nodes.Add(new() { Id = next, Kind = "literal", Type = type });
                alone.Links.Add(new(new(next, "value"), new(taker.Id, p.Name)));
            }
            string works = WorkingType(alone, taker);
            if (works.Length > 0 && !Takes(row, works)) return null;
            if (others.Any(other => Fits(other.Given, TypeAt(f, other.Pin)) && !Fits(other.Given, TypeAt(alone, other.Pin)))) return null;
            enters = TypeAt(alone, pin);
        }
        return enters.Length == 0 ? Suits.Anyhow : given == enters ? Suits.Well : Fits(given, enters) ? Suits.Converted : null;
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
