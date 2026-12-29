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
        public delegate* unmanaged[Cdecl]<void*, NativeMark*, void> watch;
        public void* watch_context;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeMark
    {
        public void* instance, tag;
        public ulong module;
        public MarkKind kind;
        public uint number, function, pc, depth, values;
        public byte* frame;
        public uint socket;
        public byte* calls;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeSaid
    {
        public void* instance, tag;
        public ulong module;
        public uint message, values;
        public void** args;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeAsked
    {
        public void* tag;
        public byte may_run;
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
    [LibraryImport(Lib)] internal static partial void fx_graph_set_watch(void* runtime, delegate* unmanaged[Cdecl]<void*, NativeMark*, void> watch, void* context);
    [LibraryImport(Lib)] internal static partial byte fx_graph_mark_value(NativeMark* mark, uint index, ReflectStr* pin, Value* value);
    [LibraryImport(Lib)] internal static partial byte fx_graph_mark_place(NativeMark* mark, uint up, GraphPlace* place);
    [LibraryImport(Lib)] internal static partial void fx_graph_set_said(void* runtime, delegate* unmanaged[Cdecl]<void*, NativeSaid*, void> said, void* context);
    [LibraryImport(Lib)] internal static partial byte fx_graph_said_value(NativeSaid* said, uint index, ReflectStr* name, Value* value);
    [LibraryImport(Lib)] internal static partial nuint fx_graph_cut(void* runtime, ulong module);
    [LibraryImport(Lib)] internal static partial void fx_graph_instance_set_watched(void* instance, byte watched);
    [LibraryImport(Lib)] internal static partial void fx_graph_set_budget(void* runtime, uint budget);
    [LibraryImport(Lib)] internal static partial void fx_graph_set_seed(void* runtime, ulong seed);
    [LibraryImport(Lib)] internal static partial void fx_graph_set_there(void* runtime, delegate* unmanaged[Cdecl]<void*, ulong, byte> there, void* context);
    [LibraryImport(Lib)] internal static partial nuint fx_graph_tick(void* runtime, void* clock, double seconds,
        delegate* unmanaged[Cdecl]<void*, NativeAsked*, nuint, void> may_run, void* context);
    [LibraryImport(Lib)] internal static partial void fx_graph_begin_frame(void* runtime, void* clock);
    [LibraryImport(Lib)] internal static partial int fx_graph_clock_create(void* runtime, void** clock);
    [LibraryImport(Lib)] internal static partial void fx_graph_clock_destroy(void* clock);
    [LibraryImport(Lib)] internal static partial void fx_graph_instance_set_time(void* instance, void* clock);
    [LibraryImport(Lib)] internal static partial ulong fx_graph_later(void* runtime);
    [LibraryImport(Lib)] internal static partial byte fx_graph_finish(void* runtime, ulong number, void* result);
    [LibraryImport(Lib)] internal static partial byte fx_graph_fail(void* runtime, ulong number, byte* message, nuint len);
    [LibraryImport(Lib)] internal static partial nuint fx_graph_later_size(void* runtime, ulong number);
    [LibraryImport(Lib)] internal static partial nuint fx_graph_instance_hear(void* instance, uint id, void* payload);
    [LibraryImport(Lib)] internal static partial byte fx_graph_module_hears(void* runtime, ulong module, uint import);
    [LibraryImport(Lib)] internal static partial int fx_graph_call(void* instance, ScriptEntry* entry, void** args, void* result,
        delegate* unmanaged[Cdecl]<void*, int, void*, void> ended, void* context);
    [LibraryImport(Lib)] internal static partial nuint fx_graph_call_each(nint* instances, nuint count, ScriptEntry* entry, void** args, ulong* changes, int* how);
    [LibraryImport(Lib), UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl), typeof(CallConvSuppressGCTransition)])]
    internal static partial nuint fx_graph_waiting(void* runtime);
    [LibraryImport(Lib)] internal static partial void fx_graph_find_held(void* runtime, ulong* numbers, nuint count, bool* held);
    [LibraryImport(Lib)] internal static partial int fx_graph_instance_create(void* runtime, ulong module, ulong self, void* clock, void** instance);
    [LibraryImport(Lib)] internal static partial void fx_graph_instance_set_tag(void* instance, void* tag);
    [LibraryImport(Lib), UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl), typeof(CallConvSuppressGCTransition)])]
    internal static partial nuint fx_graph_instance_waits(void* instance, GraphPlace* places, nuint room);
    [LibraryImport(Lib)] internal static partial void fx_graph_instance_destroy(void* instance);
    [LibraryImport(Lib), UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl), typeof(CallConvSuppressGCTransition)])]
    internal static partial void* fx_graph_instance_memory(void* instance);
    [LibraryImport(Lib)] internal static partial byte fx_graph_instance_variable(void* instance, byte* name, nuint len, Value* value);
    [LibraryImport(Lib)] internal static partial int fx_graph_instance_set(void* instance, byte* name, nuint len, void* value);
    [LibraryImport(Lib)] internal static partial byte fx_graph_instance_at_initial(void* instance, byte* name, nuint len);
    [LibraryImport(Lib)] internal static partial int fx_graph_instance_keep(void* instance, byte* name, nuint len, byte keeps);
    [LibraryImport(Lib)] internal static partial byte fx_graph_instance_keeps(void* instance, byte* name, nuint len);
    [LibraryImport(Lib)] internal static partial ImageHeader* fx_graph_module_image(void* runtime, ulong module);
    [LibraryImport(Lib)] internal static partial uint fx_graph_node_at(ImageHeader* image, uint function, uint pc);
}

