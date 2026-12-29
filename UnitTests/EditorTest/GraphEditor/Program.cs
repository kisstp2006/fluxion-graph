// SPDX-License-Identifier: MIT OR Apache-2.0
// The editor's view without a window: frames laid out with Fluxion UI and
// read back as commands, and the pointer and the keys acting on a graph -
// links drawn and taken off, nodes picked, moved, boxed and taken out,
// comments, reroutes, a function opened, copies, what a game held. Given a
// path, it also draws a graph into a PNG there with a font of the system's.
// Run with `zig build test-editor -Deditor [-- picture.png [font.ttf]]`.
using System.IO.Compression;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Fluxion.Graph.Compiler;
using Fluxion.Graph.Editor;
using Fluxion.RendererCore.UI;
using Font = Fluxion.RendererCore.Fonts.Font;

static unsafe class Program
{
    static int checks;

    static void Check(bool condition, string what)
    {
        checks++;
        if (!condition) throw new Exception("check failed: " + what);
    }

    // An engine's API as fx_scripting_api_describe writes it.
    const string Described = """
        {"abi":1,"handle":"ulong",
         "functions":[{"name":"add","params":[{"name":"a","type":"float"},{"name":"b","type":"float"}],"result":"float","flags":1},
                      {"name":"log","params":[{"name":"x","type":"float"}],"result":null}],
         "classes":[{"name":"Entity","type":"Body","methods":[{"name":"heal","params":[{"name":"amount","type":"float"}],"result":"float"}]}],
         "components":[],"events":[{"name":"hit","payload":"float"}],
         "hooks":[{"name":"update","params":[{"name":"dt","type":"float"}],"result":null},{"name":"ready","params":[],"result":null}],
         "types":[{"name":"float","kind":"float","size":4,"alignment":4,"bits":32},{"name":"int","kind":"int","size":4,"alignment":4,"bits":32,"signed":true},
                  {"name":"bool","kind":"bool","size":1,"alignment":1},{"name":"ulong","kind":"int","size":8,"alignment":8,"bits":64,"signed":false},
                  {"name":"Vec2","kind":"record","size":8,"alignment":4,"fields":[{"name":"X","type":"float","offset":0},{"name":"Y","type":"float","offset":4}]}]}
        """;

    static readonly ApiDescription api = ApiDescription.Parse(Described);

    sealed class Fixture
    {
        public readonly GraphFile File = new() { Name = "test", Variables = [new() { Name = "total", Type = "float" }] };
        public readonly Canvas Canvas = new() { Pan = Vector2.Zero, ViewSize = new(800, 600) };
        public readonly GraphView View = new();
        public Catalog Catalog => new(api, File);

        public Function Add(string name, FunctionKind kind)
        {
            var f = new Function { Name = name, Kind = kind };
            File.Functions.Add(f);
            Node(f, "entry", 0, 0);
            return f;
        }

        public Outcome Press(Function f, Vector2 at, bool down, bool pressed, double now = 1) =>
            View.Pointer(Canvas, Catalog, f, new PointerInput { X = at.X, Y = at.Y, Down = down, Pressed = pressed, Now = now });

        public Vector2 PinOf(Function f, uint node, Side side, string pin) =>
            Layout.Find(Layout.Place(Catalog, f, View.Metrics), node)!.PinAt(side, pin, View.Metrics)!.Value;

        public ReadOnlySpan<Command> Frame(Ui ui, Function f)
        {
            ui.Begin(Surface.Of(800, 600));
            View.Draw(ui, Canvas, Catalog, f);
            var drawn = ui.End();
            View.Measure(ui, Canvas);
            return drawn;
        }
    }

    static Node Node(Function f, string kind, float x, float y, string member = "")
    {
        var n = f.Add(kind, x, y);
        // The next number and not any, so that the tests can say which node they mean.
        n.Id = (uint)f.Nodes.Count;
        n.Member = member;
        return n;
    }

    static List<(string Text, float X)> Texts(ReadOnlySpan<Command> drawn)
    {
        var all = new List<(string, float)>();
        foreach (var c in drawn)
            if (c.Kind == CommandKind.Text) all.Add((Encoding.UTF8.GetString(c.As.Text.Bytes), c.Box.X));
        return all;
    }

