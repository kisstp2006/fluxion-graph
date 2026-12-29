// SPDX-License-Identifier: MIT OR Apache-2.0
// The image laid out as fluxion_graph.h says: the header, then strings,
// imports, functions, slots, variables, constants (16-aligned), code, lines,
// sockets and messages, little-endian.
using System.Runtime.InteropServices;
using System.Text;

namespace Fluxion.Graph.Compiler;

public readonly record struct ImportImage(ImportKind Kind, string Name, string Signature);

/// <summary>A value a function takes or a message has: what its author calls it, and what it is where nobody says; null for
/// zero.</summary>
public readonly record struct ParamImage(string Name, uint Size, byte[]? Initial);

/// <summary>A compiled function: its code, the constants its frame starts with, and its parameters' slots.</summary>
public sealed record FunctionImage(string Name, string Signature, uint Flags, uint Event, uint[] Code, uint FrameSize, byte[] Constants,
                                   (uint Offset, uint Size)[] Params, uint ResultSize)
{
    /// <summary>The same parameters for who calls it; none for one whose parameters have no names.</summary>
    public IReadOnlyList<ParamImage> Named { get; init; } = [];
}

/// <summary>What the graph says to who listens; its signature has no result.</summary>
public sealed record MessageImage(string Name, string Signature, IReadOnlyList<ParamImage> Params);

public sealed record VariableImage(string Name, string Type, uint Offset, uint Size, byte[]? Initial, bool Exported)
{
    /// <summary>What a node keeps, and no variable of the graph's.</summary>
    public bool Hidden { get; init; }
}

public sealed class ImageWriter
{
    public List<ImportImage> Imports = [];
    public List<FunctionImage> Functions = [];
    public List<VariableImage> Variables = [];
    public List<MessageImage> Messages = [];
    /// <summary>Function, pc, node: by function, then pc.</summary>
    public List<(uint Function, uint Pc, uint Node)> Lines = [];
    /// <summary>What the marks show, each mark's one after another.</summary>
    public List<(string Pin, string Type, uint Offset)> Sockets = [];
    public bool HasMarks;
    public uint InstanceSize, InstanceAlign = 1;

    const int HeaderSize = 104, SlotSize = 20, SocketSize = 20, MessageSize = 24;

    readonly MemoryStream texts = new();
    readonly Dictionary<string, (uint, uint)> textAt = [];

    /// <summary>Where <paramref name="text"/> is in the strings section, for a TEXT instruction: the texts go first,
    /// so where each is is known while the code is written.</summary>
    public (uint Offset, uint Length) Text(string text)
    {
        if (textAt.TryGetValue(text, out var n)) return n;
        var b = Encoding.UTF8.GetBytes(text);
        n = ((uint)texts.Length, (uint)b.Length);
        texts.Write(b);
        return textAt[text] = n;
    }

