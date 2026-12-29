// SPDX-License-Identifier: MIT OR Apache-2.0
// What a kind of node is, as a row of a file says it: its sockets, how it is
// shown and found, and what its code is: a formula, or a writer's.
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fluxion.Graph.Compiler;

/// <summary>What a socket is of.</summary>
public enum SocketType
{
    /// <summary>The type the node works in: that of the first wired input the row's "of" takes.</summary>
    Working,
    /// <summary>No value: the run goes in or on.</summary>
    Run,
    Bool, Int, Long, Float, Double, Text,
    /// <summary>A handle to one of the engine's things.</summary>
    Thing,
    /// <summary>Whatever is wired to it.</summary>
    Any,
    /// <summary>That of what the node names: a variable, a local, a component's or a script's field.</summary>
    Member,
    /// <summary>That of what is in the list the node works in.</summary>
    Item,
    /// <summary>The type set on the node.</summary>
    OwnType,
    /// <summary>What the function the node is in gives; what the function it calls gives; what the event it names brings.</summary>
    OwnResult, Result, Payload,
    /// <summary>One of the engine's, by its name.</summary>
    Named,
}

/// <summary>What there is a socket for each of.</summary>
public enum SocketsFor
{
    Itself,
    /// <summary>The number of ways set on the node; the cases set on it, or the names of its enum; the names in its pattern.</summary>
    Ways, Cases, Names,
    /// <summary>The fields of the node's type; what the function it calls takes; what the function it is in takes.</summary>
    Fields, Parameters, OwnParameters,
}

/// <summary>What the palette offers a node for each of.</summary>
public enum OfferedFor { Itself, Nothing, Variables, Locals, Values, Conversions, Records, Functions, ScriptFields, ScriptFieldsToSet, Fields, FieldsToSet, Components, GraphFunctions, Messages, Sends, Events }

public sealed record NodeSocket(string Name, SocketType Type)
{
    /// <summary>The engine's type, for <see cref="SocketType.Named"/>.</summary>
    public string TypeName { get; init; } = "";
    /// <summary>What it is called on the canvas, "{member}", "{field}" and "{type}" standing for what the node names. Its name is
    /// what files call it.</summary>
    public string Title { get; init; } = TitleOf(Name, Type);
    public SocketsFor Each { get; init; }
    /// <summary>A way that comes back to the node, which goes it again or leaves it: a loop's body.</summary>
    public bool Loops { get; init; }
    /// <summary>A run that comes in by it goes no further: it starts the node over.</summary>
    public bool Ends { get; init; }
    /// <summary>The thing the graph is on, unless something is wired to it.</summary>
    public bool IsSelf { get; init; }
    /// <summary>Not there when there is nothing it could be of: a call's result, for a function that gives nothing.</summary>
    public bool IsOptional { get; init; }
    /// <summary>What it is while nothing is wired to it or set on it.</summary>
    public JsonNode? Default { get; init; }
    public string Doc { get; init; } = "";

    static string TitleOf(string name, SocketType type) => (name, type) switch
    {
        ("in", SocketType.Run) => "Go",
        ("then", SocketType.Run) => "Done",
        _ => Catalog.InWords(name),
    };
}

/// <summary>Something else that is set on a node, for an editor to ask for. "ways" is a number from 1 to 16 kept as the node's
/// member; "cases", a list of names, texts or numbers, and "pattern", a text, are kept among its values.</summary>
public readonly record struct NodeSetting(string Name, string Type, string Doc);

