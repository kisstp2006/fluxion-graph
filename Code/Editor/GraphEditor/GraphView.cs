// SPDX-License-Identifier: MIT OR Apache-2.0
// A function's graph drawn with Fluxion UI, and what the pointer and the
// keys do to it.
//
// On a dark canvas with a grid, each node is a rounded box lifted off it by
// a shadow: a header in its category's colour fading darker to the right,
// its inputs down the left and its outputs down the right, each a dot in its
// type's colour - a run's a diamond - and beside an input no link feeds what
// it is given, in a small field. Math, comparisons and logic have no header:
// their symbol stands in the middle. A link hangs from an output to an
// input in its output's colour, over a darker line that lifts it.
//
// - The wheel goes nearer and farther about the pointer; the middle button,
//   or Alt and the left, moves the canvas.
// - A press on a node picks it - with Shift, adds it or takes it out - and a
//   drag moves what is picked.
// - A drag from a pin draws a link: let go on another pin it is made if the
//   two fit; on nothing, it asks for a node to make there (Outcome.Choose).
//   A drag from an input a link feeds takes that link off it.
// - A drag on nothing picks what is in its box; a second press there, or the
//   right button, asks for a node.
// - Delete takes out what is picked but the Start; Ctrl+A picks all; F shows
//   all; C draws a comment round what is picked, whose header moves it and
//   what is in it and whose corner sizes it.
// - A second press on a link leads it through a point; one on a call of the
//   graph's own function opens it (Outcome.Enter).
// - What is picked is copied as text (Copy) and put back (Paste); D does both.
// - The program may light nodes' edges (Canvas.Glow) and show what pins held
//   as the game ran (Canvas.Watched).
using System.Numerics;
using System.Text;
using Fluxion.Graph.Compiler;
using Fluxion.RendererCore.UI;

namespace Fluxion.Graph.Editor;

/// <summary>The pointer this frame, on the surface as the interface's boxes are.</summary>
public struct PointerInput
{
    public float X, Y;
    public bool Down, Pressed;
    /// <summary>The right button, pressed this frame; the middle one, held.</summary>
    public bool Secondary, Middle;
    /// <summary>How far the wheel turned this frame: up is nearer.</summary>
    public float Wheel;
    public bool Shift, Alt;
    /// <summary>Seconds, on any clock that goes on: what tells a second press.</summary>
    public double Now;
}

public enum GraphKey { Delete, SelectAll, FrameAll, Comment, Duplicate }

/// <summary>A node asked for at a point of the canvas, to be linked from a pin if one was dragged.</summary>
public readonly record struct Choice(Vector2 At, HitPin? From);

/// <summary>What the pointer or a key did that the program has to know of.</summary>
public struct Outcome
{
    /// <summary>The graph changed: one step to undo, and a file to write.</summary>
    public bool Changed;
    /// <summary>Which nodes are picked changed: what an inspector shows.</summary>
    public bool Picked;
    public Choice? Choose;
    /// <summary>The graph's own function to open: a call of it was pressed twice.</summary>
    public string? Enter;
}

public sealed unsafe class GraphView
{
    public Theme Theme = new();
    public Metrics Metrics = new();
    /// <summary>The interface's fonts for words and for titles, as its measurer numbers them.</summary>
    public ushort Font, TitleFont;
    readonly byte[] id = "graph-canvas"u8.ToArray();

    /// <summary>Where the view is, from the frame just laid out: call after End.</summary>
    public void Measure(Ui ui, Canvas c)
    {
        if (!ui.BoxOf(id, out var b)) return;
        c.ViewAt = new(b.X, b.Y);
        c.ViewSize = new(b.Width, b.Height);
    }

    // ------------------------------------------------------------------ drawing

