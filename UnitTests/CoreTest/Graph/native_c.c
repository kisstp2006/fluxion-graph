/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/* The VM from C: a graph written by hand - variables, a hook, a loop, a
 * call of its own, an engine call, an event handled and emitted, a wait -
 * run through the scripting host, reloaded with its variables moved, and
 * images the checker must refuse; then text kept in variables, records and
 * waits. */
#include "graph_asm.h"
#include "fluxion_test.h"

#include <stddef.h>
#include <stdio.h>
#include <string.h>

#define OK(call) FX_REQUIRE((call) == FX_SCRIPTING_OK)
#define S(s) s, sizeof(s) - 1

static fx_reflect_registry *types;
static fx_scripting_api *api;
static fx_scripting_events *events;
static fx_scripting_host *host;
static fx_graph_runtime *rt;
static uint32_t update_hook;

static void add(void *context, void *const *args, void *result) {
    (void)context;
    *(float *)result = *(float *)args[0] + *(float *)args[1];
}

/* "n" and the number, in one room each call writes again, as an engine's
 * text result is. */
static void name_of(void *context, void *const *args, void *result) {
    (void)context;
    static char room[16];
    int len = snprintf(room, sizeof room, "n%d", (int)*(int32_t *)args[0]);
    *(fx_reflect_str *)result = (fx_reflect_str){room, (size_t)len};
}

