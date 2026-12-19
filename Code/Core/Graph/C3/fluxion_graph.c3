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

const uint ABI_VERSION = 2;
const uint MAGIC = 0x42475846;
const uint FORMAT = 1;
const uint NONE = 0xFFFF_FFFF;

const CInt ERROR_DIVIDE = 1;
const CInt ERROR_BUDGET = 2;
const CInt ERROR_INSTANCE = 3;
const CInt ERROR_OUT_OF_MEMORY = 4;
const CInt ERROR_STACK = 5;

typedef Runtime = void*;
typedef Instance = void*;

alias TraceFn = fn void(void* context, ulong mod, uint function, uint node);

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
	Section strings, imports, functions, slots, variables, constants, code, lines;
}

struct Options
{
	ZString name;
	ZString* extensions;
	usz extension_count;
	uint budget;
	TraceFn trace;
	void* trace_context;
}

extern fn uint fx_graph_abi_version();
extern fn CInt fx_graph_runtime_create(Host host, Options* options, Runtime* out);
extern fn void fx_graph_runtime_destroy(Runtime runtime);
extern fn uint fx_graph_runtime_id(Runtime runtime);
extern fn void fx_graph_set_trace(Runtime runtime, TraceFn trace, void* context);
extern fn void fx_graph_set_budget(Runtime runtime, uint budget);
extern fn usz fx_graph_tick(Runtime runtime, double seconds);
extern fn usz fx_graph_waiting(Runtime runtime);
extern fn CInt fx_graph_instance_create(Runtime runtime, ulong mod, ulong self, Instance* out);
extern fn void fx_graph_instance_destroy(Instance instance);
extern fn ulong fx_graph_instance_module(Instance instance);
extern fn void* fx_graph_instance_memory(Instance instance);
extern fn bool fx_graph_instance_variable(Instance instance, char* name, usz len, Value* out);
extern fn CInt fx_graph_instance_set(Instance instance, char* name, usz len, void* value);
extern fn bool fx_graph_instance_at_initial(Instance instance, char* name, usz len);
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
fn void Runtime.set_trace(self, TraceFn trace, void* context = null) => fx_graph_set_trace(self, trace, context);
fn void Runtime.set_budget(self, uint budget) => fx_graph_set_budget(self, budget);

<*
 Time passes: the calls that waited it out go on. How many did.
*>
fn usz Runtime.tick(self, double seconds) => fx_graph_tick(self, seconds);
fn usz Runtime.waiting(self) => fx_graph_waiting(self);

<*
 A graph on an object: its variables, and SELF giving self.
*>
fn Instance? Runtime.instance(self, ulong mod, ulong self_value = 0)
{
	Instance i;
	check(fx_graph_instance_create(self, mod, self_value, &i))!;
	return i;
}

fn Header* Runtime.image(self, ulong mod) => fx_graph_module_image(self, mod);

fn void Instance.free(self) => fx_graph_instance_destroy(self);
fn ulong Instance.owner(self) => fx_graph_instance_module(self);
fn void* Instance.memory(self) => fx_graph_instance_memory(self);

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
 The node an instruction came from, NONE if none.
*>
fn uint Header.node_at(&self, uint function, uint pc) => fx_graph_node_at(self, function, pc);
