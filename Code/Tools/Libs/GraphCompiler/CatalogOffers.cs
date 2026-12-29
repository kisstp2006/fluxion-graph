// SPDX-License-Identifier: MIT OR Apache-2.0
// What an editor offers to put on the sheet.
namespace Fluxion.Graph.Compiler;

/// <summary>What the palette offers: a node of kind naming member, of type.</summary>
public readonly record struct Entry(string Category, string Title, string Kind, string Member = "", string Type = "", string Doc = "")
{
    public string Icon { get; init; } = "";
    /// <summary>What else it is searched by.</summary>
    public string Words { get; init; } = "";
    /// <summary>One of those a graph begins with.</summary>
    public bool Common { get; init; }
}

public sealed partial class Catalog
{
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
}