/// <summary>The VM, added to a host as a runtime of compiled graphs. Dispose it after the host: its instances and clocks
/// go with it. One thread at a time uses it, and another one only while no call waits.</summary>
public sealed unsafe class GraphRuntime : IDisposable
{
    void* handle;
    GCHandle self;

    public ScriptHost Host { get; }
    /// <summary>What counts the seconds of the instances created without a clock of their own.</summary>
    public GraphClock Clock { get; }
    /// <summary>What C knows it by, while it is there.</summary>
    internal void* Handle
    {
        get
        {
            ObjectDisposedException.ThrowIf(handle == null, this);
            return handle;
        }
    }
    internal bool IsDisposed => handle == null;
    /// <summary>What C writes to: held until it is disposed, or this is.</summary>
    internal HashSet<GraphSeen> Seen { get; } = [];
    /// <summary>Told of every mark that a watched instance (<see cref="GraphInstance.Watched"/>) of a graph compiled to be
    /// watched comes to, in the middle of its call, which goes on when this returns: it may take its time, and so hold the
    /// game still at a node. It may read, call the engine and dispose instances. If it reloads or unloads the graph the call
    /// ends there, and the mark shows nothing any more. What it throws ends the call too, as an error at the node.</summary>
    public event GraphWatch? Marked
    {
        add
        {
            Native.fx_graph_set_watch(Handle, &OnMark, (void*)GCHandle.ToIntPtr(self));
            marked += value;
        }
        remove
        {
            marked -= value;
            if (marked == null && handle != null) Native.fx_graph_set_watch(handle, null, null);
        }
    }
    GraphWatch? marked;
    /// <summary>Told of every message a graph says, in the middle of its call, which goes on when this returns. It may read,
    /// call graphs and the engine, and dispose instances. If it reloads or unloads the graph the call ends there, and the
    /// message shows nothing any more. What it throws ends the call too, as an error at the node.</summary>
    public event GraphHear? Said
    {
        add
        {
            Native.fx_graph_set_said(Handle, &OnSaid, (void*)GCHandle.ToIntPtr(self));
            said += value;
        }
        remove
        {
            said -= value;
            if (said == null && handle != null) Native.fx_graph_set_said(handle, null, null);
        }
    }
    GraphHear? said;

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
        if (handle == null) return;
        // Gone first: who is told that a call was cancelled may dispose what is its own.
        var gone = handle;
        handle = null;
        Native.fx_graph_runtime_destroy(gone);
        foreach (var seen in Seen.ToArray()) seen.Dispose();
        self.Free();
    }

    public uint Id => Native.fx_graph_runtime_id(Handle);
    public uint Budget { set => Native.fx_graph_set_budget(Handle, value); }
    /// <summary>What chance gives the graphs from here on: the same after the same seed. A runtime begins with another one
    /// each time.</summary>
    public ulong Seed { set => Native.fx_graph_set_seed(Handle, value); }
    /// <summary>Whether a thing, by its handle, still is: what the node "Is there" asks. Null: every thing is.</summary>
    public Func<ulong, bool>? IsThere
    {
        get => isThere;
        set
        {
            Native.fx_graph_set_there(Handle, value == null ? null : &OnThere, (void*)GCHandle.ToIntPtr(self));
            isThere = value;
        }
    }
    Func<ulong, bool>? isThere;
    /// <summary>Time passes for <see cref="Clock"/>: the calls that waited it out go on. How many did.</summary>
    public int Tick(double seconds) => Clock.Tick(seconds);
    /// <summary>How many calls are waiting, by any clock.</summary>
    public int Waiting => (int)Native.fx_graph_waiting(Handle);
    /// <summary>Which of these numbers, in rising order, a call that waits still has: for a host that keeps something for the calls that
    /// look at it, by its handles, and is to let go of what none can reach any more. What only looks like one of them counts as it.</summary>
    public void FindHeld(ReadOnlySpan<ulong> numbers, Span<bool> held)
    {
        if (held.Length < numbers.Length) throw new ArgumentException("there is not room for each number", nameof(held));
        fixed (ulong* first = numbers)
        fixed (bool* into = held) Native.fx_graph_find_held(Handle, first, (nuint)numbers.Length, into);
    }
    /// <summary>How many calls that waited the module's last reload ended: its new code cannot go on where the old one stood.</summary>
    public int Cut(ulong module) => (int)Native.fx_graph_cut(Handle, module);

    /// <summary>A clock for the instances of one world: they wait by its time alone.</summary>
    public GraphClock CreateClock()
    {
        void* clock;
        Native.Check(Native.fx_graph_clock_create(Handle, &clock), "create a graph clock");
        return new(this, clock);
    }

    /// <summary>A graph on an object: its variables, and SELF giving <paramref name="self"/>. Its waits count the seconds
    /// of <paramref name="clock"/>, or of <see cref="Clock"/>.</summary>
    public GraphInstance CreateInstance(ulong module, ulong self = 0, GraphClock? clock = null)
    {
        if (clock != null && clock.Runtime != this) throw new ArgumentException("a clock of another runtime", nameof(clock));
        void* i;
        Native.Check(Native.fx_graph_instance_create(Handle, module, self, clock == null ? null : clock.Handle, &i), "create a graph instance");
        return new GraphInstance(this, i, module);
    }

    /// <inheritdoc cref="CallEach(ReadOnlySpan{nint}, ScriptEntry, void**, ref readonly ulong)"/>
    public GraphCalls CallEach(ReadOnlySpan<nint> instances, ScriptEntry entry, void** args = null) =>
        CallEach(instances, entry, args, in Unsafe.NullRef<ulong>());

    /// <summary>An entry (<see cref="ScriptHost.Entry"/>) called on many instances of its module, by their
    /// <see cref="GraphInstance.Pointer"/>, one after another with the same arguments: one step into C for all. Each place is
    /// read just before its turn, so who is not to be called any more is taken out, 0, by the engine functions the graphs
    /// call. An instance that one of them disposes has no turn, though it stands there still. It stops behind a call that did
    /// not just return, and the host goes on with the places from <see cref="GraphCalls.Done"/> on, those gone by then taken
    /// out.</summary>
    /// <param name="changes">A number of the host's: behind a call that made it another one this stops too, so that the host
    /// sees anew who may run.</param>
    public GraphCalls CallEach(ReadOnlySpan<nint> instances, ScriptEntry entry, void** args, ref readonly ulong changes)
    {
        ObjectDisposedException.ThrowIf(handle == null, this);
        int how, done;
        fixed (nint* list = instances)
        fixed (ulong* number = &changes) done = (int)Native.fx_graph_call_each(list, (nuint)instances.Length, &entry, args, number, &how);
        return new(done, (GraphOutcome)how, (GraphOutcome)how == GraphOutcome.Raised ? FluxionScripting.TakeError() : null);
    }

    /// <summary>For an engine function that takes time, inside the call a graph makes of it: the number to finish it by
    /// once it is done. It returns then without writing its result. 0 when nothing can wait for it.</summary>
    public ulong Later() => Native.fx_graph_later(Handle);

    /// <summary>It is done: the graph goes on at the next tick. <paramref name="result"/> is laid out as the function's,
    /// and copied; none is all zero. False when the call is gone, or the number was used. On the thread that ticks.</summary>
    public bool Finish(ulong number, void* result = null) => Native.fx_graph_finish(Handle, number, result) != 0;

    /// <inheritdoc cref="Finish(ulong, void*)"/>
    public bool Finish<T>(ulong number, T result) where T : unmanaged
    {
        var size = (int)Native.fx_graph_later_size(Handle, number);
        if (sizeof(T) < size) throw new ArgumentException($"{typeof(T).Name} has {sizeof(T)} bytes, and the function gives {size}", nameof(result));
        return Finish(number, &result);
    }

    /// <summary>It failed: the call ends with an error at its node. False as <see cref="Finish(ulong, void*)"/>.</summary>
    public bool Fail(ulong number, string message)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(message);
        fixed (byte* p = bytes) return Native.fx_graph_fail(Handle, number, p, (nuint)bytes.Length) != 0;
    }

    /// <summary>The events a module's code waits for, by name: those a host whose objects have messages of their own
    /// tells with <see cref="GraphInstance.Hear"/>.</summary>
    public List<string> EventsWaitedFor(ulong module)
    {
        List<string> names = [];
        var image = Native.fx_graph_module_image(Handle, module);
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
        var image = Native.fx_graph_module_image(Handle, module);
        return image == null ? ImageFormat.None : Native.fx_graph_node_at(image, function, pc);
    }

    /// <summary>An opcode's name and fixed operand count, as the C core has them.</summary>
    public static (string? Name, int Operands) OpInfo(Op op) =>
        (Marshal.PtrToStringUTF8((nint)Native.fx_graph_op_name((uint)op)), (int)Native.fx_graph_op_operands((uint)op));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static byte OnThere(void* context, ulong thing)
    {
        try { return (GCHandle.FromIntPtr((nint)context).Target as GraphRuntime)?.isThere?.Invoke(thing) ?? true ? (byte)1 : (byte)0; }
        catch (Exception e)
        {
            FluxionScripting.Raise((int)GraphError.Failed, e.Message);
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnMark(void* context, Native.NativeMark* mark)
    {
        try
        {
            // Whose it is, before one of those told disposes it.
            var on = GraphInstance.Of(mark->tag);
            (GCHandle.FromIntPtr((nint)context).Target as GraphRuntime)?.marked?.Invoke(new GraphMark(mark, on));
        }
        catch (Exception e) { FluxionScripting.Raise((int)GraphError.Failed, e.Message); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnSaid(void* context, Native.NativeSaid* message)
    {
        try
        {
            var by = GraphInstance.Of(message->tag);
            (GCHandle.FromIntPtr((nint)context).Target as GraphRuntime)?.said?.Invoke(new GraphSaid(message, by));
        }
        catch (Exception e) { FluxionScripting.Raise((int)GraphError.Failed, e.Message); }
    }
}

/// <summary>Told of a mark while its call stands still.</summary>
public delegate void GraphWatch(GraphMark mark);

/// <summary>A function in the middle of a call, by its place in the image, and the node it is at.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct GraphPlace(uint Function, uint Node);

/// <summary>What a watched instance came to: a node that begins, a node's values, a wire. Good while it is told.</summary>
public readonly unsafe ref struct GraphMark
{
    readonly Native.NativeMark* mark;

    internal GraphMark(Native.NativeMark* mark, GraphInstance? instance)
    {
        this.mark = mark;
        Instance = instance;
    }

    /// <summary>Null for one whose <see cref="GraphInstance"/> nothing holds any more.</summary>
    public GraphInstance? Instance { get; }
    public ulong Module => mark->module;
    public MarkKind Kind => mark->kind;
    /// <summary>The node, or the wire by its place in <c>Function.Links</c>.</summary>
    public uint Number => mark->number;
    /// <summary>The function, by its place in the file.</summary>
    public uint Function => mark->function;
    /// <summary>How many of the graph's own calls the function is in.</summary>
    public int Depth => (int)mark->depth;
    /// <summary>Where the call's values are: of two calls that both still run on a thread, the inner one's are higher.</summary>
    public nint Frame => (nint)mark->frame;

    /// <summary>How many values it shows.</summary>
    public int Count => (int)mark->values;
    /// <summary>The image's number for value <paramref name="index"/>: the same pin of the same node has the same each time,
    /// until the graph is loaded again.</summary>
    public uint Socket(int index) => mark->socket + (uint)index;

    /// <summary>Value <paramref name="index"/>, to be read now.</summary>
    public Value Value(int index) => At(index).Value;
    /// <summary>The pin that value <paramref name="index"/> is at.</summary>
    public ReadOnlySpan<byte> Pin(int index) => At(index).Pin.Utf8;

    (ReflectStr Pin, Value Value) At(int index)
    {
        ReflectStr pin;
        Value value;
        if (Native.fx_graph_mark_value(mark, (uint)index, &pin, &value) == 0) throw new ArgumentOutOfRangeException(nameof(index));
        return (pin, value);
    }

    /// <summary>The graph's own calls it is in, this one first.</summary>
    public GraphPlace[] Calls()
    {
        var calls = new GraphPlace[mark->depth + 1];
        fixed (GraphPlace* p = calls)
            for (uint up = 0; up < calls.Length; up++) Native.fx_graph_mark_place(mark, up, p + up);
        return calls;
    }
}

/// <summary>Told of a message while the call that says it stands still.</summary>
public delegate void GraphHear(GraphSaid said);

/// <summary>What a graph says to who listens. Good while it is told.</summary>
public readonly unsafe ref struct GraphSaid
{
    readonly Native.NativeSaid* said;

    internal GraphSaid(Native.NativeSaid* said, GraphInstance? instance)
    {
        this.said = said;
        Instance = instance;
    }

    /// <summary>Who says it. Null for one whose <see cref="GraphInstance"/> nothing holds any more.</summary>
    public GraphInstance? Instance { get; }
    public ulong Module => said->module;
    /// <summary>The message, by its place among the image's.</summary>
    public uint Message => said->message;
    /// <summary>Where each value is, as a call's arguments: <see cref="GraphInstance.Call"/> of a function with the same
    /// parameters takes them as they are.</summary>
    public void** Args => said->args;

    /// <summary>How many values it has.</summary>
    public int Count => (int)said->values;
    /// <summary>Value <paramref name="index"/>, to be read now.</summary>
    public Value Value(int index) => At(index).Value;
    /// <summary>What the graph's author calls value <paramref name="index"/>.</summary>
    public ReadOnlySpan<byte> Name(int index) => At(index).Name.Utf8;

    (ReflectStr Name, Value Value) At(int index)
    {
        ReflectStr name;
        Value value;
        if (Native.fx_graph_said_value(said, (uint)index, &name, &value) == 0) throw new ArgumentOutOfRangeException(nameof(index));
        return (name, value);
    }
}

/// <summary>The time a world's graphs wait by. Disposed, the calls that wait by it end. The runtime's own goes with the
/// runtime alone.</summary>
public sealed unsafe class GraphClock : IDisposable
{
    readonly void* handle;
    bool disposed;
    /* Of the tick running. */
    Func<GraphInstance, bool>? mayRun;
    Exception? failure;
    bool ticking;

    /// <param name="handle">null for the runtime's own.</param>
    internal GraphClock(GraphRuntime runtime, void* handle)
    {
        Runtime = runtime;
        this.handle = handle;
    }

    internal GraphRuntime Runtime { get; }
    /// <summary>What C knows it by, while it is there: null is the runtime's own.</summary>
    internal void* Handle
    {
        get
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return handle;
        }
    }

    /// <summary>Time passes: the calls that waited it out, and those whose event or function came, go on in the order
    /// they began waiting. How many did. While an instance may not run its waits stand still, their time too;
    /// <paramref name="mayRun"/> only answers, for some of them ahead, and what it throws is thrown once the tick is over.</summary>
    public int Tick(double seconds, Func<GraphInstance, bool>? mayRun = null)
    {
        if (mayRun == null) return (int)Native.fx_graph_tick(Runtime.Handle, Handle, seconds, null, null);
        if (ticking) return 0;
        ticking = true;
        this.mayRun = mayRun;
        var self = GCHandle.Alloc(this);
        try
        {
            int resumed = (int)Native.fx_graph_tick(Runtime.Handle, Handle, seconds, &MayRun, (void*)GCHandle.ToIntPtr(self));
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
    public void BeginFrame() => Native.fx_graph_begin_frame(Runtime.Handle, Handle);

    public void Dispose()
    {
        if (disposed || handle == null) return;
        disposed = true;
        if (!Runtime.IsDisposed) Native.fx_graph_clock_destroy(handle);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void MayRun(void* context, Native.NativeAsked* asked, nuint count)
    {
        var clock = (GraphClock)GCHandle.FromIntPtr((nint)context).Target!;
        if (clock.failure != null) return;
        try
        {
            var mayRun = clock.mayRun!;
            for (nuint i = 0; i < count; i++)
                asked[i].may_run = GraphInstance.Of(asked[i].tag) is not { } on || mayRun(on) ? (byte)1 : (byte)0;
        }
        catch (Exception e) { clock.failure = e; }
    }
}

/// <summary>How a call of a graph's function stands, or ended.</summary>
public enum GraphOutcome
{
    Returned,
    /// <summary>It waits: its result comes later.</summary>
    Waits,
    /// <summary>An error ended it: <see cref="GraphInstance.Error"/>, or a diagnostic of its module if it had waited.</summary>
    Raised,
    /// <summary>Its instance, its code or its clock went while it waited, or its code while it ran.</summary>
    Cancelled,
}

/// <summary>How far <see cref="GraphRuntime.CallEach(ReadOnlySpan{nint}, ScriptEntry, void**)"/> came.</summary>
/// <param name="Done">The places it is done with: all of them, or up to the call that <paramref name="How"/> tells of.</param>
/// <param name="Error">Why it raised, if it did.</param>
public readonly record struct GraphCalls(int Done, GraphOutcome How, ScriptError? Error);

/// <summary>A graph on an object. Its pointer is the instance a hook is called on. It goes with its runtime at the latest.</summary>
public sealed unsafe class GraphInstance : IDisposable
{
    readonly GraphRuntime runtime;
    void* handle;
    /* What a tick knows it by. */
    GCHandle self;

    internal GraphInstance(GraphRuntime runtime, void* handle, ulong module)
    {
        this.runtime = runtime;
        this.handle = handle;
        Module = module;
        self = GCHandle.Alloc(this, GCHandleType.Weak);
        Native.fx_graph_instance_set_tag(handle, (void*)GCHandle.ToIntPtr(self));
    }

    /// <summary>Whose tag it is; null if nothing holds that one any more.</summary>
    internal static GraphInstance? Of(void* tag) => tag == null ? null : GCHandle.FromIntPtr((nint)tag).Target as GraphInstance;

    /// <summary>What C knows it by, while it is there.</summary>
    void* Handle
    {
        get
        {
            ObjectDisposedException.ThrowIf(handle == null || runtime.IsDisposed, this);
            return handle;
        }
    }

    public ulong Module { get; }
    /// <summary>What the host has it for: a script, an entity. Its to set and read.</summary>
    public object? Owner { get; set; }
    /// <summary>Whether <see cref="GraphRuntime.Marked"/> is told what it runs. Kept through a reload.</summary>
    public bool Watched
    {
        get => watched;
        set
        {
            Native.fx_graph_instance_set_watched(Handle, value ? (byte)1 : (byte)0);
            watched = value;
        }
    }
    bool watched;
    /// <summary>Where its calls wait, for an editor that shows it: the node of each, and of every one of the graph's own calls that it is in,
    /// which wait as well. As many as there is room for; how many there are.</summary>
    public int Waits(Span<GraphPlace> places)
    {
        fixed (GraphPlace* first = places) return (int)Native.fx_graph_instance_waits(Handle, first, (nuint)places.Length);
    }
    /// <summary>What it does is counted and kept in <paramref name="seen"/> from now on, null for nowhere. That ends by
    /// itself when its module is reloaded or unloaded.</summary>
    public void See(GraphSeen? seen)
    {
        if (seen != null && seen.Runtime != runtime) throw new ArgumentException("what another runtime's graphs are seen by", nameof(seen));
        Native.Check(Native.fx_graph_instance_set_seen(Handle, seen == null ? null : seen.Handle), "see a graph");
    }
    /// <summary>From here on what a graph asks as the time is that of <paramref name="clock"/> in this instance, whichever
    /// counts its waits: for a host in whose worlds time stands still for some, as in a pause. It goes on from what it
    /// said before.</summary>
    public void SetTime(GraphClock clock)
    {
        if (clock.Runtime != runtime) throw new ArgumentException("a clock of another runtime", nameof(clock));
        Native.fx_graph_instance_set_time(Handle, clock.Handle);
    }
    /// <summary>What a host's CallHook and an entry take as their instance.</summary>
    public nint Pointer => (nint)Handle;
    /// <summary>Its variables, as the image lays them out, until the next reload. Their text is read here, and written
    /// only by <see cref="Set"/>.</summary>
    public void* Memory => Native.fx_graph_instance_memory(Handle);

    /// <summary>A variable by name, through reflection; null if there is none.</summary>
    public Value? Variable(string name)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(name);
        Value v;
        fixed (byte* p = bytes)
            return Native.fx_graph_instance_variable(Handle, p, (nuint)bytes.Length, &v) != 0 ? v : null;
    }

    /// <summary>A variable given the value at <paramref name="value"/>, laid out as its type is: its text copied as the
    /// instance's own, the text it held before freed.</summary>
    public void Set(string name, void* value)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(name);
        fixed (byte* p = bytes) Native.Check(Native.fx_graph_instance_set(Handle, p, (nuint)bytes.Length, value), $"set the variable {name}");
    }

    /// <summary>Whether a variable holds its initial value, its text by what it says; false if there is none.</summary>
    public bool AtInitial(string name)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(name);
        fixed (byte* p = bytes) return Native.fx_graph_instance_at_initial(Handle, p, (nuint)bytes.Length) != 0;
    }

    /// <summary>Whether a variable keeps what it holds, over every reload: for what a level or a person gave it. One
    /// that does not has the new code's initial value where it holds the old one's, also where the graph moved it away
    /// and back, as nothing takes note of each write.</summary>
    public void Keep(string name, bool keeps = true)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(name);
        fixed (byte* p = bytes) Native.Check(Native.fx_graph_instance_keep(Handle, p, (nuint)bytes.Length, (byte)(keeps ? 1 : 0)), $"keep the variable {name}");
    }

    /// <summary>Whether <see cref="Keep"/> was said of a variable.</summary>
    public bool Keeps(string name)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(name);
        fixed (byte* p = bytes) return Native.fx_graph_instance_keeps(Handle, p, (nuint)bytes.Length) != 0;
    }

    /// <summary>An event for this instance alone: its calls that wait for it have it, the payload copied. How many.
    /// Told before the handlers are called, one that waits for the next event does not get this one again.</summary>
    public int Hear(uint id, void* payload = null) => (int)Native.fx_graph_instance_hear(Handle, id, payload);

    /// <summary>An entry (<see cref="ScriptHost.Entry"/>) called for who wants its result though it waits. If this says
    /// <see cref="GraphOutcome.Waits"/>, <paramref name="result"/> is all zero and <paramref name="ended"/> is told once how
    /// it ended, with where its result is if it returned: to be read then. It throws nothing. When it is cancelled it only
    /// takes note: it calls no graph and disposes nothing. If this says <see cref="GraphOutcome.Raised"/>,
    /// <see cref="Error"/> is why. An entry is good until its module is reloaded.</summary>
    public GraphOutcome Call(ScriptEntry entry, void** args, void* result, Action<GraphOutcome, nint>? ended = null)
    {
        var on = Handle;
        var told = ended == null ? default : GCHandle.Alloc(ended);
        var how = (GraphOutcome)Native.fx_graph_call(on, &entry, args, result, ended == null ? null : &OnEnded,
                                                     ended == null ? null : (void*)GCHandle.ToIntPtr(told));
        if (how != GraphOutcome.Waits && told.IsAllocated) told.Free();
        Error = how == GraphOutcome.Raised ? FluxionScripting.TakeError() : null;
        return how;
    }

    /// <summary>What ended the last <see cref="Call"/>, if it raised; else null. It is taken from
    /// <see cref="FluxionScripting.TakeError"/>, so that no other call is ended by it.</summary>
    public ScriptError? Error { get; private set; }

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
        // Gone first: who is told that a call of it was cancelled may dispose it again.
        var gone = handle;
        handle = null;
        if (!runtime.IsDisposed) Native.fx_graph_instance_destroy(gone);
        self.Free();
    }
}
