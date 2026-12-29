// SPDX-License-Identifier: MIT OR Apache-2.0
// What the functions of a graph share as they are compiled: where its variables
// lie, what it imports, and values written as JSON laid out as their types are.
using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fluxion.Graph.Compiler;

/// <summary>What the functions share: the catalog, the variables' layout, the imports.</summary>
sealed class Module(Catalog catalog, bool watched)
{
    /// <summary>The type of what could not be worked out: a problem was told, and what it feeds tells none of its own.</summary>
    public static readonly TypeInfo Unknown = new("", TypeKind.Void, 4, 4);

    public readonly Catalog Catalog = catalog;
    /// <summary>Compiled to be watched: with marks.</summary>
    public readonly bool Watched = watched;
    public readonly ImageWriter Image = new() { HasMarks = watched };
    public readonly Dictionary<string, (int Index, int Offset, TypeInfo Type)> Variables = [];
    readonly Dictionary<(ImportKind, string, string), uint> imports = [];

    public ApiDescription Api => Catalog.Api;

    public TypeInfo Type(string name, uint node = 0) =>
        Api.Type(name) ?? throw new CompileError(node, name.Length == 0 ? (FormattableString)$"a value of no type" : $"a type the engine does not have: {name}");

    /// <summary>The variables laid out one after another; what is wrong with one is added to <paramref name="problems"/>, and
    /// the rest go on.</summary>
    public void Lay(List<Problem> problems)
    {
        var names = new HashSet<string>();
        foreach (var v in Catalog.File.Variables)
        {
            if (!names.Add(v.Name))
            {
                problems.Add(Problem.Of(new Subject(SubjectKind.Variable, v.Name), $"two variables called {v.Name}"));
                continue;
            }
            Variables[v.Name] = (0, 0, Unknown);
            try
            {
                Variables[v.Name] = Add(v.Name, Type(v.Type), v.Default, v.Exported);
            }
            catch (CompileError e)
            {
                problems.Add(Problem.Of(new Subject(SubjectKind.Variable, v.Name), $"variable {v.Name}: {e.Words}"));
            }
        }
        foreach (var message in Catalog.File.Messages) LayMessage(message, problems);
    }

    /// <summary>The most values the VM passes at once.</summary>
    public const int MostParams = 32;

    void LayMessage(Message message, List<Problem> problems)
    {
        void Tell(FormattableString words) => problems.Add(Problem.Of(new Subject(SubjectKind.Message, message.Name), $"message {message.Name}: {words}"));
        if (message.Params.Count > MostParams) Tell($"{message.Params.Count} values, more than the {MostParams} one can have");
        foreach (var twice in message.Params.GroupBy(p => p.Name).Where(g => g.Count() > 1)) Tell($"two values called {twice.Key}");
        var values = new List<ParamImage>();
        foreach (var p in message.Params)
        {
            try { values.Add(Told(p)); }
            catch (CompileError e) { Tell($"{p.Name}: {e.Words}"); }
        }
        Image.Messages.Add(new(message.Name, Signature(message.Params.Select(p => p.Type), ""), values));
    }

    /// <summary>A parameter as the image tells it to who gives it a value.</summary>
    public ParamImage Told(Param p)
    {
        var t = Type(p.Type);
        return new(p.Name, (uint)t.Size, p.Default == null ? null : Initial(t, p.Default));
    }

    int size, align = 1;

    (int Index, int Offset, TypeInfo Type) Add(string name, TypeInfo t, JsonNode? first, bool isExported, bool isHidden = false)
    {
        int a = Math.Clamp(t.Alignment, 1, 16);
        size = (size + a - 1) & -a;
        var added = (Image.Variables.Count, size, t);
        Image.Variables.Add(new(name, t.Name, (uint)size, (uint)t.Size, first == null ? null : Initial(t, first), isExported) { Hidden = isHidden });
        size += t.Size;
        align = Math.Max(align, a);
        Image.InstanceSize = (uint)((size + align - 1) & -align);
        Image.InstanceAlign = (uint)align;
        return added;
    }

