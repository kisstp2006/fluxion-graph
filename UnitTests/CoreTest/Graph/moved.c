/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/* Where a component is, kept from one field to the next, from C: asked for
 * once as long as nothing is called; and found anew after each way there is
 * for the engine to act, which here moves every component elsewhere and
 * leaves nothing where they were. */
#include "graph_asm.h"
#include "fluxion_test.h"

#include <stdio.h>
#include <string.h>

#define OK(call) FX_REQUIRE((call) == FX_SCRIPTING_OK)
#define S(s) s, sizeof(s) - 1
#define THINGS 3

typedef struct lamp {
    float energy;
    int32_t colour;
} lamp;

static fx_scripting_host *host;
static fx_graph_runtime *rt;
static fx_scripting_module module;
static fx_graph_instance *on;

/* ------------------------------------------------------------------ the engine */

static lamp rooms[2][THINGS], *lamps = rooms[0];
static int asked;
static uint64_t number;

static void move_all(void) {
    lamp *old = lamps;
    lamps = lamps == rooms[0] ? rooms[1] : rooms[0];
    memcpy(lamps, old, sizeof rooms[0]);
    memset(old, 0xEE, sizeof rooms[0]);
}

static void *get_lamp(void *context, uint64_t thing) {
    (void)context;
    asked++;
    return thing < THINGS ? &lamps[thing] : NULL;
}

static void *add_lamp(void *context, uint64_t thing) {
    move_all();
    return get_lamp(context, thing);
}

static bool remove_lamp(void *context, uint64_t thing) {
    (void)context, (void)thing;
    move_all();
    return true;
}

static void get_colour(void *context, const void *object, void *out) {
    (void)context;
    *(int32_t *)out = ((const lamp *)object)->colour;
    move_all();
}

static void set_colour(void *context, void *object, const void *in) {
    (void)context;
    ((lamp *)object)->colour = *(const int32_t *)in;
    move_all();
}

static void shake(void *context, void *const *args, void *result) {
    (void)context, (void)args, (void)result;
    move_all();
}

/* As an engine's function that sends a message: another graph's function runs
 * inside, and reads the same lamp, before all moves. */
static void look_and_shake(void *context, void *const *args, void *result) {
    (void)context, (void)args, (void)result;
    fx_scripting_entry e;
    OK(fx_scripting_host_entry(host, module, S("look"), &e));
    float seen;
    e.call(e.context, on, NULL, &seen);
    move_all();
}

static void rest(void *context, void *const *args, void *result) {
    (void)context, (void)args, (void)result;
    number = fx_graph_later(rt);
    move_all();
}

static void on_quake(void *context, uint32_t event, const void *payload) {
    (void)context, (void)event, (void)payload;
    move_all();
}

static bool there(void *context, uint64_t thing) {
    (void)context, (void)thing;
    move_all();
    return true;
}

static void hear(void *context, const fx_graph_said *said) {
    (void)context, (void)said;
    move_all();
}

static void watch(void *context, const fx_graph_mark *mark) {
    (void)context, (void)mark;
    move_all();
}

/* ------------------------------------------------------------------ the graph */

/* What a function does between two looks at its lamp. */
typedef enum between {
    NOTHING, WORKS_OUT, CALLS, CALLS_INWARD, CALLS_ITS_OWN, EMITS, AWAITS, WAITS_A_TICK, READS_A_PROPERTY, SETS_A_PROPERTY, ADDS, TAKES_OFF, SAYS, IS_MARKED,
    ASKS_WHETHER_THERE, LOOKS_AT_ANOTHER, BETWEEN_COUNT
} between;

static const char *const names[] = {
    "nothing", "works_out", "calls", "calls_inward", "calls_its_own", "emits", "awaits", "waits", "reads", "sets", "adds", "takes_off", "says", "is_marked", "asks", "another",
};