/* The mover graph; v2 lays its variables out otherwise and adds one. */
static void *mover(bool v2, size_t *len) {
    static gasm g;
    gasm *a = &g;
    memset(a, 0, sizeof *a);
    float two = 2, nine = 9;
    int32_t five = 5;
    uint32_t speed, count, total;
    if (v2) {
        total = gasm_variable(a, "total", "float", 4, NULL);
        gasm_variable(a, "extra", "int32_t", 4, &five);
        speed = gasm_variable(a, "speed", "float", 4, &nine);
        count = gasm_variable(a, "count", "int32_t", 4, NULL);
    } else {
        speed = gasm_variable(a, "speed", "float", 4, &two);
        count = gasm_variable(a, "count", "int32_t", 4, NULL);
        total = gasm_variable(a, "total", "float", 4, NULL);
    }
    uint32_t math_add = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "math.add", "float,float:float");
    uint32_t hit = gasm_import(a, FX_GRAPH_IMPORT_EVENT, "hit", "float");

    /* update(dt): total += speed * dt; count += 1 */
    int32_t one = 1;
    gasm_function(a, "update", "float:", 48, &one, 4, (gasm_slot[]){{16, 4}}, 1, 0);
    gasm_line(a, 1);
    E(a, OP(IN), 20, speed, 4);
    E(a, OP(MUL_F32), 24, 20, 16);
    E(a, OP(IN), 32, total, 4);
    E(a, OP(ADD_F32), 32, 32, 24);
    E(a, OP(OUT), total, 32, 4);
    gasm_line(a, 2);
    E(a, OP(IN), 28, count, 4);
    E(a, OP(ADD_I32), 28, 28, 0);
    E(a, OP(OUT), count, 28, 4);
    E(a, OP(RET), NONE);
    gasm_end(a);

    /* sum(n): 0 + 1 + ... + n-1, a loop */
    int32_t zero_one[2] = {0, 1};
    gasm_function(a, "sum", "int32_t:int32_t", 32, zero_one, 8, (gasm_slot[]){{16, 4}}, 1, 4);
    E(a, OP(MOV4), 20, 0);
    E(a, OP(MOV4), 24, 0);
    uint32_t loop = gasm_here(a);
    E(a, OP(LT_I32), 28, 20, 16);
    uint32_t jf = gasm_here(a);
    E(a, OP(JF), 28, 0);
    E(a, OP(ADD_I32), 24, 24, 20);
    E(a, OP(ADD_I32), 20, 20, 4);
    E(a, OP(JMP), loop);
    a->code[a->fns[a->nfn - 1].code + jf + 2] = gasm_here(a);
    E(a, OP(RET), 24);
    gasm_end(a);

    /* twice(n): sum(n) * 2, through a call of its own */
    gasm_function(a, "twice", "int32_t:int32_t", 32, NULL, 0, (gasm_slot[]){{16, 4}}, 1, 4);
    E(a, OP(CALLG), 1, 20, 1, 16);
    E(a, OP(ADD_I32), 20, 20, 20);
    E(a, OP(RET), 20);
    gasm_end(a);

    /* on_hit(amount): total += amount */
    uint32_t on_hit = gasm_function(a, "on_hit", "float:", 32, NULL, 0, (gasm_slot[]){{16, 4}}, 1, 0);
    a->fns[on_hit].flags = FX_GRAPH_FUNCTION_HANDLER;
    a->fns[on_hit].event = hit;
    E(a, OP(IN), 20, total, 4);
    E(a, OP(ADD_F32), 20, 20, 16);
    E(a, OP(OUT), total, 20, 4);
    E(a, OP(RET), NONE);
    gasm_end(a);

    /* boom(): 1 / 0, at node 42 */
    int32_t one_zero[2] = {1, 0};
    gasm_function(a, "boom", ":", 16, one_zero, 8, NULL, 0, 0);
    gasm_line(a, 42);
    E(a, OP(DIV_I32), 8, 0, 4);
    E(a, OP(RET), NONE);
    gasm_end(a);

    /* waiter(): count += 1; wait 0.5; count += 10 */
    struct { int32_t one; float half; int32_t ten; } wk = {1, 0.5f, 10};
    gasm_function(a, "waiter", ":", 32, &wk, 12, NULL, 0, 0);
    E(a, OP(IN), 16, count, 4);
    E(a, OP(ADD_I32), 16, 16, 0);
    E(a, OP(OUT), count, 16, 4);
    E(a, OP(WAIT), 4);
    E(a, OP(IN), 16, count, 4);
    E(a, OP(ADD_I32), 16, 16, 8);
    E(a, OP(OUT), count, 16, 4);
    E(a, OP(RET), NONE);
    gasm_end(a);

    /* add_api(a, b): the engine's math.add */
    gasm_function(a, "add_api", "float,float:float", 32, NULL, 0, (gasm_slot[]){{16, 4}, {20, 4}}, 2, 4);
    E(a, OP(CALL), math_add, 24, 2, 16, 20);
    E(a, OP(RET), 24);
    gasm_end(a);

    /* fire(): emit hit(3) */
    float three = 3;
    gasm_function(a, "fire", ":", 16, &three, 4, NULL, 0, 0);
    E(a, OP(EMIT), hit, 0);
    E(a, OP(RET), NONE);
    gasm_end(a);

    /* who(): SELF */
    gasm_function(a, "who", ":uint64_t", 16, NULL, 0, NULL, 0, 8);
    E(a, OP(SELF), 0);
    E(a, OP(RET), 0);
    gasm_end(a);

    /* vec(): |(3,4)| + (1,2)·(3,4) = 5 + 11 */
    float vk[4] = {3, 4, 1, 2};
    gasm_function(a, "vec", ":float", 32, vk, 16, NULL, 0, 4);
    E(a, OP(VLEN), 16, 0, 2);
    E(a, OP(VDOT), 20, 8, 0, 2);
    E(a, OP(ADD_F32), 16, 16, 20);
    E(a, OP(RET), 16);
    gasm_end(a);
    return gasm_image(a, len);
}

static fx_scripting_status call(fx_scripting_module m, fx_graph_instance *inst, const char *name, void *const *args, void *result) {
    fx_scripting_entry e;
    fx_scripting_status s = fx_scripting_host_entry(host, m, name, strlen(name), &e);
    if (s != FX_SCRIPTING_OK) return s;
    e.call(e.context, inst, args, result);
    return fx_scripting_raised() ? FX_SCRIPTING_RAISED : FX_SCRIPTING_OK;
}

static float var_f(fx_graph_instance *inst, const char *name) {
    fx_reflect_value v;
    FX_REQUIRE(fx_graph_instance_variable(inst, name, strlen(name), &v));
    return *(float *)v.ptr;
}

static int32_t var_i(fx_graph_instance *inst, const char *name) {
    fx_reflect_value v;
    FX_REQUIRE(fx_graph_instance_variable(inst, name, strlen(name), &v));
    return *(int32_t *)v.ptr;
}


