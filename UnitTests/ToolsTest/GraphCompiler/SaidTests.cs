// SPDX-License-Identifier: MIT OR Apache-2.0
// What graphs say, heard from C#: with its values, passed on as a call of
// another graph, a listener that throws or disposes who says it, and no
// garbage; and how many waiting calls a reload ended. The images are laid out
// here word by word, whatever the compiler can write.
using System.Runtime.InteropServices;
using System.Text;
using Fluxion.Graph;
using Fluxion.Graph.Compiler;
using Fluxion.Reflect;
using Fluxion.Scripting;

sealed unsafe class SaidTests(World world)
{
    const uint Opened = 0, Shut = 1;
    int checks;

    public static int RunAll(World world)
    {
        var tests = new SaidTests(world);
        tests.SaidTest();
        tests.PassedOnTest();
        tests.ListenerThatThrowsTest();
        tests.ListenerThatDisposesTest();
        tests.NoGarbageTest();
        tests.CutTest();
        return tests.checks;
    }

    void Check(bool condition, string what)
    {
        checks++;
        if (!condition) throw new Exception("check failed: " + what);
    }

    /// <summary>open(amount, words) says Opened(amount, words); shut(amount, words) says Shut().</summary>
    byte[] Door()
    {
        string signature = $"float,{world.Text}:";
        (uint, uint)[] slots = [(0, 4), (8, 16)];
        var writer = new ImageWriter
        {
            Functions =
            [
                new("open", signature, ImageFormat.FunctionConnectable, ImageFormat.None, [(uint)Op.Say, Opened, 2, 0, 8, (uint)Op.Ret, ImageFormat.None], 32, [], slots, 0),
                new("shut", signature, 0, ImageFormat.None, [(uint)Op.Say, Shut, 0, (uint)Op.Ret, ImageFormat.None], 32, [], slots, 0),
            ],
            Lines = [(0, 0, 11), (1, 0, 21)],
        };
        // The messages, after what the writer writes: their slots after a copy of the functions'.
        ImageName Text(string text)
        {
            var (offset, length) = writer.Text(text);
            return new() { Offset = offset, Length = length };
        }
        ImageName amount = Text("amount"), words = Text("words"), types = Text(signature), none = Text(":"), opened = Text("Opened"), shut = Text("Shut");
        var image = writer.Write();
        var header = MemoryMarshal.Read<ImageHeader>(image);
        ImageSlot[] all =
        [
            .. MemoryMarshal.Cast<byte, ImageSlot>(image.AsSpan((int)header.Slots.Offset, (int)header.Slots.Count * sizeof(ImageSlot))),
            new() { Size = 4, Name = amount, Initial = ImageFormat.None },
            new() { Size = 16, Name = words, Initial = ImageFormat.None },
        ];
        ImageMessage[] messages = [new() { Name = opened, Signature = types, Params = header.Slots.Count, ParamCount = 2 }, new() { Name = shut, Signature = none }];
        header.Slots = new() { Offset = header.Size, Count = (uint)all.Length };
        header.Messages = new() { Offset = header.Size + (uint)(all.Length * sizeof(ImageSlot)), Count = (uint)messages.Length };
        header.Size = header.Messages.Offset + (uint)(messages.Length * sizeof(ImageMessage));
        MemoryMarshal.Write(image, header);
        return [.. image, .. MemoryMarshal.AsBytes<ImageSlot>(all), .. MemoryMarshal.AsBytes<ImageMessage>(messages)];
    }

    ScriptEntry Entry(ulong module, string name) => world.Host.Entry(module, name) is { IsNull: false } entry ? entry : throw new Exception("no function " + name);

    static GraphOutcome Open(GraphInstance on, ScriptEntry open, float amount, ReflectStr words)
    {
        void** args = stackalloc void*[] { &amount, &words };
        return on.Call(open, args, null);
    }

    GraphOutcome Open(GraphInstance on, float amount, string words)
    {
        var bytes = Encoding.UTF8.GetBytes(words);
        fixed (byte* p = bytes) return Open(on, Entry(on.Module, "open"), amount, new(p, (nuint)bytes.Length));
    }

