// SPDX-License-Identifier: MIT OR Apache-2.0
// Where a graph's nodes and pins are, in the canvas's own units: a node's
// size from its pins and the width of its words, each pin's point on its
// edge, what is under a point, and the curve a link draws. Arithmetic only,
// so the view draws and the pointer finds the same places.
using System.Numerics;
using System.Text.Json.Nodes;
using Fluxion.Graph.Compiler;

namespace Fluxion.Graph.Editor;

/// <summary>How big things are at a zoom of one, and how words are measured.</summary>
public sealed class Metrics
{
    public float FontSize = 13, Header = 28, Row = 22, Pin = 10, Pad = 10, Middle = 24, MinWidth = 120;
    /// <summary>How wide words are at a font size: the interface's measurer; an average character's width where there is none.</summary>
    public Func<string, float, float>? Measure;

    public float Width(string text, float size) => text.Length == 0 ? 0 : Measure?.Invoke(text, size) ?? text.Length * size * 0.55f;
}

public enum Side { Input, Output }

/// <summary>A pin as the pointer finds it.</summary>
public readonly record struct HitPin(uint Node, Side Side, int Index, string Name, bool Exec, string Type);

/// <summary>A node as it is drawn: its words and its pins.</summary>
public sealed class Shape
{
    public string Title = "", Category = "Other";
    public List<Pin> Inputs = [], Outputs = [];
    /// <summary>A kind the catalog has; one it does not is drawn from its links, to be seen and taken out.</summary>
    public bool Known = true;
    /// <summary>A point a link is led through: a dot, its input and output either side of it.</summary>
    public bool Reroute;
    /// <summary>Math, a comparison, logic: drawn as its symbol, with no header.</summary>
    public bool Operator;
}

public sealed class Placed(Node node, Shape shape, Vector2 size)
{
    public Node Node { get; } = node;
    public Shape Shape { get; } = shape;
    public Vector2 Size { get; } = size;
    public Vector2 At => new(Node.At.X, Node.At.Y);

    public bool Contains(Vector2 p) => p.X >= At.X && p.X < At.X + Size.X && p.Y >= At.Y && p.Y < At.Y + Size.Y;

    public Vector2? PinAt(Side side, string name, Metrics m)
    {
        int i = (side == Side.Input ? Shape.Inputs : Shape.Outputs).FindIndex(p => p.Name == name);
        return i < 0 ? null : Layout.PinPoint(this, side, i, m);
    }
}

public static class Layout
{
    /// <summary>How much bigger than the words an operator's symbol is.</summary>
    public const float Symbol = 2.2f;

    public static Shape ShapeOf(Catalog cat, Function f, Node n)
    {
        var s = new Shape { Category = Catalog.CategoryOf(n.Kind), Reroute = n.Kind is "reroute" or "flow.reroute", Operator = Catalog.IsOperator(n.Kind) };
        if (!Catalog.IsKnown(n.Kind))
        {
            // Its pins as its links and values name them, so what it was is still seen.
            s.Known = false;
            s.Title = n.Kind;
            foreach (var l in f.Links)
            {
                if (l.To.Node == n.Id && !s.Inputs.Exists(p => p.Name == l.To.Pin)) s.Inputs.Add(Pin.In(l.To.Pin, ""));
                if (l.From.Node == n.Id && !s.Outputs.Exists(p => p.Name == l.From.Pin)) s.Outputs.Add(Pin.Out(l.From.Pin, ""));
            }
            foreach (var pin in n.Values.Keys)
                if (!s.Inputs.Exists(p => p.Name == pin)) s.Inputs.Add(Pin.In(pin, ""));
            return s;
        }
        s.Title = n.Kind == "entry" ? f.Kind == FunctionKind.Handler ? "On " + f.Event : f.Name : cat.Title(n);
        if (n.Kind == "entry" && f.Kind == FunctionKind.Function) s.Category = "Call";
        foreach (var p in cat.Pins(f, n)) (p.Output ? s.Outputs : s.Inputs).Add(p);
        return s;
    }

    /// <summary>A pin's label: its name, but the run's "in" and "then" and an operator's "a", "b" and "value", which say nothing the dot does not.</summary>
    public static string Label(Pin p, Shape s) =>
        (p.Exec && p.Name is "in" or "then") || (s.Operator && p.Name is "a" or "b" or "value") || (s.Reroute) ? "" : p.Name;

