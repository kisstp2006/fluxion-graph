// SPDX-License-Identifier: MIT OR Apache-2.0
// What a graph's file holds: its variables, and its functions, each a graph
// of nodes and the links between their pins. Read and written as JSON.
//
// The model knows names, not meanings: a node's kind is what the catalog
// calls it ("flow.branch", "math.add", "call"), and a link joins two pins
// by their names, so a file keeps every node a newer catalog or a missing
// plugin has, and a catalog that reorders a kind's pins breaks no link.
// A type is written as the reflection registry names it ("float", "Vec3").
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fluxion.Graph.Compiler;

public enum FunctionKind
{
    /// <summary>One the engine calls, a hook of the scripting API: "update", "ready".</summary>
    Hook,
    /// <summary>One an event calls: its payload is its parameter.</summary>
    Handler,
    /// <summary>One of its own, which nodes and the engine call.</summary>
    Function,
}

public sealed class GraphFile
{
    /// <summary>What a graph's file ends in.</summary>
    public const string Extension = ".fxgraph";
    /// <summary>The version of the format this writes, and the newest it reads. 1 was the Flux one.</summary>
    public const int Version = 2;

    public string Name = "";
    public string Doc = "";
    public List<Variable> Variables = [];
    public List<Function> Functions = [];

    public Function? Function(string name) => Functions.Find(f => f.Name == name);
    public Variable? Variable(string name) => Variables.Find(v => v.Name == name);