    readonly Dictionary<string, (int Index, int Offset, TypeInfo Type)> kept = [];

    /// <summary>A variable of a node's own, one on each thing the graph is on as the graph's are, which nobody is shown.</summary>
    public (int Index, int Offset, TypeInfo Type) Kept(string name, TypeInfo t, JsonNode? first)
    {
        while (Variables.ContainsKey(name)) name += "'";
        if (!kept.TryGetValue(name, out var variable)) return kept[name] = Add(name, t, first, false, isHidden: true);
        if (variable.Type != t) throw new InvalidOperationException($"it keeps {name} as a {variable.Type.Name} and as a {t.Name}");
        if (first != null) Image.Variables[variable.Index] = Image.Variables[variable.Index] with { Initial = Initial(t, first) };
        return variable;
    }

    /// <summary>What a variable starts as, or a parameter is. Its text is named where it goes, in the strings: the VM copies it for each instance.</summary>
    byte[] Initial(TypeInfo t, JsonNode value)
    {
        var texts = new List<(int At, string Text)>();
        var initial = Bytes(t, value, texts);
        foreach (var (at, s) in texts)
        {
            var (offset, length) = Image.Text(s);
            BinaryPrimitives.WriteUInt32LittleEndian(initial.AsSpan(at), offset);
            BinaryPrimitives.WriteUInt32LittleEndian(initial.AsSpan(at + 4), length);
        }
        return initial;
    }

    public uint Import(ImportKind kind, string name, string signature)
    {
        if (imports.TryGetValue((kind, name, signature), out uint i)) return i;
        Image.Imports.Add(new(kind, name, signature));
        return imports[(kind, name, signature)] = (uint)(Image.Imports.Count - 1);
    }

    /// <summary>Whether a value of <paramref name="t"/> is or has text: a pointer, which no constant can hold, and which a
    /// variable owns.</summary>
    public bool HoldsText(TypeInfo t) => t.Kind == TypeKind.String || t.Kind == TypeKind.Array && t.Item.Length > 0 && HoldsText(Type(t.Item)) ||
                                         t.Kind == TypeKind.Record && t.Fields.Any(field => HoldsText(Type(field.Type)));

    /// <summary>"a,b:r", as the VM checks an import's or a function's against the engine.</summary>
    public static string Signature(IEnumerable<string> types, string result) => string.Join(",", types) + ":" + result;

