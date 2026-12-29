# Fluxion Graph

Scripts drawn as graphs of nodes, for the [Fluxion engine](https://github.com/kisstp2006/fluxion-engine).
A graph compiles to bytecode that a small VM in C runs as one more runtime
of [Fluxion Scripting](https://github.com/kisstp2006/fluxion-scripting)'s
host, so it calls the same engine functions, handles the same events and is
called as the same hooks as every other language, and reloads while the
game runs. The model, the compiler and the editor are C#, where a graph is
easy to work on; what runs it is C, where it is fast.

![A graph in the editor](Data/Docs/graph-editor.png)

| Part | What it is |
| --- | --- |
| `Code/Core/Graph/` | The image format and the VM: the C header and core (`Implementation/`), the C3 module (`C3/`) and the thin C# layer (`Managed/`, `Fluxion.Graph`). |
| `Code/Tools/Libs/GraphCompiler/` | `Fluxion.Graph.Compiler`: the graph's file, the catalog of nodes read from the engine's API, and the compiler. |
| `Code/Editor/GraphEditor/` | `Fluxion.Graph.Editor`: the view on [Fluxion UI](https://github.com/kisstp2006/fluxion-ui) - the canvas, its theme, the layout and what the pointer and keys do. |

## A graph

A `.fxgraph` file is JSON: the graph's **variables**, one copy on each
object it is on, the **messages** it says to whoever is joined to it, and its
**functions**, each a graph of nodes:

- a **hook** is one the engine calls (`update`, `ready`): its parameters
  and result are the hook's;
- a **handler** is called with an event's payload;
- any other function is the graph's own, which its nodes call; one marked
  `connectable` is offered to messages of others too.

A node is either an **action**, run in order along the links of its run
pins - a set, a call, a branch, a loop, a wait - or **pure**, worked out
where an action wants its value: math, a comparison, a get, a literal, an
engine function marked pure, a component's field. A pure call that the run is
wired to runs there all the same, as it did in a graph made before the engine
called it pure. A node's `kind` is the catalog's name for it
(`flow.branch`, `math.add`, `call`), and a link joins two pins by their
names, so a file keeps every node a newer catalog or a missing plugin has.
What else a newer editor wrote in the graph, a variable, a function, a node or
a comment is kept as well, and written back as it was; so is a known one, as
`member`, that has another kind of value there, until it is set.

```json
{"fluxion_graph": 2, "name": "mover",
 "variables": [{"name": "total", "type": "float", "default": 1.5}],
 "functions": [{"name": "update", "kind": "hook",
   "nodes": [{"id": 1, "kind": "entry", "at": [0, 0]},
             {"id": 2, "kind": "var.get", "at": [0, 120], "member": "total"},
             {"id": 3, "kind": "call", "at": [200, 80], "member": "add"},
             {"id": 4, "kind": "var.set", "at": [400, 0], "member": "total"}],
   "links": [{"from": {"node": 1, "pin": "then"}, "to": {"node": 4, "pin": "in"}},
             {"from": {"node": 2, "pin": "value"}, "to": {"node": 3, "pin": "a"}},
             {"from": {"node": 1, "pin": "dt"}, "to": {"node": 3, "pin": "b"}},
             {"from": {"node": 3, "pin": "value"}, "to": {"node": 4, "pin": "value"}}]}]}
```

A node's number is any below 2^31 that no other of its function has, and a new one
gets one at random (`Function.NewId`): in two branches of a project new nodes hardly
ever have the same. Beside what stands above, a variable may have `hints` for who
shows it, a parameter a `default`, a comment a `color`, and a graph `messages`:
`{"name": "Opened", "params": [{"name": "how far", "type": "float", "default": 90}]}`.
Names are any words but for a dot and a quote, and but for `in` and `then`, as the
sockets of the run are called; `GraphNames.Fault` says what is wrong with a new one.

`GraphFile.Parse` throws one thing, a `GraphFormatException` with its line and column,
for text that is no graph at all. Whatever else is wrong in a file is in
`GraphFile.Faults`, the rest of it is read, and compiling tells them among its problems.

A thing's **components** are reached by nodes of their own, made from what the
engine describes of them:

| Kind | `member` | What it does |
| --- | --- | --- |
| `component.get` | `Light.energy` | gives a field; pure |
| `component.set` | `Light.energy` | sets it |
| `component.has` | `Light` | whether the thing has one; pure |
| `component.add`, `component.remove` | `Light` | gives it one, if it has none; takes it off, if it has one |

A field within a field that is a record is named through it:
`Light.position.x`. Whose component it is, a wire to the pin `of` says; without
one it is the thing the graph is on, whatever value the file has there. A field
of a thing that has no such component is an error at the node. Read-only fields
and properties without a setter have no set; neither has text lying in a
component, which the component would not own - a property's setter copies it.
Lists, maps and fields of single bits are left out.

## Nodes are rows

What a kind of node is, a row of a file says: [`nodes.json`](Code/Tools/Libs/GraphCompiler/nodes.json)
for the library's own. Most are a formula, and nothing else:

```json
{ "kind": "math.lerp", "title": "Mix", "group": "Maths", "colour": "Math", "icon": "sliders", "words": "lerp blend between", "of": ["float", "vector"],
  "in": [ { "name": "a" }, { "name": "b" }, { "name": "t", "type": "float", "title": "Part", "default": 0.5 } ], "out": [ { "name": "value", "title": "Result" } ],
  "is": "a + (b - a) * t" }
```

A socket without a type is of the one the node works in: that of the first wired
input that `of` takes (`number`, `whole`, `float`, `vector`, `bool`, `enum`,
`text`, `thing`, `list`, `any`), or a float. A socket's `name` is what files say, its `title` what is
shown. A formula has the inputs' names, numbers, `+ - * / %`,
comparisons, `&& || !`, `condition ? this : that` with only the one worked out,
steps before the outcome (`far = length(b - a); far < 1`), `pi`, and `min max abs
sqrt floor ceil round sign dot length sin cos tan asin acos atan atan2 exp log pow
int long float double text random now there`. Angles are in radians. Two of unlike
types meet in one that holds both: a whole number and a float in a `double`, a number
and a vector in the vector. A row whose
sockets have a run (`"type": "run"`) runs and keeps its value; one without is worked out where its
value is wanted. An input of the run with `"ends": true` leads nowhere on, as
*Start over* of *Once*, and a row with `"in_loop": true` is offered inside of loops alone.

What no formula can say is written in C#:

```csharp
sealed class Countdown : INodeWriter
{
    public string Name => "countdown";                         // the row's "writer"
    public IEnumerable<NodeWay> Run(NodeCode code)
    {
        var from = code.Input("from");
        code.Began();                                          // the inputs are read: who watches is told here
        var number = code.Room("int");
        code.Copy(number, from);
        var (head, turn, done) = (new NodeLabel(), new NodeLabel(), new NodeLabel());
        code.Place(head);
        code.JumpUnless(code.WorkOut("number > 0", null, ("number", number)), done);
        code.Give("number", number);
        yield return new NodeWay("body", Back: turn, Leave: done);
        code.Place(turn);
        code.Copy(number, code.WorkOut("number - 1", null, ("number", number)));
        code.Jump(head);
        code.Place(done);
        yield return "then";
    }
}

var nodes = NodeSet.BuiltIn.With(File.ReadAllText("my-nodes.json"), new Countdown());
var result = GraphCompiler.Compile(file, api, nodes: nodes);   // and new Catalog(api, file, nodes) for the editor
```

A way without an output, `NodeWay.End`, is the end of the run there.
`Kept` and `Keep` are what a node remembers on its thing from one run to the next,
over a reload too: a variable of the image marked as hidden. A fault in a row is a
`FormatException` that names the kind; one of a writer is a problem at the node.

An engine adds its own by what its description says. Beside a function, a method,
an event or a component, `"node"` says how it is shown, and without it the title is
made of the name's words and the group of its class; `"former"` are names it had
before, by which older graphs still find it; and `"nodes"` are rows like the above:

```json
{ "functions": [ { "name": "PlayOneShot", "former": ["PlaySound"],
                   "node": { "title": "Play a sound", "group": "Sound", "icon": "volumeUp", "words": "audio", "common": true } } ],
  "nodes": [ { "kind": "engine.half", "title": "Half", "of": ["float"], "in": [ { "name": "a" } ], "out": [ { "name": "value" } ], "is": "a / 2" } ] }
```

The classes of a game's own scripts are described with `"script": true` and their
`fields`, each read by a method `get_<name>` and set by `set_<name>`: those are the nodes
`script.get` and `script.set`, and a call of a method is of the graph's own thing until
another is wired, as is a function's parameter with `"own": true`. An event with
`"send": "function"` can be sent to one thing. Lists are types the engine holds, named by
`"lists": [ { "type": "FloatList", "item": "float" } ]` and worked with by functions
called after the type: `FloatList.count`, `.at`, `.add`, `.remove`, `.has`, for *For each*
`.taken` and `.done`, a copy taken as the loop starts and given back as it ends, and
`.fill(list, from)`: a variable that is set keeps its own list, which then holds what the
other does.

Some nodes have more set on them than their inputs, which the row's `settings`
name: the number of ways of a *Sequence*, *One after another* or *At random* is
the node's `member`; the cases of *Choose* are the list `cases` among its values -
for an enum, by the names of its members, all of them until some are given; the
`pattern` of *Join texts*, `"{name}: {time:1}"`, has a socket for each name, and
the number is how many digits stand behind the point.

## Shown

`Catalog` tells an editor all it draws, so that it needs no node's name in its code:

```csharp
var catalog = new Catalog(api, file);
var look = catalog.Look(function, node);                     // title, group, family, icon, doc, and its sockets:
foreach (var s in look.Inputs) Console.WriteLine($"{s.Title}: {s.Type}, {s.Default}, one of {string.Join(", ", s.Choices)}");

var offers = catalog.Entries(function, new End(node.Id, "value"), fromOutput: true);   // what fits a wire's end, best first
var added = offers[0].Make(function, x, y);                  // wired at offers[0].Pin
```

What is offered at a wire's end compiles there, with the other wires the open node has.
A graph large enough to notice is indexed once for many questions: `catalog.Index(function)`,
and `catalog.Forget()` when it changes.
`Beginnings` are the hooks and messages a function can begin with, `Between` the node to
put between two types that do not fit, and `SuitsBetween` how well a wire goes between two
nodes. `NodeLook.Id` and `Entry.Id` stay the same whatever a node is titled, for words in
another language.

## Compiled

```csharp
var api = ApiDescription.Parse(scriptApi.Describe());   // what the engine gives
var result = GraphCompiler.Compile(GraphFile.Parse(json), api, watched: editing);
foreach (var p in result.Problems) Console.WriteLine(p);            // "update, node 7: ...": why there is no image
foreach (var w in result.Warnings) Console.WriteLine(w);            // what runs, but is hardly meant

using var vm = new GraphRuntime(host, extensions: [".fxgraph"]);
host.Load("res://mover.fxgraph", result.Image, out ulong mover);
using var onHero = vm.CreateInstance(mover, heroHandle);   // its variables; Self gives heroHandle
host.CallHook(mover, update, (void*)onHero.Pointer, args);
vm.Tick(dt);                                                // the calls that wait go on
```

A host with several worlds gives each a clock, so that a wait counts its own
world's time; one whose objects can be switched off says which may run:

```csharp
using var clock = vm.CreateClock();
using var onHero = vm.CreateInstance(mover, heroHandle, clock);
onHero.Owner = hero;
clock.BeginFrame();                                         // what waits from here on is not due in this frame
// ... the frame's hooks and events ...
clock.Tick(dt, on => ((Hero)on.Owner!).IsOn);               // off: its waits stand still
```

Thousands on one graph are called with one step into C:

```csharp
nint[] list = [.. heroes.Select(hero => hero.Graph.Pointer)];   // kept; 0 where one was taken out, also in the middle of it
for (int from = 0; from < list.Length;)
{
    var calls = vm.CallEach(list.AsSpan(from), entry, args, in changes);    // entry = host.Entry(mover, "update")
    from += calls.Done;                                     // all of them, or up to one that raised or waits, or that changed `changes`
    if (calls.Error is { } error) Console.WriteLine(error.Message);
}
```

`vm.IsThere = handle => world.IsAlive(handle)` is what the node *Is there* asks, and
`vm.Seed` makes chance the same each time, as a replay or a test wants it.

```c
fx_graph_runtime *vm;
fx_graph_runtime_create(host, NULL, &vm);               /* images ending in .fxgb */
uint64_t door;
fx_scripting_host_load(host, "res://door.fxgb", 15, image, size, &door);
fx_graph_instance *on_door;
fx_graph_instance_create(vm, door, entity, NULL, &on_door);
fx_scripting_host_call_hook(host, door, update, on_door, args, NULL);
fx_graph_tick(vm, NULL, dt, NULL, NULL);                /* the calls that wait go on */
```

```c3
Runtime vm = graph::runtime(host)!;
host.load("res://door.fxgb", image, &door)!;
Instance on_door = vm.instance(door, entity)!;
host.call_hook(door, update, (void*)on_door, { &dt })!;
```

A `Problem` names its function, its node and its pin or wire, and `Repair` says what
mends it where that is clear: take the wire off, give one of two nodes a new number
(`Function.GiveNewNumber`, which takes the node's wires along), use
the name something has now, put a value back. A faulty description of the engine is told as
a problem too: compiling throws nothing. Several graphs may be compiled at once, each
on a thread of its own.

## Watched

A graph compiled with `watched` has marks in its code, which tell an editor
what runs, node by node, with the values there. Only the instances it looks at
are told of:

```csharp
onHero.Watched = true;
vm.Marked += mark =>                                        // in the middle of the call, which goes on when this returns
{
    // Ran: a node begins, its inputs ready. Seen: what a node gives is there. Took: the run goes along a wire.
    Console.WriteLine($"{mark.Kind} {mark.Number}");        // the node, or the wire's place in Function.Links
    for (int i = 0; i < mark.Count; i++) Console.WriteLine($"{Encoding.UTF8.GetString(mark.Pin(i))}: {mark.Value(i).ToJson()}");
};
```

A pure node is only `Seen`: it has no turn of its own. One that asks again - a
loop, a wait until - is `Ran` each time it asks. `mark.Calls()` are the graph's
own functions it is in, and `mark.Frame` tells a deeper call of the same function
from the one around it. What is told may take its time, which is all a
breakpoint needs. What it throws ends the call, as an error at the node; a
reload of the graph meanwhile ends it too, with none. In C it is `fx_graph_set_watch`,
`fx_graph_instance_set_watched` and `fx_graph_mark_value`.

An event for each mark is for who looks at a few. For an editor that shows what
runs a few times a second, C counts and copies by itself:

```csharp
using var seen = new GraphSeen(vm, module);                 // room for how often each mark was come to, and each socket's last value
onHero.See(seen);                                           // several instances may share one
seen.Stops[place] = 1;                                      // Marked is told here alone, and everywhere while seen.Step

for (int i = 0; i < seen.Marks.Length; i++)                 // later, as often as there is somebody to look
{
    var mark = seen.Marks[i];                               // its function, its kind, its node or wire, its sockets
    if (seen.Times[i] > 0) Console.WriteLine($"{mark.Kind} {mark.Number}: {seen.Times[i]} times");
    for (int socket = (int)mark.Socket; socket < mark.Socket + mark.Values; socket++)
        if (seen.Take(socket) != 0) Console.WriteLine(seen.Value(socket).ToJson());
}
seen.Times.Clear();
```

A value's text is copied with it, up to the room there is, and `SeenState.Cut` says
if that was not all. A list is its owner's and shows nothing; a handle is a number,
and whether its thing still is, the engine says. It ends when the graph is
reloaded, whose marks are others then. In C it is `fx_graph_instance_set_seen`, on
memory of the host's.

## Said

A graph has messages of its own, which its image lists with their values' names,
types and defaults. The node `message.say` says one, which is told to the host at once, in the middle of the call:

```csharp
vm.Said += said =>
{
    // The message by its place among the image's (ImageMessage), its values by name.
    Console.WriteLine($"{said.Instance?.Owner}: {said.Message}");
    for (int i = 0; i < said.Count; i++) Console.WriteLine($"{Encoding.UTF8.GetString(said.Name(i))}: {said.Value(i).ToJson()}");
    onDoor.Call(open, said.Args, null);                     // passed on to a function with the same parameters
};
```

A function whose author offers it for such a connection has
`ImageFormat.FunctionConnectable` among its flags. Every parameter in the image has
its name and may have an initial value, for a host that calls it with less than it
takes. In C it is `fx_graph_set_said` and `fx_graph_said_value`.

## How it holds together

- **The image is checked once.** It names what it calls - engine
  functions, events and components' fields by name, with their types' names - and
  the VM finds them when it loads, so an image outlives a rebuilt engine
  whose fields lie elsewhere, and refuses one whose functions or fields changed. Every instruction is verified
  then: operands inside their frame and aligned for their type, jumps onto
  instructions, calls that give what the callee takes, no list kept over a
  wait. Running checks nothing. An image is code all the same, to be trusted
  like a DLL: that a place in a frame holds what is read there is the
  compiler's word.
- **The compiler tells all that is wrong at once**, each at its node and pin,
  with the wire to take off where there is one: a ring of values that wait for
  each other, a value of the wrong kind, a call of what is gone. What does not
  keep the graph from running is a warning: a node nothing leads to, a wire to a
  socket that is gone, a loop that never ends, a hook that waits and so gives no
  result. `CompileResult.Waiting` names the functions that may wait. Nodes in a
  row are bounded by memory, not by the stack.
- **Whole numbers and enums of every size** are worked with in 32 or 64 bits
  and wrap in their own. A float that does not fit one becomes the nearest that
  does. Unsigned numbers of 64 bits are divided and turned into floats as they should up
  to 2^63 - 1. A number written in a graph that its type does not hold is a problem at the
  node, and things and lists are no numbers: nothing is added to them.
- **A value is worked out where it is read**, and again for each node that reads it. Only
  in a function that becomes very large by that, those that nothing can change meanwhile are
  worked out once and kept.
- **What a node gives is empty until it ran.** A value read on a way its node is
  not on is zero, or text without letters.
- **A frame is the function's constants, then its values.** A call copies
  the constants - a function's locals among them, so the copy sets them -
  and every operand is an offset in the frame. Math is typed (int, long,
  float, double, bool, and vectors of 2 to 4 floats); an engine function is
  called straight through its pointer.
- **A wait costs nothing until it waits.** A call that waits takes its
  frames off the stack into a fiber, which `tick` puts back, in the order
  the calls began waiting. It belongs to its instance and to the instance's
  clock: it goes when the instance, its code or the clock goes, and a reload
  says how many it ended (`GraphRuntime.Cut`).
- **There are five ways to wait**: for seconds (`flow.wait`), for the next
  frame (`flow.next_frame`), until something is so (`flow.wait_until`, asked in
  each frame from the next one on), for an event with a limit or none
  (`event.wait`, which goes on at `came` or at `late`), and for an engine
  function that takes time.
- **An engine function may take time.** One added with
  `ApiDescription.TakesTimeFlag` may ask `GraphRuntime.Later` for a number and
  return; `Finish` with that number gives its result, `Fail` an error at the
  node. One that is done at once just gives its result, and the graph does not
  wait. All of it is on the thread that ticks.
- **Who calls a graph's function from outside** gets nothing at once from one
  that waits; `GraphInstance.Call` tells it the result once it is there, or
  that it never comes. When it says `Raised`, `GraphInstance.Error` is why, and
  no error is left pending.
- **Graphs that set each other off are stopped.** A handler that sends its own
  event ends in an error at its node once 64 runs are in one another, before
  the thread's stack does.
- **Text is kept where it is used.** A text constant points into the
  image. Text an engine function gives, a call is given or a variable is
  read as is copied onto the thread's text, which lasts until the next
  outermost call, or as long as a call that waits has it in its values. A variable's text,
  a record field's too, is the instance's own, copied when it is set
  (`GraphInstance.Set`) and moved by a reload.
- **Errors name the node.** A division by zero, a loop past its budget, an
  engine function that raised: each is reported against the graph's file,
  with the node's id as its line, through the host's diagnostics.
- **A reload keeps the game.** Instances stay put; their variables are
  carried over by name and type into the new layout. An engine function may
  reload or unload the very graph that calls it: that call ends there. An entry
  (`ScriptHost.Entry`) is asked for anew after a reload; the old one raises.
- **What is gone says so.** The runtime's instances and clocks go with it, and
  each of them used after that, or after its own `Dispose`, throws an
  `ObjectDisposedException`.
- **A value as text** is what a person reads: an enum by its name, a record as
  `(1, 2)`, a float with as few digits as say it. A sine and its like, text put
  together and chance are instructions out of the interpreter's way, which it calls.
- **A component is found anew** once anything of the engine ran that may have
  moved it; until then one node after another reaches it where it was found.
  A plain field is read and set where it lies, and
  nobody is told; a property goes through its calls, which is how a component
  hears that it changed.
- **The editor lights what runs.** What the marks tell it (see [Watched](#watched))
  it shows as a glow, and what a pin held beside it.

## The editor

`GraphView` draws a function on a Fluxion UI frame and takes the pointer
and the keys; `Canvas` keeps where the view is and what is picked. Dark,
rounded nodes on a grid, each with a header in its category's colour, pins
and links coloured by type, math and logic as their symbol alone. The wheel
zooms about the pointer, the middle button pans; a drag from a pin draws a
link, from a fed input takes it off; a box picks; Delete, Ctrl+A, F, C (a
comment round what is picked), D (a copy); a second press on a link leads
it through a reroute point, on a call of the graph's own function opens it.
What it asks of the program - a node to make, a function to open - it says
in its `Outcome`.

## Speed

`zig build bench`, on one core of a Ryzen 7 3750H:

| | |
| --- | --- |
| fib(32), recursive, graph calls | 144 ms |
| a loop of 50 million adds | 513 ms (10.3 ns a turn) |
| an engine function called in a loop | 10.2 ns |
| the graph's own function called in a loop | 17.7 ns |
| a hook called, empty | 14.1 ns |
| a hook called, one instance at a time | 26.6 ns |
| a hook called on 1024 instances at once, each | 22.6 ns |
| an event emitted to 1024 handlers, each | 21.8 ns |
| a wait and its resume | 41.7 ns |
| an image loaded and verified | 7.1 us |

A graph of two thousand nodes compiles in 15 to 29 ms at best, on one thread, while
other programs kept the computer busy, and in 83 to 126 ms in the middle of its runs
when they left it least; that is 34 to 37 million of the processor's cycles at best.
Reading its file takes 18 to 49 ms at best, and as many cycles.

A tick goes over every call that waits: ten thousand of them, none due, took
0.03 to 0.05 ms, timed while other programs kept the computer busy. When a C#
host is asked for each whether it may run it took 0.10 to 0.12 ms at best and
0.18 to 0.23 ms in the middle: it is asked for up to 64 of them at once, as long
as none goes on, so that reaching ten thousand objects is not waited for one
after another. The wait and its resume in the table were timed before a wait
belonged to its instance and a clock; in turns, that made it 1.3 to 1.6 times as
long.

Timed while other programs kept the computer busy, when an engine function
called in a loop took 25 ns at best, turn and all, and a turn alone 7 to 9: a component's
field read took 12 to 15 ns, set 15 to 16 ns, and a property read 33 to 41 ns. A function of three
instructions took 47 to 48 ns without marks, and 44 to 55 ns with the seven the
compiler gives it, whether nobody watches or another instance is watched: no
more than the noise. Watched itself, it took 365 to 445 ns, near 50 ns for each
mark told and its value read.

A component is asked for once for the fields read and set one after another,
and again after anything that may have moved it: an engine function, an event, a
message, a mark told, a property, a component added or taken off, a wait. A host
that calls its instances in the order they were made has the next ones' variables
fetched from memory while one runs; one that calls them in another order pays
nothing for it. Together, in turns with the library before both, on the busy
computer and from C#, for each of ten thousand instances, the best of seven
turns' fastest and middle frames:

| an update that | before | now |
| --- | --- | --- |
| counts a variable up | 134, 239 ns | 89, 116 ns |
| moves a component along one axis | 249, 308 ns | 148, 194 ns |
| along three axes | 515, 633 ns | 276, 421 ns |

Each instruction ends in a jump of its own to the next one's code, so the
processor predicts each from the one before it. Clang shares one jump among
all instructions unless it is told to copy jumps with more than 16 targets;
`build.zig` tells it, which makes fib(32) about 15% and the loop about 13%
faster than the shared jump, timed in turns.

The graphs this replaces compiled to Flux and ran on its VM: the same
fib(32) took 275 to 430 ms and the loop 0.9 to 1.2 s there, timed as whole
processes, start-up and all, so this is 1.8 to 3 times as fast.

## Install

```bash
zig build native      # zig-out: fluxion_graph (shared), fluxion_graph_static, and fluxion_graph.h
```

A C or C3 program links `fluxion_graph_static` with Fluxion Scripting's,
Reflect's and JSON's static libraries, or the shared `fluxion_graph` with
`FX_GRAPH_SHARED` defined. `Fluxion.Graph` loads the shared library from
beside the program and builds on `Fluxion.Scripting`; the compiler and the
editor are plain C#. Their dependencies are fetched by the build.

## The tests

| Folder | What is in it |
| --- | --- |
| `UnitTests/CoreTest/Graph/` | The C and C3 tests, on images laid out by hand; all that waits, by itself and at random beside a list of what must go on when; components and their fields; marks, told and counted; an entry on many instances while they come and go; messages; text, sines and chance; and twenty thousand images broken at random. |
| `UnitTests/ToolsTest/GraphCompiler/` | An API given from C#, a graph built, written and read back, compiled, loaded and run: hooks, a loop, a handler, a wait, a method on its object, vectors, an error at its node, marks, a reload. Components' fields, and what is told of a watched graph, in its order. Each kind of node run, by a table of what it comes to; a plugin's rows and writers, and broken ones. What an editor is told of the nodes, that all it offers at a wire compiles, and what mends a problem. Messages said and heard. What is seen without an event for each mark, the same as the marks tell on graphs at random; many instances called at once. Rings, thousands of nodes in a row, broken files, numbers of every size against C#, every problem at once, and hundreds of graphs put together at random, those that compile loaded and run, what they wait for coming or not, and doing the same with marks as without. Four hundred more that all mean something, against a plain interpreter in C# that works out the same (`ValuesByChanceTest`; by its name forty thousand, and with a number that one). |
| `UnitTests/EditorTest/GraphEditor/` | The editor without a window: frames read back as commands, and the pointer and keys acting on a graph. |
| `Tools/Bench/` | The benchmark. |

```bash
zig build test                          # the C tests
zig build bench                         # the VM timed
zig build test-c3 -Dc3c=<c3c>           # the C3 module
zig build test-managed                  # the C# layer and the compiler (.NET 10)
zig build test-managed -- NumbersOfEverySizeTest SpeedOfWaitingTest   # some of its tests by name, with their times
zig build test-editor -Deditor          # the editor; -- picture.png draws one
```

On an x86-64 computer it is built for processors with AVX2 and FMA (x86-64-v3),
whichever computer that is. `-Dcpu=` names another, `-Dcpu=native` its own; with
`-Dtarget=` alone it is the plainest of that kind.

## Licence

`SPDX-License-Identifier: MIT OR Apache-2.0`, at your option - see [LICENSE-MIT](LICENSE-MIT) and [LICENSE-APACHE](LICENSE-APACHE).