    public void Draw(Ui ui, Canvas c, Catalog cat, Function f)
    {
        fixed (byte* p = id)
            ui.Open(new Declaration
            {
                Id = new Str(p, (nuint)id.Length), Width = Sizing.Grow(), Height = Sizing.Grow(), BackgroundColor = Theme.Canvas,
                Clip = new Clip { Horizontal = true, Vertical = true },
                Cursor = (byte)(c.Drag is DragKind.Pan or DragKind.Move or DragKind.Comment ? Cursor.ResizeAll : Cursor.None),
            });
        Grid(ui, c);
        for (int i = 0; i < f.Comments.Count; i++) CommentBox(ui, c, f.Comments[i], c.Comment == i);
        var placed = Layout.Place(cat, f, Metrics);
        foreach (var l in f.Links)
            if (Layout.Ends(placed, l, Metrics) is (var a, var b)) Wire(ui, c, c.ToView(a), c.ToView(b), PinColor(cat, placed, l.From));
        if (c.Drag == DragKind.Link && Layout.Find(placed, c.DragPin.Node)?.PinAt(c.DragPin.Side, c.DragPin.Name, Metrics) is { } start)
        {
            var color = Theme.PinColor(cat.Api, c.DragPin.Type, c.DragPin.Exec);
            if (c.DragPin.Side == Side.Output) Wire(ui, c, c.ToView(start), c.Pointer, color);
            else Wire(ui, c, c.Pointer, c.ToView(start), color);
        }
        foreach (var one in placed)
            if (one.Shape.Reroute) Point(ui, c, cat, one);
            else NodeBox(ui, c, cat, f, one);
        if (c.Drag == DragKind.Box)
        {
            Vector2 a = c.ToView(c.DragFrom), b = c.ToView(c.DragTo);
            Rect(ui, Vector2.Min(a, b), Vector2.Abs(b - a), Theme.Box, 6, border: Edge(Theme.BoxBorder, 1));
        }
        ui.Close();
    }

    static ushort Px(float x) => (ushort)Math.Max(0, MathF.Round(x));
    static ushort FontPx(float x) => (ushort)Math.Max(4, MathF.Round(x));
    static Border Edge(Color c, float w) => new() { Color = c, Width = Padding.All(Px(Math.Max(1, w))) };

    /// <summary>A box hung on the canvas at a point of the view, cut off at its edge; turned about its middle if radians is given.</summary>
    static void Rect(Ui ui, Vector2 at, Vector2 size, Color background, short z, Corners corners = default, Border border = default, float? radians = null)
    {
        var fl = new Floating { Offset = at, ZIndex = z, Clip = FloatClip.Target };
        var d = new Declaration
        {
            Width = Sizing.Fixed(size.X), Height = Sizing.Fixed(size.Y), BackgroundColor = background, CornerRadius = corners, Border = border, Floating = &fl,
        };
        var turn = new Rotation { Radians = radians ?? 0, Pivot = new(0.5f, 0.5f) };
        if (radians != null) d.RotateShape = &turn;
        ui.Empty(d);
    }

    void Text(Ui ui, string text, ushort size, Color color, ushort font) =>
        ui.Text(Encoding.UTF8.GetBytes(text), new TextStyle { FontSize = size, Color = color, Wrap = WrapMode.None, Font = font });

    void Grid(Ui ui, Canvas c)
    {
        float step = 24 * c.Zoom, w = c.ViewSize.X, h = c.ViewSize.Y;
        if (step < 6 || w <= 0 || h <= 0) return;
        // Every fifth line stronger, counted from the canvas's nought.
        for (float i = MathF.Floor(-c.Pan.X / step); c.Pan.X + i * step < w; i++)
            Rect(ui, new(c.Pan.X + i * step, 0), new(1, h), i % 5 == 0 ? Theme.GridMajor : Theme.Grid, 0);
        for (float i = MathF.Floor(-c.Pan.Y / step); c.Pan.Y + i * step < h; i++)
            Rect(ui, new(0, c.Pan.Y + i * step), new(w, 1), i % 5 == 0 ? Theme.GridMajor : Theme.Grid, 0);
    }

    /// <summary>The colour of what leaves an output: its type's, a reroute's as what comes into it.</summary>
    Color PinColor(Catalog cat, List<Placed> placed, End from)
    {
        var one = Layout.Find(placed, from.Node);
        int i = one?.Shape.Outputs.FindIndex(p => p.Name == from.Pin) ?? -1;
        return i < 0 ? Theme.Other : Theme.PinColor(cat.Api, one!.Shape.Outputs[i].Type, one.Shape.Outputs[i].Exec);
    }

    /// <summary>A link from a to b in the view: short straight pieces along its curve, each turned its way, over a darker line.</summary>
    void Wire(Ui ui, Canvas c, Vector2 a, Vector2 b, Color color)
    {
        Span<Vector2> points = stackalloc Vector2[Layout.Segments + 1];
        Layout.Curve(a, b, points);
        float thick = MathF.Max(1.5f, Theme.Wire * c.Zoom);
        var under = Theme.Fade(Theme.Darker(color, 0.75f), 0.7f);
        for (int pass = 0; pass < 2; pass++)
            for (int i = 0; i < Layout.Segments; i++)
            {
                var (p, q) = (points[i], points[i + 1]);
                float t = pass == 0 ? thick + 2 * MathF.Max(1, c.Zoom) : thick;
                var d = q - p;
                float length = d.Length() + t * 0.5f;
                if (length < 0.01f) continue;
                var middle = (p + q) / 2;
                Rect(ui, new(middle.X - length / 2, middle.Y - t / 2), new(length, t), pass == 0 ? under : color, 1, radians: MathF.Atan2(d.Y, d.X));
            }
    }

