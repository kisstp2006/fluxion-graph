// SPDX-License-Identifier: MIT OR Apache-2.0
// The engine's scripting API as fx_scripting_api_describe gives it: what a
// graph may call, handle, emit and be called as, and the types they use.
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fluxion.Graph.Compiler;

/// <summary>A reflection type's kind, in fluxion_reflect.h's order.</summary>
public enum TypeKind { Void, Bool, Int, Float, Enum, Pointer, String, Array, List, Map, Record, Variant, Optional, Function, Opaque, Type }

public readonly record struct FieldInfo(string Name, string Type, int Offset)
{
    /// <summary>One that may be read, and never set.</summary>
    public bool ReadOnly { get; init; }
    /// <summary>One read and set by the engine's calls; it lies nowhere.</summary>
    public bool Property { get; init; }
}

public sealed record TypeInfo(string Name, TypeKind Kind, int Size, int Alignment, int Bits = 0, bool Signed = false)
{
    /// <summary>A record's plain fields, by offset; properties and bit fields are left out.</summary>
    public List<FieldInfo> Fields { get; init; } = [];
    /// <summary>A record's properties.</summary>
    public List<FieldInfo> Properties { get; init; } = [];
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

/// <summary>How the engine wants a node of its own to be shown and found; what is left empty is made of its name and its
/// class.</summary>
public sealed record NodeMark(string Title = "", string Group = "", string Icon = "", string Words = "", bool Common = false);

public sealed record FunctionInfo(string Name, string Doc, List<ParamInfo> Params, string Result, uint Flags)
{
    /// <summary>The class a method is of; its handle is its first parameter.</summary>
    public string Class { get; init; } = "";
    public NodeMark Node { get; init; } = new();
    /// <summary>One with no effect: a node of it has no run pins, and is worked out where its value is wanted.</summary>
    public bool Pure => (Flags & ApiDescription.PureFlag) != 0 && !TakesTime;
    /// <summary>One that may be done only later: the graph waits at it, and has its result then.</summary>
    public bool TakesTime => (Flags & ApiDescription.TakesTimeFlag) != 0;
}

public sealed record EventInfo(string Name, string Doc, string Payload)
{
    public NodeMark Node { get; init; } = new();
}

public sealed record HookInfo(string Name, string Doc, List<ParamInfo> Params, string Result);

public sealed record ClassInfo(string Name, string Doc, string Type, string Base, List<FunctionInfo> Methods);

/// <summary>A component a thing may have: what <see cref="Type"/>, a record, has as its fields.</summary>
public sealed record ComponentInfo(string Name, string Doc, string Type)
{
    public NodeMark Node { get; init; } = new();
}

/// <summary>A field of a component, or one within a field that is a record: "position.x".</summary>
public readonly record struct ComponentField(ComponentInfo Component, string Path, string Type, bool CanSet);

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
    public Dictionary<string, ComponentInfo> Components = [];
    public Dictionary<string, EventInfo> Events = [];
    public Dictionary<string, HookInfo> Hooks = [];
    public Dictionary<string, TypeInfo> Types = [];
    /// <summary>The kinds of nodes the engine and its plugins add, in the description's "nodes".</summary>
    public IReadOnlyList<NodeKind> Nodes = [];
    /// <summary>What was called otherwise before, by the old name: a graph that still says it finds it.</summary>
    readonly Dictionary<string, string> formerFunctions = [], formerComponents = [], formerEvents = [];

    /// <summary>What the registry calls the scalars a node works in when nothing else says: a comparison's bool, a loop's index.</summary>
    public string Bool = "bool", Int = "int", Long = "long", Float = "float", Double = "double";
    /// <summary>The type of text; "" when the engine has none.</summary>
    public string Text = "";

    public TypeInfo? Type(string name) => Types.GetValueOrDefault(name);

    /// <summary>A function or a method ("Entity.heal") by its whole name, or one it had before.</summary>
    public FunctionInfo? Function(string name) => Present(name) ?? (formerFunctions.TryGetValue(name, out string? now) ? Present(now) : null);

