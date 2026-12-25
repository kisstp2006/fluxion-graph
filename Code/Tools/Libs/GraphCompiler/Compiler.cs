// SPDX-License-Identifier: MIT OR Apache-2.0
// A graph to the VM's image. A node that runs (a call, a set, a branch) is
// compiled where the run reaches it, once per way on from it; a pure node
// (math, a get, a literal) where a value of its is wanted, once per node
// that runs. A value an action gives stays in its slot, so a node run later
// reads it. A function's frame is its constants - locals among them, so the
// copy that starts a call sets them - then its values; each instruction's
// node goes in the line table, which is what an error names.

namespace Fluxion.Graph.Compiler;

/// <summary>What is wrong, and the node it is wrong at (0: the function as a whole).</summary>
public readonly record struct Problem(string Function, uint Node, string Message)
{
    public override string ToString() => Node == 0 ? $"{Function}: {Message}" : $"{Function}, node {Node}: {Message}";
}

public sealed class CompileResult
{
    /// <summary>The image the VM loads; null if there were problems.</summary>
    public byte[]? Image;
    public List<Problem> Problems = [];
}

public static class GraphCompiler
{
    /// <param name="trace">Put a NODE instruction before each node that runs, for an editor to light it up as it runs.</param>
    public static CompileResult Compile(GraphFile file, ApiDescription api, bool trace = false)
    {
        var result = new CompileResult();
        var m = new Module(new Catalog(api, file), trace);
        try { m.Lay(); }
        catch (CompileError e) { result.Problems.Add(new("", e.Node, e.Message)); }
        for (int i = 0; i < file.Functions.Count; i++)
        {
            var f = file.Functions[i];
            try { m.Image.Functions.Add(new FunctionCompiler(m, f, (uint)i).Compile()); }
            catch (CompileError e) { result.Problems.Add(new(f.Name, e.Node, e.Message)); }
        }
        if (result.Problems.Count == 0) result.Image = m.Image.Write();
        return result;
    }
}

sealed class CompileError(uint node, string message) : Exception(message)
{
    public uint Node { get; } = node;
}