    void CommentBox(Ui ui, Canvas c, Comment comment, bool picked)
    {
        float z = c.Zoom, r = 6 * z;
        var at = c.ToView(new(comment.At.X, comment.At.Y));
        var fl = new Floating { Offset = at, Clip = FloatClip.Target };
        ui.Open(new Declaration
        {
            Width = Sizing.Fixed(comment.Size.X * z), Height = Sizing.Fixed(comment.Size.Y * z), Direction = Direction.TopToBottom, BackgroundColor = Theme.Comment,
            CornerRadius = Corners.All(r), Border = picked ? Edge(Theme.Selected, 2) : Edge(Theme.CommentBorder, 1), Floating = &fl,
        });
        ui.Open(new Declaration
        {
            Width = Sizing.Grow(), Height = Sizing.Fixed(Metrics.Header * z), Padding = Padding.Xy(Px(Metrics.Pad * z), 0), AlignY = AlignY.CenterY,
            BackgroundColor = Theme.CommentHeader, CornerRadius = new Corners { TopLeft = r, TopRight = r }, Clip = new Clip { Horizontal = true, Vertical = true },
        });
        if (z >= 0.35f) Text(ui, comment.Text, FontPx(Metrics.FontSize * 1.1f * z), Theme.Text, TitleFont);
        ui.Close();
        ui.Close();
        // The corner it is sized by.
        float corner = Metrics.Pin * 1.4f * z;
        var end = c.ToView(new(comment.At.X + comment.Size.X, comment.At.Y + comment.Size.Y));
        Rect(ui, end - new Vector2(corner), new(corner), Theme.CommentHeader, 0, new Corners { BottomRight = r });
    }

    /// <summary>A point a link is led through: a dot in its link's colour.</summary>
    void Point(Ui ui, Canvas c, Catalog cat, Placed one)
    {
        float dot = Metrics.Pin * 1.4f * c.Zoom, lit = c.GlowOf(one.Node.Id);
        var middle = c.ToView(one.At + one.Size / 2);
        var pin = one.Shape.Outputs.Count > 0 ? one.Shape.Outputs[0] : default;
        var border = lit > 0.05f ? Edge(Theme.Fade(Theme.Running, lit), 2) : c.IsSelected(one.Node.Id) ? Edge(Theme.Selected, 2) : Edge(Theme.NodeBorder, 1);
        Rect(ui, middle - new Vector2(dot / 2), new(dot), Theme.PinColor(cat.Api, pin.Type, pin.Exec), 3, Corners.All(dot / 2), border);
    }

