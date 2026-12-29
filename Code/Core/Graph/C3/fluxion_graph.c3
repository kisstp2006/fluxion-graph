// SPDX-License-Identifier: MIT OR Apache-2.0
<*
 Fluxion Graph for C3: the VM that runs compiled graphs as a runtime of
 Fluxion Scripting's host, through the C core
 (Code/Core/Graph/fluxion_graph.h). Link fluxion_graph_static with
 fluxion_scripting_static, fluxion_reflect_static and fluxion_json_static,
 or the shared libraries.

 ```c3
 import fluxion::core::graph, fluxion::core::scripting;

 Runtime vm = graph::runtime(host)!;
 ulong door;
 host.load("res://door.fxgb", image, &door)!;
 Instance on_door = vm.instance(door, entity)!;
 host.call_hook(door, update, (void*)on_door, { &dt })!;
 vm.tick(dt);                              // the calls that wait go on
 ```

 Every fallible function returns an Optional whose excuse is scripting's.
*>
module fluxion::core::graph;
import fluxion::core::scripting, fluxion::foundation::reflect;

const uint ABI_VERSION = 6;
const uint MAGIC = 0x42475846;
const uint FORMAT = 3;
const uint NONE = 0xFFFF_FFFF;
<*
 In a header's flags: the image has marks, so what runs on it can be watched.
*>
const uint HAS_MARKS = 1;
<*
 In a function's flags: it handles an event; its author offers it to others.
*>
const uint FUNCTION_HANDLER = 1;
const uint FUNCTION_CONNECTABLE = 4;

const CInt ERROR_DIVIDE = 1;
const CInt ERROR_BUDGET = 2;
const CInt ERROR_INSTANCE = 3;
const CInt ERROR_OUT_OF_MEMORY = 4;
const CInt ERROR_STACK = 5;
const CInt ERROR_FAILED = 6;
const CInt ERROR_COMPONENT = 7;

<*
 As many runs of graphs may be inside a first one on a thread: one more
 raises ERROR_STACK.
*>
const uint MOST_NESTED = 64;

<*
 What a mark tells: a node begins, its inputs ready; what a node gives is in
 its place; the run goes along a wire.
*>
const CInt MARK_RAN = 0;
const CInt MARK_SEEN = 1;
const CInt MARK_TOOK = 2;

<*
 How a call stands, or ended.
*>
const CInt RETURNED = 0;
const CInt WAITS = 1;
const CInt RAISED = 2;
const CInt CANCELLED = 3;

typedef Runtime = void*;
typedef Instance = void*;
typedef Clock = void*;

alias WatchFn = fn void(void* context, Mark* mark);
alias SaidFn = fn void(void* context, Said* said);
alias MayRunFn = fn void(void* context, Asked* asked, usz count);
alias EndedFn = fn void(void* context, CInt how, void* result);
alias ThereFn = fn bool(void* context, ulong thing);

struct Name
{
	uint offset, len;
}

struct Section
{
	uint offset, count;
}

struct Header
{
	uint magic, format, size, flags;
	uint instance_size, instance_align;
	Section strings, imports, functions, slots, variables, constants, code, lines, sockets, messages;
}

<*
 A parameter of a function, or of a message. Initial: where in the constants,
 or NONE for zero.
*>
struct Slot
{
	uint offset, size;
	Name name;
	uint initial;
}

<*
 What a graph says to who listens.
*>
struct Message
{
	Name name, signature;
	uint params, param_count;
}

<*
 What a watched instance came to; good until the watch returns.
*>
struct Mark
{
	Instance instance;
	void* tag;
	ulong mod;
	CInt kind;
	// The node, or the wire by its place in the function's list of them.
	uint number;
	uint function, pc;
	uint depth;
	uint values;
	char* frame;
	uint socket;
	char* calls;
}

<*
 A message an instance says, its values where a call's arguments are; good
 until who hears it returns.
*>
struct Said
{
	Instance instance;
	void* tag;
	ulong mod;
	uint message, values;
	void** args;
}

<*
 An instance with a call that waits, and the answer to be given: whether it
 may run now.
*>
struct Asked
{
	void* tag;
	bool may_run;
}

<*
 A function in the middle of a call, and the node it is at.
*>
struct Place
{
	uint function, node;
}

<*
 A mark in a module's code, by its place in the list of them: what Mark
 tells of it each time.
*>
struct MarkInfo
{
	uint function;
	CInt kind;
	uint number;
	// The image's first socket it shows, and how many.
	uint socket, values;
}

<*
 In a SeenValue's state: a value came since the host set it to 0; not all of
 it had room, or it holds a list.
