// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fluxion.Graph.Compiler;

/// <summary>A JSON object of a graph's file, read member by member. What is missing or of another kind is said by a
/// <see cref="FormatException"/> that names the place: "function update, link 3: no "from"".</summary>
sealed class FileReader
{
    readonly JsonElement element;
    /// <summary>What it is in, and what it is called there: put into words only for an error.</summary>
    readonly FileReader? outer;
    readonly string called;
    readonly int number;

    public FileReader(JsonElement file) : this(file, null, "", 0) { }

    FileReader(JsonElement element, FileReader? outer, string called, int number)
    {
        (this.element, this.outer, this.called, this.number) = (element, outer, called, number);
        if (element.ValueKind != JsonValueKind.Object) throw Wrong("not a JSON object");
    }

    /// <summary>"function update, link 3": by its name where it has one, else by its number in the list.</summary>
    string Place()
    {
        if (outer == null) return "";
        string own = number == 0 ? $"\"{called}\""
            : element.ValueKind == JsonValueKind.Object && element.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String ? $"{called} {name.GetString()}"
            : $"{called} {number}";
        return outer.Place() is { Length: > 0 } before ? $"{before}, {own}" : own;
    }

    FormatException Wrong(string what) => new(Place() is { Length: > 0 } place ? $"{place}: {what}" : what);

    /// <summary>The member, if it is there and not null.</summary>
    bool Has(string name, out JsonElement member) => element.TryGetProperty(name, out member) && member.ValueKind != JsonValueKind.Null;

    public string Text(string name) =>
        !Has(name, out var e) ? "" : e.ValueKind == JsonValueKind.String ? e.GetString()! : throw Wrong($"\"{name}\" is not text");

    public bool Truth(string name) =>
        Has(name, out var e) && (e.ValueKind is JsonValueKind.True or JsonValueKind.False ? e.GetBoolean() : throw Wrong($"\"{name}\" is neither true nor false"));

    public uint? Number(string name) =>
        !Has(name, out var e) ? null
        : e.ValueKind == JsonValueKind.Number && e.TryGetUInt32(out uint n) ? n : throw Wrong($"\"{name}\" is not a whole number from 0 to {uint.MaxValue}");

    public uint NeededNumber(string name) => Number(name) ?? throw Wrong($"no \"{name}\"");
    public string NeededText(string name) => Has(name, out _) ? Text(name) : throw Wrong($"no \"{name}\"");

    public JsonNode? Json(string name) => Has(name, out var e) ? JsonNode.Parse(e.GetRawText()) : null;

    /// <summary>Two numbers, such as a place on the canvas; zeros if the member is not there.</summary>
    public (float X, float Y) Pair(string name)
    {
        if (!Has(name, out var e)) return default;
        if (e.ValueKind == JsonValueKind.Array && e.GetArrayLength() == 2 && e.EnumerateArray().All(x => x.ValueKind == JsonValueKind.Number))
        {
            var (x, y) = (e[0].GetSingle(), e[1].GetSingle());
            if (float.IsFinite(x) && float.IsFinite(y)) return (x, y);
        }
        throw Wrong($"\"{name}\" is not two numbers");
    }

    /// <summary>The object that is a member of this one.</summary>
    public FileReader Part(string name) => Has(name, out var e) ? new(e, this, name, 0) : throw Wrong($"no \"{name}\"");

    /// <summary>The objects of a list, each called <paramref name="called"/> and its place in it; none if there is no list.</summary>
    public IEnumerable<FileReader> Items(string name, string called)
    {
        if (!Has(name, out var e)) yield break;
        if (e.ValueKind != JsonValueKind.Array) throw Wrong($"\"{name}\" is not a list");
        int count = 0;
        foreach (var item in e.EnumerateArray()) yield return new(item, this, called, ++count);
    }

    /// <summary>The members of an object, by name; none if it is not there.</summary>
    public IEnumerable<(string Name, JsonNode? Value)> Members(string name)
    {
        if (!Has(name, out var e)) return [];
        if (e.ValueKind != JsonValueKind.Object) throw Wrong($"\"{name}\" is not a JSON object");
        return e.EnumerateObject().Select(p => (p.Name, p.Value.ValueKind == JsonValueKind.Null ? null : JsonNode.Parse(p.Value.GetRawText())));
    }

    /// <summary>The members that are none of <paramref name="known"/>: a newer editor's, kept as they are.</summary>
    public Dictionary<string, JsonNode?>? Others(params ReadOnlySpan<string> known)
    {
        Dictionary<string, JsonNode?>? others = null;
        foreach (var p in element.EnumerateObject())
        {
            bool isKnown = false;
            foreach (string name in known) isKnown |= p.NameEquals(name);
            if (!isKnown) (others ??= [])[p.Name] = p.Value.ValueKind == JsonValueKind.Null ? null : JsonNode.Parse(p.Value.GetRawText());
        }
        return others;
    }
}