    void NodeBox(Ui ui, Canvas c, Catalog cat, Function f, Placed one)
    {
        var m = Metrics;
        float z = c.Zoom, r = Theme.Corner * z, lit = c.GlowOf(one.Node.Id);
        var shape = one.Shape;
        var at = c.ToView(one.At);
        bool picked = c.IsSelected(one.Node.Id), words = z >= 0.35f;
        ushort font = FontPx(m.FontSize * z), small = FontPx(m.FontSize * 0.9f * z);
        var fl = new Floating { Offset = at, ZIndex = 2, Clip = FloatClip.Target };
        ui.Open(new Declaration
        {
            Width = Sizing.Fixed(one.Size.X * z), Height = Sizing.Fixed(one.Size.Y * z), Direction = Direction.TopToBottom,
            BackgroundColor = shape.Operator ? Theme.Operator : Theme.Node, CornerRadius = Corners.All(shape.Operator ? r * 1.5f : r),
            Border = lit > 0.05f ? Edge(Theme.Fade(Theme.Running, lit), 3 * z) : picked ? Edge(Theme.Selected, 2) : Edge(Theme.NodeBorder, 1),
            Shadow = new Shadow { Color = Theme.Shadow, Blur = 14 * z, Offset = new(0, 4 * z) }, Floating = &fl,
        });
        var header = shape.Known ? Theme.HeaderColor(shape.Category) : Theme.Unknown;
        if (!shape.Operator)
        {
            var fade = new Gradient { To = Theme.Darker(header, 0.55f), Toward = Toward.Right };
            ui.Open(new Declaration
            {
                Width = Sizing.Grow(), Height = Sizing.Fixed(m.Header * z), Padding = Padding.Xy(Px(m.Pad * z), 0), AlignY = AlignY.CenterY,
                BackgroundColor = header, Gradient = &fade, CornerRadius = new Corners { TopLeft = r, TopRight = r },
            });
            if (words) Text(ui, shape.Title, font, Theme.Text, TitleFont);
            ui.Close();
        }
        else
        {
            var top = new Floating { ZIndex = 3, Clip = FloatClip.Target };
            ui.Open(new Declaration
            {
                Width = Sizing.Fixed(one.Size.X * z), Height = Sizing.Fixed(one.Size.Y * z), AlignX = AlignX.CenterX, AlignY = AlignY.CenterY, Floating = &top,
            });
            if (words) Text(ui, shape.Title, FontPx(m.FontSize * Layout.Symbol * z), Ui.Lerp(header, Theme.Text, 0.45f), TitleFont);
            ui.Close();
            ui.Empty(new Declaration { Width = Sizing.Grow(), Height = Sizing.Fixed(m.Pad * 0.5f * z) });
        }
        int rows = Math.Max(shape.Inputs.Count, shape.Outputs.Count);
        for (int i = 0; i < rows; i++)
        {
            ui.Open(new Declaration
            {
                Width = Sizing.Grow(), Height = Sizing.Fixed(m.Row * z), Padding = Padding.Xy(Px((m.Pad + m.Pin) * z), 0), AlignY = AlignY.CenterY, Gap = Px(6 * z),
            });
            if (i < shape.Inputs.Count && words)
            {
                var pin = shape.Inputs[i];
                if (Layout.Label(pin, shape) is { Length: > 0 } label) Text(ui, label, small, Theme.DimText, Font);
                if (f.Into(one.Node.Id, pin.Name) == null && Layout.ValueText(cat, one.Node, pin) is { } shown)
                {
                    ui.Open(new Declaration { Padding = Padding.Xy(Px(4 * z), Px(1 * z)), BackgroundColor = Theme.ValueBox, CornerRadius = Corners.All(3 * z) });
                    Text(ui, shown, small, Theme.ValueText, Font);
                    ui.Close();
                }
            }
            ui.Empty(new Declaration { Width = Sizing.Grow() });
            if (i < shape.Outputs.Count && words && Layout.Label(shape.Outputs[i], shape) is { Length: > 0 } outLabel) Text(ui, outLabel, small, Theme.DimText, Font);
            ui.Close();
        }
        ui.Close();

        // The dots, half over the edge: a run's a diamond, a value's a ring filled once linked.
        float dot = m.Pin * z;
        foreach (var side in new[] { Side.Input, Side.Output })
        {
            var pins = side == Side.Input ? shape.Inputs : shape.Outputs;
            for (int i = 0; i < pins.Count; i++)
            {
                var pin = pins[i];
                var p = c.ToView(Layout.PinPoint(one, side, i, m));
                bool linked = side == Side.Input ? f.Into(one.Node.Id, pin.Name) != null : f.OutOf(one.Node.Id, pin.Name) != null;
                var color = Theme.PinColor(cat.Api, pin.Type, pin.Exec);
                float d = pin.Exec ? dot * 0.85f : dot;
                Rect(ui, p - new Vector2(d / 2), new(d), linked ? color : Theme.Node, 3, pin.Exec ? Corners.All(1.5f * z) : Corners.All(d / 2),
                     Edge(color, MathF.Round(1.5f * z)), pin.Exec ? MathF.PI / 4 : null);
                if (!words || pin.Exec || c.WatchedOf(one.Node.Id, pin.Name) is not { } held) continue;
                // What it held as the game ran: an input's left of the node, an output's right.
                string text = held.Length > 24 ? held[..21] + "..." : held;
                float wide = m.Width(text, small) + 8 * z, tall = small + 4 * z, x = side == Side.Input ? p.X - dot - wide : p.X + dot;
                var wf = new Floating { Offset = new(x, p.Y - tall / 2), ZIndex = 4, Clip = FloatClip.Target };
                ui.Open(new Declaration
                {
                    Width = Sizing.Fixed(wide), Height = Sizing.Fixed(tall), Padding = Padding.Xy(Px(4 * z), 0), AlignY = AlignY.CenterY,
                    AlignX = (byte)(side == Side.Input ? AlignX.Right : AlignX.Left), BackgroundColor = Theme.Watched, CornerRadius = Corners.All(3 * z), Floating = &wf,
                });
                Text(ui, text, small, Theme.WatchedText, Font);
                ui.Close();
            }
        }
    }