static void test_run(void) {
    size_t len;
    void *image = mover(false, &len);
    fx_scripting_module m;
    OK(fx_scripting_host_load(host, S("res://mover.fxgb"), image, len, &m));
    free(image);
    FX_CHECK(fx_graph_module_image(rt, m) != NULL);
    FX_CHECK(fx_scripting_host_has_hook(host, m, update_hook));

    fx_graph_instance *inst, *other;
    OK(fx_graph_instance_create(rt, m, 77, NULL, &inst));
    OK(fx_graph_instance_create(rt, m, 78, NULL, &other));
    FX_CHECK(var_f(inst, "speed") == 2 && var_i(inst, "count") == 0);

    /* The hook. */
    float dt = 0.5f;
    void *dargs[] = {&dt};
    OK(fx_scripting_host_call_hook(host, m, update_hook, inst, dargs, NULL));
    FX_CHECK(var_f(inst, "total") == 1 && var_i(inst, "count") == 1);

    void *both[] = {inst, other};
    OK(fx_scripting_host_call_hook_all(host, m, update_hook, both, 2, dargs));
    FX_CHECK(var_f(inst, "total") == 2 && var_f(other, "total") == 1);

    /* A loop, a call of its own, an engine call, SELF, vectors. */
    int32_t n = 10, r = 0;
    void *nargs[] = {&n};
    OK(call(m, inst, "sum", nargs, &r));
    FX_CHECK(r == 45);
    n = 4;
    OK(call(m, inst, "twice", nargs, &r));
    FX_CHECK(r == 12);
    float x = 2, y = 3.5f, z = 0;
    void *xy[] = {&x, &y};
    OK(call(m, inst, "add_api", xy, &z));
    FX_CHECK(z == 5.5f);
    uint64_t self = 0;
    OK(call(m, other, "who", NULL, &self));
    FX_CHECK(self == 78);
    OK(call(m, inst, "vec", NULL, &z));
    FX_CHECK(z == 16);

    /* An event emitted from a graph reaches both instances' handlers. */
    OK(call(m, inst, "fire", NULL, NULL));
    FX_CHECK(var_f(inst, "total") == 5 && var_f(other, "total") == 4);
    float ten = 10;
    fx_scripting_emit(events, fx_scripting_api_event(api, S("hit")), &ten);
    FX_CHECK(var_f(inst, "total") == 15);

    /* A raise names the node. */
    FX_CHECK(call(m, inst, "boom", NULL, NULL) == FX_SCRIPTING_RAISED);
    fx_scripting_error e;
    FX_REQUIRE(fx_scripting_take_error(&e));
    FX_CHECK(e.code == FX_GRAPH_ERROR_DIVIDE && e.line == 42 && e.file.len == 16 && memcmp(e.file.ptr, "res://mover.fxgb", 16) == 0);

    /* The budget stops a loop. */
    fx_graph_set_budget(rt, 5);
    n = 100;
    FX_CHECK(call(m, inst, "sum", nargs, &r) == FX_SCRIPTING_RAISED);
    FX_CHECK(fx_scripting_take_error(&e) && e.code == FX_GRAPH_ERROR_BUDGET);
    fx_graph_set_budget(rt, 0);

    /* A wait, resumed when its time has passed. */
    int32_t before = var_i(inst, "count");
    OK(call(m, inst, "waiter", NULL, NULL));
    FX_CHECK(var_i(inst, "count") == before + 1 && fx_graph_waiting(rt) == 1);
    fx_graph_place waits[2];
    FX_CHECK(fx_graph_instance_waits(inst, waits, 2) == 1 && fx_graph_instance_waits(inst, NULL, 0) == 1);
    FX_CHECK(fx_graph_tick(rt, NULL, 0.25, NULL, NULL) == 0 && fx_graph_waiting(rt) == 1);
    /* Its frame begins with a 1 and the 0.5 it waits for: one number of 8 bytes. */
    const uint64_t numbers[] = {7, UINT64_C(0x3F00000000000001), UINT64_C(0x3F00000000000002)};
    bool held[3] = {true, false, true};
    fx_graph_find_held(rt, numbers, 3, held);
    FX_CHECK(!held[0] && held[1] && !held[2]);
    FX_CHECK(fx_graph_tick(rt, NULL, 0.3, NULL, NULL) == 1 && var_i(inst, "count") == before + 11 && fx_graph_waiting(rt) == 0);
    FX_CHECK(fx_graph_instance_waits(inst, waits, 2) == 0);
    fx_graph_find_held(rt, numbers, 3, held);
    FX_CHECK(!held[0] && !held[1] && !held[2]);

    /* An instance of another module is refused. */
    image = mover(false, &len);
    fx_scripting_module m2;
    OK(fx_scripting_host_load(host, S("res://other.fxgb"), image, len, &m2));
    free(image);
    FX_CHECK(fx_scripting_host_call_hook(host, m2, update_hook, inst, dargs, NULL) == FX_SCRIPTING_RAISED);
    fx_scripting_host_unload(host, m2);

    /* A reload: variables carried by name, a new one at its initial value, and
     * one that held its initial value at the new one, unless it is kept;
     * waiting calls dropped, handlers subscribed again. */
    OK(fx_graph_instance_keep(other, S("speed"), true));
    FX_CHECK(fx_graph_instance_keep(other, S("nope"), true) == FX_SCRIPTING_NOT_FOUND);
    FX_CHECK(fx_graph_instance_keeps(other, S("speed")) && !fx_graph_instance_keeps(other, S("total")) && !fx_graph_instance_keeps(inst, S("speed")));
    OK(call(m, inst, "waiter", NULL, NULL));
    FX_CHECK(fx_graph_waiting(rt) == 1);
    float total = var_f(inst, "total");
    int32_t count = var_i(inst, "count");
    image = mover(true, &len);
    OK(fx_scripting_host_reload(host, m, image, len));
    free(image);
    FX_CHECK(fx_graph_waiting(rt) == 0);
    FX_CHECK(var_f(inst, "total") == total && var_i(inst, "count") == count && var_f(inst, "speed") == 9 && var_i(inst, "extra") == 5);
    FX_CHECK(var_f(other, "speed") == 2 && fx_graph_instance_keeps(other, S("speed")) && !fx_graph_instance_keeps(other, S("extra")));
    fx_scripting_emit(events, fx_scripting_api_event(api, S("hit")), &ten);
    FX_CHECK(var_f(inst, "total") == total + 10);
    OK(fx_scripting_host_call_hook(host, m, update_hook, inst, dargs, NULL));
    FX_CHECK(var_f(inst, "total") == total + 14.5f && var_i(inst, "count") == count + 1);

    fx_graph_instance_destroy(other);
    fx_graph_instance_destroy(inst);
    fx_scripting_host_unload(host, m);
}

