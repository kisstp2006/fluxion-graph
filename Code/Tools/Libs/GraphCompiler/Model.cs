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
    /// <summary>What it tells whoever listens to a thing that it is on.</summary>
    public List<Message> Messages = [];
    public List<Function> Functions = [];
    /// <summary>What could not be read of the file it is out of, at its node or its function. The rest was read, and
    /// <see cref="GraphCompiler.Compile"/> tells these before what it finds itself.</summary>
    public IReadOnlyList<Problem> Faults = [];
    /// <summary>What the file says that this version does not know, by name: written back as it was.</summary>
    public Dictionary<string, JsonNode?>? Others;

    public Function? Function(string name) => Functions.Find(f => f.Name == name);
    public Variable? Variable(string name) => Variables.Find(v => v.Name == name);
    public Message? Message(string name) => Messages.Find(m => m.Name == name);

    /// <summary>A graph out of its file's text. Text that is none throws a <see cref="GraphFormatException"/> and nothing
    /// else; what is only wrong in a graph is among its <see cref="Faults"/>.</summary>
    public static GraphFile Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            // A copy, for the values of nodes and variables stay parts of it.
            return Read(document.RootElement.Clone());
        }
        catch (JsonException e) { throw new GraphFormatException("not a graph: " + e.Message, e) { Line = (int)(e.LineNumber ?? 0) + 1, Column = (int)(e.BytePositionInLine ?? 0) + 1 }; }
        // Text with half a character in it.
        catch (ArgumentException e) { throw new GraphFormatException("not a graph: " + e.Message, e); }
    }

    static GraphFile Read(JsonElement file)
    {
        var faults = new List<Problem>();
        var root = new FileReader(file, faults);
        if (!root.IsObject) throw new GraphFormatException("not a graph: no JSON object");
        uint version = root.Number("fluxion_graph") ?? throw new GraphFormatException("not a graph: no \"fluxion_graph\"");
        if (version != Version) throw new GraphFormatException($"a graph of format {version}; this reads {Version}");
        return new GraphFile
        {
            Name = root.Text("name"), Doc = root.Text("doc"),
            Variables = [.. root.Items("variables", "variable").Select(Compiler.Variable.Read)],
            Messages = [.. root.Items("messages", "message").Select(Compiler.Message.Read)],
            Functions = [.. root.Items("functions", FileReader.OfFunction).Select(Compiler.Function.Read)],
            Others = root.Others("fluxion_graph", "name", "doc", "variables", "messages", "functions"),
            Faults = faults,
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
            WriteList(w, "messages", Messages, (message, to) => message.Write(to));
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

    /// <summary>A list that is only written when something is in it.</summary>
    internal static void WriteList<T>(Utf8JsonWriter w, string name, List<T> items, Action<T, Utf8JsonWriter> write)
    {
        if (items.Count == 0) return;
        w.WriteStartArray(name);
        foreach (var item in items) write(item, w);
        w.WriteEndArray();
    }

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
    /// <summary>How it is shown and what it may be, in the words C# has for its fields: {"range": [0.1, 5], "unit": "s"}.</summary>
    public JsonObject? Hints;
    public string Doc = "";
    /// <summary>What the file says that this version does not know, by name: written back as it was.</summary>
    public Dictionary<string, JsonNode?>? Others;

    internal static Variable Read(FileReader r) => new()
    {
        Name = r.Text("name"), Type = r.Text("type"), Default = r.Json("default"), Exported = r.Truth("exported"), Hints = r.Object("hints"), Doc = r.Text("doc"),
        Others = r.Others("name", "type", "default", "exported", "hints", "doc"),
    };

    internal void Write(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteString("name", Name);
        w.WriteString("type", Type);
        if (Default != null) GraphFile.WriteNode(w, "default", Default);
        if (Exported) w.WriteBoolean("exported", true);
        if (Hints != null) GraphFile.WriteNode(w, "hints", Hints);
        if (Doc.Length > 0) w.WriteString("doc", Doc);
        GraphFile.WriteOthers(w, Others);
        w.WriteEndObject();
    }
}

/// <summary>What a function of the graph's own takes, or a message brings; <see cref="Default"/> is what a call that leaves it
/// unset gives.</summary>
public readonly record struct Param(string Name, string Type, JsonNode? Default = null)
{
    /// <summary>What the file says that this version does not know, by name: written back as it was.</summary>
    public Dictionary<string, JsonNode?>? Others { get; init; }

    internal static Param Read(FileReader r) => new(r.Text("name"), r.Text("type"), r.Json("default")) { Others = r.Others("name", "type", "default") };

    internal void Write(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteString("name", Name);
        w.WriteString("type", Type);
        if (Default != null) GraphFile.WriteNode(w, "default", Default);
        GraphFile.WriteOthers(w, Others);
        w.WriteEndObject();
    }
}

/// <summary>A message of the graph's own, which connections and C# can listen to: its name, and what comes with it.</summary>
public sealed class Message
{
    public string Name = "";
    public List<Param> Params = [];
    public string Doc = "";
    /// <summary>What the file says that this version does not know, by name: written back as it was.</summary>
    public Dictionary<string, JsonNode?>? Others;

    internal static Message Read(FileReader r) => new()
    {
        Name = r.Text("name"), Params = [.. r.Items("params", "parameter").Select(Param.Read)], Doc = r.Text("doc"), Others = r.Others("name", "params", "doc"),
    };

    internal void Write(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteString("name", Name);
        GraphFile.WriteList(w, "params", Params, (param, to) => param.Write(to));
        if (Doc.Length > 0) w.WriteString("doc", Doc);
        GraphFile.WriteOthers(w, Others);
        w.WriteEndObject();
    }
}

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
    /// <summary>Connections and C# may call it.</summary>
    public bool Connectable;
    /// <summary>Its own variables, gone when it returns.</summary>
    public List<Variable> Locals = [];
    public List<Node> Nodes = [];
    public List<Link> Links = [];
    public List<Comment> Comments = [];
    /// <summary>What the file says that this version does not know, by name: written back as it was.</summary>
    public Dictionary<string, JsonNode?>? Others;
    /// <summary>The same of its links.</summary>
    Dictionary<Link, Dictionary<string, JsonNode?>>? linkOthers;
    /// <summary>What the file calls its kind, where that is none this version knows.</summary>
    string unknownKind = "";

    public Node? Node(uint id)
    {
        foreach (var n in Nodes)
            if (n.Id == id) return n;
        return null;
    }

    /// <summary>A number for a new node, one that no node has. It is any number, not the next one: in two branches of a project
    /// new nodes hardly ever get the same.</summary>
    public uint NewId()
    {
        while (true)
        {
            uint id = (uint)Random.Shared.Next(1, int.MaxValue);
            if (Node(id) == null) return id;
        }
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
        string name = r.Text("name"), kind = r.Text("kind");
        r.Function = name;
        var f = new Function
        {
            Name = name, Event = r.Text("event"), Result = r.Text("result"), Doc = r.Text("doc"), Connectable = r.Truth("connectable"),
            Kind = kind switch { "hook" => FunctionKind.Hook, "handler" => FunctionKind.Handler, _ => FunctionKind.Function },
            Params = [.. r.Items("params", "parameter").Select(Param.Read)],
            Locals = [.. r.Items("locals", "local").Select(Variable.Read)],
            Nodes = [.. r.Items("nodes", FileReader.OfNode).Select(Compiler.Node.Read)],
            Comments = [.. r.Items("comments", "comment").Select(Comment.Read)],
            // The number the next node was to get: files had it, and nobody needs it.
            Others = r.Others("name", "kind", "event", "result", "doc", "connectable", "params", "locals", "nodes", "links", "comments", "next_id"),
        };
        if (kind is not ("hook" or "handler" or "function" or ""))
        {
            f.unknownKind = kind;
            r.Wrong($"a function of a kind this version does not know: {kind}");
        }
        foreach (var l in r.Items("links", "link")) f.ReadLink(l);
        return f;
    }

    /// <summary>A link, if both its ends can be read: one that cannot is told at the node of the other end.</summary>
    void ReadLink(FileReader r)
    {
        uint? from = End.NodeOf(r, "from"), to = End.NodeOf(r, "to");
        r.Node = to ?? from ?? 0;
        var (start, end) = (End.Read(r.Part("from")), End.Read(r.Part("to")));
        if (start is not { } a || end is not { } b) return;
        var link = new Link(a, b);
        Links.Add(link);
        if (r.Others("from", "to") is { } others) (linkOthers ??= [])[link] = others;
    }

    internal void Write(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteString("name", Name);
        w.WriteString("kind", Kind switch { FunctionKind.Hook => "hook", FunctionKind.Handler => "handler", _ => unknownKind.Length > 0 ? unknownKind : "function" });
        if (Connectable) w.WriteBoolean("connectable", true);
        if (Event.Length > 0) w.WriteString("event", Event);
        GraphFile.WriteList(w, "params", Params, (param, to) => param.Write(to));
        if (Result.Length > 0) w.WriteString("result", Result);
        if (Doc.Length > 0) w.WriteString("doc", Doc);
        GraphFile.WriteList(w, "locals", Locals, (local, to) => local.Write(to));
        w.WriteStartArray("nodes");
        foreach (var n in Nodes) n.Write(w);
        w.WriteEndArray();
        w.WriteStartArray("links");
        foreach (var l in Links)
        {
            w.WriteStartObject();
            l.From.Write(w, "from");
            l.To.Write(w, "to");
            GraphFile.WriteOthers(w, linkOthers?.GetValueOrDefault(l));
            w.WriteEndObject();
        }
        w.WriteEndArray();
        GraphFile.WriteList(w, "comments", Comments, (comment, to) => comment.Write(to));
        GraphFile.WriteOthers(w, Others);
        w.WriteEndObject();
    }
}

