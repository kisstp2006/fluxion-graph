// SPDX-License-Identifier: MIT OR Apache-2.0
// Graphs from C# at their edges: what is used after it was disposed, or handed
// to another runtime, says so; an error is handed out with the call it ended;
// and graphs and C# that call each other without end are stopped in time.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Fluxion.Graph;
using Fluxion.Graph.Compiler;
using Fluxion.Reflect;
using Fluxion.Scripting;

sealed unsafe class LifeTests : IDisposable
{
    static LifeTests? current;
    static int checks;

    readonly Registry types = new();
    readonly ScriptApi api;
    readonly ScriptHost host;
    readonly GraphRuntime vm;
    readonly ulong module;
    readonly List<ulong> unfinished = [];
    byte[] image = [];
    int loaded;

    public static int RunAll()
    {
        Action<LifeTests>[] tests =
        [
            t => t.DisposedInstanceTest(), t => t.DisposedClockTest(), t => t.DisposedRuntimeTest(), t => t.DisposedWhileItWaitsTest(),
            t => t.ClockOfAnotherTest(), t => t.SeenToTheEndTest(), t => t.ErrorTest(), t => t.SmallerResultTest(), t => t.WithoutEndTest(),
        ];
        foreach (var test in tests)
        {
            using var on = new LifeTests();
            test(on);
        }
        return checks;
    }

    LifeTests()
    {
        types.AddClrTypes();
        api = new(types);
        api.AddFunction(new("again", &Again, default, []));
        api.AddFunction(new("slow", &Slow, types.Of<double>(), [], flags: ApiDescription.TakesTimeFlag));
        host = new(api);
        vm = new(host);
        module = Load();
        current = this;
    }

    public void Dispose()
    {
        host.Dispose();
        vm.Dispose();
        api.Dispose();
        types.Dispose();
    }

    static void Check(bool condition, string what)
    {
        checks++;
        if (!condition) throw new Exception("check failed: " + what);
    }

    static void Throws<T>(string what, Action act) where T : Exception
    {
        try { act(); }
        catch (T) { checks++; return; }
        throw new Exception($"check failed: {what} throws no {typeof(T).Name}");
    }

    /// <summary>A variable "count", and functions that wait, call C#, divide by nothing, and do nothing.</summary>
    ulong Load()
    {
        static FunctionImage Of(string name, params uint[] code) => new(name, ":", 0, ImageFormat.None, [.. code, (uint)Op.Ret, ImageFormat.None], 16, new byte[8], [], 0);
        image = new ImageWriter
        {
            Imports = [new(ImportKind.Function, "again", ":"), new(ImportKind.Function, "slow", $":{types.Of<double>().Name}")],
            Functions =
            [
                Of("wait", (uint)Op.Wait, 0), Of("again", (uint)Op.Call, 0, ImageFormat.None, 0), Of("slow", (uint)Op.Await, 1, 8, 0),
                Of("divide", (uint)Op.DivI32, 8, 0, 4), Of("nothing"),
            ],
            Variables = [new("count", types.Of<int>().Name, 0, 4, BitConverter.GetBytes(3), false)],
            InstanceSize = 4,
            InstanceAlign = 4,
            Lines = [(3, 0, 31)],
        }.Write();
        var status = host.Load($"res://life{++loaded}.fxgb", image, out ulong made);
        if (status != ScriptingStatus.Ok) throw new Exception(string.Join("; ", host.Diagnostics(made).Select(d => d.Message)));
        return made;
    }

    GraphOutcome Call(GraphInstance on, string function, Action<GraphOutcome, nint>? ended = null) => on.Call(host.Entry(module, function), null, null, ended);

    void AllThrow(GraphInstance on)
    {
        Throws<ObjectDisposedException>("Pointer", () => _ = on.Pointer);
        Throws<ObjectDisposedException>("Memory", () => _ = (nint)on.Memory);
        Throws<ObjectDisposedException>("Variable", () => on.Variable("count"));
        Throws<ObjectDisposedException>("AtInitial", () => on.AtInitial("count"));
        Throws<ObjectDisposedException>("Set", () => on.Set("count", null));
        Throws<ObjectDisposedException>("Watched", () => on.Watched = true);
        Throws<ObjectDisposedException>("Hear", () => on.Hear(0));
        Throws<ObjectDisposedException>("Call", () => on.Call(default, null, null));
        on.Dispose();
    }