    public static GraphFile Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        int version = root.TryGetProperty("fluxion_graph", out var v) ? v.GetInt32() : 0;
        if (version == 0) throw new FormatException("not a graph: no \"fluxion_graph\"");
        if (version != Version) throw new FormatException($"a graph of format {version}; this reads {Version}");
        var g = new GraphFile { Name = Str(root, "name"), Doc = Str(root, "doc") };
        foreach (var e in Items(root, "variables")) g.Variables.Add(Compiler.Variable.Read(e));
        foreach (var e in Items(root, "functions")) g.Functions.Add(Compiler.Function.Read(e));
        return g;
    }

    public string Write(bool indented = true)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = indented }))
        {
            w.WriteStartObject();
            w.WriteNumber("fluxion_graph", Version);
            w.WriteString("name", Name);
            if (Doc.Length > 0) w.WriteString("doc", Doc);
            w.WriteStartArray("variables");
            foreach (var x in Variables) x.Write(w);
            w.WriteEndArray();
            w.WriteStartArray("functions");
            foreach (var f in Functions) f.Write(w);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    internal static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()! : "";

    internal static IEnumerable<JsonElement> Items(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Array ? p.EnumerateArray() : [];

    internal static JsonNode? Node(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind != JsonValueKind.Null ? JsonNode.Parse(p.GetRawText()) : null;

    internal static void WriteNode(Utf8JsonWriter w, string name, JsonNode? value)
    {
        w.WritePropertyName(name);
        if (value == null) w.WriteNullValue();
        else value.WriteTo(w);
    }
}

public sealed class Variable
{
    public string Name = "";
    public string Type = "";
    /// <summary>What it starts as, as JSON; null for its type's zero.</summary>
    public JsonNode? Default;
    /// <summary>Shown in the Inspector and saved with a scene.</summary>
    public bool Exported;
    public string Doc = "";

    internal static Variable Read(JsonElement e) => new()
    {
        Name = GraphFile.Str(e, "name"), Type = GraphFile.Str(e, "type"), Default = GraphFile.Node(e, "default"),
        Exported = e.TryGetProperty("exported", out var x) && x.ValueKind == JsonValueKind.True, Doc = GraphFile.Str(e, "doc"),
    };

    internal void Write(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteString("name", Name);
        w.WriteString("type", Type);
        if (Default != null) GraphFile.WriteNode(w, "default", Default);
        if (Exported) w.WriteBoolean("exported", true);
        if (Doc.Length > 0) w.WriteString("doc", Doc);
        w.WriteEndObject();
    }
}

public readonly record struct Param(string Name, string Type);

public sealed class Function
{
    public string Name = "";
    public FunctionKind Kind = FunctionKind.Function;
    /// <summary>The event a handler handles.</summary>
    public string Event = "";
    /// <summary>What a function of its own takes; a hook's and a handler's come from the API.</summary>
    public List<Param> Params = [];
    /// <summary>What it gives back, as a type's name; empty for nothing.</summary>
    public string Result = "";
    public string Doc = "";
    /// <summary>Its own variables, gone when it returns.</summary>
    public List<Variable> Locals = [];
    public List<Node> Nodes = [];
    public List<Link> Links = [];
    public List<Comment> Comments = [];
    /// <summary>The id the next node is given: one is never given twice.</summary>
    public uint NextId = 1;

    public Node? Node(uint id) => Nodes.Find(n => n.Id == id);

    /// <summary>A node of kind, given the next id.</summary>
    public Node Add(string kind, float x = 0, float y = 0)
    {
        var n = new Node { Id = NextId++, Kind = kind, At = (x, y) };
        Nodes.Add(n);
        return n;
    }

    public void Link(Node from, string fromPin, Node to, string toPin) => Links.Add(new(new(from.Id, fromPin), new(to.Id, toPin)));

    /// <summary>The link feeding an input, if any.</summary>
    public Link? Into(uint node, string pin)
    {
        foreach (var l in Links)
            if (l.To.Node == node && l.To.Pin == pin) return l;
        return null;
    }

    /// <summary>The first link leaving an output, if any.</summary>
    public Link? OutOf(uint node, string pin)
    {
        foreach (var l in Links)
            if (l.From.Node == node && l.From.Pin == pin) return l;
        return null;
    }

    internal static Function Read(JsonElement e)
    {
        var f = new Function
        {
            Name = GraphFile.Str(e, "name"), Event = GraphFile.Str(e, "event"), Result = GraphFile.Str(e, "result"), Doc = GraphFile.Str(e, "doc"),
            Kind = GraphFile.Str(e, "kind") switch { "hook" => FunctionKind.Hook, "handler" => FunctionKind.Handler, _ => FunctionKind.Function },
        };
        foreach (var p in GraphFile.Items(e, "params")) f.Params.Add(new(GraphFile.Str(p, "name"), GraphFile.Str(p, "type")));
        foreach (var l in GraphFile.Items(e, "locals")) f.Locals.Add(Variable.Read(l));
        foreach (var n in GraphFile.Items(e, "nodes")) f.Nodes.Add(Compiler.Node.Read(n));
        foreach (var l in GraphFile.Items(e, "links")) f.Links.Add(new(End.Read(l.GetProperty("from")), End.Read(l.GetProperty("to"))));
        foreach (var c in GraphFile.Items(e, "comments")) f.Comments.Add(Comment.Read(c));
        f.NextId = e.TryGetProperty("next_id", out var id) ? id.GetUInt32() : (f.Nodes.Count == 0 ? 1 : f.Nodes.Max(n => n.Id) + 1);
        return f;
    }

    internal void Write(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteString("name", Name);
        w.WriteString("kind", Kind switch { FunctionKind.Hook => "hook", FunctionKind.Handler => "handler", _ => "function" });
        if (Event.Length > 0) w.WriteString("event", Event);
        if (Params.Count > 0)
        {
            w.WriteStartArray("params");
            foreach (var p in Params)
            {
                w.WriteStartObject();
                w.WriteString("name", p.Name);
                w.WriteString("type", p.Type);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        if (Result.Length > 0) w.WriteString("result", Result);
        if (Doc.Length > 0) w.WriteString("doc", Doc);
        if (Locals.Count > 0)
        {
            w.WriteStartArray("locals");
            foreach (var l in Locals) l.Write(w);
            w.WriteEndArray();
        }
        w.WriteStartArray("nodes");
        foreach (var n in Nodes) n.Write(w);
        w.WriteEndArray();
        w.WriteStartArray("links");
        foreach (var l in Links)
        {
            w.WriteStartObject();
            l.From.Write(w, "from");
            l.To.Write(w, "to");
            w.WriteEndObject();
        }
        w.WriteEndArray();
        if (Comments.Count > 0)
        {
            w.WriteStartArray("comments");
            foreach (var c in Comments) c.Write(w);
            w.WriteEndArray();
        }
        w.WriteNumber("next_id", NextId);
        w.WriteEndObject();
    }
}

public sealed class Node
{
    /// <summary>Its own in its function, never given again.</summary>
    public uint Id;
    /// <summary>What it does: "flow.branch", "math.add", "call".</summary>
    public string Kind = "";
    /// <summary>Where it is on the canvas.</summary>
    public (float X, float Y) At;
    /// <summary>What it names: a variable, a local, an event, a function of the graph's or the engine's, a sequence's count.</summary>
    public string Member = "";
    /// <summary>The type a literal, a conversion, a make or a break is of, or a math node is worked out in.</summary>
    public string Type = "";
    /// <summary>What its inputs no link feeds are given, by pin.</summary>
    public Dictionary<string, JsonNode?> Values = [];

    public Node Set(string pin, JsonNode? value)
    {
        Values[pin] = value;
        return this;
    }

    internal static Node Read(JsonElement e)
    {
        var n = new Node { Id = e.GetProperty("id").GetUInt32(), Kind = GraphFile.Str(e, "kind"), Member = GraphFile.Str(e, "member"), Type = GraphFile.Str(e, "type") };
        if (e.TryGetProperty("at", out var at) && at.ValueKind == JsonValueKind.Array && at.GetArrayLength() == 2)
            n.At = (at[0].GetSingle(), at[1].GetSingle());
        if (e.TryGetProperty("values", out var vs) && vs.ValueKind == JsonValueKind.Object)
            foreach (var p in vs.EnumerateObject()) n.Values[p.Name] = p.Value.ValueKind == JsonValueKind.Null ? null : JsonNode.Parse(p.Value.GetRawText());
        return n;
    }

    internal void Write(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteNumber("id", Id);
        w.WriteString("kind", Kind);
        w.WriteStartArray("at");
        w.WriteNumberValue(At.X);
        w.WriteNumberValue(At.Y);
        w.WriteEndArray();
        if (Member.Length > 0) w.WriteString("member", Member);
        if (Type.Length > 0) w.WriteString("type", Type);
        if (Values.Count > 0)
        {
            w.WriteStartObject("values");
            foreach (var (pin, value) in Values) GraphFile.WriteNode(w, pin, value);
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }
}

/// <summary>From an output pin to an input pin: a run going on, or a value given.</summary>
public readonly record struct Link(End From, End To);

public readonly record struct End(uint Node, string Pin)
{
    internal static End Read(JsonElement e) => new(e.GetProperty("node").GetUInt32(), GraphFile.Str(e, "pin"));

    internal void Write(Utf8JsonWriter w, string name)
    {
        w.WriteStartObject(name);
        w.WriteNumber("node", Node);
        w.WriteString("pin", Pin);
        w.WriteEndObject();
    }
}

/// <summary>A box drawn round nodes, with words in it.</summary>
public sealed class Comment
{
    public (float X, float Y) At, Size;
    public string Text = "";

    internal static Comment Read(JsonElement e)
    {
        var c = new Comment { Text = GraphFile.Str(e, "text") };
        if (e.TryGetProperty("at", out var a)) c.At = (a[0].GetSingle(), a[1].GetSingle());
        if (e.TryGetProperty("size", out var s)) c.Size = (s[0].GetSingle(), s[1].GetSingle());
        return c;
    }

    internal void Write(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteStartArray("at");
        w.WriteNumberValue(At.X);
        w.WriteNumberValue(At.Y);
        w.WriteEndArray();
        w.WriteStartArray("size");
        w.WriteNumberValue(Size.X);
        w.WriteNumberValue(Size.Y);
        w.WriteEndArray();
        w.WriteString("text", Text);
        w.WriteEndObject();
    }
}
