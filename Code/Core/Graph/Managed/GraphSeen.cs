// SPDX-License-Identifier: MIT OR Apache-2.0
// What is seen of graphs without a call into C# for each mark.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Fluxion.Reflect;
using Fluxion.Scripting;

namespace Fluxion.Graph;

static unsafe partial class Native
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeSeen
    {
        public uint mark_count, socket_count, function_count;
        public uint* times;
        public NativeSeenValue* values;
        public NativeSeenFunction* functions;
        public byte* stops;
        public byte step;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeSeenValue
    {
        public void* at;
        public uint room;
        public SeenState state;
        public uint call;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeSeenFunction
    {
        public void* tag;
        public byte* frame;
        public uint call;
    }

    [LibraryImport(Lib)] internal static partial GraphMarkInfo* fx_graph_module_marks(void* runtime, ulong module, nuint* count);
    [LibraryImport(Lib)] internal static partial byte fx_graph_module_socket(void* runtime, ulong module, uint socket, ReflectStr* pin, void** type);
    [LibraryImport(Lib)] internal static partial int fx_graph_instance_set_seen(void* instance, NativeSeen* seen);
    [LibraryImport(Lib)] internal static partial void fx_graph_seen_end(void* runtime, NativeSeen* seen);
}

/// <summary>A mark in a graph's code: what a <see cref="GraphMark"/> tells of it each time.</summary>
/// <param name="Number">The node, or the wire by its place in <c>Function.Links</c>.</param>
/// <param name="Socket">The image's first socket it shows, of <paramref name="Values"/>.</param>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct GraphMarkInfo(uint Function, MarkKind Kind, uint Number, uint Socket, uint Values);

/// <summary>What there is of a socket's last value.</summary>
[Flags]
public enum SeenState : uint
{
    /// <summary>One came since <see cref="GraphSeen.Take"/>.</summary>
    Seen = 1,
    /// <summary>And it is not whole: its text had no room, or it is a list or holds one, and is all zero then.</summary>
    Cut = 2,
}

/// <summary>What is seen of instances of one graph: how often each mark was come to, and the last value of each socket. C
/// counts and copies by itself, for each that is told to by <see cref="GraphInstance.See"/>: no event comes, except where a
/// call is to stand still. It is for the module's code as it was when this was made: after a reload another one is. Read it
/// while no graph runs, or in the middle of a call. The runtime holds it until it is disposed.</summary>
public sealed unsafe class GraphSeen : IDisposable
{
    readonly int functions;
    readonly GraphMarkInfo[] marks;
    readonly (ReflectType Type, uint Room)[] sockets;
    /* One piece of native memory, which begins with what C is given. */
    Native.NativeSeen* memory;

    /// <param name="module">A graph compiled to be watched.</param>
    /// <param name="textRoom">How many bytes the texts of a value may have in all; what is longer is cut.</param>
    public GraphSeen(GraphRuntime runtime, ulong module, int textRoom = 64)
    {
        Runtime = runtime;
        var image = Native.fx_graph_module_image(runtime.Handle, module);
        if (image == null) throw new ArgumentException("a module without a graph's code", nameof(module));
        nuint count;
        var first = Native.fx_graph_module_marks(runtime.Handle, module, &count);
        marks = new ReadOnlySpan<GraphMarkInfo>(first, (int)count).ToArray();
        functions = (int)image->Functions.Count;
        sockets = new (ReflectType, uint)[image->Sockets.Count];
        nuint room = 0;
        for (uint i = 0; i < sockets.Length; i++)
        {
            ReflectStr pin;
            void* type;
            Native.fx_graph_module_socket(runtime.Handle, module, i, &pin, &type);
            var of = new ReflectType(type);
            sockets[i] = (of, (uint)(of.Size + textRoom));
            room += Whole(sockets[i].Room);
        }
        nuint values = Whole((nuint)sizeof(Native.NativeSeen)), ran = values + Whole((nuint)(sizeof(Native.NativeSeenValue) * sockets.Length)),
              times = ran + Whole((nuint)(sizeof(Native.NativeSeenFunction) * functions)), stops = times + Whole(sizeof(uint) * count), rooms = stops + Whole(count);
        var bytes = (byte*)NativeMemory.AlignedAlloc(rooms + room, 16);
        NativeMemory.Clear(bytes, rooms + room);
        memory = (Native.NativeSeen*)bytes;
        *memory = new()
        {
            mark_count = (uint)count, socket_count = (uint)sockets.Length, function_count = (uint)functions,
            values = (Native.NativeSeenValue*)(bytes + values), functions = (Native.NativeSeenFunction*)(bytes + ran), times = (uint*)(bytes + times), stops = bytes + stops,
        };
        var at = bytes + rooms;
        for (var i = 0; i < sockets.Length; i++)
        {
            memory->values[i] = new() { at = at, room = sockets[i].Room };
            at += Whole(sockets[i].Room);
        }
        runtime.Seen.Add(this);
    }

    internal GraphRuntime Runtime { get; }

    static nuint Whole(nuint size) => (size + 15) & ~(nuint)15;

    internal Native.NativeSeen* Handle
    {
        get
        {
            ObjectDisposedException.ThrowIf(memory == null, this);
            return memory;
        }
    }

    /// <summary>The graph's marks, in the order of its functions and of their code: a mark's place here is its place in
    /// <see cref="Times"/> and <see cref="Stops"/>. A node or a wire may have several, where its code stands in several
    /// places: it ran as often as all of them say.</summary>
    public ReadOnlySpan<GraphMarkInfo> Marks => marks;
    /// <summary>How often each mark was come to. It is counted on: whoever took it sets it to 0.</summary>
    public Span<uint> Times => new(Handle->times, marks.Length);
    /// <summary>The marks at which <see cref="GraphRuntime.Marked"/> is told, not 0 where it is.</summary>
    public Span<byte> Stops => new(Handle->stops, marks.Length);
    /// <summary>Whether it is told at every mark, for a step from node to node.</summary>
    public bool Step
    {
        get => Handle->step != 0;
        set => Handle->step = value ? (byte)1 : (byte)0;
    }

    /// <summary>How many sockets the image has: a mark says which it shows.</summary>
    public int Sockets => sockets.Length;
    /// <summary>What there is of a socket's last value; 0 if none came since it was taken.</summary>
    public SeenState State(int socket) => ValueAt(socket).state;
    /// <summary>The same, and from here on it is 0 until the next comes.</summary>
    public SeenState Take(int socket)
    {
        ref var value = ref ValueAt(socket);
        var state = value.state;
        value.state = 0;
        return state;
    }
    /// <summary>A socket's last value, laid out as its type is: its text lies here too, a handle is the number it was, and
    /// whether its thing still is, the engine says. Good until the socket is come to again; all zero before.</summary>
    public Value Value(int socket) => new(sockets[socket].Type, ValueAt(socket).at, readOnly: true);
    /// <summary>The call a socket's last value is of: that function's <see cref="Call"/> then.</summary>
    public uint CallOf(int socket) => ValueAt(socket).call;
    /// <summary>Whether a socket's values are kept: all are, until this says otherwise.</summary>
    public void Keep(int socket, bool kept) => ValueAt(socket).room = kept ? sockets[socket].Room : 0;

    ref Native.NativeSeenValue ValueAt(int socket)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)socket, (uint)sockets.Length, nameof(socket));
        return ref Handle->values[socket];
    }

    /// <summary>The instance that came to a mark of the function last; null once it is not seen any more.</summary>
    public GraphInstance? By(int function) => GraphInstance.Of(FunctionAt(function).tag);
    /// <summary>Which call of the function was seen last, by a number that is another for each: the values with the same
    /// <see cref="CallOf"/> are that call's.</summary>
    public uint Call(int function) => FunctionAt(function).call;

    ref Native.NativeSeenFunction FunctionAt(int function)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)function, (uint)functions, nameof(function));
        return ref Handle->functions[function];
    }

    /// <summary>Nothing is seen here any more, of whatever instance.</summary>
    public void Dispose()
    {
        if (memory == null) return;
        if (!Runtime.IsDisposed) Native.fx_graph_seen_end(Runtime.Handle, memory);
        NativeMemory.AlignedFree(memory);
        memory = null;
        Runtime.Seen.Remove(this);
    }
}
