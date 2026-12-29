// SPDX-License-Identifier: MIT OR Apache-2.0
// A small engine for the compiler's tests to compile against and run on: types
// of every size, functions that keep what they are given, hooks and an event.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Fluxion.Graph;
using Fluxion.Graph.Compiler;
using Fluxion.Reflect;
using Fluxion.Scripting;

#pragma warning disable CS0649 // written through reflection

enum Byte1 : byte { None, One, Many = 200 }
enum SByte1 : sbyte { Down = -5, Level = 0, Up = 5 }
enum Short2 : short { Low = -3000, High = 3000 }
enum UShort2 : ushort { Low = 1, High = 60000 }
enum Int4 { Below = -1, Above = 1 }
enum UInt4 : uint { Low = 1, High = 4000000000 }
enum Long8 : long { Below = -5000000000, Above = 5000000000 }

struct Point
{
    public float X, Y;
}

struct Label
{
    public int Id;
    public ReflectStr Name;
}

struct Night
{
    public float Power;
}

struct Lamp
{
    public float Energy;
    public Point At;
    public ReflectStr Name;
    public int Colour;
}

static class Numbered
{
    /// <summary>A new node with the next number and not any: what a test says of a node stays the same.</summary>
    public static Node Put(this Function f, string kind)
    {
        var n = new Node { Id = (uint)f.Nodes.Count + 1, Kind = kind };
        f.Nodes.Add(n);
        return n;
    }
}

sealed unsafe class World : IDisposable
{
    /// <summary>The things there are, by their handles from 1; what an instance of <see cref="Run"/> is on.</summary>
    public const int Things = 16, Own = 7;
    static readonly Lamp* lamps = (Lamp*)NativeMemory.AllocZeroed(Things, (nuint)sizeof(Lamp));
    static readonly bool[] lit = new bool[Things];

    /// <summary>What each thing's script of the class Night holds; the lists there are, by their handles from 1, and how many
    /// copies of them loops have taken and not given back.</summary>
    public static readonly float[] Power = new float[Things];
    public static readonly List<List<float>> Lists = [];
    public static int Taken;

    static readonly List<string> kept = [];
    static byte* room;

    public const uint Budget = 100_000;

    readonly Registry types = new();
    readonly ScriptApi api;
    readonly ScriptEvents events;
    int loaded;

    public readonly ScriptHost Host;
    public readonly GraphRuntime Vm;
    public readonly ApiDescription Api;
    public readonly uint RunHook, AskHook, DirtyHook, HitEvent, NamedEvent, PairEvent;
    public readonly ScriptEvents Events;

    static GraphRuntime? ticked;
    /// <summary>The numbers "load" and "rest" are to be finished by, in the order they were called.</summary>
    public static readonly List<ulong> Unfinished = [];

    /// <summary>What "keep" and "keep_text" were given since it was last cleared.</summary>
    public List<string> Kept => kept;

