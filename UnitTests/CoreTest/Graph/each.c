/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/* One entry called on many instances, from C: in the list's order, past empty
 * slots, up to a call that raises or waits and on behind it; while the calls
 * destroy and make instances, change what the host goes by, and take away the
 * code they run. */
#include "graph_asm.h"
#include "fluxion_test.h"

#include <stdio.h>
#include <string.h>

#define OK(call) FX_REQUIRE((call) == FX_SCRIPTING_OK)
#define S(s) s, sizeof(s) - 1
#define MANY 6

static fx_reflect_registry *types;
static fx_scripting_api *api;
static fx_scripting_host *host;
static fx_graph_runtime *rt;
static fx_scripting_module module;
static fx_graph_instance *list[MANY];
static uint64_t changes;

static void *graph(size_t *len);

/* ------------------------------------------------------------------ the engine */

static uint64_t logged[64];
static uint32_t log_count;

static bool log_is(uint32_t count, const uint64_t *want) {
    const bool is = log_count == count && !memcmp(logged, want, count * sizeof *want);
    if (!is) {
        printf("  logged");
        for (uint32_t i = 0; i < log_count; i++) printf(" %u", (unsigned)logged[i]);
        printf("\n");
    }
    log_count = 0;
    return is;
}
#define LOGGED(...) log_is(sizeof((uint64_t[]){__VA_ARGS__}) / 8, (uint64_t[]){__VA_ARGS__})

/* What the engine does when a graph on the thing `on` calls it. */
typedef enum deed { NOTHING, RAISE, DESTROY, DESTROY_AND_EMPTY, MAKE, CHANGE, UNLOAD, RELOAD, CALL_ALL } deed;
static deed next_deed;
static uint64_t on_thing, other;
static fx_graph_instance *made;

static fx_scripting_entry entry_of(const char *name) {
    fx_scripting_entry e;
    OK(fx_scripting_host_entry(host, module, name, strlen(name), &e));
    return e;
}

static void act(void *context, void *const *args, void *result) {
    (void)context, (void)result;
    const uint64_t thing = *(uint64_t *)args[0];
    logged[log_count++] = thing;
    if (thing != on_thing) return;
    const deed now = next_deed;
    next_deed = NOTHING;
    switch (now) {
    case NOTHING: break;
    case RAISE: fx_scripting_raise(9, S("the host's own")); break;
    case DESTROY: fx_graph_instance_destroy(list[other - 1]); break;
    case DESTROY_AND_EMPTY: fx_graph_instance_destroy(list[other - 1]), list[other - 1] = NULL; break;
    case MAKE: OK(fx_graph_instance_create(rt, module, 9, NULL, &made)); break;
    case CHANGE: changes++; break;
    case UNLOAD: fx_scripting_host_unload(host, module); break;
    case RELOAD: {
        size_t len;
        void *image = graph(&len);
        OK(fx_scripting_host_reload(host, module, image, len));
        free(image);
        break;
    }
    case CALL_ALL: {
        const fx_scripting_entry e = entry_of("visit");
        fx_graph_outcome how;
        float by = 1;
        void *more[] = {&by};
        FX_CHECK(fx_graph_call_each(list + 3, 2, &e, more, NULL, &how) == 2 && how == FX_GRAPH_RETURNED);
        break;
    }
    }
}

/* ------------------------------------------------------------------ the graph */

static void *graph(size_t *len) {
    static gasm g;
    gasm *a = &g;
    memset(a, 0, sizeof *a);
    const uint32_t total = gasm_variable(a, "total", "float", 4, NULL), act_ = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "act", "uint64_t:");
    /* visit(by): act(self), total += by */
    gasm_function(a, "visit", "float:", 48, NULL, 0, (gasm_slot[]){{16, 4}}, 1, 0);
    gasm_line(a, 5);
    E(a, OP(SELF), 24);
    E(a, OP(CALL), act_, NONE, 1, 24);
    E(a, OP(IN), 20, total, 4);
    E(a, OP(ADD_F32), 20, 20, 16);
    E(a, OP(OUT), total, 20, 4);
    E(a, OP(RET), NONE);
    gasm_end(a);
    /* The same, those before it at once and the others after a wait. */
    const struct { uint64_t fourth; float zero; } k = {4, 0};
    gasm_function(a, "visit_and_wait", "float:", 48, &k, 12, (gasm_slot[]){{16, 4}}, 1, 0);
    E(a, OP(SELF), 24);
    E(a, OP(CALL), act_, NONE, 1, 24);
    E(a, OP(EQ_I64), 20, 24, 0);
    E(a, OP(JF), 20, 16);
    E(a, OP(WAIT), 8);
    E(a, OP(RET), NONE);
    gasm_end(a);
    return gasm_image(a, len);
}

