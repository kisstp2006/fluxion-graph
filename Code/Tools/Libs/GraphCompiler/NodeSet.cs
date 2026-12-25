// SPDX-License-Identifier: MIT OR Apache-2.0
// The kinds of nodes there are: the library's own, from nodes.json, and those a
// plugin adds in a file like it.
using System.Text.Json;

namespace Fluxion.Graph.Compiler;

/// <summary>Kinds of nodes, and what writes the code of those no formula can say. It does not change: one with more is another.</summary>
public sealed class NodeSet
{
    /// <summary>What the library has of its own.</summary>
    public static NodeSet BuiltIn { get; } = ReadBuiltIn();

    readonly Dictionary<string, NodeKind> byKind = [];
    readonly Dictionary<string, INodeWriter> writers = [];

    /// <summary>All of them, in the palette's order.</summary>
    public IReadOnlyList<NodeKind> Kinds { get; }

    NodeSet(IEnumerable<NodeKind> kinds, IEnumerable<INodeWriter> writers)
    {
        // The last of a kind counts, where the first was.
        foreach (var kind in kinds) byKind[kind.Kind] = kind;
        Kinds = [.. byKind.Values];
        foreach (var writer in writers) this.writers[writer.Name] = writer;
    }

    public NodeKind? Find(string kind) => byKind.GetValueOrDefault(kind);
    public INodeWriter? Writer(string name) => writers.GetValueOrDefault(name);

    /// <summary>These and the ones a file has, {"nodes": [...]}, written as nodes.json is. One of a kind that was there takes
    /// its place. What is wrong with the file is a <see cref="FormatException"/>.</summary>
    public NodeSet With(string json, params IEnumerable<INodeWriter> writers) => With(Read(json), writers);

    public NodeSet With(IEnumerable<NodeKind> kinds, params IEnumerable<INodeWriter> writers) => new(Kinds.Concat(kinds), this.writers.Values.Concat(writers));

    /// <summary>The rows of such a file.</summary>
    public static IReadOnlyList<NodeKind> Read(string json)
    {
        try
        {
            using var file = JsonDocument.Parse(json);
            return Read(file.RootElement);
        }
        catch (JsonException e) { throw new FormatException("not a file of nodes: " + e.Message, e); }
    }

    internal static IReadOnlyList<NodeKind> Read(JsonElement root) => [.. GraphFile.Items(root, "nodes").Select(NodeKind.Read)];

    static NodeSet ReadBuiltIn()
    {
        using var file = typeof(NodeSet).Assembly.GetManifestResourceStream("nodes.json")!;
        using var json = JsonDocument.Parse(file);
        return new(Read(json.RootElement), FlowWriters.All);
    }
}