/* An image that must not load, and what the module's diagnostic says. */
static void refused(const void *image, size_t len, const char *says) {
    fx_scripting_module m;
    FX_CHECK(fx_scripting_host_load(host, S("res://bad.fxgb"), image, len, &m) == FX_SCRIPTING_LOAD_FAILED);
    const fx_scripting_diagnostic *d = fx_scripting_host_diagnostic_at(host, m, 0);
    FX_CHECK(d && d->message.len >= strlen(says) && strstr(d->message.ptr, says));
    if (!d || !strstr(d->message.ptr, says)) printf("  wanted \"%s\", got \"%.*s\"\n", says, d ? (int)d->message.len : 0, d ? d->message.ptr : "");
    fx_scripting_host_unload(host, m);
}

static void *one_function(const char *import, const char *signature, const uint32_t *code, size_t n, size_t *len) {
    static gasm g;
    memset(&g, 0, sizeof g);
    if (import) gasm_import(&g, FX_GRAPH_IMPORT_FUNCTION, import, signature);
    gasm_function(&g, "f", ":", 16, NULL, 0, NULL, 0, 0);
    gasm_emit(&g, code, n);
    gasm_end(&g);
    return gasm_image(&g, len);
}

static void test_refused(void) {
    size_t len;
    void *image;
#define BAD(import, sig, says, ...)                                                                 \
    image = one_function(import, sig, (uint32_t[]){__VA_ARGS__}, sizeof((uint32_t[]){__VA_ARGS__}) / 4, &len); \
    refused(image, len, says);                                                                      \
    free(image);
    BAD(NULL, NULL, "operands", OP(MOV4), 100, 0, OP(RET), NONE)
    BAD(NULL, NULL, "operands", OP(MOV4), 2, 0, OP(RET), NONE)
    BAD(NULL, NULL, "operands", OP(JMP), 1)
    BAD(NULL, NULL, "runs off", OP(NOP))
    BAD(NULL, NULL, "opcode", 999, OP(RET), NONE)
    BAD(NULL, NULL, "cut short", OP(MOV4), 0)
    BAD("math.nope", ":", "does not have", OP(RET), NONE)
    BAD("math.add", "float:float", "changed", OP(RET), NONE)
    BAD("math.add", "float,float:float", "operands", OP(CALL), 0, 0, 1, 4, OP(RET), NONE)
#undef BAD
    image = one_function(NULL, NULL, (uint32_t[]){OP(RET), NONE}, 2, &len);
    ((fx_graph_header *)image)->magic = 0;
    refused(image, len, "not a compiled graph");
    ((fx_graph_header *)image)->magic = FX_GRAPH_MAGIC;
    ((fx_graph_header *)image)->format = 99;
    refused(image, len, "another version");
    ((fx_graph_header *)image)->format = FX_GRAPH_FORMAT;
    refused(image, len - 4, "cut short");
    ((fx_graph_header *)image)->code.offset = (uint32_t)len;
    refused(image, len, "section");
    free(image);
}