    public EventInfo? Event(string name) => Events.GetValueOrDefault(name) ?? (formerEvents.TryGetValue(name, out string? now) ? Events.GetValueOrDefault(now) : null);

    public ComponentInfo? Component(string name) =>
        Components.GetValueOrDefault(name) ?? (formerComponents.TryGetValue(name, out string? now) ? Components.GetValueOrDefault(now) : null);

    FunctionInfo? Present(string name)
    {
        if (Functions.TryGetValue(name, out var f)) return f;
        int dot = name.LastIndexOf('.');
        return dot > 0 && Classes.TryGetValue(name[..dot], out var c) ? c.Methods.Find(m => m.Name == name) : null;
    }

    (NodeSet Own, NodeSet Joined)? joined;

    /// <summary>These kinds of nodes and the engine's.</summary>
    internal NodeSet NodesWith(NodeSet own)
    {
        if (Nodes.Count == 0) return own;
        if (joined is not { } known || known.Own != own) joined = known = (own, own.With(Nodes));
        return known.Joined;
    }

    /// <summary>Every function and method, methods by their whole name.</summary>
    public IEnumerable<FunctionInfo> AllFunctions() => Functions.Values.Concat(Classes.Values.SelectMany(c => c.Methods));

    /// <summary>The fields and properties of a component that a graph can hold the values of.</summary>
    public IEnumerable<ComponentField> FieldsOf(ComponentInfo component) =>
        Type(component.Type) is not { } record ? [] :
        record.Fields.Concat(record.Properties).Select(field => Field(component, field.Name)).OfType<ComponentField>();

    /// <summary>A component's field by both names, "Light.energy" or "Light.position.x"; null when there is none, or one a
    /// graph cannot hold: a list, single bits.</summary>
    public ComponentField? Field(string name)
    {
        // Either name may have points in it.
        for (int dot = name.LastIndexOf('.'); dot > 0; dot = name.LastIndexOf('.', dot - 1))
            if (Component(name[..dot]) is { } component && Field(component, name[(dot + 1)..]) is { } field) return field;
        return null;
    }

    ComponentField? Field(ComponentInfo component, string path)
    {
        var (type, field, canSet) = (component.Type, default(FieldInfo), true);
        foreach (string name in path.Split('.'))
        {
            // What a property gives is a value of its own: nothing is set within it, or read.
            if (field.Property || Type(type) is not { Kind: TypeKind.Record } record) return null;
            field = record.Fields.Concat(record.Properties).FirstOrDefault(f => f.Name == name);
            if (field.Name == null) return null;
            type = field.Type;
            canSet &= !field.ReadOnly;
        }
        if (Type(type) is not { } held || !IsHeld(held)) return null;
        // Text set in place would not outlast the call; a property's setter copies it.
        return new(component, path, type, canSet && (field.Property || !KeepsText(held)));
    }

    /// <summary>Whether a copy of the value's bytes, and of its text, is the whole of it.</summary>
    bool IsHeld(TypeInfo t) => t.Kind switch
    {
        TypeKind.List or TypeKind.Map or TypeKind.Void or TypeKind.Variant => false,
        TypeKind.Array => Type(t.Item) is { } item && IsHeld(item),
        TypeKind.Optional => Type(t.Item) is { } item && IsHeld(item) && !KeepsText(item),
        TypeKind.Record => t.Fields.All(f => Type(f.Type) is { } type && IsHeld(type)),
        _ => true,
    };

    bool KeepsText(TypeInfo t) =>
        t.Kind == TypeKind.String || t.Kind == TypeKind.Array && KeepsText(Type(t.Item)!) || t.Kind == TypeKind.Record && t.Fields.Any(f => KeepsText(Type(f.Type)!));

