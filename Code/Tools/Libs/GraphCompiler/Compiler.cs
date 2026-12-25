// SPDX-License-Identifier: MIT OR Apache-2.0
// A graph to the VM's image. A node that runs (a call, a set, a branch) is
// compiled where the run reaches it, once per way on from it; a pure node
// (math, a get, a literal) where a value of its is wanted, once per node
// that runs. A value an action gives stays in its slot, so a node run later
// reads it. A function's frame is its constants - locals among them, so the
// copy that starts a call sets them - then its values; each instruction's
// node goes in the line table, which is what an error names.
//
// No graph ends the compiler: what is wrong is told at its node, all of it at
// once, and what only looks wrong is a warning. Nodes in a row are gone over in
// lists, so their number is bounded by memory and not by the stack.
namespace Fluxion.Graph.Compiler;

/// <summary>What an editor can offer to do about a problem.</summary>
public enum Repair
{
    None,
    /// <summary>Take <see cref="Problem.Wire"/> off.</summary>
    TakeOffWire,
    /// <summary>Give one of the nodes with this number a new one.</summary>
    GiveNewNumber,
}

/// <summary>What is wrong, and the node it is wrong at (0: the function as a whole, or without one the graph).</summary>
public readonly record struct Problem(string Function, uint Node, string Message)
{
    /// <summary>The pin of the node it is about; null for the node as a whole.</summary>
    public string? Pin { get; init; }
    /// <summary>The link it is about, if it is one.</summary>
    public Link? Wire { get; init; }
    public Repair Repair { get; init; }
    /// <summary>The message with what it names apart, for who says it in another language: its format is the same each time
    /// the same thing is wrong. What it names may be such a message in turn.</summary>
    public FormattableString? Words { get; init; }

    internal static Problem Of(string function, uint node, FormattableString words) => new(function, node, FormattableString.Invariant(words)) { Words = words };

    public override string ToString() =>
        Function.Length == 0 ? Message : Node == 0 ? $"{Function}: {Message}" : $"{Function}, node {Node}: {Message}";
}

public sealed class CompileResult
{
    /// <summary>The image the VM loads; null if there were problems.</summary>
    public byte[]? Image;
    /// <summary>All that keeps the graph from running, in every function.</summary>
    public List<Problem> Problems = [];
    /// <summary>What lets it run, but is hardly meant: a node nothing leads to, a wire to a socket that is gone.</summary>
    public List<Problem> Warnings = [];
    /// <summary>The functions that may wait, by themselves or in one they call. Who calls such a function from outside the
    /// graph has no result when the call comes back.</summary>
    public HashSet<string> Waiting = [];
}

public static class GraphCompiler
{
    /// <param name="watched">With marks, for <see cref="GraphRuntime.Marked"/> to be told of each node, value and wire of
    /// the instances watched. They cost the others a jump each.</param>
    /// <param name="nodes">The kinds of nodes there are: the library's own without it, and those of plugins with
    /// <see cref="NodeSet.With(string, IEnumerable{INodeWriter})"/>. The API's come to them by themselves.</param>
    public static CompileResult Compile(GraphFile file, ApiDescription api, bool watched = false, NodeSet? nodes = null)
    {
        var result = new CompileResult();
        var m = new Module(new Catalog(api, file, nodes), watched);
        m.Lay(result.Problems);
        var functions = new List<FunctionCompiler>();
        for (int i = 0; i < file.Functions.Count; i++)
        {
            var function = new FunctionCompiler(m, file.Functions[i], (uint)i, result);
            if (function.Compile() is { } image) m.Image.Functions.Add(image);
            functions.Add(function);
        }
        FindWaiting(functions, result.Waiting);
        foreach (var function in functions) function.Warn();
        if (result.Problems.Count == 0) result.Image = m.Image.Write();
        return result;
    }

    /// <summary>The functions with a wait, then those that call one of them, until no more are found.</summary>
    static void FindWaiting(List<FunctionCompiler> functions, HashSet<string> waiting)
    {
        for (int before = -1; before != waiting.Count;)
        {
            before = waiting.Count;
            foreach (var function in functions)
                if (function.WaitsAt() != null) waiting.Add(function.Name);
        }
    }
}

sealed class CompileError(uint node, FormattableString words) : Exception(FormattableString.Invariant(words))
{
    public FormattableString Words { get; } = words;
    public uint Node { get; } = node;
}