*>
const uint SEEN = 1;
const uint SEEN_CUT = 2;

<*
 The last value of a socket, copied to at with its text behind it, as much as
 room holds; nobody asks for one with a room of 0.
*>
struct SeenValue
{
	void* at;
	uint room;
	uint state;
	uint call;
}

<*
 Whose call of a function was seen last, and its number: the values with the
 same are of it.
*>
struct SeenFunction
{
	void* tag;
	char* frame;
	uint call;
}

<*
 Where what is seen of instances goes: the host's memory, with as many places
 as the image has marks, sockets and functions, or null. The watch is told of
 the marks whose stop is not 0, and of all with step.
*>
struct Seen
{
	uint mark_count, socket_count, function_count;
	uint* times;
	SeenValue* values;
	SeenFunction* functions;
	char* stops;
	bool step;
}

struct Options
{
	ZString name;
	ZString* extensions;
	usz extension_count;
	uint budget;
	WatchFn watch;
	void* watch_context;
}

extern fn uint fx_graph_abi_version();
extern fn CInt fx_graph_runtime_create(Host host, Options* options, Runtime* out);
extern fn void fx_graph_runtime_destroy(Runtime runtime);
extern fn uint fx_graph_runtime_id(Runtime runtime);
extern fn void fx_graph_set_watch(Runtime runtime, WatchFn watch, void* context);
extern fn void fx_graph_instance_set_watched(Instance instance, bool watched);
extern fn bool fx_graph_mark_value(Mark* mark, uint index, Str* pin, Value* out);
extern fn bool fx_graph_mark_place(Mark* mark, uint up, Place* out);
extern fn void fx_graph_set_said(Runtime runtime, SaidFn said, void* context);
extern fn bool fx_graph_said_value(Said* said, uint index, Str* name, Value* out);
extern fn usz fx_graph_cut(Runtime runtime, ulong mod);
extern fn void fx_graph_set_budget(Runtime runtime, uint budget);
extern fn void fx_graph_set_seed(Runtime runtime, ulong seed);
extern fn void fx_graph_set_there(Runtime runtime, ThereFn there, void* context);
extern fn CInt fx_graph_clock_create(Runtime runtime, Clock* out);
extern fn void fx_graph_clock_destroy(Clock clock);
extern fn void fx_graph_instance_set_time(Instance instance, Clock clock);
extern fn usz fx_graph_tick(Runtime runtime, Clock clock, double seconds, MayRunFn may_run, void* context);
extern fn void fx_graph_begin_frame(Runtime runtime, Clock clock);
extern fn ulong fx_graph_later(Runtime runtime);
extern fn bool fx_graph_finish(Runtime runtime, ulong number, void* result);
extern fn bool fx_graph_fail(Runtime runtime, ulong number, char* message, usz len);
extern fn usz fx_graph_later_size(Runtime runtime, ulong number);
extern fn usz fx_graph_waiting(Runtime runtime);
extern fn usz fx_graph_instance_waits(Instance instance, Place* places, usz room);
extern fn void fx_graph_find_held(Runtime runtime, ulong* numbers, usz count, bool* held);
extern fn CInt fx_graph_instance_create(Runtime runtime, ulong mod, ulong self, Clock clock, Instance* out);
extern fn void fx_graph_instance_destroy(Instance instance);
extern fn void fx_graph_instance_set_tag(Instance instance, void* tag);
extern fn usz fx_graph_instance_hear(Instance instance, uint event, void* payload);
extern fn bool fx_graph_module_hears(Runtime runtime, ulong mod, uint import_index);
extern fn CInt fx_graph_call(Instance instance, Entry* entry, void** args, void* result, EndedFn ended, void* context);
extern fn usz fx_graph_call_each(Instance* instances, usz count, Entry* entry, void** args, ulong* changes, CInt* how);
extern fn MarkInfo* fx_graph_module_marks(Runtime runtime, ulong mod, usz* count);
extern fn bool fx_graph_module_socket(Runtime runtime, ulong mod, uint socket, Str* pin, Type* type);
extern fn CInt fx_graph_instance_set_seen(Instance instance, Seen* seen);
extern fn void fx_graph_seen_end(Runtime runtime, Seen* seen);
extern fn ulong fx_graph_instance_module(Instance instance);
extern fn void* fx_graph_instance_memory(Instance instance);
extern fn bool fx_graph_instance_variable(Instance instance, char* name, usz len, Value* out);
extern fn CInt fx_graph_instance_set(Instance instance, char* name, usz len, void* value);
extern fn bool fx_graph_instance_at_initial(Instance instance, char* name, usz len);
extern fn CInt fx_graph_instance_keep(Instance instance, char* name, usz len, bool keeps);
extern fn bool fx_graph_instance_keeps(Instance instance, char* name, usz len);
extern fn Header* fx_graph_module_image(Runtime runtime, ulong mod);
extern fn uint fx_graph_node_at(Header* image, uint function, uint pc);

