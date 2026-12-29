/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/* The text calls hold, from inside of the VM, whose code this takes in: what a
 * call gives given to the next one, a variable set by its own texts, and how
 * much a call that waits keeps from being freed. */
#include <stdint.h>
#include <stdlib.h>
#include <string.h>

/* The VM's memory, overwritten once it is freed: what is read of it then is
 * found out. Its size stands before it. */
static void *said_size(void *p, size_t size) { return p ? (*(size_t *)p = size, (uint8_t *)p + 16) : NULL; }
static void *new_memory(size_t size) { return said_size(malloc(size + 16), size); }
static void *new_zeros(size_t count, size_t size) { return said_size(calloc(1, count * size + 16), count * size); }
static void spoil(void *p) {
    if (!p) return;
    size_t *whole = (size_t *)((uint8_t *)p - 16);
    memset(p, 0xdd, *whole);
    free(whole);
}
static void *moved_memory(void *p, size_t size) {
    void *to = new_memory(size);
    if (to && p) memcpy(to, p, size < ((size_t *)p)[-2] ? size : ((size_t *)p)[-2]), spoil(p);
    return to;
}
#define malloc new_memory
#define calloc new_zeros
#define realloc moved_memory
#define free spoil
#include "Implementation/fluxion_graph.c"
#undef malloc
#undef calloc
#undef realloc
#undef free

#include "graph_asm.h"
#include "fluxion_test.h"

#define OK(call) FX_REQUIRE((call) == FX_SCRIPTING_OK)

typedef struct pair {
    fx_reflect_str first, second;
} pair;

static fx_scripting_host *host;
static fx_graph_runtime *rt;
static fx_scripting_module module;
static fx_graph_instance *on;

static bool is(fx_reflect_str s, const char *want) {
    const bool same_ = same(s.ptr, s.len, want, strlen(want));
    if (!same_) printf("  \"%.*s\" for \"%s\"\n", (int)s.len, s.ptr, want);
    return same_;
}

/* So many letters, one after another in one room, as an engine gives text. */
static void letters(void *context, void *const *args, void *result) {
    (void)context;
    static char room[16384];
    const int32_t count = *(int32_t *)args[0];
    memset(room, 'a' + count % 26, sizeof room);
    *(fx_reflect_str *)result = (fx_reflect_str){room, (size_t)count};
}

static void *graph(size_t *len) {
    static gasm g;
    gasm *a = &g;
    memset(a, 0, sizeof *a);
    const uint32_t both = a->nvar;
    gasm_variable(a, "both", "pair", sizeof(pair), NULL);
    const uint32_t letters_ = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "letters", "int32_t:text");
    const gasm_slot two[] = {{16, 16}, {32, 16}};
    const float no_time = 0;

    /* join(a, b): both, one after the other; late_join: the same after a wait */
    for (int late = 0; late < 2; late++) {
        gasm_function(a, late ? "late_join" : "join", "text,text:text", 64, &no_time, 4, two, 2, 16);
        if (late) E(a, OP(WAIT), 0);
        E(a, OP(JOIN), 48, 2, 16, 32);
        E(a, OP(RET), 48);
        gasm_end(a);
    }
    /* set(second, first): both = {first, second} */
    gasm_function(a, "set", "text,text:", 64, NULL, 0, (gasm_slot[]){{16, 16}, {0, 16}}, 2, 0);
    E(a, OP(OUT_TEXT), both, 0);
    E(a, OP(RET), NONE);
    gasm_end(a);
    /* get(): both, its text as it is in the call */
    gasm_function(a, "get", ":pair", 32, NULL, 0, NULL, 0, sizeof(pair));
    E(a, OP(IN_TEXT), 0, both);
    E(a, OP(RET), 0);
    gasm_end(a);

    /* gather(number): four long texts made one after another, the last of them kept over a wait, and given */
    const int32_t counts[] = {3000, 3001, 9000, 3002, 0};
    gasm_function(a, "gather", "uint64_t:text", 64, counts, sizeof counts, (gasm_slot[]){{24, 8}}, 1, 16);
    for (uint32_t i = 0; i < 4; i++) E(a, OP(CALL), letters_, 32, 1, i * 4);
    E(a, OP(WAIT), 16);
    E(a, OP(RET), 32);
    gasm_end(a);
    /* rest(number): a wait with a number in its frame */
    gasm_function(a, "rest", "uint64_t:", 32, &no_time, 4, (gasm_slot[]){{16, 8}}, 1, 0);
    E(a, OP(WAIT), 0);
    E(a, OP(RET), NONE);
    gasm_end(a);
    return gasm_image(a, len);
}