static void *graph(size_t *len) {
    static gasm g;
    gasm *a = &g;
    memset(a, 0, sizeof *a);
    a->flags = FX_GRAPH_HAS_MARKS;
    uint32_t energy = gasm_import(a, FX_GRAPH_IMPORT_FIELD, "Lamp", "energy:float");
    uint32_t colour = gasm_import(a, FX_GRAPH_IMPORT_FIELD, "Lamp", "colour:int32_t");
    uint32_t whole = gasm_import(a, FX_GRAPH_IMPORT_COMPONENT, "Lamp", "");
    uint32_t shake_all = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "shake", ":");
    uint32_t inward = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "look_and_shake", ":");
    uint32_t resting = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "rest", ":");
    uint32_t quake = gasm_import(a, FX_GRAPH_IMPORT_EVENT, "quake", "");
    uint32_t said = gasm_message(a, "Said", ":", 0);

    gasm_function(a, "look", ":float", 16, NULL, 0, NULL, 0, 4);
    E(a, OP(GETF), energy, NONE, 0);
    E(a, OP(RET), 0);
    gasm_end(a);
    uint32_t own = gasm_function(a, "own", ":", 16, NULL, 0, NULL, 0, 0);
    E(a, OP(GETF), energy, NONE, 0);
    E(a, OP(CALL), shake_all, NONE, 0);
    E(a, OP(RET), NONE);
    gasm_end(a);

    for (between b = NOTHING; b < BETWEEN_COUNT; b++) {
        /* x = energy; ...; energy = x + 1; x = energy; gives x. SELF is thing 1, another 2 */
        struct { uint64_t another; float one, none; } k = {2, 1, 0};
        gasm_function(a, names[b], ":float", 48, &k, sizeof k, NULL, 0, 4);
        E(a, OP(GETF), energy, NONE, 16);
        switch (b) {
        case WORKS_OUT: E(a, OP(CALC_F32), 24, 8, 8, FX_GRAPH_CALC_SIN); break;
        case CALLS: E(a, OP(CALL), shake_all, NONE, 0); break;
        case CALLS_INWARD: E(a, OP(CALL), inward, NONE, 0); break;
        case CALLS_ITS_OWN: E(a, OP(CALLG), own, NONE, 0); break;
        case EMITS: E(a, OP(EMIT), quake, NONE); break;
        case AWAITS: E(a, OP(AWAIT), resting, NONE, 0); break;
        case WAITS_A_TICK: E(a, OP(WAIT), 12); break;
        case READS_A_PROPERTY: E(a, OP(GETF), colour, NONE, 20); break;
        case SETS_A_PROPERTY: E(a, OP(SETF), colour, NONE, 20); break;
        case ADDS: E(a, OP(ADDC), whole, NONE); break;
        case TAKES_OFF: E(a, OP(DROPC), whole, 0); break;
        case SAYS: E(a, OP(SAY), said, 0); break;
        case IS_MARKED: E(a, OP(MARK), FX_GRAPH_MARK_RAN, 1, 0, 0); break;
        case ASKS_WHETHER_THERE: E(a, OP(THERE), 24, NONE); break;
        case LOOKS_AT_ANOTHER: E(a, OP(GETF), energy, 0, 28); break;
        default: break;
        }
        E(a, OP(ADD_F32), 16, 16, 8);
        E(a, OP(SETF), energy, NONE, 16);
        E(a, OP(GETF), energy, NONE, 16);
        E(a, OP(RET), 16);
        gasm_end(a);
    }
    return gasm_image(a, len);
}

static float given;
static void ended(void *context, fx_graph_outcome how, const void *result) {
    (void)context;
    FX_CHECK(how == FX_GRAPH_RETURNED);
    if (result) given = *(const float *)result;
}