public sealed class Node
{
    /// <summary>Its own in its function: <see cref="Function.NewId"/> gives one.</summary>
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
        // One without a number has nought, which the compiler tells of.
        r.Node = r.Number("id") ?? 0;
        var n = new Node
        {
            Id = r.Node, Kind = r.Text("kind"), At = r.Pair("at"), Member = r.Text("member"), Type = r.Text("type"),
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
    /// <summary>The few pins of a node differ in length or in how they begin.</summary>
    public override int GetHashCode() => (int)Node * 1009 + 31 * Pin.Length + (Pin.Length > 0 ? Pin[0] : 0);

    /// <summary>The number of the node an end of a link names, if it names one: for its faults to be told there.</summary>
    internal static uint? NodeOf(FileReader link, string name) => link.NumberIn(name, "node");

    internal static End? Read(FileReader? r)
    {
        var (node, pin) = (r?.NeededNumber("node"), r?.NeededText("pin"));
        return node is { } id && pin != null ? new(id, pin) : null;
    }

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
    /// <summary>What colour it is, by the name of a family of nodes, as "call"; "" for the usual one.</summary>
    public string Color = "";
    /// <summary>What the file says that this version does not know, by name: written back as it was.</summary>
    public Dictionary<string, JsonNode?>? Others;

    internal static Comment Read(FileReader r) =>
        new() { At = r.Pair("at"), Size = r.Pair("size"), Text = r.Text("text"), Color = r.Text("color"), Others = r.Others("at", "size", "text", "color") };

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
        if (Color.Length > 0) w.WriteString("color", Color);
        GraphFile.WriteOthers(w, Others);
        w.WriteEndObject();
    }
}