static fx_scripting_entry entry_of(const char *name) {
    fx_scripting_entry e;
    OK(fx_scripting_host_entry(host, module, name, strlen(name), &e));
    return e;
}

static fx_reflect_str join(fx_reflect_str a, fx_reflect_str b) {
    fx_scripting_entry e = entry_of("join");
    fx_reflect_str r = {0};
    FX_CHECK(fx_graph_call(on, &e, (void *[]){&a, &b}, &r, NULL, NULL) == FX_GRAPH_RETURNED);
    return r;
}
#define T(s) ((fx_reflect_str){s, sizeof(s) - 1})

/* The pieces of memory the thread has for text: one being filled, and one to spare. */
static uint32_t piece_sizes(void) { return (stack.fill ? stack.fill->capacity : 0) + (stack.spare ? stack.spare->capacity : 0); }

/* What one call gave, given to the next: each on its own is outermost, and
 * lets go of the text of those before it. */
static void test_given_on(void) {
    fx_reflect_str name = join(T("Ana "), T("Kovacs"));
    FX_CHECK(is(name, "Ana Kovacs"));
    name = join(name, T(", twenty-one"));
    FX_CHECK(is(name, "Ana Kovacs, twenty-one"));
    /* Behind a longer one, which is copied first. */
    name = join(T("The name of her who is meant, in full: "), name);
    FX_CHECK(is(name, "The name of her who is meant, in full: Ana Kovacs, twenty-one"));
    name = join(T("Ana Kovacs"), T(", twenty-one"));
    name = join(name, name);
    FX_CHECK(is(name, "Ana Kovacs, twenty-oneAna Kovacs, twenty-one"));
    /* For ever, and it does not gather what they gave. */
    name = join(T("a"), T("b"));
    const uint32_t room = piece_sizes();
    bool lasts = true;
    for (int i = 0; lasts && i < 1000; i++) lasts = is(name = join(name, T("")), "ab");
    FX_CHECK(lasts);
    FX_CHECK(stack.held_count == 0 && piece_sizes() == room);
    /* Long ones, in more than one piece of memory. */
    static char many[6000];
    memset(many, 'm', sizeof many);
    name = join((fx_reflect_str){many, sizeof many}, T("!"));
    for (int i = 0; i < 20; i++) name = join(name, T(""));
    FX_CHECK(name.len == sizeof many + 1 && !memcmp(name.ptr, many, sizeof many) && name.ptr[sizeof many] == '!');
}

static uint32_t endings;
static void use_result(void *context, fx_graph_outcome how, const void *result) {
    (void)context;
    endings++;
    FX_CHECK(how == FX_GRAPH_RETURNED);
    if (how != FX_GRAPH_RETURNED) return;
    const fx_reflect_str first = *(const fx_reflect_str *)result;
    FX_CHECK(is(join(first, T("!")), "slowly!") && is(join(T("so "), first), "so slowly") && is(first, "slowly"));
}

/* The same in the middle of being told that a call has ended: what it gave is there until that returns. */
static void test_given_on_late(void) {
    fx_scripting_entry e = entry_of("late_join");
    fx_reflect_str a = T("slow"), b = T("ly"), r;
    FX_CHECK(fx_graph_call(on, &e, (void *[]){&a, &b}, &r, use_result, NULL) == FX_GRAPH_WAITS && !r.len);
    FX_CHECK(fx_graph_tick(rt, NULL, 1, NULL, NULL) == 1 && endings == 1 && !stack.top);
}