macro void? check(CInt status) @local
{
	if (status != 0) return scripting::status_fault(status)~;
}

fn uint abi_version() => fx_graph_abi_version();

<*
 The VM, added to the host as a runtime: images ending in `.fxgb`, or
 what options say. The host is freed before it.
*>
fn Runtime? runtime(Host host, Options* options = null)
{
	Runtime r;
	check(fx_graph_runtime_create(host, options, &r))!;
	return r;
}

fn void Runtime.free(self) => fx_graph_runtime_destroy(self);
fn uint Runtime.id(self) => fx_graph_runtime_id(self);
<*
 Told of the marks watched instances come to, in the middle of their calls.
*>
fn void Runtime.set_watch(self, WatchFn watch, void* context = null) => fx_graph_set_watch(self, watch, context);
<*
 Told of what graphs say, in the middle of their calls.
*>
fn void Runtime.set_said(self, SaidFn said, void* context = null) => fx_graph_set_said(self, said, context);
fn void Runtime.set_budget(self, uint budget) => fx_graph_set_budget(self, budget);
<*
 What chance gives a graph from here on: the same after the same seed.
*>
fn void Runtime.set_seed(self, ulong seed) => fx_graph_set_seed(self, seed);
<*
 Whether a thing still is, asked where a graph asks; without one every thing is.
*>
fn void Runtime.set_there(self, ThereFn there, void* context = null) => fx_graph_set_there(self, there, context);

<*
 A clock for the instances of one world: they wait by its time alone.
*>
fn Clock? Runtime.clock(self)
{
	Clock c;
	check(fx_graph_clock_create(self, &c))!;
	return c;
}

<*
 The calls that wait by it end.
*>
fn void Clock.free(self) => fx_graph_clock_destroy(self);

<*
 From here on NOW says the time of clock in the instance, the runtime's own if
 none, whichever counts its waits. It goes on from what it said before.
*>
fn void Instance.set_time(self, Clock clock = (Clock)null) => fx_graph_instance_set_time(self, clock);

<*
 Time passes for a clock, the runtime's own if none: the calls that waited
 it out go on, except those of instances may_run says no for, whose time
 stands still: it answers for some of them at once. How many did.
*>
fn usz Runtime.tick(self, double seconds, Clock clock = (Clock)null, MayRunFn may_run = null, void* context = null)
	=> fx_graph_tick(self, clock, seconds, may_run, context);
<*
 A frame begins: what begins to wait from here on is passed over by the
 clock's first tick in it.
*>
fn void Runtime.begin_frame(self, Clock clock = (Clock)null) => fx_graph_begin_frame(self, clock);
fn usz Runtime.waiting(self) => fx_graph_waiting(self);
<*
 Which of the numbers, in rising order, a call that waits has in its frames.
 @require numbers.len == held.len
*>
fn void Runtime.find_held(self, ulong[] numbers, bool[] held) => fx_graph_find_held(self, numbers.ptr, numbers.len, held.ptr);
<*
 How many calls that waited a module's last reload ended.
*>
fn usz Runtime.cut(self, ulong mod) => fx_graph_cut(self, mod);

<*
 For an engine function that takes time, inside the call a graph makes of
 it: the number to finish it by. 0 when nothing can wait for it.
*>
fn ulong Runtime.later(self) => fx_graph_later(self);
<*
 It is done, or it failed. False when the call is gone.
*>
fn bool Runtime.finish(self, ulong number, void* result = null) => fx_graph_finish(self, number, result);
fn bool Runtime.fail(self, ulong number, String message) => fx_graph_fail(self, number, message.ptr, message.len);
<*
 The bytes of the result a number's function gives, which finish reads.
*>
fn usz Runtime.later_size(self, ulong number) => fx_graph_later_size(self, number);
<*
 Whether a module's code waits for the event of an import of its image.
*>
fn bool Runtime.hears(self, ulong mod, uint import_index) => fx_graph_module_hears(self, mod, import_index);

<*
 A graph on an object: its variables, and SELF giving self. Its waits count
 the seconds of clock, the runtime's own if none.
*>
fn Instance? Runtime.instance(self, ulong mod, ulong self_value = 0, Clock clock = (Clock)null)
{
	Instance i;
	check(fx_graph_instance_create(self, mod, self_value, clock, &i))!;
	return i;
}

