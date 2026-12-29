// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fluxion.Graph.Compiler;

/// <summary>Text that is no graph at all: no JSON, or of another format. What is only wrong in a graph is among
/// <see cref="GraphFile.Faults"/>.</summary>
public sealed class GraphFormatException(string message, Exception? inner = null) : FormatException(message, inner)
{
    /// <summary>Where in the text it is wrong, from 1; nought where it is no single place.</summary>
    public int Line { get; init; }
    public int Column { get; init; }
}

/// <summary>A JSON object of a graph's file, read member by member. What is of another kind than it should be is told as a
/// problem that names the place, "link 3: no "from"", and reads as if it were not there.</summary>
sealed class FileReader
{
    readonly JsonElement element;
    readonly List<Problem> faults;
    /// <summary>What it is in, and what it is called there: put into words only for a fault.</summary>
    readonly FileReader? outer;
    readonly string called;
    readonly int number;

    /// <summary>The function and the node it is a part of, for its faults to be told at.</summary>
    public string Function = "";
    public uint Node;

    public FileReader(JsonElement file, List<Problem> faults) : this(file, faults, null, "", 0) { }

    FileReader(JsonElement element, List<Problem> faults, FileReader? outer, string called, int number)
    {
        (this.element, this.faults, this.outer, this.called, this.number) = (element, faults, outer, called, number);
        if (outer != null) (Function, Node) = (outer.Function, outer.Node);
    }

    public bool IsObject => element.ValueKind == JsonValueKind.Object;

    internal const string OfFunction = "function", OfNode = "node";

    /// <summary>"link 3, "from"": by its number in the list, or its name in the object it is a member of. A function with a name
    /// and a node with a number are said beside the words already.</summary>
    string Place()
    {
        if (outer == null) return "";
        string own = called == OfFunction && Function.Length > 0 || called == OfNode && Node != 0 ? "" : number == 0 ? $"\"{called}\"" : $"{called} {number}";
        string before = outer.Place();
        return before.Length > 0 && own.Length > 0 ? $"{before}, {own}" : before + own;
    }

    public void Wrong(FormattableString what) => faults.Add(Problem.Of(Function, Node, Place() is { Length: > 0 } place ? $"{place}: {what}" : what));

    /// <summary>The members that are of another kind than is read here, and are kept with those nobody knows.</summary>
    HashSet<string>? unread;

    void WrongKind(string name, JsonElement member, FormattableString what)
    {
        Wrong(what);
        if (IsSound(member)) (unread ??= []).Add(name);
    }

    /// <summary>The member, if it is there and not null.</summary>
    bool Has(string name, out JsonElement member) => element.TryGetProperty(name, out member) && member.ValueKind != JsonValueKind.Null;

    /// <summary>A member that must be there: told, and null, if it is not or is of another kind.</summary>
    public uint? NeededNumber(string name) => IsThere(name) ? Number(name) : null;
    public string? NeededText(string name) => IsThere(name) && Has(name, out var e) ? Text(name, e) : null;

    bool IsThere(string name)
    {
        if (Has(name, out _)) return true;
        Wrong($"no \"{name}\"");
        return false;
    }

    /// <summary>A number within a member that is an object, if all of that is as it should be; nothing is told.</summary>
    public uint? NumberIn(string name, string within) =>
        Has(name, out var e) && e.ValueKind == JsonValueKind.Object && e.TryGetProperty(within, out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetUInt32(out uint number) ? number : null;

    public string Text(string name) => Has(name, out var e) ? Text(name, e) ?? "" : "";

    string? Text(string name, JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.String && TryText(e, out string text)) return text;
        WrongKind(name, e, $"\"{name}\" is not text");
        return null;
    }

    /// <summary>JSON can write half of a character, which is no text.</summary>
    static bool TryText(JsonElement e, out string text)
    {
        try
        {
            text = e.GetString()!;
            return true;
        }
        catch (InvalidOperationException)
        {
            text = "";
            return false;
        }
    }

    public bool Truth(string name)
    {
        if (!Has(name, out var e)) return false;
        if (e.ValueKind is JsonValueKind.True or JsonValueKind.False) return e.GetBoolean();
        WrongKind(name, e, $"\"{name}\" is neither true nor false");
        return false;
    }

    public uint? Number(string name)
    {
        if (!Has(name, out var e)) return null;
        if (e.ValueKind == JsonValueKind.Number && e.TryGetUInt32(out uint n)) return n;
        WrongKind(name, e, $"\"{name}\" is not a whole number from 0 to {uint.MaxValue}");
        return null;
    }

