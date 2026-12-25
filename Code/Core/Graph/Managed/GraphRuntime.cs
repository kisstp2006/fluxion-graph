// SPDX-License-Identifier: MIT OR Apache-2.0
// The VM as a runtime of a ScriptHost, and graphs on objects: a thin layer
// over the C core (Code/Core/Graph/fluxion_graph.h).
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Fluxion.Reflect;
using Fluxion.Scripting;

namespace Fluxion.Graph;

static unsafe partial class Native
{
    const string Lib = "fluxion_graph";

    [StructLayout(LayoutKind.Sequential)]
    internal struct Options
    {
        public byte* name;
        public byte** extensions;
        public nuint extension_count;
        public uint budget;
        public delegate* unmanaged[Cdecl]<void*, ulong, uint, uint, void> trace;
        public void* trace_context;
    }

    internal static void Check(int status, string what)
    {
        if (status != 0) throw new ScriptingException((ScriptingStatus)status, $"{what}: {(ScriptingStatus)status}");
    }

    [LibraryImport(Lib)] internal static partial uint fx_graph_abi_version();
    [LibraryImport(Lib)] internal static partial byte* fx_graph_op_name(uint op);
    [LibraryImport(Lib)] internal static partial uint fx_graph_op_operands(uint op);
    [LibraryImport(Lib)] internal static partial int fx_graph_runtime_create(void* host, Options* options, void** runtime);
    [LibraryImport(Lib)] internal static partial void fx_graph_runtime_destroy(void* runtime);
    [LibraryImport(Lib)] internal static partial uint fx_graph_runtime_id(void* runtime);
    [LibraryImport(Lib)] internal static partial void fx_graph_set_trace(void* runtime, delegate* unmanaged[Cdecl]<void*, ulong, uint, uint, void> trace, void* context);
    [LibraryImport(Lib)] internal static partial void fx_graph_set_budget(void* runtime, uint budget);
    [LibraryImport(Lib)] internal static partial nuint fx_graph_tick(void* runtime, void* clock, double seconds,
        delegate* unmanaged[Cdecl]<void*, void*, void*, byte> may_run, void* context);
    [LibraryImport(Lib)] internal static partial void fx_graph_begin_frame(void* runtime, void* clock);
    [LibraryImport(Lib)] internal static partial int fx_graph_clock_create(void* runtime, void** clock);
    [LibraryImport(Lib)] internal static partial void fx_graph_clock_destroy(void* clock);
    [LibraryImport(Lib)] internal static partial ulong fx_graph_later(void* runtime);
    [LibraryImport(Lib)] internal static partial byte fx_graph_finish(void* runtime, ulong number, void* result);
    [LibraryImport(Lib)] internal static partial byte fx_graph_fail(void* runtime, ulong number, byte* message, nuint len);
    [LibraryImport(Lib)] internal static partial nuint fx_graph_instance_hear(void* instance, uint id, void* payload);
    [LibraryImport(Lib)] internal static partial byte fx_graph_module_hears(void* runtime, ulong module, uint import);
    [LibraryImport(Lib)] internal static partial int fx_graph_call(void* instance, ScriptEntry* entry, void** args, void* result,
        delegate* unmanaged[Cdecl]<void*, int, void*, void> ended, void* context);
    [LibraryImport(Lib), UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl), typeof(CallConvSuppressGCTransition)])]
    internal static partial nuint fx_graph_waiting(void* runtime);
    [LibraryImport(Lib)] internal static partial int fx_graph_instance_create(void* runtime, ulong module, ulong self, void* clock, void** instance);
    [LibraryImport(Lib)] internal static partial void fx_graph_instance_set_tag(void* instance, void* tag);
    [LibraryImport(Lib)] internal static partial void fx_graph_instance_destroy(void* instance);
    [LibraryImport(Lib), UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl), typeof(CallConvSuppressGCTransition)])]
    internal static partial void* fx_graph_instance_memory(void* instance);
    [LibraryImport(Lib)] internal static partial byte fx_graph_instance_variable(void* instance, byte* name, nuint len, Value* value);
    [LibraryImport(Lib)] internal static partial int fx_graph_instance_set(void* instance, byte* name, nuint len, void* value);
    [LibraryImport(Lib)] internal static partial byte fx_graph_instance_at_initial(void* instance, byte* name, nuint len);
    [LibraryImport(Lib)] internal static partial ImageHeader* fx_graph_module_image(void* runtime, ulong module);
    [LibraryImport(Lib)] internal static partial uint fx_graph_node_at(ImageHeader* image, uint function, uint pc);
}