/// <summary>A kind of node.</summary>
public sealed record NodeKind(string Kind)
{
    /// <summary>What it is called, "{member}" and "{type}" standing for what a node names.</summary>
    public string Title { get; init; } = "";
    /// <summary>What it is drawn as, with nothing else; "" for a node with a header.</summary>
    public string Symbol { get; init; } = "";
    /// <summary>Where the palette lists it, and which colour its header has.</summary>
    public string Group { get; init; } = "Other";
    public string Colour { get; init; } = "Other";
    public string Icon { get; init; } = "";
    /// <summary>What else it is searched by.</summary>
    public string Words { get; init; } = "";
    /// <summary>One of those a graph begins with, for the top of the palette.</summary>
    public bool Common { get; init; }
    public string Doc { get; init; } = "";
    public OfferedFor For { get; init; }
    /// <summary>What it may work in: "number", "whole", "float", "vector", "bool", "enum", "text", "thing", "list", "any"; empty for one
    /// that works in no type of its inputs'.</summary>
    public IReadOnlyList<string> Of { get; init; } = [];
    public IReadOnlyList<NodeSocket> In { get; init; } = [];
    public IReadOnlyList<NodeSocket> Out { get; init; } = [];
    public IReadOnlyList<NodeSetting> Settings { get; init; } = [];
    /// <summary>Whether it is of use inside of a loop only.</summary>
    public bool IsForLoops { get; init; }
    /// <summary>Whether a call may come to wait at it.</summary>
    public bool Waits { get; init; }
    /// <summary>Whether it runs; one that does not is worked out where its value is wanted.</summary>
    public bool Runs { get; init; }
    /// <summary>The name of the <see cref="INodeWriter"/> that writes its code; "compiler" for one the compiler has itself, ""
    /// for one with a formula.</summary>
    public string Writer { get; init; } = "";
    internal Formula? Formula { get; init; }
    /// <summary>The inputs that are of the type it works in.</summary>
    internal IReadOnlyList<NodeSocket> Working { get; init; } = [];

    public const string OfCompiler = "compiler";

    static readonly Dictionary<string, SocketType> Types = new()
    {
        [""] = SocketType.Working, ["run"] = SocketType.Run, ["bool"] = SocketType.Bool, ["int"] = SocketType.Int, ["long"] = SocketType.Long,
        ["float"] = SocketType.Float, ["double"] = SocketType.Double, ["text"] = SocketType.Text, ["thing"] = SocketType.Thing, ["any"] = SocketType.Any,
        ["member"] = SocketType.Member, ["item"] = SocketType.Item, ["own type"] = SocketType.OwnType, ["own result"] = SocketType.OwnResult, ["result"] = SocketType.Result,
        ["payload"] = SocketType.Payload,
    };
    static readonly string[] Classes = ["number", "whole", "float", "vector", "bool", "enum", "text", "thing", "list", "any"];
    static readonly string[] SettingTypes = ["ways", "cases", "pattern"];

    /// <summary>A row of a file. What is wrong with it is a <see cref="FormatException"/> that names the kind.</summary>
    public static NodeKind Read(JsonElement row)
    {
        string kind = row.ValueKind == JsonValueKind.Object ? GraphFile.Str(row, "kind") : "";
        if (kind.Length == 0) throw new FormatException("a node without a kind");
        try { return Read(kind, row); }
        catch (Exception e) when (e is FormatException or InvalidOperationException) { throw new FormatException($"the node {kind}: {e.Message}", e); }
    }

    static NodeKind Read(string kind, JsonElement row)
    {
        Only(row, "kind", "title", "symbol", "group", "colour", "icon", "words", "common", "doc", "for", "of", "in", "out", "settings", "is", "writer", "waits", "in_loop");
        string group = GraphFile.Str(row, "group"), formula = GraphFile.Str(row, "is"), writer = GraphFile.Str(row, "writer"), colour = GraphFile.Str(row, "colour");
        if (group.Length == 0) group = "Other";
        if (formula.Length > 0 == writer.Length > 0) throw new FormatException("it is either a formula, \"is\", or code by a \"writer\"");
        var of = Strings(row, "of");
        if (of.FirstOrDefault(name => !Classes.Contains(name)) is { } odd) throw new FormatException($"it cannot be \"of\" {odd}, only of {string.Join(", ", Classes)}");
        var inputs = Sockets(row, "in");
        var outputs = Sockets(row, "out");
        bool goesIn = inputs.Any(s => s.Type == SocketType.Run), goesOn = outputs.Any(s => s.Type == SocketType.Run);
        if (goesOn && !goesIn && kind != "entry") throw new FormatException("the run goes on from it, but not in");
        var working = inputs.Where(s => s.Type == SocketType.Working && s.Each == SocketsFor.Itself).ToList();
        if (of.Count > 0 != working.Count > 0) throw new FormatException(of.Count > 0 ? "\"of\" types no input has" : $"the input \"{working[0].Name}\" has no type, and the node no \"of\"");
        if (!of.Contains("list") && inputs.Concat(outputs).Any(s => s.Type == SocketType.Item)) throw new FormatException("the \"item\" of a list, but it is not \"of\" one");
        if (of.Count == 0 && outputs.Any(s => s.Type == SocketType.Working && s.Each == SocketsFor.Itself)) throw new FormatException("an output without a type");
        return new(kind)
        {
            Title = GraphFile.Str(row, "title"), Symbol = GraphFile.Str(row, "symbol"), Group = group, Colour = colour.Length > 0 ? colour : group,
            Icon = GraphFile.Str(row, "icon"), Words = GraphFile.Str(row, "words"), Common = Is(row, "common"), Doc = GraphFile.Str(row, "doc"),
            For = Word<OfferedFor>(row, "for"), Of = of, In = inputs, Out = outputs, Waits = Is(row, "waits"), IsForLoops = Is(row, "in_loop"), Runs = goesIn || goesOn, Writer = writer, Working = working,
            Settings = [.. GraphFile.Items(row, "settings").Select(Setting)],
            Formula = formula.Length > 0 ? FormulaOf(formula, inputs, outputs) : null,
        };
    }