static float total_of(const fx_graph_instance *on) {
    fx_reflect_value v;
    FX_REQUIRE(fx_graph_instance_variable(on, S("total"), &v));
    return *(const float *)v.ptr;
}

static void setup(void) {
    size_t len;
    void *image = graph(&len);
    OK(fx_scripting_host_load(host, S("res://each.fxgb"), image, len, &module));
    free(image);
    for (uint64_t i = 0; i < MANY; i++) OK(fx_graph_instance_create(rt, module, i + 1, NULL, &list[i]));
    log_count = 0;
}

static void teardown(void) {
    for (int i = 0; i < MANY; i++) fx_graph_instance_destroy(list[i]), list[i] = NULL;
    fx_scripting_host_unload(host, module);
}

/* The entry on the list from `from` on: how many slots it went through. */
static size_t call_from(size_t from, const char *name, const uint64_t *number, fx_graph_outcome *how) {
    const fx_scripting_entry e = entry_of(name);
    float by = 0.5f;
    void *args[] = {&by};
    return fx_graph_call_each(list + from, MANY - from, &e, args, number, how);
}

static void deed_on(deed what, uint64_t thing, uint64_t on_other) { next_deed = what, on_thing = thing, other = on_other; }

/* ------------------------------------------------------------------ the tests */

static void test_all(void) {
    fx_graph_outcome how = FX_GRAPH_CANCELLED;
    FX_CHECK(call_from(0, "visit", NULL, &how) == MANY && how == FX_GRAPH_RETURNED && LOGGED(1, 2, 3, 4, 5, 6));
    for (int i = 0; i < MANY; i++) FX_CHECK(total_of(list[i]) == 0.5f);
    /* The list's order, whichever they were made in, and none for an empty slot. */
    fx_graph_instance *first = list[0], *third = list[2], *last = list[MANY - 1];
    list[0] = last, list[MANY - 1] = first, list[2] = NULL;
    FX_CHECK(call_from(0, "visit", NULL, &how) == MANY && how == FX_GRAPH_RETURNED && LOGGED(6, 2, 4, 5, 1));
    list[0] = list[MANY - 1] = NULL;
    FX_CHECK(call_from(0, "visit", NULL, &how) == MANY && how == FX_GRAPH_RETURNED && LOGGED(2, 4, 5));
    list[0] = first, list[2] = third, list[MANY - 1] = last;
    const fx_scripting_entry visit = entry_of("visit");
    FX_CHECK(fx_graph_call_each(list, 0, &visit, NULL, NULL, &how) == 0 && how == FX_GRAPH_RETURNED && log_count == 0);
}

/* It stops where the host has something to do, and goes on behind that. */
static void test_stops(void) {
    fx_graph_outcome how;
    fx_scripting_error e;
    deed_on(RAISE, 3, 0);
    FX_CHECK(call_from(0, "visit", NULL, &how) == 3 && how == FX_GRAPH_RAISED && LOGGED(1, 2, 3));
    FX_CHECK(fx_scripting_take_error(&e) && e.code == 9 && e.line == 5 && total_of(list[2]) == 0);
    FX_CHECK(call_from(3, "visit", NULL, &how) == MANY - 3 && how == FX_GRAPH_RETURNED && LOGGED(4, 5, 6));

    FX_CHECK(call_from(0, "visit_and_wait", NULL, &how) == 4 && how == FX_GRAPH_WAITS && LOGGED(1, 2, 3, 4) && fx_graph_waiting(rt) == 1);
    FX_CHECK(call_from(4, "visit_and_wait", NULL, &how) == 2 && how == FX_GRAPH_RETURNED && LOGGED(5, 6));
    FX_CHECK(fx_graph_tick(rt, NULL, 1, NULL, NULL) == 1 && fx_graph_waiting(rt) == 0);

    /* The number is another behind the second: it says so there, and not again. */
    deed_on(CHANGE, 2, 0);
    FX_CHECK(call_from(0, "visit", &changes, &how) == 2 && how == FX_GRAPH_RETURNED && LOGGED(1, 2));
    FX_CHECK(call_from(2, "visit", &changes, &how) == MANY - 2 && how == FX_GRAPH_RETURNED && LOGGED(3, 4, 5, 6));

    /* No graph's entry. */
    const fx_scripting_entry none = {0};
    FX_CHECK(fx_graph_call_each(list, MANY, &none, NULL, NULL, &how) == MANY && how == FX_GRAPH_RAISED && fx_scripting_take_error(&e));
    FX_CHECK(e.code == FX_GRAPH_ERROR_INSTANCE && log_count == 0);
}