    public byte[] Write()
    {
        var strings = new MemoryStream();
        texts.WriteTo(strings);
        var at = new Dictionary<string, (uint, uint)>(textAt);
        (uint, uint) Name(string s)
        {
            if (at.TryGetValue(s, out var n)) return n;
            var b = Encoding.UTF8.GetBytes(s);
            n = ((uint)strings.Length, (uint)b.Length);
            strings.Write(b);
            return at[s] = n;
        }
        foreach (var s in Imports.SelectMany(i => new[] { i.Name, i.Signature }).Concat(Functions.SelectMany(f => new[] { f.Name, f.Signature }))
                              .Concat(Variables.SelectMany(v => new[] { v.Name, v.Type })).Concat(Sockets.SelectMany(s => new[] { s.Pin, s.Type }))
                              .Concat(Functions.SelectMany(f => f.Named).Concat(Messages.SelectMany(m => m.Params)).Select(p => p.Name)).Concat(Messages.SelectMany(m => new[] { m.Name, m.Signature })))
            Name(s);

        // The constants: each function's, 16-aligned, then the variables' initial values.
        var consts = new MemoryStream();
        uint Put(byte[] b, int align)
        {
            while (consts.Length % align != 0) consts.WriteByte(0);
            uint o = (uint)consts.Length;
            consts.Write(b);
            return o;
        }
        var fnConsts = Functions.Select(f => f.Constants.Length == 0 ? 0 : Put(f.Constants, 16)).ToArray();
        uint PutInitial(byte[]? initial) => initial == null ? ImageFormat.None : Put(initial, 8);
        var initial = Variables.Select(v => PutInitial(v.Initial)).ToArray();
        // The slots: each function's, then each message's, which have no place in a frame.
        var slots = new List<(uint Offset, uint Size, (uint Offset, uint Length) Name, uint Initial)>();
        foreach (var f in Functions)
            for (int i = 0; i < f.Params.Length; i++)
            {
                var named = i < f.Named.Count ? f.Named[i] : default;
                slots.Add((f.Params[i].Offset, f.Params[i].Size, named.Name == null ? default : at[named.Name], PutInitial(named.Initial)));
            }
        foreach (var p in Messages.SelectMany(m => m.Params)) slots.Add((0, p.Size, at[p.Name], PutInitial(p.Initial)));
        while (consts.Length % 16 != 0) consts.WriteByte(0);

        static uint Up(long x, int a) => (uint)((x + a - 1) & -a);
        uint sStrings = HeaderSize, sImports = Up(sStrings + strings.Length, 4), sFunctions = sImports + (uint)Imports.Count * 20,
             sSlots = sFunctions + (uint)Functions.Count * 56, slotCount = (uint)slots.Count,
             sVariables = sSlots + slotCount * SlotSize, sConstants = Up(sVariables + Variables.Count * 32, 16),
             sCode = sConstants + (uint)consts.Length, codeCount = (uint)Functions.Sum(f => f.Code.Length),
             sLines = sCode + codeCount * 4, sSockets = sLines + (uint)Lines.Count * 12,
             sMessages = sSockets + (uint)Sockets.Count * SocketSize, size = sMessages + (uint)Messages.Count * MessageSize;

        var o = new MemoryStream((int)size);
        var w = new BinaryWriter(o);
        void Words(params ReadOnlySpan<uint> words) => w.Write(MemoryMarshal.AsBytes(words));
        void Named((uint Offset, uint Length) n) => Words(n.Offset, n.Length);
        void Pad(uint to) { while (o.Length < to) w.Write((byte)0); }

        Words(ImageFormat.Magic, ImageFormat.Version, size, HasMarks ? ImageFormat.HasMarks : 0, InstanceSize, InstanceAlign,
              sStrings, (uint)strings.Length, sImports, (uint)Imports.Count, sFunctions, (uint)Functions.Count, sSlots, slotCount,
              sVariables, (uint)Variables.Count, sConstants, (uint)consts.Length, sCode, codeCount, sLines, (uint)Lines.Count, sSockets, (uint)Sockets.Count,
              sMessages, (uint)Messages.Count);
        strings.WriteTo(o);
        Pad(sImports);
        foreach (var i in Imports)
        {
            Words((uint)i.Kind);
            Named(at[i.Name]);
            Named(at[i.Signature]);
        }
        uint code = 0, slot = 0;
        for (int k = 0; k < Functions.Count; k++)
        {
            var f = Functions[k];
            Named(at[f.Name]);
            Named(at[f.Signature]);
            Words(f.Flags, f.Event, code, (uint)f.Code.Length, f.FrameSize, fnConsts[k], (uint)f.Constants.Length, slot, (uint)f.Params.Length, f.ResultSize);
            code += (uint)f.Code.Length;
            slot += (uint)f.Params.Length;
        }
        foreach (var s in slots) Words(s.Offset, s.Size, s.Name.Offset, s.Name.Length, s.Initial);
        for (int k = 0; k < Variables.Count; k++)
        {
            var v = Variables[k];
            Named(at[v.Name]);
            Named(at[v.Type]);
            Words(v.Offset, v.Size, initial[k], (v.Exported ? ImageFormat.VariableExported : 0) | (v.Hidden ? ImageFormat.VariableHidden : 0));
        }
        Pad(sConstants);
        consts.WriteTo(o);
        foreach (var f in Functions) Words(f.Code);
        foreach (var l in Lines) Words(l.Function, l.Pc, l.Node);
        foreach (var s in Sockets)
        {
            Named(at[s.Pin]);
            Named(at[s.Type]);
            Words(s.Offset);
        }
        foreach (var m in Messages)
        {
            Named(at[m.Name]);
            Named(at[m.Signature]);
            Words(slot, (uint)m.Params.Count);
            slot += (uint)m.Params.Count;
        }
        w.Flush();
        // It has just this length.
        return o.Length == o.GetBuffer().Length ? o.GetBuffer() : o.ToArray();
    }
}