    public JsonNode? Json(string name) => Has(name, out var e) ? Json(name, e) : null;

    /// <summary>A member's JSON as it is. One that no program can go through, since a name is twice in it or half a character,
    /// is told.</summary>
    JsonNode? Json(string name, JsonElement e)
    {
        if (IsSound(e)) return NodeOf(e);
        Wrong($"\"{name}\" has a name twice, or half a character");
        return null;
    }

    public JsonObject? Object(string name)
    {
        if (Json(name) is not { } node) return null;
        if (node is JsonObject o) return o;
        WrongKind(name, element.GetProperty(name), $"\"{name}\" is not a JSON object");
        return null;
    }

    static JsonNode? NodeOf(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.Object => JsonObject.Create(e),
        JsonValueKind.Array => JsonArray.Create(e),
        _ => JsonValue.Create(e),
    };

    static bool IsSound(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.String: return TryText(e, out _);
            case JsonValueKind.Array:
                foreach (var item in e.EnumerateArray())
                    if (!IsSound(item)) return false;
                return true;
            case JsonValueKind.Object:
                var names = new HashSet<string>();
                foreach (var (name, value) in Members(e))
                    if (name == null || !names.Add(name) || !IsSound(value)) return false;
                return true;
            default: return true;
        }
    }

    /// <summary>An object's members; the name is null where it is no text.</summary>
    static IEnumerable<(string? Name, JsonElement Value)> Members(JsonElement e)
    {
        foreach (var p in e.EnumerateObject())
        {
            string? name;
            try { name = p.Name; }
            catch (InvalidOperationException) { name = null; }
            yield return (name, p.Value);
        }
    }

    /// <summary>Two numbers, such as a place on the canvas; zeros if the member is not there.</summary>
    public (float X, float Y) Pair(string name)
    {
        if (!Has(name, out var e)) return default;
        if (e.ValueKind == JsonValueKind.Array && e.GetArrayLength() == 2 && e.EnumerateArray().All(x => x.ValueKind == JsonValueKind.Number))
        {
            var (x, y) = (e[0].GetSingle(), e[1].GetSingle());
            if (float.IsFinite(x) && float.IsFinite(y)) return (x, y);
        }
        WrongKind(name, e, $"\"{name}\" is not two numbers");
        return default;
    }

    /// <summary>The object that is a member of this one; null, and told, if there is none.</summary>
    public FileReader? Part(string name)
    {
        if (!IsThere(name) || !Has(name, out var e)) return null;
        if (new FileReader(e, faults, this, name, 0) is { IsObject: true } part) return part;
        Wrong($"\"{name}\" is not a JSON object");
        return null;
    }

    /// <summary>The objects of a list, each called <paramref name="called"/> and its place in it; none if there is no list.</summary>
    public IEnumerable<FileReader> Items(string name, string called)
    {
        if (!Has(name, out var e)) yield break;
        if (e.ValueKind != JsonValueKind.Array)
        {
            WrongKind(name, e, $"\"{name}\" is not a list");
            yield break;
        }
        int count = 0;
        foreach (var item in e.EnumerateArray())
        {
            var reader = new FileReader(item, faults, this, called, ++count);
            if (reader.IsObject) yield return reader;
            else reader.Wrong($"not a JSON object");
        }
    }

    /// <summary>The members of an object, by name; none if it is not there.</summary>
    public IEnumerable<(string Name, JsonNode? Value)> Members(string name)
    {
        if (!Has(name, out var e)) yield break;
        if (e.ValueKind != JsonValueKind.Object)
        {
            WrongKind(name, e, $"\"{name}\" is not a JSON object");
            yield break;
        }
        foreach (var (member, value) in Members(e))
            if (member != null) yield return (member, Json(member, value));
            else Wrong($"\"{name}\" has half a character for a name");
    }

    /// <summary>The members that are none of <paramref name="known"/>, or of another kind than they were read as: a newer editor's,
    /// kept as they are. To be asked for once all the others are read.</summary>
    public Dictionary<string, JsonNode?>? Others(params ReadOnlySpan<string> known)
    {
        Dictionary<string, JsonNode?>? others = null;
        foreach (var p in element.EnumerateObject())
        {
            bool isKnown = false;
            foreach (string name in known) isKnown |= p.NameEquals(name) && unread?.Contains(name) != true;
            if (isKnown) continue;
            try { (others ??= [])[p.Name] = Json(p.Name, p.Value); }
            catch (InvalidOperationException) { Wrong($"half a character for a name"); }
        }
        return others;
    }
}