/* A variable's texts, each in the other's place: from outside, and by a graph. */
static void test_set_by_itself(void) {
    fx_scripting_entry set = entry_of("set"), get = entry_of("get");
    fx_reflect_str one = T("the first of them"), two = T("the second of them");
    FX_CHECK(fx_graph_call(on, &set, (void *[]){&two, &one}, NULL, NULL, NULL) == FX_GRAPH_RETURNED);
    fx_reflect_value v;
    FX_REQUIRE(fx_graph_instance_variable(on, S("both"), &v));
    const pair *both = v.ptr;
    FX_CHECK(is(both->first, "the first of them") && is(both->second, "the second of them"));
    OK(fx_graph_instance_set(on, S("both"), &(pair){both->second, both->first}));
    FX_CHECK(is(both->first, "the second of them") && is(both->second, "the first of them"));
    OK(fx_graph_instance_set(on, S("both"), &(pair){both->first, both->first}));
    FX_CHECK(is(both->first, "the second of them") && is(both->second, "the second of them") && both->first.ptr != both->second.ptr);
    OK(fx_graph_instance_set(on, S("both"), both));
    FX_CHECK(is(both->first, "the second of them") && is(both->second, "the second of them"));
    pair got;
    FX_CHECK(fx_graph_call(on, &get, NULL, &got, NULL, NULL) == FX_GRAPH_RETURNED);
    FX_CHECK(fx_graph_call(on, &set, (void *[]){&got.first, &two}, NULL, NULL, NULL) == FX_GRAPH_RETURNED);
    FX_CHECK(is(both->first, "the second of them") && is(both->second, "the second of them"));
}

/* A call that waits holds the pieces of memory its own frames point into, and no others. */
static void test_held(void) {
    fx_scripting_entry gather = entry_of("gather"), rest = entry_of("rest");
    uint64_t number = 0;
    FX_CHECK(fx_graph_call(on, &gather, (void *[]){&number}, NULL, NULL, NULL) == FX_GRAPH_WAITS);
    FX_CHECK(stack.held_count == 2 && on->waits->text_count == 1);
    FX_CHECK(fx_graph_tick(rt, NULL, 1, NULL, NULL) == 1);
    /* Whatever a number in a frame looks like: a call that made no text has none to hold, though others did before. */
    join(T("a"), T("b"));
    FX_REQUIRE(stack.fill != NULL);
    number = (uint64_t)(uintptr_t)stack.fill->bytes;
    FX_CHECK(fx_graph_call(on, &rest, (void *[]){&number}, NULL, NULL, NULL) == FX_GRAPH_WAITS);
    FX_CHECK(stack.fill && on->waits->text_count == 0);
    FX_CHECK(fx_graph_tick(rt, NULL, 1, NULL, NULL) == 1 && fx_graph_waiting(rt) == 0);
}

int main(void) {
    fx_reflect_registry *types;
    fx_scripting_api *api;
    FX_REQUIRE(fx_reflect_registry_create(&types) == FX_REFLECT_OK);
    FX_REQUIRE(fx_reflect_registry_add_c_types(types) == FX_REFLECT_OK);
    const fx_reflect_type *i32 = fx_reflect_registry_find(types, S("int32_t")), *text_type, *pair_type;
    FX_REQUIRE(fx_reflect_registry_define_string(types, "text", sizeof(fx_reflect_str), _Alignof(fx_reflect_str), NULL, &text_type) == FX_REFLECT_OK);
    fx_reflect_field_desc fields[] = {FX_REFLECT_FIELD(pair, first, text_type), FX_REFLECT_FIELD(pair, second, text_type)};
    fx_reflect_record_desc desc = {.name = "pair", .size = sizeof(pair), .alignment = _Alignof(pair), .fields = fields, .field_count = 2};
    FX_REQUIRE(fx_reflect_registry_define_record(types, &desc, &pair_type) == FX_REFLECT_OK);
    OK(fx_scripting_api_create(types, &api));
    OK(fx_scripting_api_add_function(api, &(fx_scripting_function_desc){.name = "letters", .params = &i32, .param_count = 1, .result = text_type, .invoke = letters}, NULL));
    OK(fx_scripting_host_create(api, NULL, &host));
    OK(fx_graph_runtime_create(host, NULL, &rt));
    size_t len;
    void *image = graph(&len);
    OK(fx_scripting_host_load(host, S("res://texts.fxgb"), image, len, &module));
    free(image);
    OK(fx_graph_instance_create(rt, module, 1, NULL, &on));

    /* The first, for the pieces grow with what they had to hold. */
    test_held();
    test_given_on();
    test_given_on_late();
    test_set_by_itself();

    fx_graph_instance_destroy(on);
    fx_scripting_host_destroy(host);
    fx_graph_runtime_destroy(rt);
    fx_scripting_api_destroy(api);
    fx_reflect_registry_destroy(types);
    return fx_test_result("fluxion-graph texts of calls");
}