    /// <summary>A value of t as JSON gives it, laid out as t is: a number, a bool, an enum's name, an array or object of a
    /// record's fields, a UUID's text for a record of its bytes. A field that is not given is as in a new one. Text is left zero, and added to <paramref name="texts"/> with where it goes.</summary>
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
        if (v == null)
        {
            if (t.Kind != TypeKind.Record) return;
            v = new JsonObject();
        }
        try
        {
            switch (t.Kind)
            {
                case TypeKind.Bool: b[0] = (byte)(Number(v) != 0 ? 1 : 0); break;
                case TypeKind.Int or TypeKind.Enum when t.IsWhole:
                    var whole = Whole(t, v);
                    for (int i = 0; i < t.Size; i++) b[i] = (byte)(whole >> (8 * i));
                    break;
                case TypeKind.Float when t.Size == 2: BinaryPrimitives.WriteHalfLittleEndian(b, (Half)Number(v, (double)Half.MaxValue)); break;
                case TypeKind.Float when t.Size == 4: BinaryPrimitives.WriteSingleLittleEndian(b, (float)Number(v, float.MaxValue)); break;
                case TypeKind.Float when t.Size == 8: BinaryPrimitives.WriteDoubleLittleEndian(b, Number(v)); break;
                case TypeKind.String: texts.Add((at, TextOf(v))); break;
                case TypeKind.Record when v is JsonArray or JsonObject:
                    for (int i = 0; i < t.Fields.Count; i++)
                    {
                        var fl = t.Fields[i];
                        var x = (v is JsonArray a ? (i < a.Count ? a[i] : null) : v[fl.Name]) ?? fl.Default;
                        if (x == null && Api.Type(fl.Type)?.Kind != TypeKind.Record) continue;
                        var ft = Type(fl.Type, node);
                        Write(b.Slice(fl.Offset, ft.Size), at + fl.Offset, ft, x, texts, node);
                    }
                    break;
                case TypeKind.Record when t.Size == UuidSize && v.GetValueKind() == JsonValueKind.String: Uuid(v.GetValue<string>()).TryWriteBytes(b, bigEndian: true, out _); break;
                // Nothing, as an editor may write it for what has no value in a file: a handle's or a list's.
                default:
                    if (v is not (JsonArray { Count: 0 } or JsonObject { Count: 0 }) && (v.GetValueKind() != JsonValueKind.Number || Number(v) != 0)) throw new FormatException();
                    break;
            }
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or ArgumentException)
        {
            throw new CompileError(node, $"{Shown(v)} is not a {t.Name}");
        }
        catch (OverflowException)
        {
            throw new CompileError(node, $"{Shown(v)} does not fit a {t.Name}");
        }
    }

    const int UuidSize = 16;

    /// <summary>The UUID of a text, which may have a scheme before it, as "uid://", or be empty for none.</summary>
    static Guid Uuid(string text) => text.Length == 0 ? default : Guid.Parse(text[(text.LastIndexOf('/') + 1)..]);

    /// <summary>Whether a whole number is one of those of t's size. An unsigned one may be written as the negative number of the
    /// same bits, and one described without its bits as either.</summary>
    public static bool Holds(TypeInfo t, Int128 whole)
    {
        int bits = 8 * t.Size;
        return whole >= -(Int128.One << bits - 1) && whole < Int128.One << (t.Signed ? bits - 1 : bits);
    }

    public static bool Holds(TypeInfo t, double whole) => Math.Abs(whole) < Math.Pow(2, 64) && Holds(t, (Int128)whole);

    /// <summary>A number or an enum's name as a whole number of t's size: one that t does not hold overflows. A fraction is cut
    /// off.</summary>
    static Int128 Whole(TypeInfo t, JsonNode v)
    {
        Int128 whole;
        if (t.Kind == TypeKind.Enum && v.GetValueKind() == JsonValueKind.String)
        {
            string name = v.GetValue<string>();
            int member = t.Members.FindIndex(m => m.Name == name);
            whole = member >= 0 ? t.Members[member].Value : throw new FormatException();
        }
        else if (v is JsonValue number && number.TryGetValue(out long small)) whole = small;
        else if (v.GetValueKind() != JsonValueKind.Number || !Int128.TryParse(v.ToJsonString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out whole))
        {
            whole = checked((Int128)Number(v));
        }
        return Holds(t, whole) ? whole : throw new OverflowException();
    }

    /// <summary>A number no larger than a type's largest, which infinity is not meant by.</summary>
    static double Number(JsonNode v, double largest) => Number(v) is var number && double.IsFinite(number) && Math.Abs(number) > largest ? throw new OverflowException() : number;

    static double Number(JsonNode v) => v.GetValueKind() switch
    {
        JsonValueKind.True => 1,
        JsonValueKind.False => 0,
        JsonValueKind.Number => v.AsValue().TryGetValue(out double number) ? number : double.Parse(v.ToJsonString(), CultureInfo.InvariantCulture),
        _ => throw new FormatException(),
    };

    /// <summary>A value as a problem quotes it: its JSON, cut when it is long, or what C# calls a number that JSON cannot write.</summary>
    static string Shown(JsonNode v)
    {
        const int Longest = 60;
        string s;
        try { s = v.ToJsonString(); }
        catch (ArgumentException) { s = v.AsValue().TryGetValue(out double number) ? number.ToString(CultureInfo.InvariantCulture) : "a value JSON has no way to write"; }
        return s.Length <= Longest ? s : s[..Longest] + "...";
    }
}
