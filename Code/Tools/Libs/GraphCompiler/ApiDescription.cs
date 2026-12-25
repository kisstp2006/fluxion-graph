// SPDX-License-Identifier: MIT OR Apache-2.0
// The engine's scripting API as fx_scripting_api_describe gives it: what a
// graph may call, handle, emit and be called as, and the types they use.
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fluxion.Graph.Compiler;

/// <summary>A reflection type's kind, in fluxion_reflect.h's order.</summary>
public enum TypeKind { Void, Bool, Int, Float, Enum, Pointer, String, Array, List, Map, Record, Variant, Optional, Function, Opaque, Type }

public readonly record struct FieldInfo(string Name, string Type, int Offset);

public sealed record TypeInfo(string Name, TypeKind Kind, int Size, int Alignment, int Bits = 0, bool Signed = false)
{
    /// <summary>A record's plain fields, by offset; properties and bit fields are left out.</summary>
    public List<FieldInfo> Fields { get; init; } = [];
    /// <summary>What an array, a list, an optional or a pointer is of.</summary>
    public string Item { get; init; } = "";
    /// <summary>An enum's names and what each is.</summary>
    public List<(string Name, long Value)> Members { get; init; } = [];

    /// <summary>A whole number, an enum's included, of 1, 2, 4 or 8 bytes: one the compiler works with.</summary>
    internal bool IsWhole => Kind is TypeKind.Int or TypeKind.Enum && Size is 1 or 2 or 4 or 8;
    /// <summary>Whether a whole number is below zero with its highest bit set. One described without its bits is taken to be.</summary>
    internal bool IsSigned => Signed || Bits == 0;
}

/// <summary>A parameter; <see cref="Default"/> is what a call that leaves it unset gives, when the API says.</summary>
public readonly record struct ParamInfo(string Name, string Type, JsonNode? Default = null);

public sealed record FunctionInfo(string Name, string Doc, List<ParamInfo> Params, string Result, uint Flags)
{
    /// <summary>The class a method is of; its handle is its first parameter.</summary>
    public string Class { get; init; } = "";
    /// <summary>One with no effect: a node of it has no run pins, and is worked out where its value is wanted.</summary>
    public bool Pure => (Flags & ApiDescription.PureFlag) != 0 && !TakesTime;
    /// <summary>One that may be done only later: the graph waits at it, and has its result then.</summary>
    public bool TakesTime => (Flags & ApiDescription.TakesTimeFlag) != 0;
}

public sealed record EventInfo(string Name, string Doc, string Payload);

public sealed record HookInfo(string Name, string Doc, List<ParamInfo> Params, string Result);

public sealed record ClassInfo(string Name, string Doc, string Type, string Base, List<FunctionInfo> Methods);

public sealed class ApiDescription
{
    /// <summary>The flag of a function's that marks it pure, as the graph reads it: the engine sets it on a ScriptFunction.</summary>
    public const uint PureFlag = 1;
    /// <summary>The flag of one that takes time: called by a graph it may ask <see cref="GraphRuntime.Later"/> for a number
    /// and be finished by that. Its result is declared as what it gives in the end.</summary>
    public const uint TakesTimeFlag = 2;

    /// <summary>The type of a handle to an engine object: what SELF gives and a method takes first.</summary>
    public string Handle = "";
    public Dictionary<string, FunctionInfo> Functions = [];
    public Dictionary<string, ClassInfo> Classes = [];
    public Dictionary<string, EventInfo> Events = [];
    public Dictionary<string, HookInfo> Hooks = [];
    public Dictionary<string, TypeInfo> Types = [];

    /// <summary>What the registry calls the scalars a node works in when nothing else says: a comparison's bool, a loop's index.</summary>
    public string Bool = "bool", Int = "int", Long = "long", Float = "float", Double = "double";

    public TypeInfo? Type(string name) => Types.GetValueOrDefault(name);

    /// <summary>A function or a method ("Entity.heal") by its whole name.</summary>
    public FunctionInfo? Function(string name)
    {
        if (Functions.TryGetValue(name, out var f)) return f;
        int dot = name.LastIndexOf('.');
        return dot > 0 && Classes.TryGetValue(name[..dot], out var c) ? c.Methods.Find(m => m.Name == name) : null;
    }

    /// <summary>Every function and method, methods by their whole name.</summary>
    public IEnumerable<FunctionInfo> AllFunctions() => Functions.Values.Concat(Classes.Values.SelectMany(c => c.Methods));