    /// <summary>What an input no link feeds is given, short: its value, the default the API describes, or its type's
    /// zero; the thing the graph is on where that is meant; null for a run or a type with none.</summary>
    public static string? ValueText(Catalog cat, Node n, Pin p)
    {
        if (p.Exec || p.Output) return null;
        if (Catalog.IsSelfUnlessWired(n, p.Name)) return "self";
        var v = n.Values.GetValueOrDefault(p.Name) ?? cat.DescribedDefault(n, p.Name) ?? Catalog.DefaultValue(cat.Api.Type(p.Type));
        if (v == null) return null;
        string text = v is JsonArray a ? "(" + string.Join(", ", a.Select(x => x?.ToJsonString() ?? "0")) + ")" : v.ToJsonString();
        return text.Length > 14 ? text[..12] + "…" : text;
    }

    public static Vector2 SizeOf(Catalog cat, Node n, Shape s, Metrics m)
    {
        if (s.Reroute) return new(m.Row, m.Row);
        float small = m.FontSize * 0.9f, widestIn = 0, widestOut = 0;
        foreach (var p in s.Inputs)
        {
            float w = m.Width(Label(p, s), small);
            if (ValueText(cat, n, p) is { } v) w += m.Width(v, small) + 12;
            widestIn = Math.Max(widestIn, w);
        }
        foreach (var p in s.Outputs) widestOut = Math.Max(widestOut, m.Width(Label(p, s), small));
        int rows = Math.Max(Math.Max(s.Inputs.Count, s.Outputs.Count), 1);
        float body = 2 * m.Pad + 2 * m.Pin + widestIn + widestOut + m.Middle;
        if (s.Operator) return new(Math.Max(body, 2 * m.Pad + m.Width(s.Title, m.FontSize * Symbol) + 2 * m.Pin + 16), rows * m.Row + m.Pad);
        return new(Math.Max(Math.Max(m.MinWidth, body), 2 * m.Pad + m.Width(s.Title, m.FontSize) + 8), m.Header + rows * m.Row + m.Pad * 0.5f);
    }

    /// <summary>Where pin <paramref name="index"/> of <paramref name="side"/> is, on the node's edge.</summary>
    public static Vector2 PinPoint(Placed p, Side side, int index, Metrics m)
    {
        float x = side == Side.Input ? p.At.X : p.At.X + p.Size.X;
        if (p.Shape.Reroute) return new(x, p.At.Y + p.Size.Y / 2);
        float top = p.Shape.Operator ? m.Pad * 0.5f : m.Header;
        return new(x, p.At.Y + top + (index + 0.5f) * m.Row);
    }

    /// <summary>Every node of f laid out, in the order drawn: the last on top.</summary>
    public static List<Placed> Place(Catalog cat, Function f, Metrics m)
    {
        var all = new List<Placed>(f.Nodes.Count);
        foreach (var n in f.Nodes)
        {
            var s = ShapeOf(cat, f, n);
            all.Add(new(n, s, SizeOf(cat, n, s, m)));
        }
        return all;
    }

    public static Placed? Find(List<Placed> placed, uint id) => placed.Find(p => p.Node.Id == id);

    /// <summary>The pin at p - a little past its node's edge too, so its dot is easy to hit - or else the node, the topmost first; 0 for none.</summary>
    public static (uint Node, HitPin? Pin) Hit(List<Placed> placed, Vector2 p, Metrics m)
    {
        for (int k = placed.Count - 1; k >= 0; k--)
        {
            var one = placed[k];
            float reach = one.Shape.Reroute ? m.Pin * 0.6f : m.Row * 0.5f;
            foreach (var side in new[] { Side.Input, Side.Output })
            {
                var pins = side == Side.Input ? one.Shape.Inputs : one.Shape.Outputs;
                for (int i = 0; i < pins.Count; i++)
                {
                    var at = PinPoint(one, side, i, m);
                    if (MathF.Abs(p.X - at.X) <= reach && MathF.Abs(p.Y - at.Y) <= reach)
                        return (one.Node.Id, new(one.Node.Id, side, i, pins[i].Name, pins[i].Exec, pins[i].Type));
                }
            }
            if (one.Contains(p)) return (one.Node.Id, null);
        }
        return (0, null);
    }

