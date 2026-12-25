/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/* What runs, told to who watches, from C: each mark with its values, only of
 * the instances watched, through the graph's own calls, a wait and a reload;
 * a watch that raises, and one that ends the instance; and marks that must
 * not load. */
#include "graph_asm.h"
#include "fluxion_test.h"

#include <stdio.h>
#include <string.h>

#define OK(call) FX_REQUIRE((call) == FX_SCRIPTING_OK)
#define S(s) s, sizeof(s) - 1

static fx_reflect_registry *types;
static fx_scripting_api *api;
static fx_scripting_host *host;
static fx_graph_runtime *rt;
static fx_scripting_module module;

/* twice(n): n + n, in outer(n): twice(n), a wait, + 1 */
static void *graph(size_t *len) {
    static gasm g;
    gasm *a = &g;
    memset(a, 0, sizeof *a);
    uint32_t twice = gasm_function(a, "twice", "int32_t:int32_t", 32, NULL, 0, (fx_graph_slot[]){{0, 4}}, 1, 4);
    gasm_line(a, 21);
    uint32_t n = gasm_socket(a, "a", "int32_t", 0), sum = gasm_socket(a, "value", "int32_t", 4);
    E(a, OP(MARK), FX_GRAPH_MARK_RAN, 21, n, 1);
    E(a, OP(ADD_I32), 4, 0, 0);
    E(a, OP(MARK), FX_GRAPH_MARK_SEEN, 21, sum, 1);
    E(a, OP(RET), 4);
    gasm_end(a);

    struct { int32_t one; float seconds; } k = {1, 0.5f};
    gasm_function(a, "outer", "int32_t:", 32, &k, 8, (fx_graph_slot[]){{8, 4}}, 1, 0);
    gasm_line(a, 1);
    uint32_t both = gasm_socket(a, "n", "int32_t", 8);
    gasm_socket(a, "seconds", "float", 4);
    E(a, OP(MARK), FX_GRAPH_MARK_RAN, 1, both, 2);
    E(a, OP(MARK), FX_GRAPH_MARK_TOOK, 0, 0, 0);
    gasm_line(a, 2);
    E(a, OP(CALLG), twice, 12, 1, 8);
    gasm_line(a, 3);
    E(a, OP(WAIT), 4);
    E(a, OP(ADD_I32), 12, 12, 0);
    uint32_t last = gasm_socket(a, "value", "int32_t", 12);
    E(a, OP(MARK), FX_GRAPH_MARK_SEEN, 3, last, 1);
    E(a, OP(RET), NONE);
    gasm_end(a);
    a->flags = FX_GRAPH_HAS_MARKS;
    return gasm_image(a, len);
}

/* ------------------------------------------------------------------ the watch */

static char told[1024];
static bool raises;
static fx_graph_instance *to_end;

static void tell(void *context, const fx_graph_mark *mark) {
    FX_CHECK(context == &told && mark->module == module && fx_graph_instance_module(mark->instance) == module);
    size_t at = strlen(told);
    at += (size_t)snprintf(told + at, sizeof told - at, "%s%s%u", at ? " " : "", (const char *[]){"ran", "seen", "took"}[mark->kind], (unsigned)mark->number);
    fx_reflect_str pin;
    fx_reflect_value v;
    for (uint32_t i = 0; fx_graph_mark_value(mark, i, &pin, &v); i++) {
        double x;
        FX_CHECK(fx_reflect_value_get_f64(&v, &x) == FX_REFLECT_OK || (x = *(int32_t *)v.ptr, true));
        at += (size_t)snprintf(told + at, sizeof told - at, " %.*s=%g", (int)pin.len, pin.ptr, x);
    }
    /* The calls it is in, from the inside. */
    fx_graph_place p;
    uint32_t up = 0;
    for (; fx_graph_mark_place(mark, up, &p); up++)
        if (mark->depth) at += (size_t)snprintf(told + at, sizeof told - at, up ? "<%u" : " in %u", (unsigned)p.node);
    FX_CHECK(up == mark->depth + 1);
    if (raises) fx_scripting_raise(8, S("stopped"));
    fx_graph_instance_destroy(to_end);
    to_end = NULL;
}

static bool was_told(const char *want) {
    bool is = !strcmp(told, want);
    if (!is) printf("  told \"%s\"\n", told);
    told[0] = 0;
    return is;
}

static void outer(fx_graph_instance *on, int32_t n) {
    fx_scripting_entry e;
    OK(fx_scripting_host_entry(host, module, S("outer"), &e));
    void *args[] = {&n};
    e.call(e.context, on, args, NULL);
}