    static void Links()
    {
        var fx = new Fixture();
        var f = fx.Add("update", FunctionKind.Hook);
        var set = Node(f, "var.set", 300, 0, "total");
        _ = fx.Press(f, fx.PinOf(f, 1, Side.Output, "then"), true, true);
        Check(fx.Canvas.Drag == DragKind.Link, "a drag from a pin draws a link");
        Check(fx.Press(f, fx.PinOf(f, set.Id, Side.Input, "in"), false, false).Changed && f.Links.Count == 1, "let go on a pin, made");
        _ = fx.Press(f, fx.PinOf(f, 1, Side.Output, "dt"), true, true);
        _ = fx.Press(f, fx.PinOf(f, set.Id, Side.Input, "value"), false, false);
        Check(f.Links.Count == 2, "dt into value");
        Check(fx.Press(f, fx.PinOf(f, set.Id, Side.Input, "value"), true, true).Changed && f.Links.Count == 1, "a press on a fed input takes its link");
        var asked = fx.Press(f, new(700, 500), false, false);
        Check(asked.Choose is { From.Name: "dt" }, "let go on nothing, a node is asked for, linked from dt");
        Check(!Edits.Connect(fx.Catalog, f, new(1, Side.Output, 0, "then", true, ""), new(set.Id, Side.Input, 1, "value", false, "float")), "a run does not go into a value");
        Check(!Edits.Connect(fx.Catalog, f, new(1, Side.Output, 1, "dt", false, "float"), new(set.Id, Side.Input, 1, "value", false, "Vec2")), "a float does not go into a Vec2");
    }

    static void PickMoveDelete()
    {
        var fx = new Fixture();
        var f = fx.Add("ready", FunctionKind.Hook);
        var a = Node(f, "call", 300, 100, "log");
        var b = Node(f, "call", 300, 300, "log");
        _ = fx.Press(f, new(320, 105), true, true);
        Check(fx.Canvas.IsSelected(a.Id) && !fx.Canvas.IsSelected(b.Id), "a press picks");
        _ = fx.Press(f, new(340, 125), true, false);
        Check(fx.Press(f, new(340, 125), false, false).Changed && a.At == (320, 120), "a drag moves");
        _ = fx.Press(f, new(200, 50), true, true);
        Check(fx.Canvas.Selected.Count == 0, "a press on nothing lets go");
        _ = fx.Press(f, new(700, 500), true, false);
        _ = fx.Press(f, new(700, 500), false, false);
        Check(fx.Canvas.IsSelected(a.Id) && fx.Canvas.IsSelected(b.Id), "a box picks what is in it");
        fx.View.Key(fx.Canvas, fx.Catalog, f, GraphKey.SelectAll);
        Check(fx.View.Key(fx.Canvas, fx.Catalog, f, GraphKey.Delete).Changed && f.Nodes.Count == 1 && f.Nodes[0].Kind == "entry", "Delete, but the Start");
    }

