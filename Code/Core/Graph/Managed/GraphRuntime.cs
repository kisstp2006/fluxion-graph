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
    [LibraryImport(Lib)] internal static partial nuint fx_graph_tick(void* runtime, double seconds);
    [LibraryImport(Lib), UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl), typeof(CallConvSuppressGCTransition)])]
    internal static partial nuint fx_graph_waiting(void* runtime);
    [LibraryImport(Lib)] internal static partial int fx_graph_instance_create(void* runtime, ulong module, ulong self, void** instance);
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
    }

    public void Dispose()
    {
        if (handle != null) Native.fx_graph_runtime_destroy(handle);
        handle = null;
        if (self.IsAllocated) self.Free();
    }

    public uint Id => Native.fx_graph_runtime_id(handle);
    public uint Budget { set => Native.fx_graph_set_budget(handle, value); }
    /// <summary>Time passes: the calls that waited it out go on. How many did.</summary>
    public int Tick(double seconds) => (int)Native.fx_graph_tick(handle, seconds);
    public int Waiting => (int)Native.fx_graph_waiting(handle);

    /// <summary>A graph on an object: its variables, and SELF giving <paramref name="self"/>.</summary>
    public GraphInstance CreateInstance(ulong module, ulong self = 0)
    {
        void* i;
        Native.Check(Native.fx_graph_instance_create(handle, module, self, &i), "create a graph instance");
        return new GraphInstance(i, module);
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

/// <summary>A graph on an object. Its pointer is the instance a hook is called on.</summary>
public sealed unsafe class GraphInstance : IDisposable
{
    void* handle;

    internal GraphInstance(void* handle, ulong module)
    {
        this.handle = handle;
        Module = module;
    }

    public ulong Module { get; }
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

    public void Dispose()
    {
        if (handle != null) Native.fx_graph_instance_destroy(handle);
        handle = null;
    }
}
