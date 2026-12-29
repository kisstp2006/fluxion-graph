// SPDX-License-Identifier: MIT OR Apache-2.0
// The engine's scripting API as fx_scripting_api_describe gives it: what a
// graph may call, handle, emit and be called as, and the types they use.
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fluxion.Graph.Compiler;

/// <summary>A reflection type's kind, in fluxion_reflect.h's order.</summary>
public enum TypeKind { Void, Bool, Int, Float, Enum, Pointer, String, Array, List, Map, Record, Variant, Optional, Function, Opaque, Type }

public sealed record FieldInfo(string Name, string Type, int Offset)
{
    /// <summary>One that may be read, and never set.</summary>
    public bool ReadOnly { get; init; }
    /// <summary>One read and set by the engine's calls; it lies nowhere.</summary>
    public bool Property { get; init; }
    /// <summary>For a handle to an asset, the asset's kind, as "texture".</summary>
    public string Kind { get; init; } = "";
    /// <summary>For the id of a file, the endings such a file may have, as "wav"; none where any will do.</summary>
    public IReadOnlyList<string> Endings { get; init; } = [];
    /// <summary>What it is in a new one of its record; null for nought.</summary>
    public JsonNode? Default { get; init; }
    /// <summary>The engine's own: no node is offered for it.</summary>
    public bool Hidden { get; init; }
    /// <summary>What it was called before.</summary>
    internal IReadOnlyList<string> Former { get; init; } = [];

    internal bool IsCalled(string name) => Name == name || Former.Contains(name);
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
public readonly record struct ParamInfo(string Name, string Type, JsonNode? Default = null)
{
    /// <summary>For a handle to an asset, the asset's kind, as "sound".</summary>
    public string Kind { get; init; } = "";
    /// <summary>For the id of a file, the endings such a file may have, as "wav"; none where any will do.</summary>
    public IReadOnlyList<string> Endings { get; init; } = [];
    /// <summary>A thing that is the graph's own unless one is wired, as a method's.</summary>
    public bool IsOwn { get; init; }
}

/// <summary>How the engine wants a node of its own to be shown and found; what is left empty is made of its name and its
/// class.</summary>
public sealed record NodeMark(string Title = "", string Group = "", string Icon = "", string Words = "", bool Common = false)
{
    /// <summary>What its sockets are called, by their names, where that is not the name in words.</summary>
    public IReadOnlyDictionary<string, string> Sockets { get; init; } = new Dictionary<string, string>();