    public static ApiDescription Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        var api = new ApiDescription { Handle = GraphFile.Str(r, "handle") };
        var tags = new Dictionary<string, string>();
        foreach (var e in GraphFile.Items(r, "types"))
        {
            var t = new TypeInfo(GraphFile.Str(e, "name"), Enum.Parse<TypeKind>(GraphFile.Str(e, "kind"), true), Number(e, "size"), Number(e, "alignment"),
                                 Number(e, "bits"), e.TryGetProperty("signed", out var s) && s.ValueKind == JsonValueKind.True) { Item = GraphFile.Str(e, "item") };
            foreach (var f in GraphFile.Items(e, "fields"))
                if (f.TryGetProperty("offset", out var at) && !f.TryGetProperty("bit_size", out _))
                    t.Fields.Add(new(GraphFile.Str(f, "name"), GraphFile.Str(f, "type"), at.GetInt32()));
            foreach (var x in GraphFile.Items(e, "members"))
                if (x.TryGetProperty("value", out var value) && value.TryGetInt64(out long number)) t.Members.Add((GraphFile.Str(x, "name"), number));
            api.Types[t.Name] = t;
            if (t.Kind == TypeKind.Enum) tags[t.Name] = GraphFile.Str(e, "tag");
        }
        // An enum's bits are those of the whole number it is kept in.
        foreach (var (name, tag) in tags)
            if (api.Type(tag) is { } number) api.Types[name] = api.Types[name] with { Bits = number.Bits, Signed = number.Signed };
        foreach (var e in GraphFile.Items(r, "functions"))
        {
            var f = ReadFunction(e, null, "");
            api.Functions[f.Name] = f;
        }
        foreach (var e in GraphFile.Items(r, "classes"))
        {
            string name = GraphFile.Str(e, "name");
            var c = new ClassInfo(name, GraphFile.Str(e, "doc"), GraphFile.Str(e, "type"), GraphFile.Str(e, "base"), []);
            foreach (var m in GraphFile.Items(e, "methods")) c.Methods.Add(ReadFunction(m, api.Handle, name));
            api.Classes[name] = c;
        }
        foreach (var e in GraphFile.Items(r, "events"))
            api.Events[GraphFile.Str(e, "name")] = new(GraphFile.Str(e, "name"), GraphFile.Str(e, "doc"), GraphFile.Str(e, "payload"));
        foreach (var e in GraphFile.Items(r, "hooks"))
            api.Hooks[GraphFile.Str(e, "name")] = new(GraphFile.Str(e, "name"), GraphFile.Str(e, "doc"), Params(e), GraphFile.Str(e, "result"));
        api.NameScalars();
        return api;
    }

    /// <summary>The scalars by what the description has of them, so a C registry's "int32_t" is found as well as C#'s "int".</summary>
    void NameScalars()
    {
        foreach (var t in Types.Values)
            switch (t.Kind, t.Bits, t.Signed)
            {
                case (TypeKind.Bool, _, _): Bool = t.Name; break;
                case (TypeKind.Int, 32, true): Int = t.Name; break;
                case (TypeKind.Int, 64, true): Long = t.Name; break;
                case (TypeKind.Float, 32, _): Float = t.Name; break;
                case (TypeKind.Float, 64, _): Double = t.Name; break;
            }
        // A handle's type is described only where something takes one.
        if (Handle.Length > 0) Scalar(Handle, TypeKind.Int, 8, 64, false);
        Scalar(Bool, TypeKind.Bool, 1, 8, false);
        Scalar(Int, TypeKind.Int, 4, 32, true);
        Scalar(Long, TypeKind.Int, 8, 64, true);
        Scalar(Float, TypeKind.Float, 4, 32, true);
        Scalar(Double, TypeKind.Float, 8, 64, true);
    }

    void Scalar(string name, TypeKind kind, int size, int bits, bool signed) => Types.TryAdd(name, new(name, kind, size, size, bits, signed));

    static FunctionInfo ReadFunction(JsonElement e, string? self, string owner)
    {
        var ps = Params(e);
        if (self != null) ps.Insert(0, new("self", self));
        string name = GraphFile.Str(e, "name");
        return new(owner.Length > 0 ? owner + "." + name : name, GraphFile.Str(e, "doc"), ps, GraphFile.Str(e, "result"),
                   e.TryGetProperty("flags", out var fl) ? fl.GetUInt32() : 0) { Class = owner };
    }

    static List<ParamInfo> Params(JsonElement e) =>
        [.. GraphFile.Items(e, "params").Select(p => new ParamInfo(GraphFile.Str(p, "name"), GraphFile.Str(p, "type"),
                                                                   p.TryGetProperty("default", out var d) ? JsonNode.Parse(d.GetRawText()) : null))];

    static int Number(JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : 0;
}