    // ------------------------------------------------------------------ the pointer and the keys

    public Outcome Pointer(Canvas c, Catalog cat, Function f, PointerInput p)
    {
        var o = new Outcome();
        var local = new Vector2(p.X, p.Y) - c.ViewAt;
        bool inside = local.X >= 0 && local.Y >= 0 && local.X < c.ViewSize.X && local.Y < c.ViewSize.Y;
        c.Pointer = local;
        var at = c.ToCanvas(local);
        var placed = Layout.Place(cat, f, Metrics);
        if (inside && p.Wheel != 0) c.ZoomBy(MathF.Pow(1.1f, p.Wheel), local);

        switch (c.Drag)
        {
            case DragKind.Pan:
                if (p.Down || p.Middle) c.Pan = c.DragPan + local - c.DragFrom;
                else c.Drag = DragKind.None;
                return o;
            case DragKind.Move or DragKind.Comment:
                if (p.Down)
                {
                    var by = at - c.DragLast;
                    if (by != Vector2.Zero)
                    {
                        if (c.Drag == DragKind.Comment && c.DragIndex < f.Comments.Count) Shift(f.Comments[c.DragIndex], by);
                        foreach (uint id in c.Drag == DragKind.Move ? c.Selected : c.Carried)
                            if (f.Node(id) is { } n) n.At = (n.At.X + by.X, n.At.Y + by.Y);
                        c.DragMoved = true;
                    }
                    c.DragLast = at;
                }
                else (o.Changed, c.Drag) = (c.DragMoved, DragKind.None);
                return o;
            case DragKind.Resize:
                if (p.Down)
                {
                    if (c.DragIndex < f.Comments.Count)
                    {
                        var cm = f.Comments[c.DragIndex];
                        (float, float) size = (MathF.Max(Metrics.MinWidth, at.X - cm.At.X), MathF.Max(Metrics.Header * 2, at.Y - cm.At.Y));
                        if (size != cm.Size) (cm.Size, c.DragMoved) = (size, true);
                    }
                }
                else (o.Changed, c.Drag) = (c.DragMoved, DragKind.None);
                return o;
            case DragKind.Link:
                if (p.Down) return o;
                c.Drag = DragKind.None;
                if (Layout.Hit(placed, at, Metrics).Pin is { } there) o.Changed = Edits.Connect(cat, f, c.DragPin, there);
                else if (inside) o.Choose = new(at, c.DragPin);
                return o;
            case DragKind.Box:
                if (p.Down)
                {
                    c.DragTo = at;
                    return o;
                }
                foreach (uint id in Layout.Inside(placed, c.DragFrom, c.DragTo)) c.Select(id);
                (o.Picked, c.Drag) = (true, DragKind.None);
                return o;
        }
        if (!inside) return o;

        if (p.Middle || (p.Pressed && p.Alt))
        {
            (c.Drag, c.DragFrom, c.DragPan) = (DragKind.Pan, local, c.Pan);
            return o;
        }
        var (node, pin) = Layout.Hit(placed, at, Metrics);
        if (p.Secondary && node == 0)
        {
            o.Choose = new(at, null);
            return o;
        }
        if (!p.Pressed) return o;
        bool again = p.Now - c.LastPress < 0.4 && MathF.Abs(local.X - c.LastPressAt.X) < 6 && MathF.Abs(local.Y - c.LastPressAt.Y) < 6;
        (c.LastPress, c.LastPressAt) = (p.Now, local);

        if (pin is { } held)
        {
            // An input a link feeds gives the link up, to be put elsewhere.
            if (held.Side == Side.Input && !held.Exec && f.Into(held.Node, held.Name) is { } link)
            {
                f.Links.Remove(link);
                o.Changed = true;
                var from = Layout.Find(placed, link.From.Node);
                int index = from?.Shape.Outputs.FindIndex(q => q.Name == link.From.Pin) ?? -1;
                if (index < 0) return o;
                var output = from!.Shape.Outputs[index];
                held = new(link.From.Node, Side.Output, index, output.Name, output.Exec, output.Type);
            }
            (c.Drag, c.DragPin) = (DragKind.Link, held);
            return o;
        }
        if (node != 0)
        {
            if (again && f.Node(node) is { Kind: "graph.call" } call && cat.File.Function(call.Member) != null)
            {
                o.Enter = call.Member;
                return o;
            }
            if (!p.Shift) c.Comment = null;
            if (p.Shift)
            {
                if (!c.Selected.Remove(node)) c.Select(node);
            }
            else if (!c.IsSelected(node))
            {
                c.Selected.Clear();
                c.Select(node);
            }
            o.Picked = true;
            (c.Drag, c.DragLast, c.DragMoved) = (DragKind.Move, at, false);
            return o;
        }
        if (Layout.HitComment(f.Comments, at, Metrics) is (var index2, var corner))
        {
            if (!p.Shift) c.Selected.Clear();
            (c.Comment, o.Picked, c.DragIndex, c.DragMoved) = (index2, true, index2, false);
            if (corner) c.Drag = DragKind.Resize;
            else
            {
                c.Carried.Clear();
                c.Carried.AddRange(Layout.Within(placed, f.Comments[index2]));
                (c.Drag, c.DragLast) = (DragKind.Comment, at);
            }
            return o;
        }
        if (again)
        {
            if (Layout.HitLink(placed, f, at, 6 / c.Zoom, Metrics) is { } l)
            {
                bool exec = Layout.Find(placed, l.From.Node)?.Shape.Outputs.Find(q => q.Name == l.From.Pin).Exec ?? false;
                Edits.Reroute(f, l, exec, at, Metrics.Row / 2);
                o.Changed = true;
                return o;
            }
            o.Choose = new(at, null);
            return o;
        }
        if (!p.Shift && (c.Selected.Count > 0 || c.Comment != null))
        {
            c.Clear();
            o.Picked = true;
        }
        (c.Drag, c.DragFrom, c.DragTo) = (DragKind.Box, at, at);
        return o;
    }

