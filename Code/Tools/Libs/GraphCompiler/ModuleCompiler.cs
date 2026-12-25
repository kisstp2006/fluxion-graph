// SPDX-License-Identifier: MIT OR Apache-2.0
// What the functions of a graph share as they are compiled: where its variables
// lie, what it imports, and values written as JSON laid out as their types are.
using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fluxion.Graph.Compiler;

/// <summary>What the functions share: the catalog, the variables' layout, the imports.</summary>
sealed class Module(Catalog catalog, bool trace)
{
    public readonly Catalog Catalog = catalog;
    public readonly bool Trace = trace;
    public readonly ImageWriter Image = new();
    public readonly Dictionary<string, (int Index, int Offset, TypeInfo Type)> Variables = [];
    readonly Dictionary<(ImportKind, string), uint> imports = [];

    public ApiDescription Api => Catalog.Api;

    public TypeInfo Type(string name, uint node = 0) =>
        Api.Type(name) ?? throw new CompileError(node, name.Length == 0 ? "a value of no type" : $"a type the engine does not have: {name}");

    public void Lay()
    {
        int size = 0, align = 1;
        var names = new HashSet<string>();
        foreach (var v in Catalog.File.Variables)
        {
            if (!names.Add(v.Name)) throw new CompileError(0, $"two variables called {v.Name}");
            var t = Type(v.Type);
            int a = Math.Clamp(t.Alignment, 1, 16);
            size = (size + a - 1) & -a;
            Variables[v.Name] = (Image.Variables.Count, size, t);
            // Its text named where it goes, in the strings: the VM copies it for each instance.
            byte[]? initial = null;
            if (v.Default != null)
            {
                var texts = new List<(int At, string Text)>();
                initial = Bytes(t, v.Default, texts);
                foreach (var (at, s) in texts)
                {
                    var (offset, length) = Image.Text(s);
                    BinaryPrimitives.WriteUInt32LittleEndian(initial.AsSpan(at), offset);
                    BinaryPrimitives.WriteUInt32LittleEndian(initial.AsSpan(at + 4), length);
                }
            }
            Image.Variables.Add(new(v.Name, t.Name, (uint)size, (uint)t.Size, initial, v.Exported));
            size += t.Size;
            align = Math.Max(align, a);
        }
        Image.InstanceSize = (uint)((size + align - 1) & -align);
        Image.InstanceAlign = (uint)align;
    }

    public uint Import(ImportKind kind, string name, string signature)
    {
        if (imports.TryGetValue((kind, name), out uint i)) return i;
        Image.Imports.Add(new(kind, name, signature));
        return imports[(kind, name)] = (uint)(Image.Imports.Count - 1);
    }

    /// <summary>Whether a value of <paramref name="t"/> is or has text: a pointer, which no constant can hold, and which a
    /// variable owns.</summary>
    public bool HoldsText(TypeInfo t) => t.Kind == TypeKind.String || t.Kind == TypeKind.Record && t.Fields.Any(field => HoldsText(Type(field.Type)));

    /// <summary>"a,b:r", as the VM checks an import's or a function's against the engine.</summary>
    public static string Signature(IEnumerable<string> types, string result) => string.Join(",", types) + ":" + result;

    /// <summary>A value of t as JSON gives it, laid out as t is: a number, a bool, an array or object of a record's fields.
    /// Text is left zero, and added to <paramref name="texts"/> with where it goes.</summary>
    public byte[] Bytes(TypeInfo t, JsonNode? v, List<(int At, string Text)> texts, uint node = 0)
    {
        var b = new byte[t.Size];
        Write(b, 0, t, v, texts, node);
        return b;
    }

    /// <summary>Text as a pin's or a variable's value gives it: a JSON string, or any other JSON as it is written.</summary>
    public static string TextOf(JsonNode v) => v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : v.ToJsonString();

    void Write(Span<byte> b, int at, TypeInfo t, JsonNode? v, List<(int At, string Text)> texts, uint node)
    {
        if (v == null) return;
        try
        {
            switch (t.Kind)
            {
                case TypeKind.Bool: b[0] = (byte)(Number(v) != 0 ? 1 : 0); break;
                case TypeKind.Int or TypeKind.Enum:
                    long l = long.TryParse(v.ToJsonString(), out var whole) ? whole : (long)Number(v);
                    for (int i = 0; i < t.Size; i++) b[i] = (byte)(l >> (8 * i));
                    break;
                case TypeKind.Float when t.Size == 4: BinaryPrimitives.WriteSingleLittleEndian(b, (float)Number(v)); break;
                case TypeKind.Float when t.Size == 8: BinaryPrimitives.WriteDoubleLittleEndian(b, Number(v)); break;
                case TypeKind.String: texts.Add((at, TextOf(v))); break;
                case TypeKind.Record:
                    for (int i = 0; i < t.Fields.Count; i++)
                    {
                        var fl = t.Fields[i];
                        var x = v is JsonArray a ? (i < a.Count ? a[i] : null) : v is JsonObject o ? o[fl.Name] : null;
                        var ft = Type(fl.Type, node);
                        Write(b.Slice(fl.Offset, ft.Size), at + fl.Offset, ft, x, texts, node);
                    }
                    break;
            }
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException)
        {
            throw new CompileError(node, $"{v.ToJsonString()} is not a {t.Name}");
        }
    }

    static double Number(JsonNode v) => v.GetValueKind() switch
    {
        JsonValueKind.True => 1,
        JsonValueKind.False => 0,
        JsonValueKind.Number => double.Parse(v.ToJsonString(), CultureInfo.InvariantCulture),
        _ => throw new FormatException(),
    };
}
