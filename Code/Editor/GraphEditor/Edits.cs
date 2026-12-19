// SPDX-License-Identifier: MIT OR Apache-2.0
// The changes the view makes to a function's graph: links made and taken
// off, nodes taken out, and what is picked copied as text and put back.
using System.Numerics;
using Fluxion.Graph.Compiler;

namespace Fluxion.Graph.Editor;

public static class Edits
{
    /// <summary>The node and its links taken out; the Start never is.</summary>
    public static bool RemoveNode(Function f, uint id)
    {
        if (f.Node(id) is not { } n || n.Kind == "entry") return false;
        f.Nodes.Remove(n);
        f.Links.RemoveAll(l => l.From.Node == id || l.To.Node == id);
        return true;
    }

    /// <summary>The link between two pins, either way round, if they fit: an output to an input of another node, a
    /// run to a run and a value to a value of a type it goes into. What the input was fed, or where the run went,
    /// is let go of first.</summary>
    public static bool Connect(Catalog cat, Function f, HitPin a, HitPin b)
    {
        if (a.Side == b.Side || a.Node == b.Node || a.Exec != b.Exec) return false;
        var (o, i) = a.Side == Side.Output ? (a, b) : (b, a);
        if (!o.Exec && !cat.Fits(o.Type, i.Type)) return false;
        End from = new(o.Node, o.Name), to = new(i.Node, i.Name);
        f.Links.RemoveAll(l => o.Exec ? l.From == from : l.To == to);
        f.Links.Add(new(from, to));
        return true;
    }

    /// <summary>The link led through a new point at <paramref name="at"/>, a node of its own.</summary>
    public static uint Reroute(Function f, Link l, bool exec, Vector2 at, float half)
    {
        var point = f.Add(exec ? "flow.reroute" : "reroute", at.X - half, at.Y - half);
        f.Links.Remove(l);
        f.Links.Add(new(l.From, new(point.Id, "in")));
        f.Links.Add(new(new(point.Id, exec ? "then" : "value"), l.To));
        return point.Id;
    }

    /// <summary>The nodes ids - not the Start - the links between them and a comment, as text for a clipboard.</summary>
    public static string Copy(Function f, ICollection<uint> ids, int? comment)
    {
        var clip = new Function { Name = "clipboard" };
        clip.Nodes.AddRange(f.Nodes.Where(n => ids.Contains(n.Id) && n.Kind != "entry"));
        clip.Links.AddRange(f.Links.Where(l => clip.Node(l.From.Node) != null && clip.Node(l.To.Node) != null));
        if (comment is int c && c < f.Comments.Count) clip.Comments.Add(f.Comments[c]);
        return new GraphFile { Name = "clipboard", Functions = [clip] }.Write(indented: false);
    }

    /// <summary>What <see cref="Copy"/> gave put into f with its top left at <paramref name="at"/>, as new nodes: their ids.
    /// Text that is no copy of nodes puts in nothing.</summary>
    public static List<uint> Paste(Function f, string text, Vector2 at)
    {
        Function clip;
        try
        {
            clip = GraphFile.Parse(text).Function("clipboard") ?? throw new FormatException();
        }
        catch (Exception e) when (e is FormatException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return [];
        }
        var corners = clip.Nodes.Select(n => new Vector2(n.At.X, n.At.Y)).Concat(clip.Comments.Select(c => new Vector2(c.At.X, c.At.Y))).ToList();
        if (corners.Count == 0) return [];
        var lo = corners.Aggregate(Vector2.Min);
        var ids = new Dictionary<uint, uint>();
        foreach (var n in clip.Nodes.Where(n => n.Kind != "entry"))
        {
            ids[n.Id] = n.Id = f.NextId++;
            n.At = (n.At.X - lo.X + at.X, n.At.Y - lo.Y + at.Y);
            f.Nodes.Add(n);
        }
        foreach (var l in clip.Links)
            if (ids.TryGetValue(l.From.Node, out uint a) && ids.TryGetValue(l.To.Node, out uint b)) f.Links.Add(new(l.From with { Node = a }, l.To with { Node = b }));
        foreach (var c in clip.Comments)
        {
            c.At = (c.At.X - lo.X + at.X, c.At.Y - lo.Y + at.Y);
            f.Comments.Add(c);
        }
        return [.. ids.Values];
    }
}