    static NodeSetting Setting(JsonElement e)
    {
        Only(e, "name", "type", "doc");
        var setting = new NodeSetting(GraphFile.Str(e, "name"), GraphFile.Str(e, "type"), GraphFile.Str(e, "doc"));
        return SettingTypes.Contains(setting.Type) ? setting : throw new FormatException($"a setting of the type \"{setting.Type}\", which is none of {string.Join(", ", SettingTypes)}");
    }

    static Formula FormulaOf(string text, List<NodeSocket> inputs, List<NodeSocket> outputs)
    {
        if (inputs.Concat(outputs).Any(s => s.Each != SocketsFor.Itself || s.Type == SocketType.Any)) throw new FormatException("a formula wants sockets with names and types");
        if (outputs.Count(s => s.Type != SocketType.Run) != 1) throw new FormatException("a formula gives one value, for one output");
        if (outputs.Any(s => s.Type == SocketType.Run && s.Name != "then")) throw new FormatException("a formula goes on by \"then\" only");
        return new(text, inputs.Where(s => s.Type != SocketType.Run).Select(s => s.Name));
    }

    static List<NodeSocket> Sockets(JsonElement row, string side)
    {
        var all = new List<NodeSocket>();
        foreach (var e in GraphFile.Items(row, side))
        {
            Only(e, "name", "type", "title", "each", "loops", "ends", "self", "optional", "default", "doc");
            string type = GraphFile.Str(e, "type"), name = GraphFile.Str(e, "name");
            var each = e.TryGetProperty("each", out _) ? Word<SocketsFor>(e, "each") : SocketsFor.Itself;
            if (name.Length > 0 == (each != SocketsFor.Itself)) throw new FormatException("a socket has a name, or is there for \"each\" of something");
            if (name.Length > 0 && all.Exists(s => s.Name == name)) throw new FormatException($"two sockets called {name}");
            if (Is(e, "ends") && (side != "in" || type != "run")) throw new FormatException($"{name} \"ends\" a run, but none comes in by it");
            bool isKnown = Types.TryGetValue(type, out var known);
            var socket = new NodeSocket(name, isKnown ? known : SocketType.Named);
            all.Add(socket with
            {
                Title = GraphFile.Str(e, "title") is { Length: > 0 } title ? title : socket.Title,
                TypeName = isKnown ? "" : type, Each = each, Loops = Is(e, "loops"), Ends = Is(e, "ends"), IsSelf = Is(e, "self"), IsOptional = Is(e, "optional"), Doc = GraphFile.Str(e, "doc"),
                Default = e.TryGetProperty("default", out var set) ? JsonNode.Parse(set.GetRawText()) : null,
            });
        }
        return all;
    }

    /// <summary>The texts of a list. None are one and the same list, so that records that hold it are the same.</summary>
    internal static IReadOnlyList<string> Strings(JsonElement e, string name) =>
        GraphFile.Items(e, name).Select(x => x.GetString() ?? "").ToArray() is { Length: > 0 } texts ? texts : [];

    internal static bool Is(JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;

    /// <summary>One of an enum's names, written as words: "own parameters".</summary>
    static T Word<T>(JsonElement e, string name) where T : struct, Enum
    {
        string word = GraphFile.Str(e, name);
        if (word.Length == 0) return default;
        return Enum.TryParse(word.Replace(" ", ""), true, out T value) && !char.IsAsciiDigit(word[0]) ? value : throw new FormatException($"\"{name}\" cannot be \"{word}\"");
    }

    static void Only(JsonElement e, params ReadOnlySpan<string> names)
    {
        foreach (var p in e.EnumerateObject())
            if (!names.Contains(p.Name)) throw new FormatException($"\"{p.Name}\", which it cannot have");
    }
}