    public World()
    {
        types.AddClrTypes();
        api = new(types);
        var (f32, i32, text) = (types.Of<float>(), types.Of<int>(), types.Of<ReflectStr>());
        var point = types.Record<Point>("Point");
        var label = types.Record<Label>("Label");
        api.AddFunction(new("keep", &Keep, default, [f32], ["x"]));
        api.AddFunction(new("keep_text", &KeepText, default, [text], ["text"]));
        api.AddFunction(new("give", &Give, i32, [i32], ["x"]));
        api.AddFunction(new("give_text", &GiveText, text, [i32], ["id"]));
        api.AddFunction(new("add", &Add, f32, [f32, f32], ["a", "b"], flags: ApiDescription.PureFlag));
        api.AddFunction(new("load", &Load, text, [i32], ["id"], flags: ApiDescription.TakesTimeFlag));
        api.AddFunction(new("rest", &Rest, default, [], flags: ApiDescription.TakesTimeFlag));
        api.AddFunction(new("turn", &Turn, point, [point], ["point"]));
        api.AddFunction(new("send_hit", &SendHit, default, [types.Find("fx_scripting_handle"), f32], ["to", "payload"]));
        api.AddFunction(new("nudge", &Nudge, default, [types.Find("fx_scripting_handle"), f32], ["thing", "by"]));
        api.AddClass("Night", types.Record<Night>("Night"), methods:
        [
            new("get_power", &GetPower, f32, [], flags: ApiDescription.PureFlag), new("set_power", &SetPower, default, [f32], ["value"]),
            new("get_size", &GetPower, f32, [], flags: ApiDescription.PureFlag), new("play_thunder", &PlayThunder, default, [f32], ["loudness"]),
        ]);
        var floats = types.DefineScalar("floats", ReflectKind.Int, 64, false);
        api.AddFunction(new("floats.count", &CountOf, i32, [floats], ["list"], flags: ApiDescription.PureFlag));
        api.AddFunction(new("floats.at", &ItemAt, f32, [floats, i32], ["list", "index"], flags: ApiDescription.PureFlag));
        api.AddFunction(new("floats.add", &AddItem, default, [floats, f32], ["list", "item"]));
        api.AddFunction(new("floats.remove", &RemoveItem, types.Of<bool>(), [floats, f32], ["list", "item"]));
        api.AddFunction(new("floats.has", &HasItem, types.Of<bool>(), [floats, f32], ["list", "item"], flags: ApiDescription.PureFlag));
        api.AddFunction(new("floats.taken", &TakeList, floats, [floats], ["list"]));
        api.AddFunction(new("floats.done", &GiveBack, default, [floats], ["list"]));
        api.AddFunction(new("floats.fill", &FillList, default, [floats, floats], ["list", "from"]));
        api.AddComponent("Lamp", types.Record<Lamp>("Lamp"), &GetLamp, &AddLamp, &RemoveLamp, doc: "A light.");
        HitEvent = api.AddEvent("hit", f32);
        NamedEvent = api.AddEvent("named", label);
        PairEvent = api.AddEvent("pair", types.ArrayOf(text, 2));
        // Events are where the description takes the enums from.
        api.AddEvent("e1", types.Enum<Byte1>());
        api.AddEvent("e2", types.Enum<SByte1>());
        api.AddEvent("e3", types.Enum<Short2>());
        api.AddEvent("e4", types.Enum<UShort2>());
        api.AddEvent("e5", types.Enum<Int4>());
        api.AddEvent("e6", types.Enum<UInt4>());
        api.AddEvent("e7", types.Enum<Long8>());
        api.AddEvent("t1", types.Of<byte>());
        api.AddEvent("t2", types.Of<sbyte>());
        api.AddEvent("t3", types.Of<short>());
        api.AddEvent("t4", types.Of<ushort>());
        api.AddEvent("t5", types.Of<uint>());
        api.AddEvent("t6", types.Of<ulong>());
        api.AddEvent("t7", types.Of<long>());
        api.AddEvent("t8", types.Of<double>());
        RunHook = api.AddHook("run");
        AskHook = api.AddHook("ask", i32);
        DirtyHook = api.AddHook("dirty");
        Events = events = new(api);
        Host = new(api, events);
        Vm = ticked = new(Host, "graph", [GraphFile.Extension], budget: Budget);
        description = Marked(api.Describe());
        Api = ApiDescription.Parse(description);
    }

    readonly string description;

    /// <summary>The description of this engine as another version of it would have it. Its graphs run here as long as what they call takes and gives the same.</summary>
    public ApiDescription Described(Action<JsonNode> change)
    {
        var root = JsonNode.Parse(description)!;
        change(root);
        return ApiDescription.Parse(root.ToJsonString());
    }

    /// <summary>One of the things a description lists, by its name.</summary>
    public static JsonNode Named(JsonNode root, string of, string name) => root[of]!.AsArray().First(e => e!["name"]!.GetValue<string>() == name)!;

    /// <summary>The description with what the engine adds to it.</summary>
    static string Marked(string description)
    {
        var root = JsonNode.Parse(description)!;
        root["lists"] = JsonNode.Parse("""[ { "type": "floats", "item": "float", "title": "list of numbers" } ]""");
        Named(root, "events", "hit")["send"] = "send_hit";
        Named(root, "functions", "nudge")["params"]![0]!["own"] = true;
        var night = Named(root, "classes", "Night");
        night["script"] = true;
        night["former"] = new JsonArray("Dusk");
        night["fields"] = JsonNode.Parse("""[ { "name": "power", "type": "float", "doc": "How loud.", "former": ["force"] }, { "name": "size", "type": "float", "doc": "" }, { "name": "gone", "type": "float" } ]""");
        return root.ToJsonString();
    }

    public string Text => Api.Types.Values.First(t => t.Kind == TypeKind.String).Name;

    public ulong Load(byte[] image)
    {
        var status = Host.Load($"res://graph{++loaded}.fxgraph", image, out ulong module);
        if (status != ScriptingStatus.Ok)
            throw new Exception($"the VM refuses what the compiler made: {string.Join("; ", Host.Diagnostics(module).Select(d => d.Message))}");
        return module;
    }

    /// <summary>A graph compiled, loaded and its "run" called on a new instance, its variables set first by
    /// <paramref name="prepare"/>.</summary>
    public GraphInstance Run(GraphFile graph, Action<GraphInstance>? prepare = null)
    {
        var compiled = GraphCompiler.Compile(graph, Api);
        if (compiled.Image == null) throw new Exception("does not compile: " + string.Join("; ", compiled.Problems));
        var instance = Vm.CreateInstance(Load(compiled.Image), Own);
        prepare?.Invoke(instance);
        var status = Host.CallHook(instance.Module, RunHook, (void*)instance.Pointer);
        if (status != ScriptingStatus.Ok) throw new Exception("run: " + string.Join("; ", Host.Diagnostics(instance.Module).Select(d => d.Message)));
        return instance;
    }

