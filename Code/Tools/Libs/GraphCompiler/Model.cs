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
    /// <summary>What the file says that this version does not know, by name: written back as it was.</summary>
    public Dictionary<string, JsonNode?>? Others;

    public Function? Function(string name) => Functions.Find(f => f.Name == name);
    public Variable? Variable(string name) => Variables.Find(v => v.Name == name);

    /// <summary>A graph out of its file's text. Text that is no JSON throws a <see cref="JsonException"/>, and what is
    /// wrong in the JSON a <see cref="FormatException"/> that says where.</summary>
    public static GraphFile Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        try { return Read(doc.RootElement); }
        catch (InvalidOperationException e) { throw new FormatException($"not a graph: {e.Message}", e); }   // Text with half a character in it.
    }

    static GraphFile Read(JsonElement file)
    {
        var root = new FileReader(file);
        uint version = root.Number("fluxion_graph") ?? throw new FormatException("not a graph: no \"fluxion_graph\"");
        if (version != Version) throw new FormatException($"a graph of format {version}; this reads {Version}");
        return new GraphFile
        {
            Name = root.Text("name"), Doc = root.Text("doc"),
            Variables = [.. root.Items("variables", "variable").Select(Compiler.Variable.Read)],
            Functions = [.. root.Items("functions", "function").Select(Compiler.Function.Read)],
            Others = root.Others("fluxion_graph", "name", "doc", "variables", "functions"),
        };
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
            WriteOthers(w, Others);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    internal static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()! : "";

    internal static IEnumerable<JsonElement> Items(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Array ? p.EnumerateArray() : [];

    internal static void WriteOthers(Utf8JsonWriter w, Dictionary<string, JsonNode?>? others)
    {
        foreach (var (name, value) in others ?? []) WriteNode(w, name, value);
    }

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
    /// <summary>What the file says that this version does not know, by name: written back as it was.</summary>
    public Dictionary<string, JsonNode?>? Others;

    internal static Variable Read(FileReader r) => new()
    {
        Name = r.Text("name"), Type = r.Text("type"), Default = r.Json("default"), Exported = r.Truth("exported"), Doc = r.Text("doc"),
        Others = r.Others("name", "type", "default", "exported", "doc"),
    };

    internal void Write(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteString("name", Name);
        w.WriteString("type", Type);
        if (Default != null) GraphFile.WriteNode(w, "default", Default);
        if (Exported) w.WriteBoolean("exported", true);
        if (Doc.Length > 0) w.WriteString("doc", Doc);
        GraphFile.WriteOthers(w, Others);
        w.WriteEndObject();
    }
}

/// <summary>What a function of the graph's own takes; <see cref="Default"/> is what a call that leaves it unset gives.</summary>
public readonly record struct Param(string Name, string Type, JsonNode? Default = null);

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
    /// <summary>The id the next node is given, if no node has it: see <see cref="NewId"/>.</summary>
    public uint NextId = 1;
    /// <summary>What the file says that this version does not know, by name: written back as it was.</summary>
    public Dictionary<string, JsonNode?>? Others;

    public Node? Node(uint id)
    {
        foreach (var n in Nodes)
            if (n.Id == id) return n;
        return null;
    }

    /// <summary>A number for a new node, one that no node has.</summary>
    public uint NewId()
    {
        uint id = NextId == 0 || Node(NextId) != null ? Unused() : NextId;
        NextId = unchecked(id + 1);   // Past the last there is comes nought, which none may have.
        return id;
    }

    /// <summary>A node of kind, given a new id.</summary>
    public Node Add(string kind, float x = 0, float y = 0)
    {
        var n = new Node { Id = NewId(), Kind = kind, At = (x, y) };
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

    internal static Function Read(FileReader r)
    {
        string kind = r.Text("kind");
        var f = new Function
        {
            Name = r.Text("name"), Event = r.Text("event"), Result = r.Text("result"), Doc = r.Text("doc"),
            Kind = kind switch
            {
                "hook" => FunctionKind.Hook,
                "handler" => FunctionKind.Handler,
                "function" or "" => FunctionKind.Function,
                _ => throw new FormatException($"function {r.Text("name")}: of a kind this version does not know: {kind}"),
            },
            Params = [.. r.Items("params", "parameter").Select(p => new Param(p.Text("name"), p.Text("type"), p.Json("default")))],
            Locals = [.. r.Items("locals", "local").Select(Variable.Read)],
            Nodes = [.. r.Items("nodes", "node").Select(Compiler.Node.Read)],
            Links = [.. r.Items("links", "link").Select(l => new Link(End.Read(l.Part("from")), End.Read(l.Part("to"))))],
            Comments = [.. r.Items("comments", "comment").Select(Comment.Read)],
            Others = r.Others("name", "kind", "event", "result", "doc", "params", "locals", "nodes", "links", "comments", "next_id"),
        };
        f.NextId = Math.Max(r.Number("next_id") ?? 1, f.Unused());
        return f;
    }

    /// <summary>A number no node has: one above the highest, or the first that is free if the highest is the last there is.</summary>
    uint Unused()
    {
        uint highest = Nodes.Count == 0 ? 0 : Nodes.Max(n => n.Id);
        if (highest < uint.MaxValue) return highest + 1;
        var taken = Nodes.Select(n => n.Id).ToHashSet();
        uint free = 1;
        while (taken.Contains(free)) free++;
        return free;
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
                if (p.Default != null) GraphFile.WriteNode(w, "default", p.Default);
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
        GraphFile.WriteOthers(w, Others);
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
    /// <summary>What the file says that this version does not know, by name: written back as it was.</summary>
    public Dictionary<string, JsonNode?>? Others;

    public Node Set(string pin, JsonNode? value)
    {
        Values[pin] = value;
        return this;
    }

    internal static Node Read(FileReader r)
    {
        var n = new Node
        {
            Id = r.NeededNumber("id"), Kind = r.NeededText("kind"), At = r.Pair("at"), Member = r.Text("member"), Type = r.Text("type"),
            Others = r.Others("id", "kind", "at", "member", "type", "values"),
        };
        foreach (var (pin, value) in r.Members("values")) n.Values[pin] = value;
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
        GraphFile.WriteOthers(w, Others);
        w.WriteEndObject();
    }
}

/// <summary>From an output pin to an input pin: a run going on, or a value given.</summary>
public readonly record struct Link(End From, End To);

public readonly record struct End(uint Node, string Pin)
{
    internal static End Read(FileReader r) => new(r.NeededNumber("node"), r.NeededText("pin"));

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
    /// <summary>What the file says that this version does not know, by name: written back as it was.</summary>
    public Dictionary<string, JsonNode?>? Others;

    internal static Comment Read(FileReader r) =>
        new() { At = r.Pair("at"), Size = r.Pair("size"), Text = r.Text("text"), Others = r.Others("at", "size", "text") };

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
        GraphFile.WriteOthers(w, Others);
        w.WriteEndObject();
    }
}