    static void Draws(Ui ui)
    {
        var fx = new Fixture();
        var f = fx.Add("ready", FunctionKind.Hook);
        var log = Node(f, "call", 300, 100, "log").Set("x", 2.5);
        f.Link(f.Nodes[0], "then", log, "in");
        var sum = Node(f, "math.add", 300, 250);
        var drawn = fx.Frame(ui, f);
        Check(fx.Canvas.ViewSize.X == 800, "measured");
        var texts = Texts(drawn);
        Check(texts.Any(t => t.Text == "Log") && texts.Any(t => t.Text == "ready") && texts.Any(t => t.Text == "2.5") && texts.Any(t => t.Text == "+"),
              "titles, a value, an operator's symbol: " + string.Join(",", texts.Select(t => t.Text)));
        int rects = 0;
        foreach (var c in drawn) rects += c.Kind == CommandKind.Rectangle ? 1 : 0;
        Check(rects > 50, "the link's pieces, the nodes, their dots and the grid: " + rects);
        Check(fx.View.Theme.PinColor(api, "float", false) == fx.View.Theme.Float && fx.View.Theme.PinColor(api, "Vec2", false) == fx.View.Theme.Vector &&
              fx.View.Theme.PinColor(api, "ulong", false) == fx.View.Theme.Handle && fx.View.Theme.PinColor(api, "", true) == fx.View.Theme.Run, "pins by type");
        _ = sum;

        // A node with a header though it works something out, its default beside its socket, and a socket for each name in a pattern.
        var mix = Node(f, "math.lerp", 500, 250);
        Check(Layout.ShapeOf(fx.Catalog, f, mix) is { Operator: false, Title: "Mix", Category: "Math" } mixed && Layout.ValueText(fx.Catalog, mix, mixed.Inputs[2]) == "0.5", "a default of its row's");
        var join = Node(f, "text.join", 500, 400).Set("pattern", "{name}: {score}");
        Check(string.Join(" ", Layout.ShapeOf(fx.Catalog, f, join).Inputs.Select(p => p.Name)) == "name score", "its pattern's names");
        f.Nodes.RemoveAll(n => n == mix || n == join);

        // What a game held, beside its pins; an input's left of its node.
        fx.Canvas.Watched.Add((log.Id, "x", "0.016"));
        f.Link(Node(f, "literal", 0, 200), "value", log, "x");
        texts = Texts(fx.Frame(ui, f));
        Check(texts.Any(t => t.Text == "0.016" && t.X < 300), "watched, left of the node");
        fx.Canvas.Watched.Clear();
        Check(!Texts(fx.Frame(ui, f)).Any(t => t.Text == "0.016"), "not watched, not shown");

        // A kind the catalog does not have: drawn from its links, to be taken out.
        var odd = Node(f, "plugin.thing", 600, 100);
        f.Link(odd, "out", log, "x");
        var shape = Layout.ShapeOf(fx.Catalog, f, odd);
        Check(!shape.Known && shape.Outputs.Count == 1 && shape.Outputs[0].Name == "out", "an unknown node keeps its pins");
        Check(Texts(fx.Frame(ui, f)).Any(t => t.Text == "plugin.thing"), "and is drawn");
    }

    static void Comments()
    {
        var fx = new Fixture();
        var f = fx.Add("ready", FunctionKind.Hook);
        var a = Node(f, "call", 300, 100, "log");
        var b = Node(f, "call", 700, 400, "log");
        fx.Canvas.Select(a.Id);
        Check(fx.View.Key(fx.Canvas, fx.Catalog, f, GraphKey.Comment).Changed && fx.Canvas.Comment == 0, "C draws a comment");
        var c = f.Comments[0];
        Check(c.At.X < 300 && c.At.Y < 100 - fx.View.Metrics.Header, "round what is picked");
        _ = fx.Press(f, new(c.At.X + 20, c.At.Y + 5), true, true, 10);
        Check(fx.Canvas.Drag == DragKind.Comment, "its header picks it up");
        _ = fx.Press(f, new(c.At.X + 70, c.At.Y + 25), true, false, 10.1);
        Check(fx.Press(f, new(c.At.X + 70, c.At.Y + 25), false, false, 10.2).Changed && a.At == (350, 120) && b.At == (700, 400), "moved with what is in it");
        var corner = new Vector2(c.At.X + c.Size.X - 3, c.At.Y + c.Size.Y - 3);
        _ = fx.Press(f, corner, true, true, 20);
        Check(fx.Canvas.Drag == DragKind.Resize, "its corner sizes it");
        _ = fx.Press(f, new(900, 700), true, false, 20.1);
        _ = fx.Press(f, new(900, 700), false, false, 20.2);
        Check(c.At.X + c.Size.X == 900 && c.At.Y + c.Size.Y == 700, "sized");
        fx.View.Key(fx.Canvas, fx.Catalog, f, GraphKey.Delete);
        Check(f.Comments.Count == 0 && f.Nodes.Count == 3, "Delete takes the comment alone");
    }

