// SPDX-License-Identifier: MIT OR Apache-2.0
// What a view of a function's graph keeps from frame to frame: where the
// canvas is moved to and how near, which nodes are picked, and what the
// pointer is doing to it. One for each graph open; the graph is the program's.
using System.Numerics;

namespace Fluxion.Graph.Editor;

public enum DragKind
{
    None,
    /// <summary>The canvas moved with the pointer.</summary>
    Pan,
    /// <summary>The picked nodes moved with it.</summary>
    Move,
    /// <summary>A link being drawn from a pin to the pointer.</summary>
    Link,
    /// <summary>A box drawn to pick what is in it.</summary>
    Box,
    /// <summary>A comment moved by its header, with what is in it.</summary>
    Comment,
    /// <summary>A comment sized by its corner.</summary>
    Resize,
}

public sealed class Canvas
{
    public const float MinZoom = 0.2f, MaxZoom = 2.5f;

    /// <summary>Where the canvas's nought is, from the view's top left.</summary>
    public Vector2 Pan = new(60, 60);
    /// <summary>How many of the view's pixels a unit of the canvas is.</summary>
    public float Zoom = 1;
    /// <summary>The picked nodes, in the order picked.</summary>
    public readonly List<uint> Selected = [];
    /// <summary>The picked comment, by its place in the function's.</summary>
    public int? Comment;
    /// <summary>How bright each node's edge is, nought to one: the program's to say - the nodes a game ran just now.</summary>
    public readonly Dictionary<uint, float> Glow = [];
    /// <summary>What a game's pins held as it ran, as text: the program's to say.</summary>
    public readonly List<(uint Node, string Pin, string Text)> Watched = [];

    public DragKind Drag;
    internal Vector2 DragFrom, DragPan, DragLast, DragTo;
    internal bool DragMoved;
    internal HitPin DragPin;
    internal int DragIndex;
    internal readonly List<uint> Carried = [];
    internal double LastPress = -10;
    internal Vector2 LastPressAt;

    /// <summary>The view's box on the surface last frame.</summary>
    public Vector2 ViewAt, ViewSize;
    /// <summary>Where the pointer was last frame, in the view.</summary>
    public Vector2 Pointer;

    public Vector2 ToCanvas(Vector2 p) => (p - Pan) / Zoom;
    public Vector2 ToView(Vector2 p) => p * Zoom + Pan;

    /// <summary>Nearer or farther by <paramref name="by"/>, the point <paramref name="around"/> of the view staying put.</summary>
    public void ZoomBy(float by, Vector2 around)
    {
        var at = ToCanvas(around);
        Zoom = Math.Clamp(Zoom * by, MinZoom, MaxZoom);
        Pan = around - at * Zoom;
    }

    public bool IsSelected(uint id) => Selected.Contains(id);

    public void Select(uint id)
    {
        if (!Selected.Contains(id)) Selected.Add(id);
    }

    /// <summary>Nothing picked: no node, no comment.</summary>
    public void Clear()
    {
        Selected.Clear();
        Comment = null;
    }

    public float GlowOf(uint id) => Glow.GetValueOrDefault(id);

    public string? WatchedOf(uint id, string pin)
    {
        foreach (var w in Watched)
            if (w.Node == id && w.Pin == pin) return w.Text;
        return null;
    }

    /// <summary>Every node shown, as near as fits up to a zoom of one, in the middle of the view.</summary>
    public void Frame(List<Placed> placed)
    {
        if (Layout.Bounds(placed) is not (var lo, var hi) || ViewSize.X <= 0 || ViewSize.Y <= 0) return;
        var size = hi - lo + new Vector2(120);
        Zoom = Math.Clamp(MathF.Min(MathF.Min(ViewSize.X / size.X, ViewSize.Y / size.Y), 1), MinZoom, MaxZoom);
        Pan = ViewSize / 2 - (lo + hi) / 2 * Zoom;
    }
}