    void DisposedInstanceTest()
    {
        var on = vm.CreateInstance(module);
        Check(on.AtInitial("count") && *(int*)on.Memory == 3, "it is there");
        on.Dispose();
        AllThrow(on);
        Check(!on.Watched && on.Module == module, "what it was is known yet");
    }

    void DisposedClockTest()
    {
        var clock = vm.CreateClock();
        using var on = vm.CreateInstance(module, 0, clock);
        clock.Dispose();
        clock.Dispose();
        Throws<ObjectDisposedException>("Tick", () => clock.Tick(1));
        Throws<ObjectDisposedException>("Tick that asks", () => clock.Tick(1, _ => true));
        Throws<ObjectDisposedException>("BeginFrame", clock.BeginFrame);
        Throws<ObjectDisposedException>("an instance by it", () => vm.CreateInstance(module, 0, clock));
        // The runtime's own goes with the runtime.
        vm.Clock.Dispose();
        Check(Call(on, "wait") == GraphOutcome.Waits && vm.Tick(0) == 1, "its instances are on the runtime's own then, which is there yet");
    }

    void DisposedRuntimeTest()
    {
        var clock = vm.CreateClock();
        var (on, by) = (vm.CreateInstance(module), vm.CreateInstance(module, 0, clock));
        static void Hear(GraphSaid said) { }
        vm.Said += Hear;
        host.Dispose();
        vm.Dispose();
        AllThrow(on);
        by.Dispose();
        vm.Said -= Hear;
        Throws<ObjectDisposedException>("a listener", () => vm.Said += Hear);
        Throws<ObjectDisposedException>("a clock's Tick", () => clock.Tick(1));
        Throws<ObjectDisposedException>("the runtime's Tick", () => vm.Tick(1));
        Throws<ObjectDisposedException>("Waiting", () => _ = vm.Waiting);
        Throws<ObjectDisposedException>("CreateInstance", () => vm.CreateInstance(module));
        Throws<ObjectDisposedException>("CreateClock", () => vm.CreateClock());
        Throws<ObjectDisposedException>("Finish", () => vm.Finish(1));
        Throws<ObjectDisposedException>("Seed", () => vm.Seed = 1);
        Throws<ObjectDisposedException>("NodeAt", () => vm.NodeAt(module, 0, 0));
        clock.Dispose();
        vm.Clock.Dispose();
    }

    /// <summary>Who is told of the end finds the instance disposed already.</summary>
    void DisposedWhileItWaitsTest()
    {
        var (on, last) = (vm.CreateInstance(module), vm.CreateInstance(module));
        List<GraphOutcome> ends = [];
        Check(Call(on, "wait", (how, _) => { ends.Add(how); on.Dispose(); }) == GraphOutcome.Waits, "it waits");
        on.Dispose();
        Check(ends is [GraphOutcome.Cancelled], "told once");
        Check(Call(last, "wait", (how, _) => { ends.Add(how); last.Dispose(); }) == GraphOutcome.Waits, "the other waits");
        host.Dispose();
        vm.Dispose();
        Check(ends is [_, GraphOutcome.Cancelled], "and so when all of it goes");
    }

    void ClockOfAnotherTest()
    {
        using var other = new LifeTests();
        var clock = other.vm.CreateClock();
        Throws<ArgumentException>("another runtime's clock", () => vm.CreateInstance(module, 0, clock));
        Throws<ArgumentException>("another runtime's own", () => vm.CreateInstance(module, 0, other.vm.Clock));
        vm.CreateInstance(module, 0, vm.Clock).Dispose();
    }

