// SPDX-License-Identifier: MIT OR Apache-2.0
// How a graph is drawn: a dark canvas, rounded nodes lifted off it by a
// shadow, each with a header in its category's colour, pins and links in
// their type's. A program gives its own to match the rest of it.
using Fluxion.Graph.Compiler;
using Fluxion.RendererCore.UI;

namespace Fluxion.Graph.Editor;

public sealed class Theme
{
    static Color Rgba(byte r, byte g, byte b, byte a = 255) => new(r / 255f, g / 255f, b / 255f, a / 255f);

    public Color Canvas = Rgba(27, 29, 34), Grid = Rgba(255, 255, 255, 7), GridMajor = Rgba(255, 255, 255, 16);
    public Color Node = Rgba(40, 43, 50, 245), NodeBorder = Rgba(0, 0, 0, 150), Shadow = Rgba(0, 0, 0, 120);
    /// <summary>A node drawn as its symbol alone: math, a comparison, logic.</summary>
    public Color Operator = Rgba(50, 54, 62, 245);
    public Color Selected = Rgba(245, 166, 35), Unknown = Rgba(180, 66, 60);
    public Color Text = Rgba(232, 234, 237), DimText = Rgba(154, 160, 166), ValueText = Rgba(214, 220, 160), ValueBox = Rgba(24, 26, 30, 230);
    /// <summary>What a pin held as the game ran: the box beside it, and its words.</summary>
    public Color Watched = Rgba(16, 18, 20, 225), WatchedText = Rgba(255, 214, 120);
    public Color Box = Rgba(245, 166, 35, 26), BoxBorder = Rgba(245, 166, 35, 150);
    /// <summary>The run: its pins and its links.</summary>
    public Color Run = Rgba(240, 240, 240), Other = Rgba(150, 150, 150);
    public Color Comment = Rgba(70, 90, 125, 40), CommentHeader = Rgba(70, 90, 125, 150), CommentBorder = Rgba(110, 135, 175, 120);
    /// <summary>The edge of a node the game ran just now, as bright as it was lately.</summary>
    public Color Running = Rgba(110, 210, 255);

    /// <summary>Each header by the catalog's category.</summary>
    public Dictionary<string, Color> Headers = new()
    {
        ["Event"] = Rgba(178, 58, 58), ["Flow"] = Rgba(78, 84, 96), ["Variable"] = Rgba(199, 125, 46), ["Value"] = Rgba(47, 143, 131),
        ["Math"] = Rgba(84, 140, 60), ["Logic"] = Rgba(138, 90, 181), ["Call"] = Rgba(59, 111, 182), ["Component"] = Rgba(38, 128, 158), ["Other"] = Rgba(85, 85, 85),
    };

    /// <summary>Pins and links by their type's kind; a record or handle not here gets a colour of its own from its name.</summary>
    public Color Bool = Rgba(224, 82, 82), Int = Rgba(60, 200, 180), Long = Rgba(47, 168, 152), Float = Rgba(140, 210, 90),
                 Double = Rgba(95, 176, 74), String = Rgba(230, 110, 200), Vector = Rgba(240, 196, 60), Handle = Rgba(79, 163, 255);

    public float Wire = 3f, Corner = 8f;

    public Color HeaderColor(string category) => Headers.TryGetValue(category, out var c) ? c : Headers["Other"];

    public Color PinColor(ApiDescription api, string type, bool exec)
    {
        if (exec) return Run;
        if (type.Length == 0) return Other;
        if (type == api.Handle) return Handle;
        var t = api.Type(type);
        switch (t?.Kind, t?.Size)
        {
            case (TypeKind.Bool, _): return Bool;
            case (TypeKind.Int or TypeKind.Enum, 8): return Long;
            case (TypeKind.Int or TypeKind.Enum, _): return Int;
            case (TypeKind.Float, 8): return Double;
            case (TypeKind.Float, _): return Float;
            case (TypeKind.String, _): return String;
            case (TypeKind.Record, _) when t!.Fields.Count is >= 2 and <= 4 && t.Fields.All(f => api.Type(f.Type)?.Kind == TypeKind.Float): return Vector;
        }
        // The rest each a colour of its own, the same every time.
        uint h = 2166136261;
        foreach (char ch in type) h = (h ^ ch) * 16777619;
        return Ui.Hsv(h % 360 / 360f, 0.45f, 0.85f, 1);
    }

    public static Color Fade(Color c, float by) => c with { A = c.A * Math.Clamp(by, 0, 1) };

    public static Color Darker(Color c, float by) => Ui.Lerp(c, new Color(0, 0, 0, c.A), by);
}
