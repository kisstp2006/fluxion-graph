// SPDX-License-Identifier: MIT OR Apache-2.0
namespace Fluxion.Graph.Compiler;

/// <summary>What the variables, functions and messages of a graph may be called: any words, but for a few.</summary>
public static class GraphNames
{
    /// <summary>Two that differ in capitals alone are the same to who reads them.</summary>
    public static StringComparer Comparer => StringComparer.OrdinalIgnoreCase;

    /// <summary>What a scene writes beside the values of each script.</summary>
    static readonly string[] OfScripts = ["type", "graph", "enabled"];

    /// <summary>The sockets of the run, by which a wire says where it goes.</summary>
    static readonly string[] OfTheRun = ["in", "then"];

    /// <summary>What is wrong with a new name, whatever else has one; null for nothing.</summary>
    public static FormattableString? Fault(string name)
    {
        if (FaultIn(name) is { } fault) return fault;
        if (OfScripts.Contains(name, Comparer)) return $"every script has something called {name} already";
        if (OfTheRun.Contains(name)) return $"{name} is what the sockets of the run are called";
        return null;
    }

    static FormattableString? FaultIn(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return $"it has no name";
        // The dot parts a graph from its function where a connection names both.
        if (name.IndexOfAny(['.', '"']) >= 0) return $"{name} has a dot or a quote in it, which a name cannot have";
        return null;
    }

    /// <summary>What is wrong with a new name beside those there are, for an editor that asks for one.</summary>
    public static FormattableString? Fault(string name, IEnumerable<string> others)
    {
        if (Fault(name) is { } fault) return fault;
        if (others.Contains(name, Comparer)) return $"there is one called {name} already";
        return null;
    }

    /// <summary>What is wrong with the names of a graph. Where one breaks nothing yet it is a warning: a graph made before
    /// these rules goes on. Of a variable that a scene has its own use for the engine warns, which knows what its scenes keep.</summary>
    internal static IEnumerable<Problem> Faults(GraphFile file)
    {
        foreach (var v in file.Variables)
            if (FaultIn(v.Name) is { } fault) yield return Of(new Subject(SubjectKind.Variable, v.Name), $"variable {v.Name}: {fault}", string.IsNullOrWhiteSpace(v.Name));
        foreach (var f in file.Functions)
            if (f.Kind == FunctionKind.Function && FaultIn(f.Name) is { } fault) yield return Of(f.Name, fault, f.Connectable || f.Name.Length == 0);
        foreach (var m in file.Messages)
            if (FaultIn(m.Name) is { } fault) yield return Of(new Subject(SubjectKind.Message, m.Name), $"message {m.Name}: {fault}", true);
        foreach (var p in Twice("variables", file.Variables.Select(v => v.Name))) yield return p;
        foreach (var p in Twice("functions", file.Functions.Select(f => f.Name))) yield return p;
        foreach (string name in file.Messages.Select(m => m.Name).GroupBy(name => name, Comparer).Where(g => g.Count() > 1).Select(g => g.Key))
            yield return Of(new Subject(SubjectKind.Message, name), $"two messages called {name}", true);
    }

    /// <summary>Those that differ in capitals alone. The same name twice is told where the things are laid out.</summary>
    static IEnumerable<Problem> Twice(string what, IEnumerable<string> names)
    {
        foreach (var same in names.Distinct().GroupBy(name => name, Comparer))
            if (same.Count() > 1) yield return Of("", $"{what} whose names differ in capitals alone: {string.Join(", ", same)}", false);
    }

    static Problem Of(string function, FormattableString words, bool isWrong) => Problem.Of(function, 0, words) with { IsWarning = !isWrong };
    static Problem Of(Subject subject, FormattableString words, bool isWrong) => Problem.Of(subject, words) with { IsWarning = !isWrong };
}
