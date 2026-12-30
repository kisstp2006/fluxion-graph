// SPDX-License-Identifier: MIT OR Apache-2.0
// What a graph tells of itself: its own messages, said by a node and heard with
// their values, and the names, defaults and mark of its functions in the image.
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Fluxion.Graph;
using Fluxion.Graph.Compiler;
using Fluxion.Reflect;

sealed unsafe partial class SoundTests
{
    /// <summary>The image's sections, read as the VM lays them out.</summary>
    static T[] Section<T>(byte[] image, ImageSection section) where T : unmanaged =>
        MemoryMarshal.Cast<byte, T>(image.AsSpan((int)section.Offset, (int)section.Count * sizeof(T))).ToArray();

    static string TextIn(byte[] image, ImageName name) =>
        Encoding.UTF8.GetString(image.AsSpan((int)(MemoryMarshal.Read<ImageHeader>(image).Strings.Offset + name.Offset), (int)name.Length));

    GraphFile Door()
    {
        var g = Graph();
        g.Messages.Add(new() { Name = "Shut" });
        g.Messages.Add(new() { Name = "Door opened", Params = [new("How far", "float", 90), new("By", world.Text, "nobody"), new("Way", "Byte1")], Doc = "It is open." });
        return g;
    }

    void MessageSaidTest()
    {
        var g = Door();
        var f = Hook(g, out var last);
        Next(f, ref last, "message.say", "Door opened").Set("By", "the wind").Set("Way", "Many");
        var say = Next(f, ref last, "message.say", "Door opened");
        var sum = Node(f, "math.add").Set("a", 1).Set("b", 2);
        f.Link(sum, "value", say, "How far");
        var joined = Node(f, "text.join").Set("pattern", "no {what}").Set("what", 1);
        f.Link(joined, "value", say, "By");
        Next(f, ref last, "message.say", "Shut");
        List<string> heard = [];
        void Hear(GraphSaid said)
        {
            string values = "";
            for (int i = 0; i < said.Count; i++)
            {
                byte* value = (byte*)said.Value(i).Address;
                string shown = i switch { 0 => FormattableString.Invariant($"{*(float*)value}"), 1 => ((ReflectStr*)value)->ToString(), _ => ((Byte1*)value)->ToString() };
                values += $" {Encoding.UTF8.GetString(said.Name(i))}={shown}";
            }
            heard.Add(said.Message + values);
        }
        world.Vm.Said += Hear;
        tried.Add("message.say");
        try { world.Run(GraphFile.Parse(g.Write())).Dispose(); }
        finally { world.Vm.Said -= Hear; }
        Check(heard.SequenceEqual(["1 How far=90 By=the wind Way=Many", "1 How far=3 By=no 1 Way=None", "0"]), string.Join("; ", heard));
    }

    void MessagesInTheCatalogTest()
    {
        var g = Door();
        var f = Hook(g, out var last);
        var say = Next(f, ref last, "message.say", "Door opened");
        var catalog = new Catalog(world.Api, g);
        var look = catalog.Look(f, say);
        Check(look is { Title: "Emit Door opened", Id: "message.say", Doc: "It is open.", Origin: NodeOrigin.Graph, Family: "call", Group: "Messages", Runs: true }, look.ToString());
        Check(Shown(look.Inputs) == "in:Go, How far:How far, By:By, Way:Way" && Shown(look.Outputs) == "then:Done" && look.Inputs[1].Default!.GetValue<int>() == 90, Shown(look.Inputs));
        Check(catalog.Entries(f).Where(e => e.Kind == "message.say").Select(e => e.Member).SequenceEqual(["Shut", "Door opened"]), "each of them offered");

        say.Member = "Door shut";
        Check(GraphCompiler.Compile(g, world.Api).Problems is [{ Message: "the graph has no message called Door shut" } none] && none.Node == say.Id, "one that is not there");
    }

    void FaultyMessagesTest()
    {
        var g = Door();
        Hook(g, out _);
        g.Messages.Add(new() { Name = "a", Params = [new("x", "nothing such")] });
        g.Messages.Add(new() { Name = "b", Params = [new("x", "float"), new("x", "int")] });
        g.Messages.Add(new() { Name = "c", Params = [.. Enumerable.Range(0, 33).Select(i => new Param($"p{i}", "int"))] });
        g.Messages.Add(new() { Name = "d", Params = [new("x", "float", "much")] });
        g.Functions.Add(new() { Name = "swing", Params = [new("far", "float", "much")], Nodes = [new() { Id = 1, Kind = "entry" }] });
        var problems = GraphCompiler.Compile(g, world.Api).Problems.Select(p => p.ToString()).ToList();
        string[] wanted =
        [
            "message a: x: a type the engine does not have: nothing such", "message b: two values called x", "message c: 33 values, more than the 32 one can have",
            "message d: x: \"much\" is not a float", "swing: far: \"much\" is not a float",
        ];
        Check(problems.Order().SequenceEqual(wanted.Order()), string.Join("\n", problems));
    }

    /// <summary>Who joins a message to a function, or calls one, is told in the image what it takes, by name.</summary>
    void FunctionsToldInTheImageTest()
    {
        var g = Door();
        Hook(g, out _);
        g.Functions.Add(new()
        {
            Name = "Swing to", Connectable = true, Nodes = [new() { Id = 1, Kind = "entry" }],
            Params = [new("How far", "float", 90), new("Said", world.Text, "creak"), new("Way", "Byte1")],
        });
        var image = GraphCompiler.Compile(g, world.Api).Image!;
        world.Host.Unload(world.Load(image));
        var header = MemoryMarshal.Read<ImageHeader>(image);
        var functions = Section<ImageFunction>(image, header.Functions);
        var slots = Section<ImageSlot>(image, header.Slots);
        Check(functions[0].Flags == 0 && functions[1].Flags == ImageFormat.FunctionConnectable, "one that is offered to others is marked");
        var own = slots.Skip((int)functions[1].Params).Take((int)functions[1].ParamCount).ToArray();
        Check(own.Select(s => TextIn(image, s.Name)).SequenceEqual(["How far", "Said", "Way"]), "named");
        ReadOnlySpan<byte> At(ImageSlot slot) => image.AsSpan((int)(header.Constants.Offset + slot.Initial));
        Check(MemoryMarshal.Read<float>(At(own[0])) == 90 && TextIn(image, MemoryMarshal.Read<ImageName>(At(own[1]))) == "creak" && own[2].Initial == ImageFormat.None, "with their defaults");

        var messages = Section<ImageMessage>(image, header.Messages);
        Check(messages.Select(m => TextIn(image, m.Name)).SequenceEqual(["Shut", "Door opened"]) && TextIn(image, messages[1].Signature) == $"float,{world.Text},Byte1:", TextIn(image, messages[1].Signature));
        var said = slots.Skip((int)messages[1].Params).Take((int)messages[1].ParamCount).ToArray();
        Check(said.Select(s => (TextIn(image, s.Name), s.Offset, s.Size)).SequenceEqual([("How far", 0u, 4u), ("By", 0u, 16u), ("Way", 0u, 1u)]), "a message's values");
        Check(MemoryMarshal.Read<float>(At(said[0])) == 90 && said[2].Initial == ImageFormat.None, "with what they are otherwise");
    }
}