    public static ApiDescription Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        var api = new ApiDescription { Handle = GraphFile.Str(r, "handle") };
        var tags = new Dictionary<string, string>();
        foreach (var e in GraphFile.Items(r, "types"))
        {
            var t = new TypeInfo(GraphFile.Str(e, "name"), Enum.Parse<TypeKind>(GraphFile.Str(e, "kind"), true), Number(e, "size"), Number(e, "alignment"),
                                 Number(e, "bits"), IsSet(e, "signed")) { Item = GraphFile.Str(e, "item") };
            foreach (var f in GraphFile.Items(e, "fields"))
            {
                var field = new FieldInfo(GraphFile.Str(f, "name"), GraphFile.Str(f, "type"), Number(f, "offset")) { ReadOnly = IsSet(f, "read_only"), Property = IsSet(f, "property") };
                if (field.Property) t.Properties.Add(field);
                else if (f.TryGetProperty("offset", out _) && !f.TryGetProperty("bit_size", out _)) t.Fields.Add(field);
            }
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
            Former(e, api.formerFunctions, f.Name);
        }
        foreach (var e in GraphFile.Items(r, "classes"))
        {
            string name = GraphFile.Str(e, "name");
            var c = new ClassInfo(name, GraphFile.Str(e, "doc"), GraphFile.Str(e, "type"), GraphFile.Str(e, "base"), []);
            foreach (var x in GraphFile.Items(e, "methods"))
            {
                var method = ReadFunction(x, api.Handle, name);
                c.Methods.Add(method);
                // By each name the class had, with each the method had.
                string own = GraphFile.Str(x, "name");
                foreach (string owner in NodeKind.Strings(e, "former").Prepend(name))
                    foreach (string called in NodeKind.Strings(x, "former").Prepend(own)) api.formerFunctions[owner + "." + called] = method.Name;
            }
            api.Classes[name] = c;
        }
        foreach (var e in GraphFile.Items(r, "components"))
        {
            var c = new ComponentInfo(GraphFile.Str(e, "name"), GraphFile.Str(e, "doc"), GraphFile.Str(e, "type")) { Node = Mark(e) };
            api.Components[c.Name] = c;
            Former(e, api.formerComponents, c.Name);
        }
        foreach (var e in GraphFile.Items(r, "events"))
        {
            var v = new EventInfo(GraphFile.Str(e, "name"), GraphFile.Str(e, "doc"), GraphFile.Str(e, "payload")) { Node = Mark(e) };
            api.Events[v.Name] = v;
            Former(e, api.formerEvents, v.Name);
        }
        foreach (var e in GraphFile.Items(r, "hooks"))
            api.Hooks[GraphFile.Str(e, "name")] = new(GraphFile.Str(e, "name"), GraphFile.Str(e, "doc"), Params(e), GraphFile.Str(e, "result"));
        api.Nodes = NodeSet.Read(r);
        api.NameScalars();
        return api;
    }

    static void Former(JsonElement e, Dictionary<string, string> names, string now)
    {
        foreach (string name in NodeKind.Strings(e, "former")) names[name] = now;
    }

    /// <summary>What the engine's mark says of a node: {"node": {"title": ..., "group": ..., "icon": ..., "words": ..., "common": true}}.</summary>
    static NodeMark Mark(JsonElement e) => e.TryGetProperty("node", out var n)
        ? new(GraphFile.Str(n, "title"), GraphFile.Str(n, "group"), GraphFile.Str(n, "icon"), GraphFile.Str(n, "words"), n.ValueKind == JsonValueKind.Object && NodeKind.Is(n, "common")) : new();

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
                case (TypeKind.String, _, _) when Text.Length == 0: Text = t.Name; break;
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
                   e.TryGetProperty("flags", out var fl) ? fl.GetUInt32() : 0) { Class = owner, Node = Mark(e) };
    }

    static List<ParamInfo> Params(JsonElement e) =>
        [.. GraphFile.Items(e, "params").Select(p => new ParamInfo(GraphFile.Str(p, "name"), GraphFile.Str(p, "type"),
                                                                   p.TryGetProperty("default", out var d) ? JsonNode.Parse(d.GetRawText()) : null))];

    static bool IsSet(JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;

    static int Number(JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : 0;
}