    /// <summary>With the group and the icon of the class it is of, where it has none of its own.</summary>
    internal NodeMark Of(ClassInfo? owner) => owner == null ? this : this with { Group = Group.Length > 0 ? Group : owner.Node.Group, Icon = Icon.Length > 0 ? Icon : owner.Node.Icon };
}

public sealed record FunctionInfo(string Name, string Doc, List<ParamInfo> Params, string Result, uint Flags)
{
    /// <summary>The class a method is of; its handle is its first parameter.</summary>
    public string Class { get; init; } = "";
    public NodeMark Node { get; init; } = new();
    /// <summary>For a handle to an asset, the kind of what it gives.</summary>
    public string ResultKind { get; init; } = "";
    /// <summary>What it takes, as what a function of the graph's own does.</summary>
    internal List<Param> Given { get; } = [.. Params.Select(p => new Param(p.Name, p.Type, p.Default))];
    /// <summary>One with no effect: a node of it has no run pins, and is worked out where its value is wanted.</summary>
    public bool Pure => (Flags & ApiDescription.PureFlag) != 0 && !TakesTime;
    /// <summary>One that may be done only later: the graph waits at it, and has its result then.</summary>
    public bool TakesTime => (Flags & ApiDescription.TakesTimeFlag) != 0;
}

public sealed record EventInfo(string Name, string Doc, string Payload)
{
    public NodeMark Node { get; init; } = new();
    /// <summary>The function that sends it to one thing, which it takes first and what comes with it after; "" for one that only
    /// everybody can be told of.</summary>
    public string Send { get; init; } = "";
}

public sealed record HookInfo(string Name, string Doc, List<ParamInfo> Params, string Result)
{
    public NodeMark Node { get; init; } = new();
}

public sealed record ClassInfo(string Name, string Doc, string Type, string Base, List<FunctionInfo> Methods)
{
    /// <summary>A script class of the game's own.</summary>
    public bool IsScript { get; init; }
    /// <summary>Its handles are those of things: a method that is told of none is of the thing the graph is on.</summary>
    public bool IsOfThings { get; init; }
    /// <summary>What can be read of a script on a thing, and set.</summary>
    public IReadOnlyList<ScriptField> Fields { get; init; } = [];
    public NodeMark Node { get; init; } = new();
}

/// <summary>A field of a script class: its methods get_name and set_name read and set it. One without the second can only be
/// read.</summary>
public sealed record ScriptField(string Class, string Name, string Type, string Doc)
{
    public bool CanSet { get; init; }
    public string Kind { get; init; } = "";
    public IReadOnlyList<string> Endings { get; init; } = [];
    public NodeMark Node { get; init; } = new();
    /// <summary>"Night.power".</summary>
    public string FullName => Class + "." + Name;
    internal string Getter => $"{Class}.{Get}{Name}";
    internal string Setter => $"{Class}.{Set}{Name}";
    internal const string Get = "get_", Set = "set_";
}

/// <summary>A list the engine holds, by the type of its handle, and the type of what is in it. Its functions are called after
/// it: list.count(list), list.at(list, index), list.add(list, item), list.remove(list, item), list.has(list, item), and
/// list.taken(list), a copy that nobody changes, with list.done(copy) once a loop over it is over; where there is
/// list.fill(list, from), a variable's list stays its own and takes what the other holds when it is set.</summary>
public sealed record ListInfo(string Type, string Item)
{
    /// <summary>What it is called in words, as "list of things".</summary>
    public string Title { get; init; } = "";
    internal const string Count = "count", At = "at", Add = "add", Remove = "remove", Has = "has", Taken = "taken", Done = "done", Fill = "fill";
    internal static readonly string[] All = [Count, At, Add, Remove, Has, Taken, Done, Fill];
    internal string Function(string what) => Type + "." + what;
}

/// <summary>A component a thing may have: what <see cref="Type"/>, a record, has as its fields.</summary>
public sealed record ComponentInfo(string Name, string Doc, string Type)
{
    public NodeMark Node { get; init; } = new();
}

/// <summary>A field of a component, or one within a field that is a record: "position.x".</summary>
public readonly record struct ComponentField(ComponentInfo Component, string Path, string Type, bool CanSet)
{
    /// <summary>For a handle to an asset, the asset's kind.</summary>
    public string Kind { get; init; } = "";
    public IReadOnlyList<string> Endings { get; init; } = [];
    /// <inheritdoc cref="FieldInfo.Default"/>
    public JsonNode? Default { get; init; }
    public string FullName => Component.Name + "." + Path;
}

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
    /// <summary>The lists the engine holds, by the type of a handle to one.</summary>
    public Dictionary<string, ListInfo> Lists = [];
    public Dictionary<string, TypeInfo> Types = [];
    /// <summary>The kinds of nodes the engine and its plugins add, in the description's "nodes".</summary>
    public IReadOnlyList<NodeKind> Nodes = [];
    /// <summary>What was called otherwise before, by the old name: a graph that still says it finds it.</summary>
    readonly Dictionary<string, string> formerFunctions = [], formerComponents = [], formerEvents = [], formerFields = [];
    readonly Dictionary<string, FunctionInfo> methods = [];
    readonly Dictionary<string, ScriptField> scriptFields = [];
    /// <summary>The functions that other nodes than a call stand for: a field's, a list's, those that send a message.</summary>
    readonly HashSet<string> hidden = [];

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

    FunctionInfo? Present(string name) => Functions.GetValueOrDefault(name) ?? methods.GetValueOrDefault(name);

    /// <summary>A script class's field by both names, "Night.power", or by those it had before.</summary>
    public ScriptField? FieldOfScript(string name) =>
        scriptFields.GetValueOrDefault(name) ?? (formerFields.TryGetValue(name, out string? now) ? scriptFields.GetValueOrDefault(now) : null);

    public ListInfo? List(string type) => Lists.GetValueOrDefault(type);

    sealed record Joined(NodeSet Own, NodeSet All);
    /// <summary>The kinds last asked for. Threads that ask at once each make them, and either will do.</summary>
    volatile Joined? joined;

    /// <summary>These kinds of nodes and the engine's.</summary>
    internal NodeSet NodesWith(NodeSet own)
    {
        if (Nodes.Count == 0) return own;
        if (joined is not { } known || known.Own != own) joined = known = new(own, own.With(Nodes));
        return known.All;
    }

    sealed record KnownOffers(NodeSet Of, List<OfferedRows> Rows);
    volatile KnownOffers? offers;

