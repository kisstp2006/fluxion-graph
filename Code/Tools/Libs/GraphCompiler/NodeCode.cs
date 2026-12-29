// SPDX-License-Identifier: MIT OR Apache-2.0
// What writes the code of a node that no formula can say, a plugin's or the
// library's own: it reads the node's inputs, works with them, and says where the
// run goes.
using System.Text.Json.Nodes;

namespace Fluxion.Graph.Compiler;

/// <summary>Writes the code of the kinds of nodes whose row names it.</summary>
public interface INodeWriter
{
    string Name { get; }

    /// <summary>The code of a node that runs. Each way given back is gone along to its end, at the place the code has come to,
    /// before the writer goes on; after the last one the run does not go on by itself.</summary>
    IEnumerable<NodeWay> Run(NodeCode code) => throw new NotSupportedException($"{Name} writes no node that runs");

    /// <summary>The value of an output of a node that does not run.</summary>
    NodeValue Value(NodeCode code, string output) => throw new NotSupportedException($"{Name} writes no value");
}

/// <summary>A value while a graph is compiled: where it will lie, and its type.</summary>
public readonly struct NodeValue
{
    internal Val Val { get; }
    internal NodeValue(Val val) => Val = val;
    public string Type => Val.Type.Name;
}

/// <summary>A place in the code, to jump to.</summary>
public sealed class NodeLabel
{
    internal Label Label { get; } = new();
}

/// <summary>A way the run goes on, by an output of the node; null for the end of the run here, as <see cref="End"/> is. A run
/// that ends, or a "Next turn" of a loop's body, goes to <paramref name="Back"/>; without one it goes where the node's own does, back into the loop
/// or the sequence around it. "Leave the loop" goes to <paramref name="Leave"/>, which makes the way a loop's body.</summary>
public readonly record struct NodeWay(string? Output, NodeLabel? Back = null, NodeLabel? Leave = null)
{
    public static NodeWay End => new(null);

    public static implicit operator NodeWay(string output) => new(output);
}

/// <summary>The code of one node as it is written.</summary>
public sealed class NodeCode
{
    readonly FunctionCompiler function;
    readonly Dictionary<string, Formula> formulas = [];
    /// <summary>The places jumped to, or gone back to.</summary>
    internal HashSet<Label> Labels { get; } = [];

    internal NodeCode(FunctionCompiler function, Node node, string entered) => (this.function, Node, Entered) = (function, node, entered);

    public Node Node { get; }
    /// <summary>The input the run came in by; "" for a node that does not run.</summary>
    public string Entered { get; }
    public Catalog Catalog => function.Catalog;
    /// <summary>The type the node works in: that of its inputs without one in its row.</summary>
    public string WorkingType => function.WorkingType(Node);

    /// <summary>What an input is given, as its type or as <paramref name="type"/>.</summary>
    public NodeValue Input(string name, string? type = null) => new(function.InputOf(Node, name, type));

    /// <summary>To be called once all inputs are read, and again each time they are: an editor that watches is told of them
    /// here.</summary>
    public void Began() => function.Ran(Node);

    /// <summary>What an output gives from here on.</summary>
    public void Give(string output, NodeValue value) => function.Gave(Node, output, value.Val);

    /// <summary>A constant, as JSON writes a value of the type.</summary>
    public NodeValue Constant(string type, JsonNode? value) => new(function.ConstantOf(type, value));

    /// <summary>What a formula, as a row has one, comes to for the values of these names; of <paramref name="type"/>, or of
    /// the type that comes of it.</summary>
    public NodeValue WorkOut(string formula, string? type, params ReadOnlySpan<(string Name, NodeValue Value)> values)
    {
        if (!formulas.TryGetValue(formula, out var read))
        {
            var names = new List<string>();
            foreach (var (name, _) in values) names.Add(name);
            formulas[formula] = read = new(formula, names);
        }
        var given = new Dictionary<string, Val>();
        foreach (var (name, value) in values) given[name] = value.Val;
        return new(function.WorkOut(read, given, type));
    }

    /// <summary>What one of the engine's functions gives, or nothing. One that takes time is waited for: the row of such a
    /// node says "waits".</summary>
    public NodeValue? Call(string name, params ReadOnlySpan<NodeValue> given) => function.CallOf(name, [.. given.ToArray().Select(v => v.Val)]) is { } value ? new(value) : null;

    /// <summary>Room for a value that is written more than once, as in a loop; it begins empty.</summary>
    public NodeValue Room(string type) => new(function.RoomOf(type));

    public void Copy(NodeValue to, NodeValue from) => function.Copy(to.Val, from.Val);

    /// <summary>What the node keeps on the thing between one run and the next, and over a reload. It begins as
    /// <paramref name="first"/>.</summary>
    public NodeValue Kept(string name, string type, JsonNode? first = null) => new(function.Kept(Node, name, type, first));

    public void Keep(string name, NodeValue value) => function.Keep(Node, name, value.Val);

    /// <summary>The place the code has come to is this one.</summary>
    public void Place(NodeLabel label) => function.Place(label.Label);

    public void Jump(NodeLabel label) => function.Jump(LabelOf(label));
    public void JumpIf(NodeValue condition, NodeLabel label) => function.Jump(LabelOf(label), condition.Val, true);
    public void JumpUnless(NodeValue condition, NodeLabel label) => function.Jump(LabelOf(label), condition.Val, false);

    internal Label LabelOf(NodeLabel label)
    {
        Labels.Add(label.Label);
        return label.Label;
    }

    /// <summary>What is wrong with the node, to be thrown.</summary>
    public Exception Problem(FormattableString words) => new CompileError(Node.Id, words);
}