/* A label: a number and its text. */
typedef struct label {
    int32_t id;
    fx_reflect_str name;
} label;

static bool text_is(fx_reflect_str s, const char *want) { return s.len == strlen(want) && (!s.len || memcmp(s.ptr, want, s.len) == 0); }

static fx_reflect_str var_text(fx_graph_instance *inst, const char *name) {
    fx_reflect_value v;
    FX_REQUIRE(fx_graph_instance_variable(inst, name, strlen(name), &v));
    return *(fx_reflect_str *)v.ptr;
}

/* A text variable's initial value: the name of its text in the strings. */
static void named(gasm *a, uint8_t *at, const char *s) {
    fx_graph_name n = gasm_name(a, s);
    memcpy(at, &n, sizeof n);
}

/* Variables of text, and a record holding text; v2 puts them in other
 * places and adds one. */
static void *texts(bool v2, size_t *len) {
    static gasm g;
    gasm *a = &g;
    memset(a, 0, sizeof *a);
    uint8_t hello[16] = {0}, seven[24] = {7}, fresh[16] = {0};
    named(a, hello, "hello");
    named(a, seven + 8, "seven");
    uint32_t greeting = 0, tag = 1;
    if (v2) {
        named(a, fresh, "fresh");
        gasm_variable(a, "extra", "text", 16, fresh);
        tag = a->nvar, gasm_variable(a, "tag", "label", 24, seven);
        greeting = a->nvar, gasm_variable(a, "greeting", "text", 16, hello);
    } else {
        gasm_variable(a, "greeting", "text", 16, hello);
        gasm_variable(a, "tag", "label", 24, seven);
    }
    uint32_t name_of = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "name.of", "int32_t:text");

    /* pair(): greeting = name.of(1); return name.of(2) - the first kept
     * though the engine wrote the second where it was. */
    int32_t one_two[2] = {1, 2};
    gasm_function(a, "pair", ":text", 48, one_two, 8, NULL, 0, 16);
    E(a, OP(CALL), name_of, 16, 1, 0);
    E(a, OP(CALL), name_of, 32, 1, 4);
    E(a, OP(OUT_TEXT), greeting, 16);
    E(a, OP(RET), 32);
    gasm_end(a);

    /* get(): greeting */
    gasm_function(a, "get", ":text", 16, NULL, 0, NULL, 0, 16);
    E(a, OP(IN_TEXT), 0, greeting);
    E(a, OP(RET), 0);
    gasm_end(a);

    /* rename(name): tag.name = name */
    gasm_function(a, "rename", "text:", 48, NULL, 0, (gasm_slot[]){{0, 16}}, 1, 0);
    E(a, OP(IN_TEXT), 16, tag);
    E(a, OP(MOVN), 24, 0, 16);
    E(a, OP(OUT_TEXT), tag, 16);
    E(a, OP(RET), NONE);
    gasm_end(a);

    /* later(name): wait 0.5; greeting = name */
    float half = 0.5f;
    gasm_function(a, "later", "text:", 32, &half, 4, (gasm_slot[]){{16, 16}}, 1, 0);
    E(a, OP(WAIT), 0);
    E(a, OP(OUT_TEXT), greeting, 16);
    E(a, OP(RET), NONE);
    gasm_end(a);
    return gasm_image(a, len);
}