/* Who is destroyed by a call before its turn has none, whether or not its slot is emptied. */
static void test_destroyed(void) {
    fx_graph_outcome how;
    deed_on(DESTROY_AND_EMPTY, 2, 4);
    FX_CHECK(call_from(0, "visit", NULL, &how) == MANY && how == FX_GRAPH_RETURNED && LOGGED(1, 2, 3, 5, 6));
    deed_on(DESTROY, 2, 3);
    FX_CHECK(call_from(0, "visit", NULL, &how) == MANY && how == FX_GRAPH_RETURNED && LOGGED(1, 2, 5, 6));
    list[2] = NULL;
    /* Itself, and the one before it. */
    deed_on(DESTROY_AND_EMPTY, 2, 2);
    FX_CHECK(call_from(0, "visit", NULL, &how) == MANY && how == FX_GRAPH_RETURNED && LOGGED(1, 2, 5, 6));
    deed_on(DESTROY_AND_EMPTY, 5, 1);
    FX_CHECK(call_from(0, "visit", NULL, &how) == MANY && how == FX_GRAPH_RETURNED && LOGGED(1, 5, 6));
    FX_CHECK(call_from(0, "visit", NULL, &how) == MANY && how == FX_GRAPH_RETURNED && LOGGED(5, 6));
}

/* One made meanwhile is not in it, and there afterwards. */
static void test_made(void) {
    fx_graph_outcome how;
    deed_on(MAKE, 3, 0);
    FX_CHECK(call_from(0, "visit", NULL, &how) == MANY && how == FX_GRAPH_RETURNED && LOGGED(1, 2, 3, 4, 5, 6) && total_of(made) == 0);
    fx_graph_instance_destroy(list[0]);
    list[0] = made;
    FX_CHECK(call_from(0, "visit", NULL, &how) == MANY && how == FX_GRAPH_RETURNED && LOGGED(9, 2, 3, 4, 5, 6) && total_of(made) == 0.5f);
}

/* The code goes in the middle: that call ends there, and the entry is of no use to those behind it. */
static void test_code_goes(void) {
    fx_graph_outcome how;
    fx_scripting_error e;
    const fx_scripting_entry old = entry_of("visit");
    float by = 0.5f;
    void *args[] = {&by};
    deed_on(RELOAD, 3, 0);
    FX_CHECK(fx_graph_call_each(list, MANY, &old, args, NULL, &how) == 3 && how == FX_GRAPH_CANCELLED && LOGGED(1, 2, 3) && !fx_scripting_raised());
    FX_CHECK(fx_graph_call_each(list + 3, MANY - 3, &old, args, NULL, &how) == 1 && how == FX_GRAPH_RAISED && fx_scripting_take_error(&e) && log_count == 0);
    FX_CHECK(call_from(3, "visit", NULL, &how) == MANY - 3 && how == FX_GRAPH_RETURNED && LOGGED(4, 5, 6));

    const fx_scripting_entry last = entry_of("visit");
    deed_on(UNLOAD, 2, 0);
    FX_CHECK(fx_graph_call_each(list, MANY, &last, args, NULL, &how) == 2 && how == FX_GRAPH_CANCELLED && LOGGED(1, 2) && !fx_scripting_raised());
    FX_CHECK(fx_graph_call_each(list + 2, MANY - 2, &last, args, NULL, &how) == 1 && how == FX_GRAPH_RAISED && fx_scripting_take_error(&e));
    FX_CHECK(e.code == FX_GRAPH_ERROR_INSTANCE && log_count == 0);
}

/* In the middle of a call of the list, another. */
static void test_within(void) {
    fx_graph_outcome how;
    deed_on(CALL_ALL, 2, 0);
    FX_CHECK(call_from(0, "visit", NULL, &how) == MANY && how == FX_GRAPH_RETURNED && LOGGED(1, 2, 4, 5, 3, 4, 5, 6));
    FX_CHECK(total_of(list[1]) == 0.5f && total_of(list[3]) == 1.5f);
}

int main(void) {
    FX_REQUIRE(fx_reflect_registry_create(&types) == FX_REFLECT_OK);
    FX_REQUIRE(fx_reflect_registry_add_c_types(types) == FX_REFLECT_OK);
    const fx_reflect_type *u64 = fx_reflect_registry_find(types, S("uint64_t"));
    OK(fx_scripting_api_create(types, &api));
    OK(fx_scripting_api_add_function(api, &(fx_scripting_function_desc){.name = "act", .params = &u64, .param_count = 1, .invoke = act}, NULL));
    OK(fx_scripting_host_create(api, NULL, &host));
    OK(fx_graph_runtime_create(host, NULL, &rt));
    static void (*const tests[])(void) = {test_all, test_stops, test_destroyed, test_made, test_code_goes, test_within};
    for (size_t i = 0; i < sizeof tests / sizeof *tests; i++) {
        setup();
        tests[i]();
        teardown();
    }
    fx_scripting_host_destroy(host);
    fx_graph_runtime_destroy(rt);
    fx_scripting_api_destroy(api);
    fx_reflect_registry_destroy(types);
    return fx_test_result("fluxion-graph one entry on many");
}