    /// <summary>What these kinds of nodes are offered as, found out once and not for each graph.</summary>
    internal List<OfferedRows> OffersOf(NodeSet nodes, Func<List<OfferedRows>> find)
    {
        if (offers is not { } known || known.Of != nodes) offers = known = new(nodes, find());
        return known.Rows;
    }

    /// <summary>Every function and method, methods by their whole name.</summary>
    public IEnumerable<FunctionInfo> AllFunctions() => Functions.Values.Concat(Classes.Values.SelectMany(c => c.Methods));

    /// <summary>Whether a palette offers a call of it: not of those that nodes of other kinds stand for.</summary>
    public bool IsOffered(FunctionInfo function) => !hidden.Contains(function.Name);

    /// <summary>The fields and properties of a component that a graph can hold the values of, without those the engine keeps to
    /// itself.</summary>
    public IEnumerable<ComponentField> FieldsOf(ComponentInfo component) =>
        Type(component.Type) is not { } record ? [] :
        record.Fields.Concat(record.Properties).Where(field => !field.Hidden).Select(field => Field(component, field.Name)).OfType<ComponentField>();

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
        var (type, canSet) = (component.Type, true);
        FieldInfo? field = null;
        var names = new List<string>();
        foreach (string name in path.Split('.'))
        {
            // What a property gives is a value of its own: nothing is set within it, or read.
            if (field is { Property: true } || Type(type) is not { Kind: TypeKind.Record } record) return null;
            // What is called so now, before what was: a name may have gone from one to another.
            field = record.Fields.Find(f => f.Name == name) ?? record.Properties.Find(f => f.Name == name) ??
                    record.Fields.Find(f => f.IsCalled(name)) ?? record.Properties.Find(f => f.IsCalled(name));
            if (field == null) return null;
            names.Add(field.Name);
            type = field.Type;
            canSet &= !field.ReadOnly;
        }
        if (Type(type) is not { } held || !IsHeld(held)) return null;
        // Text set in place would not outlast the call; a property's setter copies it.
        return new(component, string.Join('.', names), type, canSet && (field!.Property || !KeepsText(held))) { Kind = field!.Kind, Endings = field.Endings, Default = field.Default };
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

    internal bool KeepsText(TypeInfo t) =>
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
            // It may be said of the whole record: a turn that turns nothing has a 1 in it.
            var whole = Default(e) as JsonArray;
            foreach (var f in GraphFile.Items(e, "fields"))
            {
                var field = new FieldInfo(GraphFile.Str(f, "name"), GraphFile.Str(f, "type"), Number(f, "offset"))
                {
                    ReadOnly = IsSet(f, "read_only"), Property = IsSet(f, "property"), Hidden = IsSet(f, "hidden"), Kind = GraphFile.Str(f, "kind"),
                    Endings = NodeKind.Strings(f, "endings"), Former = NodeKind.Strings(f, "former"), Default = Default(f) ?? (whole?.Count > t.Fields.Count ? whole[t.Fields.Count] : null),
                };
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
        foreach (var e in GraphFile.Items(r, "classes")) api.AddClass(GraphFile.Str(e, "name"), e);
        foreach (var e in GraphFile.Items(r, "components"))
        {
            var c = new ComponentInfo(GraphFile.Str(e, "name"), GraphFile.Str(e, "doc"), GraphFile.Str(e, "type")) { Node = Mark(e) };
            api.Components[c.Name] = c;
            Former(e, api.formerComponents, c.Name);
        }
        foreach (var e in GraphFile.Items(r, "events"))
        {
            var v = new EventInfo(GraphFile.Str(e, "name"), GraphFile.Str(e, "doc"), GraphFile.Str(e, "payload")) { Node = Mark(e), Send = GraphFile.Str(e, "send") };
            api.Events[v.Name] = v;
            if (v.Send.Length > 0) api.hidden.Add(v.Send);
            Former(e, api.formerEvents, v.Name);
        }
        foreach (var e in GraphFile.Items(r, "hooks"))
            api.Hooks[GraphFile.Str(e, "name")] = new(GraphFile.Str(e, "name"), GraphFile.Str(e, "doc"), Params(e), GraphFile.Str(e, "result")) { Node = Mark(e) };
        foreach (var e in GraphFile.Items(r, "lists"))
        {
            var list = new ListInfo(GraphFile.Str(e, "type"), GraphFile.Str(e, "item")) { Title = GraphFile.Str(e, "title") };
            api.Lists[list.Type] = list;
            foreach (string what in ListInfo.All) api.hidden.Add(list.Function(what));
        }
        api.Nodes = NodeSet.Read(r);
        api.NameScalars();
        return api;
    }