/// <summary>The VM, added to a host as a runtime of compiled graphs. Dispose it after the host.</summary>
public sealed unsafe class GraphRuntime : IDisposable
{
    void* handle;
    GCHandle self;

    public ScriptHost Host { get; }
    /// <summary>What counts the seconds of the instances created without a clock of their own.</summary>
    public GraphClock Clock { get; }
    internal void* Handle => handle;
    /// <summary>A NODE instruction ran: module, function, node. Set only while an editor watches: it costs a call per node.</summary>
    public event Action<ulong, uint, uint>? Traced
    {
        add
        {
            traced += value;
            Native.fx_graph_set_trace(handle, &OnTrace, (void*)GCHandle.ToIntPtr(self));
        }
        remove
        {
            traced -= value;
            if (traced == null) Native.fx_graph_set_trace(handle, null, null);
        }
    }
    Action<ulong, uint, uint>? traced;

    public static uint AbiVersion => Native.fx_graph_abi_version();

    /// <param name="extensions">What the images it loads end in; none for ".fxgb". An editor that loads graphs it compiled itself gives ".fxgraph".</param>
    /// <param name="budget">Backward jumps one call may take before it raises; 0 for no limit.</param>
    public GraphRuntime(ScriptHost host, string? name = null, string[]? extensions = null, uint budget = 0)
    {
        Host = host;
        var exts = extensions ?? [];
        var texts = new nint[exts.Length + 1];
        try
        {
            byte** list = stackalloc byte*[exts.Length + 1];
            for (int i = 0; i < exts.Length; i++) list[i] = (byte*)(texts[i] = Marshal.StringToCoTaskMemUTF8(exts[i]));
            texts[exts.Length] = name == null ? 0 : Marshal.StringToCoTaskMemUTF8(name);
            var o = new Native.Options { name = (byte*)texts[exts.Length], extensions = list, extension_count = (nuint)exts.Length, budget = budget };
            void* h;
            Native.Check(Native.fx_graph_runtime_create((void*)host.Pointer, &o, &h), "create the graph runtime");
            handle = h;
        }
        finally
        {
            foreach (var t in texts) Marshal.FreeCoTaskMem(t);
        }
        self = GCHandle.Alloc(this, GCHandleType.Weak);
        Clock = new(this, null);
    }

    public void Dispose()
    {
        if (handle != null) Native.fx_graph_runtime_destroy(handle);
        handle = null;
        if (self.IsAllocated) self.Free();
    }

    public uint Id => Native.fx_graph_runtime_id(handle);
    public uint Budget { set => Native.fx_graph_set_budget(handle, value); }
    /// <summary>Time passes for <see cref="Clock"/>: the calls that waited it out go on. How many did.</summary>
    public int Tick(double seconds) => Clock.Tick(seconds);
    /// <summary>How many calls are waiting, by any clock.</summary>
    public int Waiting => (int)Native.fx_graph_waiting(handle);

    /// <summary>A clock for the instances of one world: they wait by its time alone.</summary>
    public GraphClock CreateClock()
    {
        void* clock;
        Native.Check(Native.fx_graph_clock_create(handle, &clock), "create a graph clock");
        return new(this, clock);
    }

    /// <summary>A graph on an object: its variables, and SELF giving <paramref name="self"/>. Its waits count the seconds
    /// of <paramref name="clock"/>, or of <see cref="Clock"/>.</summary>
    public GraphInstance CreateInstance(ulong module, ulong self = 0, GraphClock? clock = null)
    {
        void* i;
        Native.Check(Native.fx_graph_instance_create(handle, module, self, clock == null ? null : clock.Handle, &i), "create a graph instance");
        return new GraphInstance(i, module);
    }

    /// <summary>For an engine function that takes time, inside the call a graph makes of it: the number to finish it by
    /// once it is done. It returns then without writing its result. 0 when nothing can wait for it.</summary>
    public ulong Later() => Native.fx_graph_later(handle);

