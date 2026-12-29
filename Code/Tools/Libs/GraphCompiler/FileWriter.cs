// SPDX-License-Identifier: MIT OR Apache-2.0
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fluxion.Graph.Compiler;

/// <summary>A JSON object of a graph's file as it is written: what this version knows of it, and at its end what else it was read
/// with. Among that is what was of another kind than this version reads: it stays as it was until it is given a value
/// here.</summary>
readonly struct FileWriter : IDisposable
{
    readonly Utf8JsonWriter to;
    readonly Dictionary<string, JsonNode?>? others;
    readonly HashSet<string> written = [];

    public FileWriter(Utf8JsonWriter to, Dictionary<string, JsonNode?>? others)
    {
        (this.to, this.others) = (to, others);
        to.WriteStartObject();
    }

    /// <summary>Whether to write a member: one that has a value, and one that is always there unless it was read as something
    /// else.</summary>
    bool Begins(string name, bool hasValue, bool isAlways = false)
    {
        if (!hasValue && !(isAlways && others?.ContainsKey(name) != true)) return false;
        written.Add(name);
        to.WritePropertyName(name);
        return true;
    }

    public void Text(string name, string value, bool isAlways = false)
    {
        if (Begins(name, value.Length > 0, isAlways)) to.WriteStringValue(value);
    }

    public void Number(string name, uint value)
    {
        if (Begins(name, value != 0, isAlways: true)) to.WriteNumberValue(value);
    }

    public void Truth(string name, bool value)
    {
        if (Begins(name, value)) to.WriteBooleanValue(true);
    }

    public void Pair(string name, (float X, float Y) value)
    {
        if (!Begins(name, value != default, isAlways: true)) return;
        to.WriteStartArray();
        to.WriteNumberValue(value.X);
        to.WriteNumberValue(value.Y);
        to.WriteEndArray();
    }

    public void Json(string name, JsonNode? value)
    {
        if (Begins(name, value != null)) value!.WriteTo(to);
    }

    public void List<T>(string name, List<T> items, Action<T, Utf8JsonWriter> write, bool isAlways = false)
    {
        if (!Begins(name, items.Count > 0, isAlways)) return;
        to.WriteStartArray();
        foreach (var item in items) write(item, to);
        to.WriteEndArray();
    }

    public void Members(string name, Dictionary<string, JsonNode?> values)
    {
        if (!Begins(name, values.Count > 0)) return;
        to.WriteStartObject();
        foreach (var (member, value) in values) Member(member, value);
        to.WriteEndObject();
    }

    void Member(string name, JsonNode? value)
    {
        to.WritePropertyName(name);
        if (value == null) to.WriteNullValue();
        else value.WriteTo(to);
    }

    public void Dispose()
    {
        foreach (var (name, value) in others ?? [])
            if (!written.Contains(name)) Member(name, value);
        to.WriteEndObject();
    }
}