    /// <summary>The nodes inside the box from a to b, either way round.</summary>
    public static IEnumerable<uint> Inside(List<Placed> placed, Vector2 a, Vector2 b)
    {
        var lo = Vector2.Min(a, b);
        var hi = Vector2.Max(a, b);
        return placed.Where(o => o.At.X < hi.X && o.At.X + o.Size.X > lo.X && o.At.Y < hi.Y && o.At.Y + o.Size.Y > lo.Y).Select(o => o.Node.Id);
    }

    /// <summary>What of a comment is at a point: its header, to move it and what is in it by, or its corner, to size it by.</summary>
    public static (int Index, bool Corner)? HitComment(List<Comment> comments, Vector2 p, Metrics m)
    {
        float corner = m.Pin * 1.4f;
        for (int i = comments.Count - 1; i >= 0; i--)
        {
            var c = comments[i];
            float right = c.At.X + c.Size.X, bottom = c.At.Y + c.Size.Y;
            if (p.X >= right - corner && p.X < right && p.Y >= bottom - corner && p.Y < bottom) return (i, true);
            if (p.X >= c.At.X && p.X < right && p.Y >= c.At.Y && p.Y < c.At.Y + m.Header) return (i, false);
        }
        return null;
    }

    /// <summary>The nodes wholly in a comment's box: what moves with it.</summary>
    public static IEnumerable<uint> Within(List<Placed> placed, Comment c) =>
        placed.Where(o => o.At.X >= c.At.X && o.At.Y >= c.At.Y && o.At.X + o.Size.X <= c.At.X + c.Size.X && o.At.Y + o.Size.Y <= c.At.Y + c.Size.Y)
              .Select(o => o.Node.Id);

    /// <summary>The box round the nodes, or none.</summary>
    public static (Vector2 Lo, Vector2 Hi)? Bounds(IEnumerable<Placed> placed)
    {
        Vector2 lo = new(float.MaxValue), hi = new(float.MinValue);
        bool any = false;
        foreach (var o in placed)
        {
            lo = Vector2.Min(lo, o.At);
            hi = Vector2.Max(hi, o.At + o.Size);
            any = true;
        }
        return any ? (lo, hi) : null;
    }

    /// <summary>A comment's box round the nodes ids, with room for its header.</summary>
    public static (Vector2 At, Vector2 Size)? Around(List<Placed> placed, ICollection<uint> ids, Metrics m)
    {
        if (Bounds(placed.Where(o => ids.Contains(o.Node.Id))) is not (var lo, var hi)) return null;
        float margin = m.Row;
        return (new(lo.X - margin, lo.Y - margin - m.Header), new(hi.X - lo.X + 2 * margin, hi.Y - lo.Y + 2 * margin + m.Header));
    }

    /// <summary>The link whose curve passes within reach of a point.</summary>
    public static Link? HitLink(List<Placed> placed, Function f, Vector2 p, float reach, Metrics m)
    {
        Span<Vector2> points = stackalloc Vector2[Segments + 1];
        foreach (var l in f.Links)
        {
            if (Ends(placed, l, m) is not (var a, var b)) continue;
            Curve(a, b, points);
            for (int i = 0; i < Segments; i++)
                if (NearSegment(p, points[i], points[i + 1]) <= reach) return l;
        }
        return null;
    }

    /// <summary>Where a link leaves its output and comes into its input.</summary>
    public static (Vector2 From, Vector2 To)? Ends(List<Placed> placed, Link l, Metrics m) =>
        Find(placed, l.From.Node)?.PinAt(Side.Output, l.From.Pin, m) is { } a && Find(placed, l.To.Node)?.PinAt(Side.Input, l.To.Pin, m) is { } b ? (a, b) : null;

    static float NearSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var d = b - a;
        float length = d.LengthSquared(), t = length == 0 ? 0 : Math.Clamp(Vector2.Dot(p - a, d) / length, 0, 1);
        return Vector2.Distance(a + t * d, p);
    }

    public const int Segments = 24;

    /// <summary>The points along the curve from an output to an input, leaving and coming in level, as wires hang.</summary>
    public static void Curve(Vector2 from, Vector2 to, Span<Vector2> into)
    {
        float reach = MathF.Max(40, MathF.Abs(to.X - from.X) * 0.5f);
        Vector2 c1 = new(from.X + reach, from.Y), c2 = new(to.X - reach, to.Y);
        int n = into.Length - 1;
        for (int i = 0; i <= n; i++)
        {
            float t = (float)i / n, u = 1 - t;
            into[i] = u * u * u * from + 3 * u * u * t * c1 + 3 * u * t * t * c2 + t * t * t * to;
        }
    }
}
