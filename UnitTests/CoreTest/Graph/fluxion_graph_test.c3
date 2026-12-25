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

<*
 Header at 0, strings at 96, the function at 120, its slot at 176, the
 variable at 184, the code at 216: 272 bytes.
*>
fn char[] mover(char[] buf) @local
{
	Header* h = (Header*)buf.ptr;
	*h = { .magic = graph::MAGIC, .format = graph::FORMAT, .size = 272, .instance_size = 4, .instance_align = 4,
	       .strings = { 96, 22 }, .imports = { 272, 0 }, .functions = { 120, 1 }, .slots = { 176, 1 }, .variables = { 184, 1 },
	       .constants = { 224, 0 }, .code = { 216, 14 }, .lines = { 272, 0 }, .sockets = { 272, 0 } };
	String text = "updatefloat:totalfloat";
	mem::copy(&buf[96], text.ptr, text.len);
	// name, signature, flags, event, code, code_size, frame_size, constants, constants_size, params, param_count, result_size
	uint[*] function = { 0, 6, 6, 6, 0, graph::NONE, 0, 14, 32, 0, 0, 0, 1, 0 };
	uint[*] slot = { 16, 4 };
	// name, type, offset, size, initial, flags
	uint[*] variable = { 12, 5, 17, 5, 0, 4, graph::NONE, 0 };
	uint[*] code = { OP_IN, 20, 0, 4, OP_ADD_F32, 20, 20, 16, OP_OUT, 0, 20, 4, OP_RET, graph::NONE };
	mem::copy(&buf[120], &function, function.len * 4);
	mem::copy(&buf[176], &slot, slot.len * 4);
	mem::copy(&buf[184], &variable, variable.len * 4);
	mem::copy(&buf[216], &code, code.len * 4);
	return buf[:272];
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

	char[288] buf @align(16);
	ulong door;
	host.load("res://door.fxgb", mover(&buf), &door)!!;
	test::@check(host.has_hook(door, update), "the hook found");
	Instance on_door = vm.instance(door, 7)!!;
	defer on_door.free();
	float dt = 0.5;
	host.call_hook(door, update, (void*)on_door, { &dt })!!;
	host.call_hook(door, update, (void*)on_door, { &dt })!!;
	Value total = on_door.variable("total")!!;
	test::@check(*(float*)total.ptr == 1, "total: %s", *(float*)total.ptr);
	test::@check(!on_door.at_initial("total"), "total moved off its initial value");
	float none = 0;
	on_door.set("total", &none)!!;
	test::@check(*(float*)total.ptr == 0 && on_door.at_initial("total"), "total set back");
	test::@check(@catch(on_door.set("nope", &none)) == scripting::NOT_FOUND, "no such variable");
	test::@check(vm.image(door).node_at(0, 0) == graph::NONE, "no lines");
	test::@check(vm.waiting() == 0, "nothing waits");

	buf[0] = 0;
	ulong bad;
	test::@check(@catch(host.load("res://bad.fxgb", mover(&buf)[:271], &bad)) == scripting::LOAD_FAILED, "a cut image refused");
}