    public static T Get<T>(GraphInstance on, string name) where T : unmanaged => *(T*)on.Variable(name)!.Value.Address;

    /// <summary>A thing's lamp, there or not.</summary>
    public static ref Lamp LampOf(ulong thing, bool isLit = true)
    {
        lit[thing] = isLit;
        return ref lamps[thing];
    }

    public static bool HasLamp(ulong thing) => lit[thing];

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void* GetLamp(void* context, ulong thing) => thing < Things && lit[thing] ? lamps + thing : null;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void* AddLamp(void* context, ulong thing)
    {
        if (thing >= Things) return null;
        if (!lit[thing]) lamps[thing] = new() { Energy = 1 };
        lit[thing] = true;
        return lamps + thing;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static byte RemoveLamp(void* context, ulong thing)
    {
        bool had = thing < Things && lit[thing];
        if (had) lit[thing] = false;
        return had ? (byte)1 : (byte)0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Keep(void* context, void** args, void* result) => kept.Add((*(float*)args[0]).ToString(System.Globalization.CultureInfo.InvariantCulture));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void KeepText(void* context, void** args, void* result) => kept.Add(((ReflectStr*)args[0])->ToString());

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Give(void* context, void** args, void* result) => *(int*)result = *(int*)args[0];

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void GiveText(void* context, void** args, void* result)
    {
        const int RoomSize = 32;
        if (room == null) room = (byte*)NativeMemory.Alloc(RoomSize);
        *(ReflectStr*)result = new(room, (nuint)Encoding.UTF8.GetBytes($"text {*(int*)args[0]}", new Span<byte>(room, RoomSize)));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Add(void* context, void** args, void* result) => *(float*)result = *(float*)args[0] + *(float*)args[1];

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void SendHit(void* context, void** args, void* result) => kept.Add($"hit {*(ulong*)args[0]} {*(float*)args[1]}");

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Nudge(void* context, void** args, void* result) => kept.Add($"nudge {*(ulong*)args[0]} {*(float*)args[1]}");

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void GetPower(void* context, void** args, void* result) => *(float*)result = *(ulong*)args[0] < Things ? Power[*(ulong*)args[0]] : 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void SetPower(void* context, void** args, void* result)
    {
        if (*(ulong*)args[0] < Things) Power[*(ulong*)args[0]] = *(float*)args[1];
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void PlayThunder(void* context, void** args, void* result) => kept.Add($"thunder {*(ulong*)args[0]} {*(float*)args[1]}");

    /// <summary>The list of a handle; one that nobody sees for a handle of none.</summary>
    static List<float> ListOf(void* handle) => *(ulong*)handle is > 0 and var h && h <= (ulong)Lists.Count ? Lists[(int)h - 1] : [];

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void CountOf(void* context, void** args, void* result) => *(int*)result = ListOf(args[0]).Count;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void ItemAt(void* context, void** args, void* result)
    {
        var (list, index) = (ListOf(args[0]), *(int*)args[1]);
        *(float*)result = index >= 0 && index < list.Count ? list[index] : -1;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void AddItem(void* context, void** args, void* result) => ListOf(args[0]).Add(*(float*)args[1]);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void RemoveItem(void* context, void** args, void* result) => *(bool*)result = ListOf(args[0]).Remove(*(float*)args[1]);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void HasItem(void* context, void** args, void* result) => *(bool*)result = ListOf(args[0]).Contains(*(float*)args[1]);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void TakeList(void* context, void** args, void* result)
    {
        Lists.Add([.. ListOf(args[0])]);
        Taken++;
        *(ulong*)result = (ulong)Lists.Count;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void GiveBack(void* context, void** args, void* result) => Taken--;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void FillList(void* context, void** args, void* result)
    {
        var (list, from) = (ListOf(args[0]), ListOf(args[1]).ToArray());
        list.Clear();
        list.AddRange(from);
    }

    /// <summary>Text that is there later.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Load(void* context, void** args, void* result) => Unfinished.Add(ticked!.Later());

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Rest(void* context, void** args, void* result) => Unfinished.Add(ticked!.Later());

    /// <summary>"load" done, the oldest first, with this text.</summary>
    public bool FinishLoad(string text)
    {
        ulong number = Unfinished[0];
        Unfinished.RemoveAt(0);
        var bytes = Encoding.UTF8.GetBytes(text);
        fixed (byte* p = bytes) return Vm.Finish(number, new ReflectStr(p, (nuint)bytes.Length));
    }

    /// <summary>A quarter turn, its result written before all it was given is read.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Turn(void* context, void** args, void* result)
    {
        var from = (Point*)args[0];
        var to = (Point*)result;
        to->X = -from->Y;
        to->Y = from->X;
    }

    public void Dispose()
    {
        Host.Dispose();
        Vm.Dispose();
        events.Dispose();
        api.Dispose();
        types.Dispose();
    }
}