    /// <summary>It is done: the graph goes on at the next tick. <paramref name="result"/> is laid out as the function's,
    /// and copied; none is all zero. False when the call is gone, or the number was used. On the thread that ticks.</summary>
    public bool Finish(ulong number, void* result = null) => Native.fx_graph_finish(handle, number, result) != 0;

    /// <inheritdoc cref="Finish(ulong, void*)"/>
    public bool Finish<T>(ulong number, T result) where T : unmanaged => Finish(number, &result);

    /// <summary>It failed: the call ends with an error at its node. False as <see cref="Finish(ulong, void*)"/>.</summary>
    public bool Fail(ulong number, string message)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(message);
        fixed (byte* p = bytes) return Native.fx_graph_fail(handle, number, p, (nuint)bytes.Length) != 0;
    }

    /// <summary>The events a module's code waits for, by name: those a host whose objects have messages of their own
    /// tells with <see cref="GraphInstance.Hear"/>.</summary>
    public List<string> EventsWaitedFor(ulong module)
    {
        List<string> names = [];
        var image = Native.fx_graph_module_image(handle, module);
        if (image == null) return names;
        var bytes = (byte*)image;
        var imports = (ImageImport*)(bytes + image->Imports.Offset);
        for (uint i = 0; i < image->Imports.Count; i++)
            if (Native.fx_graph_module_hears(handle, module, i) != 0)
                names.Add(System.Text.Encoding.UTF8.GetString(bytes + image->Strings.Offset + imports[i].Name.Offset, (int)imports[i].Name.Length));
        return names;
    }

    /// <summary>The node instruction <paramref name="pc"/> of <paramref name="function"/> came from; <see cref="ImageFormat.None"/> if none.</summary>
    public uint NodeAt(ulong module, uint function, uint pc)
    {
        var image = Native.fx_graph_module_image(handle, module);
        return image == null ? ImageFormat.None : Native.fx_graph_node_at(image, function, pc);
    }

    /// <summary>An opcode's name and fixed operand count, as the C core has them.</summary>
    public static (string? Name, int Operands) OpInfo(Op op) =>
        (Marshal.PtrToStringUTF8((nint)Native.fx_graph_op_name((uint)op)), (int)Native.fx_graph_op_operands((uint)op));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnTrace(void* context, ulong module, uint function, uint node) =>
        (GCHandle.FromIntPtr((nint)context).Target as GraphRuntime)?.traced?.Invoke(module, function, node);
}

/// <summary>The time a world's graphs wait by. Disposed, the calls that wait by it end.</summary>
public sealed unsafe class GraphClock : IDisposable
{
    readonly GraphRuntime runtime;
    void* handle;
    /* Of the tick running. */
    Func<GraphInstance, bool>? mayRun;
    Exception? failure;
    bool ticking;

    /// <param name="handle">null for the runtime's own.</param>
    internal GraphClock(GraphRuntime runtime, void* handle)
    {
        this.runtime = runtime;
        this.handle = handle;
    }

    internal void* Handle => handle;

    /// <summary>Time passes: the calls that waited it out, and those whose event or function came, go on in the order
    /// they began waiting. How many did. While an instance may not run its waits stand still, their time too;
    /// <paramref name="mayRun"/> only answers, and what it throws is thrown once the tick is over.</summary>
    public int Tick(double seconds, Func<GraphInstance, bool>? mayRun = null)
    {
        if (mayRun == null) return (int)Native.fx_graph_tick(runtime.Handle, handle, seconds, null, null);
        if (ticking) return 0;
        ticking = true;
        this.mayRun = mayRun;
        var self = GCHandle.Alloc(this);
        try
        {
            int resumed = (int)Native.fx_graph_tick(runtime.Handle, handle, seconds, &MayRun, (void*)GCHandle.ToIntPtr(self));
            if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
            return resumed;
        }
        finally
        {
            self.Free();
            this.mayRun = null;
            failure = null;
            ticking = false;
        }
    }

    /// <summary>A frame begins. For a host that runs graphs in a frame before it ticks: what begins to wait from here on
    /// is passed over by the frame's first tick, so that no wait is a frame short.</summary>
    public void BeginFrame() => Native.fx_graph_begin_frame(runtime.Handle, handle);