    /// <summary>What is seen is of one runtime, and gone with it: also when who hears that a call was cancelled lets go of
    /// what another one writes to.</summary>
    void SeenToTheEndTest()
    {
        using var other = new LifeTests();
        using var far = new GraphSeen(other.vm, other.module);
        GraphSeen both = new(vm, module), kept = new(vm, module);
        int told = 0;
        for (int i = 0; i < 2; i++)
        {
            var on = vm.CreateInstance(module);
            Throws<ArgumentException>("what is seen of another runtime", () => on.See(far));
            on.See(both);
            Check(Call(on, "wait", (_, _) => { told++; both.Dispose(); }) == GraphOutcome.Waits, "it waits");
        }
        vm.CreateInstance(module).See(kept);
        host.Dispose();
        vm.Dispose();
        Check(told == 2, "both are told");

        Throws<ObjectDisposedException>("its counts", () => _ = kept.Times.Length);
        kept.Dispose();
    }

    /// <summary>The error comes with the outcome, and none is left for a call that has nothing to do with it.</summary>
    void ErrorTest()
    {
        using var on = vm.CreateInstance(module);
        Check(Call(on, "divide") == GraphOutcome.Raised && !FluxionScripting.Raised, "it raised, and nothing is pending");
        Check(on.Error is { Code: (int)GraphError.Divide, Line: 31 }, $"why: {on.Error}");
        Check(Call(on, "nothing") == GraphOutcome.Returned && on.Error == null, "the next one is well");
        Check(on.Call(default, null, null) == GraphOutcome.Raised && on.Error is { Code: (int)GraphError.Instance } && !FluxionScripting.Raised, "a call of nothing");
        // An entry kept over a reload is of code that is gone.
        var kept = host.Entry(module, "nothing");
        Check(on.Call(kept, null, null) == GraphOutcome.Returned, "an entry");
        var other = Load();
        using var by = vm.CreateInstance(other);
        Check(by.Call(kept, null, null) == GraphOutcome.Raised && by.Error is { Code: (int)GraphError.Instance }, "of another module");
        Check(host.Reload(module, image) == ScriptingStatus.Ok, "reloaded");
        Check(on.Call(kept, null, null) == GraphOutcome.Raised && on.Error is { Code: (int)GraphError.Instance }, "of code that is gone");
        Check(Call(on, "nothing") == GraphOutcome.Returned, "asked for anew");
    }

    void SmallerResultTest()
    {
        using var on = vm.CreateInstance(module);
        Check(Call(on, "slow") == GraphOutcome.Waits && unfinished.Count == 1, "it waits");
        Throws<ArgumentException>("a result of 4 bytes for one of 8", () => vm.Finish(unfinished[0], 1f));
        Check(vm.Finish(unfinished[0], 1.0) && vm.Tick(0) == 1, "the number is good yet");
        Check(!vm.Finish(unfinished[0], 1f), "a number that was used is only that");
    }

    /* Of WithoutEndTest. */
    GraphInstance? turning;
    ScriptEntry entry;
    int turns, raised;
    nint highest, lowest;

    /// <summary>A graph calls C#, which calls the graph, on a thread with a stack of 1 MiB.</summary>
    void WithoutEndTest()
    {
        using var on = turning = vm.CreateInstance(module);
        entry = host.Entry(module, "again");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                Check(Call(on, "again") == GraphOutcome.Returned && raised == 1 && turns == 65, $"{turns} turns, {raised} raised");
                Check(!FluxionScripting.Raised && Call(on, "nothing") == GraphOutcome.Returned, "all is well after");
            }
            catch (Exception e) { failure = e; }
        }, 1 << 20);
        thread.Start();
        thread.Join();
        if (failure != null) throw failure;
        Console.WriteLine($"  {(highest - lowest) / (turns - 1)} bytes of the stack for each turn of graph and C#");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Again(void* context, void** args, void* result)
    {
        byte here;
        var on = current!;
        if (on.turns++ == 0) on.highest = (nint)(&here);
        on.lowest = (nint)(&here);
        if (on.turning!.Call(on.entry, null, null) != GraphOutcome.Raised) return;
        if (on.turning.Error is { Code: (int)GraphError.Stack }) on.raised++;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Slow(void* context, void** args, void* result) => current!.unfinished.Add(current.vm.Later());
}