    void AddClass(string name, JsonElement e)
    {
        bool isScript = IsSet(e, "script");
        var own = new List<FunctionInfo>();
        foreach (var x in GraphFile.Items(e, "methods"))
        {
            var method = ReadFunction(x, Handle, name);
            own.Add(method);
            methods.TryAdd(method.Name, method);
        }
        FormerOf(formerFunctions, "methods");
        var fields = new List<ScriptField>();
        foreach (var x in GraphFile.Items(e, "fields"))
        {
            var field = new ScriptField(name, GraphFile.Str(x, "name"), GraphFile.Str(x, "type"), GraphFile.Str(x, "doc"))
            {
                Kind = GraphFile.Str(x, "kind"), Endings = NodeKind.Strings(x, "endings"), Node = Mark(x),
            };
            if (!methods.ContainsKey(field.Getter)) continue;
            field = field with { CanSet = methods.ContainsKey(field.Setter) };
            fields.Add(field);
            scriptFields[field.FullName] = field;
            hidden.Add(field.Getter);
            hidden.Add(field.Setter);
        }
        FormerOf(formerFields, "fields");
        Classes[name] = new(name, GraphFile.Str(e, "doc"), GraphFile.Str(e, "type"), GraphFile.Str(e, "base"), own)
        {
            IsScript = isScript, IsOfThings = isScript || IsSet(e, "of_things"), Fields = fields, Node = Mark(e),
        };

        // By each name the class had, with each its members had: first those they have now, for a name may have gone from one to
        // another.
        void FormerOf(Dictionary<string, string> names, string members)
        {
            var called = NodeKind.Strings(e, "former").Prepend(name).ToList();
            foreach (bool now in new[] { true, false })
                foreach (var x in GraphFile.Items(e, members))
                    foreach (string member in now ? [GraphFile.Str(x, "name")] : NodeKind.Strings(x, "former"))
                        foreach (string owner in called) names.TryAdd(owner + "." + member, name + "." + GraphFile.Str(x, "name"));
        }
    }

    static void Former(JsonElement e, Dictionary<string, string> names, string now)
    {
        foreach (string name in NodeKind.Strings(e, "former")) names[name] = now;
    }

    /// <summary>What the engine's mark says of a node: {"node": {"title": ..., "group": ..., "icon": ..., "words": ..., "common": true,
    /// "sockets": {"x": "Across"}}}.</summary>
    static NodeMark Mark(JsonElement e)
    {
        if (!e.TryGetProperty("node", out var n) || n.ValueKind != JsonValueKind.Object) return new();
        var mark = new NodeMark(GraphFile.Str(n, "title"), GraphFile.Str(n, "group"), GraphFile.Str(n, "icon"), GraphFile.Str(n, "words"), NodeKind.Is(n, "common"));
        return !n.TryGetProperty("sockets", out var sockets) || sockets.ValueKind != JsonValueKind.Object ? mark
            : mark with { Sockets = sockets.EnumerateObject().Where(s => s.Value.ValueKind == JsonValueKind.String).ToDictionary(s => s.Name, s => s.Value.GetString()!) };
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
                case (TypeKind.String, _, _) when Text.Length == 0: Text = t.Name; break;
            }
        // A handle's type is described only where something takes one.
        if (Handle.Length > 0) Scalar(Handle, TypeKind.Int, 8, 64, false);
        foreach (string list in Lists.Keys) Scalar(list, TypeKind.Int, 8, 64, false);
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
                   e.TryGetProperty("flags", out var fl) ? fl.GetUInt32() : 0) { ResultKind = GraphFile.Str(e, "result_kind"), Class = owner, Node = Mark(e) };
    }

    static List<ParamInfo> Params(JsonElement e) =>
        [.. GraphFile.Items(e, "params").Select(p => new ParamInfo(GraphFile.Str(p, "name"), GraphFile.Str(p, "type"),
                                                                   Default(p)) { Kind = GraphFile.Str(p, "kind"), Endings = NodeKind.Strings(p, "endings"), IsOwn = IsSet(p, "own") })];

    static JsonNode? Default(JsonElement e) => e.TryGetProperty("default", out var given) ? JsonNode.Parse(given.GetRawText()) : null;

    static bool IsSet(JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;

    static int Number(JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : 0;
}