    public void Dispose()
    {
        // The runtime's own goes with it, and so does every other when it is disposed first.
        if (handle != null && runtime.Handle != null) Native.fx_graph_clock_destroy(handle);
        handle = null;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static byte MayRun(void* context, void* instance, void* tag)
    {
        var clock = (GraphClock)GCHandle.FromIntPtr((nint)context).Target!;
        if (clock.failure != null) return 0;
        try
        {
            return GCHandle.FromIntPtr((nint)tag).Target is not GraphInstance on || clock.mayRun!(on) ? (byte)1 : (byte)0;
        }
        catch (Exception e)
        {
            clock.failure = e;
            return 0;
        }
    }
}

/// <summary>How a call of a graph's function stands, or ended.</summary>
public enum GraphOutcome
{
    Returned,
    /// <summary>It waits: its result comes later.</summary>
    Waits,
    Raised,
    /// <summary>Its instance, its code or its clock went while it waited.</summary>
    Cancelled,
}

/// <summary>A graph on an object. Its pointer is the instance a hook is called on.</summary>
public sealed unsafe class GraphInstance : IDisposable
{
    void* handle;
    /* What a tick knows it by. */
    GCHandle self;

    internal GraphInstance(void* handle, ulong module)
    {
        this.handle = handle;
        Module = module;
        self = GCHandle.Alloc(this, GCHandleType.Weak);
        Native.fx_graph_instance_set_tag(handle, (void*)GCHandle.ToIntPtr(self));
    }

    public ulong Module { get; }
    /// <summary>What the host has it for: a script, an entity. Its to set and read.</summary>
    public object? Owner { get; set; }
    /// <summary>What a host's CallHook and an entry take as their instance.</summary>
    public nint Pointer => (nint)handle;
    /// <summary>Its variables, as the image lays them out, until the next reload. Their text is read here, and written
    /// only by <see cref="Set"/>.</summary>
    public void* Memory => Native.fx_graph_instance_memory(handle);

    /// <summary>A variable by name, through reflection; null if there is none.</summary>
    public Value? Variable(string name)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(name);
        Value v;
        fixed (byte* p = bytes)
            return Native.fx_graph_instance_variable(handle, p, (nuint)bytes.Length, &v) != 0 ? v : null;
    }

    /// <summary>A variable given the value at <paramref name="value"/>, laid out as its type is: its text copied as the
    /// instance's own, the text it held before freed.</summary>
    public void Set(string name, void* value)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(name);
        fixed (byte* p = bytes) Native.Check(Native.fx_graph_instance_set(handle, p, (nuint)bytes.Length, value), $"set the variable {name}");
    }

    /// <summary>Whether a variable holds its initial value, its text by what it says; false if there is none.</summary>
    public bool AtInitial(string name)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(name);
        fixed (byte* p = bytes) return Native.fx_graph_instance_at_initial(handle, p, (nuint)bytes.Length) != 0;
    }

    /// <summary>An event for this instance alone: its calls that wait for it have it, the payload copied. How many.
    /// Told before the handlers are called, one that waits for the next event does not get this one again.</summary>
    public int Hear(uint id, void* payload = null) => (int)Native.fx_graph_instance_hear(handle, id, payload);

    /// <summary>An entry (<see cref="ScriptHost.Entry"/>) called for who wants its result though it waits. If this says
    /// <see cref="GraphOutcome.Waits"/>, <paramref name="result"/> is all zero and <paramref name="ended"/> is told once how
    /// it ended, with where its result is if it returned: to be read then. It throws nothing. When it is cancelled it only
    /// takes note: it calls no graph and disposes nothing.</summary>
    public GraphOutcome Call(ScriptEntry entry, void** args, void* result, Action<GraphOutcome, nint>? ended = null)
    {
        var told = ended == null ? default : GCHandle.Alloc(ended);
        var how = (GraphOutcome)Native.fx_graph_call(handle, &entry, args, result, ended == null ? null : &OnEnded,
                                                     ended == null ? null : (void*)GCHandle.ToIntPtr(told));
        if (how != GraphOutcome.Waits && told.IsAllocated) told.Free();
        return how;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnEnded(void* context, int how, void* result)
    {
        var told = GCHandle.FromIntPtr((nint)context);
        var ended = (Action<GraphOutcome, nint>)told.Target!;
        told.Free();
        ended((GraphOutcome)how, (nint)result);
    }

    public void Dispose()
    {
        if (handle == null) return;
        Native.fx_graph_instance_destroy(handle);
        handle = null;
        self.Free();
    }
}