    static void RerouteEnterDuplicate()
    {
        var fx = new Fixture();
        var helper = new Function { Name = "helper" };
        helper.Add("entry");
        fx.File.Functions.Add(helper);
        var f = fx.Add("ready", FunctionKind.Hook);
        var say = Node(f, "call", 400, 0, "log").Set("x", 1);
        f.Link(f.Nodes[0], "then", say, "in");
        var middle = (fx.PinOf(f, 1, Side.Output, "then") + fx.PinOf(f, say.Id, Side.Input, "in")) / 2;
        _ = fx.Press(f, middle, true, true, 5);
        _ = fx.Press(f, middle, false, false, 5.05);
        Check(fx.Press(f, middle, true, true, 5.1).Changed, "a link pressed twice is led through a point");
        _ = fx.Press(f, middle, false, false, 5.15);
        Check(f.Links.Count == 2 && f.Node(f.Links[^1].From.Node)!.Kind == "flow.reroute", "a run's point");
        var compiled = GraphCompiler.Compile(fx.File, api);
        Check(compiled.Image != null, "it still compiles: " + string.Join("; ", compiled.Problems));

        var call = Node(f, "graph.call", 400, 300, "helper");
        f.Link(say, "then", call, "in");
        _ = fx.Press(f, new(420, 305), true, true, 30);
        _ = fx.Press(f, new(420, 305), false, false, 30.05);
        Check(fx.Press(f, new(420, 305), true, true, 30.1).Enter == "helper", "a call of the graph's own function pressed twice opens it");
        _ = fx.Press(f, new(420, 305), false, false, 30.15);

        fx.Canvas.Clear();
        fx.Canvas.Select(say.Id);
        fx.Canvas.Select(call.Id);
        Check(fx.View.Key(fx.Canvas, fx.Catalog, f, GraphKey.Duplicate).Changed && f.Nodes.Count == 6, "D copies what is picked");
        Check(!fx.Canvas.IsSelected(say.Id) && fx.Canvas.Selected.Count == 2, "the copies picked");
        var copy = f.Node(fx.Canvas.Selected[0])!;
        Check(copy.At == (400 + fx.View.Metrics.Row * 2, fx.View.Metrics.Row * 2) && copy.Values["x"]!.GetValue<int>() == 1, "a little down and right, with its values");
        Check(f.Links.Count(l => fx.Canvas.IsSelected(l.From.Node) && fx.Canvas.IsSelected(l.To.Node)) == 1, "the link between them copied");
        Check(!GraphView.Paste(fx.Canvas, f, "not a copy").Changed && f.Nodes.Count == 6, "text that is no copy puts in nothing");
    }

    // ------------------------------------------------------------------ a picture