    static void Shift(Comment cm, Vector2 by) => cm.At = (cm.At.X + by.X, cm.At.Y + by.Y);

    public Outcome Key(Canvas c, Catalog cat, Function f, GraphKey k)
    {
        var o = new Outcome();
        switch (k)
        {
            case GraphKey.Delete:
                foreach (uint id in c.Selected.ToList()) o.Changed |= Edits.RemoveNode(f, id);
                if (c.Comment is int ci && ci < f.Comments.Count)
                {
                    f.Comments.RemoveAt(ci);
                    o.Changed = true;
                }
                c.Clear();
                o.Picked = true;
                break;
            case GraphKey.Comment:
                var placed = Layout.Place(cat, f, Metrics);
                var (at, size) = Layout.Around(placed, c.Selected, Metrics) ?? (c.ToCanvas(c.Pointer), new(320, 180));
                c.Selected.Clear();
                f.Comments.Add(new Comment { At = (at.X, at.Y), Size = (size.X, size.Y), Text = "Comment" });
                (c.Comment, o.Changed, o.Picked) = (f.Comments.Count - 1, true, true);
                break;
            case GraphKey.Duplicate:
                var picked = f.Nodes.Where(n => c.IsSelected(n.Id) && n.Kind != "entry").ToList();
                if (picked.Count == 0) break;
                var lo = picked.Select(n => new Vector2(n.At.X, n.At.Y)).Aggregate(Vector2.Min);
                return Paste(c, f, Copy(c, f), lo + new Vector2(Metrics.Row * 2));
            case GraphKey.SelectAll:
                foreach (var n in f.Nodes) c.Select(n.Id);
                o.Picked = true;
                break;
            case GraphKey.FrameAll:
                c.Frame(Layout.Place(cat, f, Metrics));
                break;
        }
        return o;
    }

    /// <summary>What is picked - its nodes, the links between them and its comment - as text for a clipboard.</summary>
    public static string Copy(Canvas c, Function f) => Edits.Copy(f, c.Selected, c.Comment);

    /// <summary>What <see cref="Copy"/> gave put into f with its top left at <paramref name="at"/> - or under the pointer - as new nodes, and picked.</summary>
    public static Outcome Paste(Canvas c, Function f, string text, Vector2? at = null)
    {
        var made = Edits.Paste(f, text, at ?? c.ToCanvas(c.Pointer));
        if (made.Count == 0) return default;
        c.Clear();
        foreach (uint id in made) c.Select(id);
        return new Outcome { Changed = true, Picked = true };
    }
}