static void test_text(void) {
    size_t len;
    void *image = texts(false, &len);
    fx_scripting_module m;
    OK(fx_scripting_host_load(host, S("res://texts.fxgb"), image, len, &m));
    free(image);
    fx_graph_instance *inst, *other;
    OK(fx_graph_instance_create(rt, m, 1, NULL, &inst));
    OK(fx_graph_instance_create(rt, m, 2, NULL, &other));
    FX_CHECK(text_is(var_text(inst, "greeting"), "hello") && fx_graph_instance_at_initial(inst, S("greeting")));
    fx_reflect_value v;
    FX_REQUIRE(fx_graph_instance_variable(inst, S("tag"), &v));
    FX_CHECK(((label *)v.ptr)->id == 7 && text_is(((label *)v.ptr)->name, "seven") && fx_graph_instance_at_initial(inst, S("tag")));
    FX_CHECK(var_text(inst, "greeting").ptr != var_text(other, "greeting").ptr);

    /* Two engine results, each kept; the variable's text its own. */
    fx_reflect_str r = {0};
    OK(call(m, inst, "pair", NULL, &r));
    FX_CHECK(text_is(r, "n2") && text_is(var_text(inst, "greeting"), "n1") && !fx_graph_instance_at_initial(inst, S("greeting")));
    OK(call(m, inst, "get", NULL, &r));
    FX_CHECK(text_is(r, "n1") && r.ptr != var_text(inst, "greeting").ptr);
    FX_CHECK(text_is(var_text(other, "greeting"), "hello"));

    /* Text given to a call, kept in a record's field. */
    char given[8] = "renamed";
    fx_reflect_str name = {given, 7};
    void *args[] = {&name};
    OK(call(m, inst, "rename", args, NULL));
    memset(given, 'x', 7);
    FX_REQUIRE(fx_graph_instance_variable(inst, S("tag"), &v));
    FX_CHECK(((label *)v.ptr)->id == 7 && text_is(((label *)v.ptr)->name, "renamed") && !fx_graph_instance_at_initial(inst, S("tag")));

    /* A wait keeps the text it was given, through other calls. */
    memcpy(given, "waiting", 7);
    OK(call(m, inst, "later", args, NULL));
    memset(given, 'x', 7);
    for (int i = 0; i < 3; i++) OK(call(m, other, "pair", NULL, &r));
    FX_CHECK(fx_graph_tick(rt, NULL, 1, NULL, NULL) == 1 && text_is(var_text(inst, "greeting"), "waiting"));

    /* Set from outside, the value's text copied; then back to its initial. */
    fx_reflect_str again = {"hello", 5};
    OK(fx_graph_instance_set(inst, S("greeting"), &again));
    FX_CHECK(var_text(inst, "greeting").ptr != again.ptr && fx_graph_instance_at_initial(inst, S("greeting")));
    FX_CHECK(fx_graph_instance_set(inst, S("nope"), &again) == FX_SCRIPTING_NOT_FOUND);
    fx_reflect_str same_text = var_text(inst, "greeting");
    OK(fx_graph_instance_set(inst, S("greeting"), &same_text));
    FX_CHECK(text_is(var_text(inst, "greeting"), "hello"));

    /* A reload moves the text by name, and a new variable's comes from the strings. */
    OK(call(m, inst, "pair", NULL, &r));
    image = texts(true, &len);
    OK(fx_scripting_host_reload(host, m, image, len));
    free(image);
    FX_REQUIRE(fx_graph_instance_variable(inst, S("tag"), &v));
    FX_CHECK(text_is(var_text(inst, "greeting"), "n1") && text_is(((label *)v.ptr)->name, "renamed") && text_is(var_text(inst, "extra"), "fresh"));
    FX_CHECK(text_is(var_text(other, "greeting"), "n1") && fx_graph_instance_at_initial(other, S("tag")));
    OK(call(m, inst, "get", NULL, &r));
    FX_CHECK(text_is(r, "n1"));

    fx_graph_instance_destroy(other);
    fx_graph_instance_destroy(inst);
    fx_scripting_host_unload(host, m);

    /* IN and OUT may not reach a variable's text, nor an initial text the strings. */
    static gasm g;
    uint8_t far[16] = {0};
    fx_graph_name out_of_bounds = {1000, 4};
    memcpy(far, &out_of_bounds, sizeof out_of_bounds);
    for (int k = 0; k < 3; k++) {
        memset(&g, 0, sizeof g);
        gasm_variable(&g, "greeting", "text", 16, k == 2 ? far : NULL);
        gasm_function(&g, "f", ":", 32, NULL, 0, NULL, 0, 0);
        if (k == 0) E(&g, OP(IN), 0, 8, 8);
        if (k == 1) E(&g, OP(OUT), 4, 0, 4);
        E(&g, OP(RET), NONE);
        gasm_end(&g);
        image = gasm_image(&g, &len);
        refused(image, len, k == 2 ? "initial text" : "operands");
        free(image);
    }
}