static void test_moved(void) {
    fx_scripting_entry look;
    OK(fx_scripting_host_entry(host, module, S("look"), &look));
    for (between b = NOTHING; b < BETWEEN_COUNT; b++) {
        fx_scripting_entry e;
        OK(fx_scripting_host_entry(host, module, names[b], strlen(names[b]), &e));
        lamps[1] = (lamp){(float)b * 10, 3};
        lamps[2] = (lamp){-5, 4};
        asked = 0;
        given = 0;
        fx_graph_outcome how = fx_graph_call(on, &e, NULL, &given, ended, NULL);
        if (how == FX_GRAPH_WAITS) {
            move_all();
            if (b == AWAITS) FX_CHECK(fx_graph_finish(rt, number, NULL));
            FX_CHECK(fx_graph_tick(rt, NULL, 1, NULL, NULL) == 1);
            how = FX_GRAPH_RETURNED;
        }
        const float want = (float)b * 10 + 1;
        const bool right = how == FX_GRAPH_RETURNED && given == want && lamps[1].energy == want && lamps[2].energy == -5;
        if (!right) printf("  %s: gave %g, and the lamp has %g\n", names[b], (double)given, (double)lamps[1].energy);
        FX_CHECK(right);
        /* Once for three looks at one lamp where nothing comes between. */
        if (b == NOTHING || b == WORKS_OUT) FX_CHECK(asked == 1);
        if (b == LOOKS_AT_ANOTHER) FX_CHECK(asked == 3);
        /* Nor is it kept from one call to the next. */
        move_all();
        lamps[1].energy = 1000;
        float seen = 0;
        look.call(look.context, on, NULL, &seen);
        FX_CHECK(seen == 1000);
    }
}

int main(void) {
    fx_reflect_registry *types;
    fx_scripting_api *api;
    fx_scripting_events *events;
    FX_REQUIRE(fx_reflect_registry_create(&types) == FX_REFLECT_OK);
    FX_REQUIRE(fx_reflect_registry_add_c_types(types) == FX_REFLECT_OK);
    const fx_reflect_type *f32 = fx_reflect_registry_find(types, S("float")), *i32 = fx_reflect_registry_find(types, S("int32_t")), *lamp_type;
    fx_reflect_field_desc fields[] = {FX_REFLECT_FIELD(lamp, energy, f32), {.name = "colour", .type = i32, .get = get_colour, .set = set_colour}};
    fx_reflect_record_desc lamp_desc = {.name = "lamp", .size = sizeof(lamp), .alignment = _Alignof(lamp), .fields = fields, .field_count = 2};
    FX_REQUIRE(fx_reflect_registry_define_record(types, &lamp_desc, &lamp_type) == FX_REFLECT_OK);
    OK(fx_scripting_api_create(types, &api));
    const fx_scripting_component_ops ops = {get_lamp, add_lamp, remove_lamp};
    OK(fx_scripting_api_add_component(api, &(fx_scripting_component_desc){.name = "Lamp", .type = lamp_type, .ops = &ops}, NULL));
    OK(fx_scripting_api_add_function(api, &(fx_scripting_function_desc){.name = "shake", .invoke = shake}, NULL));
    OK(fx_scripting_api_add_function(api, &(fx_scripting_function_desc){.name = "look_and_shake", .invoke = look_and_shake}, NULL));
    OK(fx_scripting_api_add_function(api, &(fx_scripting_function_desc){.name = "rest", .invoke = rest}, NULL));
    uint32_t quake;
    OK(fx_scripting_api_add_event(api, &(fx_scripting_event_desc){.name = "quake"}, &quake));
    OK(fx_scripting_events_create(api, &events));
    fx_scripting_subscription heard;
    OK(fx_scripting_subscribe(events, quake, on_quake, NULL, 0, &heard));
    OK(fx_scripting_host_create(api, events, &host));
    OK(fx_graph_runtime_create(host, NULL, &rt));
    fx_graph_set_there(rt, there, NULL);
    fx_graph_set_said(rt, hear, NULL);
    fx_graph_set_watch(rt, watch, NULL);
    size_t len;
    void *image = graph(&len);
    OK(fx_scripting_host_load(host, S("res://moved.fxgb"), image, len, &module));
    free(image);
    OK(fx_graph_instance_create(rt, module, 1, NULL, &on));
    fx_graph_instance_set_watched(on, true);

    test_moved();

    fx_graph_instance_destroy(on);
    fx_scripting_host_destroy(host);
    fx_graph_runtime_destroy(rt);
    fx_scripting_events_destroy(events);
    fx_scripting_api_destroy(api);
    fx_reflect_registry_destroy(types);
    return fx_test_result("fluxion-graph components moved");
}