    static Font[] faces = [];

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static Size Measure(void* context, byte* text, nuint len, TextStyle* style)
    {
        var face = faces[Math.Min(style->Font, faces.Length - 1)];
        float scale = face.ScaleFor(style->FontSize);
        return new Size { Width = face.Measure(scale, Encoding.UTF8.GetString(text, (int)len)), Height = face.LineHeight(scale) };
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static float LineHeight(void* context, TextStyle* style)
    {
        var face = faces[Math.Min(style->Font, faces.Length - 1)];
        return face.LineHeight(face.ScaleFor(style->FontSize));
    }

    /// <summary>A graph like a game's, drawn 1280 by 720 into a PNG.</summary>
    static void Picture(string path, string regular, string bold)
    {
        faces = [new Font(File.ReadAllBytes(regular)), new Font(File.ReadAllBytes(File.Exists(bold) ? bold : regular))];
        var file = new GraphFile { Name = "mover", Variables = [new() { Name = "total", Type = "float" }, new() { Name = "pos", Type = "Vec2" }] };
        var f = new Function { Name = "update", Kind = FunctionKind.Hook };
        file.Functions.Add(f);
        var start = f.Add("entry", 40, 120);
        var total = Node(f, "var.get", 60, 300, "total");
        var add = Node(f, "call", 260, 260, "add");
        var set = Node(f, "var.set", 470, 110, "total");
        var more = Node(f, "compare.gt", 700, 300).Set("b", 2);
        var branch = Node(f, "flow.branch", 880, 110);
        var emit = Node(f, "event.emit", 1090, 60, "hit");
        var pos = Node(f, "var.get", 470, 420, "pos");
        var one = Node(f, "make", 470, 520);
        one.Type = "Vec2";
        one.Set("X", 1).Set("Y", 0.5);
        var step = Node(f, "math.add", 760, 470);
        var setPos = Node(f, "var.set", 1090, 250, "pos");
        f.Link(total, "value", add, "a");
        f.Link(start, "dt", add, "b");
        f.Link(add, "value", set, "value");
        f.Link(start, "then", set, "in");
        f.Link(set, "then", branch, "in");
        f.Link(set, "value", more, "a");
        f.Link(more, "value", branch, "condition");
        f.Link(branch, "true", emit, "in");
        f.Link(set, "value", emit, "payload");
        f.Link(branch, "false", setPos, "in");
        f.Link(pos, "value", step, "a");
        f.Link(one, "value", step, "b");
        f.Link(step, "value", setPos, "value");
        f.Comments.Add(new Comment { At = (440, 380), Size = (560, 250), Text = "Drift a little each frame" });

        using var ui = new Ui();
        ui.SetMeasurer(&Measure, &LineHeight);
        var view = new GraphView { Font = 0, TitleFont = 1 };
        view.Metrics.Measure = (text, size) => faces[0].Measure(faces[0].ScaleFor(size), text);
        var canvas = new Canvas { Pan = new(10, 20) };
        canvas.Select(set.Id);
        canvas.Glow[branch.Id] = 1;
        canvas.Watched.Add((set.Id, "value", "2.25"));
        var catalog = new Catalog(api, file);
        ReadOnlySpan<Command> drawn = default;
        for (int i = 0; i < 2; i++)
        {
            ui.Begin(Surface.Of(1280, 720));
            view.Draw(ui, canvas, catalog, f);
            drawn = ui.End();
            view.Measure(ui, canvas);
        }
        using var raster = new Raster(faces[0]);
        raster.SetFaces(faces);
        var pixels = new uint[1280 * 720];
        fixed (uint* p = pixels)
            Check(raster.Draw(Ui.TargetOf(p, 1280, 720), drawn, view.Theme.Canvas) == 0, "drawn");
        File.WriteAllBytes(path, Png(pixels, 1280, 720));
        foreach (var face in faces) face.Dispose();
        Console.WriteLine($"drew {path}");
    }

    static byte[] Png(uint[] pixels, int w, int h)
    {
        var raw = new byte[h * (w * 3 + 1)];
        for (int y = 0, o = 0; y < h; y++)
        {
            raw[o++] = 0;
            for (int x = 0; x < w; x++, o += 3)
            {
                uint px = pixels[y * w + x];
                (raw[o], raw[o + 1], raw[o + 2]) = ((byte)(px >> 16), (byte)(px >> 8), (byte)px);
            }
        }
        var z = new MemoryStream();
        using (var zs = new ZLibStream(z, CompressionLevel.Optimal, leaveOpen: true)) zs.Write(raw);
        var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        var head = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(head, w);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), h);
        (head[8], head[9]) = (8, 2);
        Chunk(png, "IHDR", head);
        Chunk(png, "IDAT", z.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    static void Chunk(Stream s, string type, byte[] data)
    {
        Span<byte> n = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(n, data.Length);
        s.Write(n);
        var body = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
        s.Write(body);
        uint crc = ~0u;
        foreach (byte b in body)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++) crc = (crc >> 1) ^ (0xEDB88320u & (uint)-(int)(crc & 1));
        }
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(n, ~crc);
        s.Write(n);
    }

    static int Main(string[] args)
    {
        Links();
        PickMoveDelete();
        using (var ui = new Ui())
        {
            ui.SetMonospace(0.5f, 1.0f);
            Draws(ui);
        }
        Comments();
        RerouteEnterDuplicate();
        if (args.Length > 0)
        {
            string fonts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts");
            Picture(args[0], args.Length > 1 ? args[1] : Path.Combine(fonts, "segoeui.ttf"), args.Length > 2 ? args[2] : Path.Combine(fonts, "seguisb.ttf"));
        }
        Console.WriteLine($"Fluxion.Graph.Editor: {checks} checks passed");
        return 0;
    }
}