int main(void) {
    FX_REQUIRE(fx_graph_abi_version() == FX_GRAPH_ABI_VERSION);
    FX_REQUIRE(fx_reflect_registry_create(&types) == FX_REFLECT_OK);
    FX_REQUIRE(fx_reflect_registry_add_c_types(types) == FX_REFLECT_OK);
    const fx_reflect_type *f32 = fx_reflect_registry_find(types, S("float"));
    OK(fx_scripting_api_create(types, &api));
    const fx_reflect_type *two[] = {f32, f32};
    fx_scripting_function_desc add_desc = {.name = "math.add", .params = two, .param_count = 2, .result = f32, .invoke = add};
    OK(fx_scripting_api_add_function(api, &add_desc, NULL));
    OK(fx_scripting_api_add_event(api, &(fx_scripting_event_desc){.name = "hit", .payload = f32}, NULL));
    OK(fx_scripting_api_add_hook(api, &(fx_scripting_hook_desc){.name = "update", .params = two, .param_count = 1}, &update_hook));
    const fx_reflect_type *text_type, *label_type, *i32 = fx_reflect_registry_find(types, S("int32_t"));
    FX_REQUIRE(fx_reflect_registry_define_string(types, "text", sizeof(fx_reflect_str), _Alignof(fx_reflect_str), NULL, &text_type) == FX_REFLECT_OK);
    fx_reflect_field_desc label_fields[] = {{.name = "id", .type = i32, .offset = offsetof(label, id)},
                                            {.name = "name", .type = text_type, .offset = offsetof(label, name)}};
    fx_reflect_record_desc label_desc = {.name = "label", .size = sizeof(label), .alignment = _Alignof(label), .fields = label_fields, .field_count = 2};
    FX_REQUIRE(fx_reflect_registry_define_record(types, &label_desc, &label_type) == FX_REFLECT_OK);
    fx_scripting_function_desc name_desc = {.name = "name.of", .params = &i32, .param_count = 1, .result = text_type, .invoke = name_of};
    OK(fx_scripting_api_add_function(api, &name_desc, NULL));
    OK(fx_scripting_events_create(api, &events));
    OK(fx_scripting_host_create(api, events, &host));
    OK(fx_graph_runtime_create(host, NULL, &rt));

    test_run();
    test_refused();
    test_text();

    fx_scripting_host_destroy(host);
    fx_graph_runtime_destroy(rt);
    fx_scripting_events_destroy(events);
    fx_scripting_api_destroy(api);
    fx_reflect_registry_destroy(types);
    return fx_test_result("fluxion-graph C API");
}