#define FIRST_HALF "ran1 n=4 seconds=0.5 took0 ran21 a=4 in 21<2 seen21 value=8 in 21<2"

static void test_watched(void) {
    fx_graph_instance *on, *other;
    OK(fx_graph_instance_create(rt, module, 1, NULL, &on));
    OK(fx_graph_instance_create(rt, module, 2, NULL, &other));
    fx_graph_set_watch(rt, tell, told);
    outer(on, 4);
    FX_CHECK(was_told("") && fx_graph_tick(rt, NULL, 1, NULL, NULL) == 1 && was_told(""));

    fx_graph_instance_set_watched(on, true);
    outer(on, 4);
    outer(other, 5);
    FX_CHECK(was_told(FIRST_HALF));
    FX_CHECK(fx_graph_tick(rt, NULL, 1, NULL, NULL) == 2 && was_told("seen3 value=9"));

    /* Through a reload; then nobody looks, or this one is not watched any more. */
    size_t len;
    void *image = graph(&len);
    OK(fx_scripting_host_reload(host, module, image, len));
    free(image);
    outer(on, 4);
    FX_CHECK(was_told(FIRST_HALF) && (fx_graph_module_image(rt, module)->flags & FX_GRAPH_HAS_MARKS));
    fx_graph_set_watch(rt, NULL, NULL);
    outer(on, 4);
    FX_CHECK(was_told(""));
    fx_graph_set_watch(rt, tell, told);
    fx_graph_instance_set_watched(on, false);
    outer(on, 4);
    FX_CHECK(was_told("") && fx_graph_tick(rt, NULL, 1, NULL, NULL) == 3);

    /* What a watch raises ends the call at the node. */
    fx_graph_instance_set_watched(on, true);
    raises = true;
    outer(on, 4);
    raises = false;
    fx_scripting_error e;
    FX_CHECK(was_told("ran1 n=4 seconds=0.5") && fx_scripting_take_error(&e) && e.code == 8 && e.line == 1 && fx_graph_waiting(rt) == 0);

    /* And one that ends the instance is told no more, though the call runs on to where it would wait. */
    to_end = on;
    outer(on, 4);
    FX_CHECK(was_told("ran1 n=4 seconds=0.5") && fx_graph_waiting(rt) == 0);
    fx_graph_instance_destroy(other);
}

static void test_refused(void) {
    /* kind, first socket, count, the socket's offset and type */
    const struct { uint32_t kind, first, count, offset; const char *type; bool loads; } marks[] = {
        {0, 0, 1, 12, "int32_t", true}, {0, 1, 0, 0, "int32_t", true}, {3, 0, 0, 0, "int32_t", false}, {0, 0, 2, 0, "int32_t", false},
        {0, 2, 0, 0, "int32_t", false}, {0, 1, UINT32_MAX, 0, "int32_t", false}, {0, 0, 1, 13, "int32_t", false}, {0, 0, 0, 0, "nothing", false},
    };
    for (size_t i = 0; i < sizeof marks / sizeof *marks; i++) {
        static gasm g;
        memset(&g, 0, sizeof g);
        gasm_function(&g, "f", ":", 16, NULL, 0, NULL, 0, 0);
        gasm_socket(&g, "a", marks[i].type, marks[i].offset);
        E(&g, OP(MARK), marks[i].kind, 1, marks[i].first, marks[i].count);
        E(&g, OP(RET), NONE);
        gasm_end(&g);
        size_t len;
        void *image = gasm_image(&g, &len);
        fx_scripting_module m;
        FX_CHECK((fx_scripting_host_load(host, S("res://mark.fxgb"), image, len, &m) == FX_SCRIPTING_OK) == marks[i].loads);
        fx_scripting_host_unload(host, m);
        free(image);
    }
}

int main(void) {
    FX_REQUIRE(fx_reflect_registry_create(&types) == FX_REFLECT_OK);
    FX_REQUIRE(fx_reflect_registry_add_c_types(types) == FX_REFLECT_OK);
    OK(fx_scripting_api_create(types, &api));
    OK(fx_scripting_host_create(api, NULL, &host));
    OK(fx_graph_runtime_create(host, NULL, &rt));
    size_t len;
    void *image = graph(&len);
    OK(fx_scripting_host_load(host, S("res://marks.fxgb"), image, len, &module));
    free(image);

    test_watched();
    test_refused();

    fx_scripting_host_destroy(host);
    fx_graph_runtime_destroy(rt);
    fx_scripting_api_destroy(api);
    fx_reflect_registry_destroy(types);
    return fx_test_result("fluxion-graph marks");
}
