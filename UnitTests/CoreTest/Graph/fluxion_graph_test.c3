// SPDX-License-Identifier: MIT OR Apache-2.0
// The C3 module: a graph image laid out by hand - one variable, an update
// hook adding dt to it - loaded through the host and run on an instance.
// Run with `zig build test-c3 -Dc3c=<path to c3c>`.
module fluxion::core::graph::tests;
import fluxion::core::graph, fluxion::core::scripting, fluxion::foundation::reflect;
import std::core::test;

const uint OP_IN = 4;
const uint OP_OUT = 5;
const uint OP_RET = 13;
const uint OP_ADD_F32 = 40;
const uint OP_SAY = 114;

<*
 Header at 0, strings at 104, the function at 128, its slot and the message's at
 184, the variable at 224, the code at 256, the message at 328: 352 bytes.
*>
fn char[] mover(char[] buf) @local
{
	Header* h = (Header*)buf.ptr;
	*h = { .magic = graph::MAGIC, .format = graph::FORMAT, .size = 352, .instance_size = 4, .instance_align = 4,
	       .strings = { 104, 24 }, .imports = { 352, 0 }, .functions = { 128, 1 }, .slots = { 184, 2 }, .variables = { 224, 1 },
	       .constants = { 256, 0 }, .code = { 256, 18 }, .lines = { 352, 0 }, .sockets = { 352, 0 }, .messages = { 328, 1 } };
	String text = "updatefloat:totalfloatby";
	mem::copy(&buf[104], text.ptr, text.len);
	// name, signature, flags, event, code, code_size, frame_size, constants, constants_size, params, param_count, result_size
	uint[*] function = { 0, 6, 6, 6, 0, graph::NONE, 0, 18, 32, 0, 0, 0, 1, 0 };
	// offset, size, name, initial: the function's, then the message's
	graph::Slot[2] slots = { { 16, 4, { 0, 0 }, graph::NONE }, { 0, 4, { 22, 2 }, graph::NONE } };
	// name, type, offset, size, initial, flags
	uint[*] variable = { 12, 5, 17, 5, 0, 4, graph::NONE, 0 };
	uint[*] code = { OP_IN, 20, 0, 4, OP_ADD_F32, 20, 20, 16, OP_OUT, 0, 20, 4, OP_SAY, 0, 1, 20, OP_RET, graph::NONE };
	Message total = { { 12, 5 }, { 6, 6 }, 1, 1 };
	mem::copy(&buf[128], &function, function.len * 4);
	*(graph::Slot[2]*)&buf[184] = slots;
	mem::copy(&buf[224], &variable, variable.len * 4);
	mem::copy(&buf[256], &code, code.len * 4);
	*(Message*)&buf[328] = total;
	return buf[:352];
}

<*
 Heard: the message's number, its value's name and the value.
*>
fn void hear(void* context, Said* said) @local
{
	Str name;
	Value value;
	test::@check(said.message == 0 && said.value(0, &name, &value) && !said.value(1, &name, &value), "one value said");
	test::@check((String)name.ptr[:name.len] == "by", "its name");
	*(float*)context += *(float*)value.ptr;
}

fn void runs_a_graph() @test
{
	test::@check(graph::abi_version() == graph::ABI_VERSION, "abi version");
	Registry types = reflect::create()!!;
	defer types.free();
	types.add_c3_types()!!;
	Type f32 = types.find("float");
	Api api = scripting::create(types)!!;
	defer api.free();
	Type[1] dt_type = { f32 };
	uint update = api.add_hook("update", &dt_type, { "dt" })!!;
	Host host = scripting::host(api)!!;
	Runtime vm = graph::runtime(host)!!;
	defer vm.free();
	defer host.free();

	char[368] buf @align(16);
	ulong door;
	host.load("res://door.fxgb", mover(&buf), &door)!!;
	test::@check(host.has_hook(door, update), "the hook found");
	Instance on_door = vm.instance(door, 7)!!;
	defer on_door.free();
	float dt = 0.5;
	float heard;
	vm.set_said(&hear, &heard);
	host.call_hook(door, update, (void*)on_door, { &dt })!!;
	host.call_hook(door, update, (void*)on_door, { &dt })!!;
	Value total = on_door.variable("total")!!;
	test::@check(*(float*)total.ptr == 1, "total: %s", *(float*)total.ptr);
	test::@check(heard == 1.5, "heard: %s", heard);
	test::@check(vm.cut(door) == 0, "no reload");
	test::@check(!on_door.at_initial("total"), "total moved off its initial value");
	float none = 0;
	on_door.set("total", &none)!!;
	test::@check(*(float*)total.ptr == 0 && on_door.at_initial("total"), "total set back");
	test::@check(@catch(on_door.set("nope", &none)) == scripting::NOT_FOUND, "no such variable");
	test::@check(vm.image(door).node_at(0, 0) == graph::NONE, "no lines");
	test::@check(vm.waiting() == 0, "nothing waits");
	test::@check(vm.later() == 0 && vm.later_size(1) == 0 && !vm.finish(1), "nothing that takes time");

	// All of a list at once, and what is seen of a graph without marks.
	Entry each = host.entry(door, "update")!!;
	Instance[3] all = { on_door, (Instance)null, on_door };
	void*[1] args = { &dt };
	CInt how;
	test::@check(vm.call_each(&all, &each, &args, &how) == 3 && how == graph::RETURNED, "each");
	test::@check(*(float*)total.ptr == 1, "each once: %s", *(float*)total.ptr);
	Seen seen;
	Str pin;
	Type type;
	test::@check(vm.marks(door).len == 0 && !vm.socket(door, 0, &pin, &type), "no marks");
	on_door.set_seen(&seen)!!;
	vm.end_seen(&seen);
	SeenValue value;
	seen = { .socket_count = 1, .values = &value };
	test::@check(@catch(on_door.set_seen(&seen)) == scripting::INVALID_ARGUMENT, "places for another graph");

	buf[0] = 0;
	ulong bad;
	test::@check(@catch(host.load("res://bad.fxgb", mover(&buf)[:351], &bad)) == scripting::LOAD_FAILED, "a cut image refused");
}