fn Header* Runtime.image(self, ulong mod) => fx_graph_module_image(self, mod);

<*
 An entry called on many instances of its module, one after another with the
 same arguments; a null one is passed over. It gives how many it is done with:
 all, or up to a call that did not just return, as how says, or behind which
 the number changes points at is another.
*>
fn usz Runtime.call_each(self, Instance[] instances, Entry* entry, void** args, CInt* how, ulong* changes = null)
	=> fx_graph_call_each(instances.ptr, instances.len, entry, args, changes, how);

<*
 The marks of a module's code, good until its next reload.
*>
fn MarkInfo[] Runtime.marks(self, ulong mod)
{
	usz count;
	MarkInfo* first = fx_graph_module_marks(self, mod, &count);
	return first[:count];
}

<*
 A socket of a module's image: its pin's name and its type. False past the last.
*>
fn bool Runtime.socket(self, ulong mod, uint socket, Str* pin, Type* type) => fx_graph_module_socket(self, mod, socket, pin, type);

<*
 No instance writes there any more.
*>
fn void Runtime.end_seen(self, Seen* seen) => fx_graph_seen_end(self, seen);

fn void Instance.free(self) => fx_graph_instance_destroy(self);
fn ulong Instance.owner(self) => fx_graph_instance_module(self);
fn void* Instance.memory(self) => fx_graph_instance_memory(self);
<*
 What the host knows it by, told to a tick's may_run.
*>
fn void Instance.set_tag(self, void* tag) => fx_graph_instance_set_tag(self, tag);
<*
 Whether the watch is told of it: no, until this says so.
*>
fn void Instance.set_watched(self, bool watched) => fx_graph_instance_set_watched(self, watched);
<*
 Where its calls wait: the node of each, and of every one of the graph's own
 calls that it is in. As many as there is room for; how many there are.
*>
fn usz Instance.waits(self, Place[] places) => fx_graph_instance_waits(self, places.ptr, places.len);
<*
 What it does is counted and copied there from now on, null for nowhere: until
 it is freed, or its module reloaded.
*>
fn void? Instance.set_seen(self, Seen* seen) => check(fx_graph_instance_set_seen(self, seen));

<*
 A value a mark shows, to be read now, and the name of its pin. False past
 the last.
*>
fn bool Mark.value(&self, uint index, Str* pin, Value* out) => fx_graph_mark_value(self, index, pin, out);
<*
 The graph's own calls a mark is in, the innermost first. False past the last.
*>
fn bool Mark.place(&self, uint up, Place* out) => fx_graph_mark_place(self, up, out);
<*
 A value of a message, to be read now, and its name. False past the last.
*>
fn bool Said.value(&self, uint index, Str* name, Value* out) => fx_graph_said_value(self, index, name, out);
<*
 An event for this instance alone: its calls that wait for it have it.
*>
fn usz Instance.hear(self, uint event, void* payload = null) => fx_graph_instance_hear(self, event, payload);
<*
 An entry called for who wants its result though it waits: ended is told
 once if this gives WAITS.
*>
fn CInt Instance.call(self, Entry* entry, void** args, void* result, EndedFn ended = null, void* context = null)
	=> fx_graph_call(self, entry, args, result, ended, context);

<*
 A variable by name. Its text is read through it, and written only by set.
*>
fn Value? Instance.variable(self, String name)
{
	Value v;
	if (!fx_graph_instance_variable(self, name.ptr, name.len, &v)) return scripting::NOT_FOUND~;
	return v;
}

<*
 A variable given the value at value, laid out as its type is: its text
 copied as the instance's own.
*>
fn void? Instance.set(self, String name, void* value) => check(fx_graph_instance_set(self, name.ptr, name.len, value));

<*
 Whether a variable holds its initial value, its text by what it says.
*>
fn bool Instance.at_initial(self, String name) => fx_graph_instance_at_initial(self, name.ptr, name.len);

<*
 Whether a variable keeps what it holds as a reload gives it another initial
 value, as one that a level or a person gave something: one that holds its
 initial value takes the new one otherwise.
*>
fn void? Instance.keep(self, String name, bool keeps = true) => check(fx_graph_instance_keep(self, name.ptr, name.len, keeps));
fn bool Instance.keeps(self, String name) => fx_graph_instance_keeps(self, name.ptr, name.len);

<*
 The node an instruction came from, NONE if none.
*>
fn uint Header.node_at(&self, uint function, uint pc) => fx_graph_node_at(self, function, pc);