    void SaidTest()
    {
        using var on = world.Vm.CreateInstance(world.Load(Door()));
        List<string> heard = [];
        void Hear(GraphSaid said)
        {
            Check(said.Instance == on && said.Module == on.Module && said.Message == Opened && said.Count == 2, "who says what");
            heard.Add($"{Encoding.UTF8.GetString(said.Name(0))}={*(float*)said.Value(0).Address} {Encoding.UTF8.GetString(said.Name(1))}={*(ReflectStr*)said.Value(1).Address}");
        }
        Check(Open(on, 1, "unheard") == GraphOutcome.Returned, "nobody listens");
        world.Vm.Said += Hear;
        Check(Open(on, 2.5f, "héllo") == GraphOutcome.Returned && heard.SequenceEqual(["amount=2.5 words=héllo"]), "said: " + string.Join("; ", heard));
        world.Vm.Said -= Hear;
        Check(Open(on, 3, "unheard") == GraphOutcome.Returned && heard.Count == 1, "nobody listens any more");
    }

    /// <summary>What one graph says calls a function of another, with the values as they are.</summary>
    void PassedOnTest()
    {
        ulong module = world.Load(Door());
        using var first = world.Vm.CreateInstance(module);
        using var second = world.Vm.CreateInstance(module);
        List<(GraphInstance?, uint)> heard = [];
        void Hear(GraphSaid said)
        {
            heard.Add((said.Instance, said.Message));
            if (said.Message == Opened) Check(second.Call(Entry(module, "shut"), said.Args, null) == GraphOutcome.Returned, "called in the middle of the other");
        }
        world.Vm.Said += Hear;
        Check(Open(first, 1, "") == GraphOutcome.Returned && heard.SequenceEqual([(first, Opened), (second, Shut)]), $"heard {heard.Count}");
        world.Vm.Said -= Hear;
    }

    void ListenerThatThrowsTest()
    {
        using var on = world.Vm.CreateInstance(world.Load(Door()));
        static void Throw(GraphSaid said) => throw new InvalidOperationException("enough");
        world.Vm.Said += Throw;
        var bytes = "x"u8;
        fixed (byte* p = bytes)
        {
            float amount = 1;
            var words = new ReflectStr(p, 1);
            void** args = stackalloc void*[] { &amount, &words };
            Check(on.Call(Entry(on.Module, "open"), args, null) == GraphOutcome.Raised, "it ended there");
        }
        world.Vm.Said -= Throw;
        Check(FluxionScripting.TakeError() is { Message: "enough", Line: 11 }, "with an error at its node");
    }

    void ListenerThatDisposesTest()
    {
        var on = world.Vm.CreateInstance(world.Load(Door()));
        List<GraphInstance?> told = [];
        void End(GraphSaid said) => on.Dispose();
        void Hear(GraphSaid said)
        {
            Check(*(float*)said.Value(0).Address == 4, "its values are there yet");
            told.Add(said.Instance);
        }
        world.Vm.Said += End;
        world.Vm.Said += Hear;
        Check(Open(on, 4, "") == GraphOutcome.Returned && told.SequenceEqual([on]), $"told {told.Count} times");
        world.Vm.Said -= Hear;
        world.Vm.Said -= End;
    }

    void NoGarbageTest()
    {
        using var on = world.Vm.CreateInstance(world.Load(Door()));
        var open = Entry(on.Module, "open");
        float sum = 0;
        void Hear(GraphSaid said) => sum += *(float*)said.Value(0).Address;
        world.Vm.Said += Hear;
        Open(on, open, 1, default);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) Open(on, open, 1, default);
        long made = GC.GetAllocatedBytesForCurrentThread() - before;
        world.Vm.Said -= Hear;
        Check(sum == 1001 && made == 0, $"{made} bytes of garbage for {sum} messages");
    }

    void CutTest()
    {
        byte[] waits = new ImageWriter
        {
            Functions = [new("wait", ":", 0, ImageFormat.None, [(uint)Op.Wait, 0, (uint)Op.Ret, ImageFormat.None], 16, BitConverter.GetBytes(1f), [], 0)],
        }.Write();
        ulong module = world.Load(waits);
        using var on = world.Vm.CreateInstance(module);
        for (int i = 0; i < 3; i++) Check(on.Call(Entry(module, "wait"), null, null) == GraphOutcome.Waits, "it waits");
        Check(world.Vm.Cut(module) == 0, "no reload yet");
        Check(world.Host.Reload(module, waits) == ScriptingStatus.Ok && world.Vm.Cut(module) == 3 && world.Vm.Waiting == 0, $"ended {world.Vm.Cut(module)}");
        Check(world.Host.Reload(module, waits) == ScriptingStatus.Ok && world.Vm.Cut(module) == 0, "none waited this time");
    }
}
