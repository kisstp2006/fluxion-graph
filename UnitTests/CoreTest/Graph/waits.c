/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/* The calls that wait, from C: for time by a clock of their own, for an
 * event, for an engine function that takes time; standing still, ending
 * with their instance, their code or their clock, told to who called; and a
 * long run of them at random beside a list that says what must come when. */
#include "graph_asm.h"
#include "fluxion_test.h"

#include <math.h>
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
static fx_scripting_module door;
static uint32_t hit, named;

/* A label: a number and its text. */
typedef struct label {
    int32_t id;
    fx_reflect_str name;
} label;

static void *door_graph(size_t *len);

/* ------------------------------------------------------------------ the engine */

/* What the graphs wrote, in order. */
#define LOG_SIZE 4096
static int32_t logged[LOG_SIZE];
static uint32_t log_count;
/* What the next write switches off. */
static bool *to_switch_off;

static void log_it(void *context, void *const *args, void *result) {
    (void)context, (void)result;
    if (log_count < LOG_SIZE) logged[log_count] = *(int32_t *)args[0];
    log_count++;
    if (to_switch_off) *to_switch_off = false;
    to_switch_off = NULL;
}

static bool log_is(uint32_t count, const int32_t *want) {
    bool is = log_count == count && !memcmp(logged, want, count * sizeof *want);
    if (!is) {
        printf("  logged");
        for (uint32_t i = 0; i < log_count && i < 20; i++) printf(" %d", (int)logged[i]);
        printf("\n");
    }
    log_count = 0;
    return is;
}
#define LOGGED(...) log_is(sizeof((int32_t[]){__VA_ARGS__}) / 4, (int32_t[]){__VA_ARGS__})

/* How load.text and load.number are done. */
typedef enum how_done { LATER, AT_ONCE, BEFORE_IT_RETURNS, FAILS_BEFORE_IT_RETURNS, RAISES, ASKS_IN_ANOTHER } how_done;
static how_done done;
static uint64_t last_number;
static fx_graph_instance *other_instance;

static fx_scripting_status call(fx_graph_instance *inst, const char *name, void *const *args, void *result) {
    fx_scripting_entry e;
    fx_scripting_status s = fx_scripting_host_entry(host, door, name, strlen(name), &e);
    if (s != FX_SCRIPTING_OK) return s;
    e.call(e.context, inst, args, result);
    return fx_scripting_raised() ? FX_SCRIPTING_RAISED : FX_SCRIPTING_OK;
}

/* Text or a number that takes time; result: what it is once it is there. */
static void load(void *result, const void *value, size_t size) {
    if (done == AT_ONCE) {
        memcpy(result, value, size);
        return;
    }
    if (done == RAISES) {
        fx_scripting_raise(7, S("no such file"));
        return;
    }
    last_number = fx_graph_later(rt);
    if (!last_number) fx_scripting_raise(8, S("nobody can wait for it"));
    if (done == BEFORE_IT_RETURNS) {
        FX_CHECK(fx_graph_finish(rt, last_number, value) && !fx_graph_finish(rt, last_number, value) && !fx_graph_later(rt));
    } else if (done == FAILS_BEFORE_IT_RETURNS) {
        FX_CHECK(fx_graph_fail(rt, last_number, S("the disk is gone")));
    } else if (done == ASKS_IN_ANOTHER) {
        /* A graph run in the middle of it, which calls it without waiting. */
        done = LATER;
        uint64_t mine = last_number;
        float x = 0;
        FX_CHECK(call(other_instance, "hasty", NULL, &x) == FX_SCRIPTING_RAISED);
        fx_scripting_error e;
        FX_CHECK(fx_scripting_take_error(&e) && e.code == 8 && last_number == 0);
        last_number = mine;
        FX_CHECK(fx_graph_later(rt) == mine);
    }
}

static void load_text(void *context, void *const *args, void *result) {
    (void)context;
    static char room[16];
    int len = snprintf(room, sizeof room, "file %d", (int)*(int32_t *)args[0]);
    fx_reflect_str s = {room, (size_t)len};
    load(result, &s, sizeof s);
    if (done != AT_ONCE) memset(room, 'x', sizeof room); /* What finish was given is its own by now. */
}

static void load_number(void *context, void *const *args, void *result) {
    (void)context, (void)args;
    float x = 2.5f;
    load(result, &x, sizeof x);
}

static void load_nothing(void *context, void *const *args, void *result) {
    (void)context, (void)args, (void)result;
    last_number = fx_graph_later(rt);
}

/* Destroys the instance a graph gives as its SELF. */
static fx_graph_instance *by_self[8];
static void end_instance(void *context, void *const *args, void *result) {
    (void)context, (void)result;
    uint64_t self = *(uint64_t *)args[0];
    fx_graph_instance_destroy(by_self[self]);
    by_self[self] = NULL;
}

/* Another module loaded and unloaded, while the graph that calls this runs. */
static void swap_module(void *context, void *const *args, void *result) {
    (void)context, (void)args, (void)result;
    size_t len;
    void *image = door_graph(&len);
    fx_scripting_module m;
    OK(fx_scripting_host_load(host, S("res://other.fxgb"), image, len, &m));
    fx_scripting_host_unload(host, m);
    /* What was freed would be used again by now. */
    void *room[64];
    for (int i = 0; i < 64; i++) memset(room[i] = malloc(32), 0x7f, 32);
    for (int i = 0; i < 64; i++) free(room[i]);
    free(image);
}

static fx_graph_clock *ticked;
static void tick_again(void *context, void *const *args, void *result) {
    (void)context, (void)args, (void)result;
    FX_CHECK(fx_graph_tick(rt, ticked, 1000, NULL, NULL) == 0);
}

static void end_clock(void *context, void *const *args, void *result) {
    (void)context, (void)args, (void)result;
    fx_graph_clock_destroy(ticked);
}

/* ------------------------------------------------------------------ the graph */

static void *door_graph(size_t *len) {
    static gasm g;
    gasm *a = &g;
    memset(a, 0, sizeof *a);
    uint32_t amount = gasm_variable(a, "amount", "float", 4, NULL);
    uint32_t note = a->nvar;
    gasm_variable(a, "note", "text", 16, NULL);
    uint32_t log = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "log", "int32_t:");
    uint32_t text = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "load.text", "int32_t:text");
    uint32_t number = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "load.number", ":float");
    uint32_t nothing = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "load.nothing", ":");
    uint32_t end = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "end", "uint64_t:");
    uint32_t swap = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "swap", ":");
    uint32_t again = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "tick.again", ":");
    uint32_t end_of_clock = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "end.clock", ":");
    uint32_t hit_event = gasm_import(a, FX_GRAPH_IMPORT_EVENT, "hit", "float");
    uint32_t named_event = gasm_import(a, FX_GRAPH_IMPORT_EVENT, "named", "label");
    gasm_slot id_and_seconds[] = {{16, 4}, {20, 4}};

    /* timed(id, seconds): wait, then log(id) */
    gasm_function(a, "timed", "int32_t,float:", 32, NULL, 0, id_and_seconds, 2, 0);
    gasm_line(a, 1);
    E(a, OP(WAIT), 20);
    gasm_line(a, 2);
    E(a, OP(CALL), log, NONE, 1, 16);
    E(a, OP(RET), NONE);
    gasm_end(a);

    /* frames(id): log(id) at each tick, for ever */
    float zero = 0;
    gasm_function(a, "frames", "int32_t:", 32, &zero, 4, id_and_seconds, 1, 0);
    E(a, OP(WAIT), 0);
    E(a, OP(CALL), log, NONE, 1, 16);
    E(a, OP(JMP), 0);
    gasm_end(a);

    /* hearing(id, seconds): wait for hit, so long at most; log(id) if it came, log(-id) if not; amount = its payload */
    gasm_function(a, "hearing", "int32_t,float:", 48, NULL, 0, id_and_seconds, 2, 0);
    E(a, OP(HEAR), hit_event, 20, 24, 28);
    E(a, OP(OUT), amount, 28, 4);
    E(a, OP(JT), 24, 15);
    E(a, OP(NEG_I32), 16, 16);
    E(a, OP(CALL), log, NONE, 1, 16);
    E(a, OP(RET), NONE);
    gasm_end(a);

    /* told(): wait for named as long as it takes; note = its name, log(its id) */
    gasm_function(a, "told", ":", 48, NULL, 0, NULL, 0, 0);
    E(a, OP(HEAR), named_event, NONE, 0, 16);
    E(a, OP(OUT_TEXT), note, 24);
    E(a, OP(CALL), log, NONE, 1, 16);
    E(a, OP(RET), NONE);
    gasm_end(a);

    /* loading(id): note = load.text(id), log(id) */
    gasm_function(a, "loading", "int32_t:", 48, NULL, 0, id_and_seconds, 1, 0);
    gasm_line(a, 11);
    E(a, OP(AWAIT), text, 32, 1, 16);
    gasm_line(a, 12);
    E(a, OP(OUT_TEXT), note, 32);
    E(a, OP(CALL), log, NONE, 1, 16);
    E(a, OP(RET), NONE);
    gasm_end(a);

    /* number() -> load.number(); double() -> number() * 2 */
    uint32_t inner = gasm_function(a, "number", ":float", 16, NULL, 0, NULL, 0, 4);
    E(a, OP(AWAIT), number, 0, 0);
    E(a, OP(RET), 0);
    gasm_end(a);
    float two = 2;
    gasm_function(a, "double", ":float", 32, &two, 4, NULL, 0, 4);
    E(a, OP(CALLG), inner, 16, 0);
    E(a, OP(WAIT), 0);
    E(a, OP(MUL_F32), 16, 16, 0);
    E(a, OP(RET), 16);
    gasm_end(a);

    /* hasty(): load.number() by a CALL, which cannot wait; broken(): 1 / 0 after a wait; pause(): load.nothing() */
    gasm_function(a, "hasty", ":float", 16, NULL, 0, NULL, 0, 4);
    E(a, OP(CALL), number, 0, 0);
    E(a, OP(RET), 0);
    gasm_end(a);
    int32_t one_zero[2] = {1, 0};
    gasm_function(a, "broken", ":", 16, one_zero, 8, NULL, 0, 0);
    E(a, OP(WAIT), 4);
    gasm_line(a, 21);
    E(a, OP(DIV_I32), 0, 0, 4);
    E(a, OP(RET), NONE);
    gasm_end(a);
    int32_t five = 5;
    gasm_function(a, "pause", ":", 16, &five, 4, NULL, 0, 0);
    E(a, OP(AWAIT), nothing, NONE, 0);
    E(a, OP(CALL), log, NONE, 1, 0);
    E(a, OP(RET), NONE);
    gasm_end(a);

    /* doomed(id): end(SELF), swap(), log(whether amount is what it was), log(id), then a wait and log(id) again */
    gasm_function(a, "doomed", "int32_t:", 48, &zero, 4, id_and_seconds, 1, 0);
    E(a, OP(SELF), 24);
    E(a, OP(CALL), end, NONE, 1, 24);
    E(a, OP(IN), 32, amount, 4);
    E(a, OP(CALL), swap, NONE, 0);
    E(a, OP(IN), 36, amount, 4);
    E(a, OP(EQ_F32), 40, 32, 36);
    E(a, OP(B_I32), 44, 40);
    E(a, OP(CALL), log, NONE, 1, 44);
    E(a, OP(CALL), log, NONE, 1, 16);
    E(a, OP(WAIT), 0);
    E(a, OP(CALL), log, NONE, 1, 16);
    E(a, OP(RET), NONE);
    gasm_end(a);

    /* nested(id): a wait, tick.again(), log(id); last(id): a wait, end.clock(), a wait, log(id) */
    gasm_function(a, "nested", "int32_t:", 32, &zero, 4, id_and_seconds, 1, 0);
    E(a, OP(WAIT), 0);
    E(a, OP(CALL), again, NONE, 0);
    E(a, OP(CALL), log, NONE, 1, 16);
    E(a, OP(RET), NONE);
    gasm_end(a);
    gasm_function(a, "last", "int32_t:", 32, &zero, 4, id_and_seconds, 1, 0);
    E(a, OP(WAIT), 0);
    E(a, OP(CALL), end_of_clock, NONE, 0);
    E(a, OP(WAIT), 0);
    E(a, OP(CALL), log, NONE, 1, 16);
    E(a, OP(RET), NONE);
    gasm_end(a);

    /* on_named(label): wait for the next one, log(its id) */
    uint32_t handler = gasm_function(a, "on_named", "label:", 80, NULL, 0, (gasm_slot[]){{16, sizeof(label)}}, 1, 0);
    a->fns[handler].flags = FX_GRAPH_FUNCTION_HANDLER;
    a->fns[handler].event = named_event;
    E(a, OP(HEAR), named_event, NONE, 0, 48);
    E(a, OP(NEG_I32), 48, 48);
    E(a, OP(CALL), log, NONE, 1, 48);
    E(a, OP(RET), NONE);
    gasm_end(a);
    return gasm_image(a, len);
}

static void start(fx_graph_instance *inst, const char *name, int32_t id, float seconds) {
    OK(call(inst, name, (void *[]){&id, &seconds}, NULL));
}

static fx_graph_instance *instance(uint64_t self, fx_graph_clock *clock) {
    fx_graph_instance *inst = NULL;
    OK(fx_graph_instance_create(rt, door, self, clock, &inst));
    return inst;
}

static bool note_is(fx_graph_instance *inst, const char *want) {
    fx_reflect_value v;
    FX_REQUIRE(fx_graph_instance_variable(inst, S("note"), &v));
    fx_reflect_str s = *(fx_reflect_str *)v.ptr;
    return s.len == strlen(want) && !memcmp(s.ptr ? s.ptr : "", want, s.len);
}

static float amount_of(fx_graph_instance *inst) {
    fx_reflect_value v;
    FX_REQUIRE(fx_graph_instance_variable(inst, S("amount"), &v));
    return *(float *)v.ptr;
}

/* The last thing said of the graph: where, and what. */
static bool said(uint32_t line, const char *words) {
    size_t count = fx_scripting_host_diagnostic_count(host, door);
    const fx_scripting_diagnostic *d = count ? fx_scripting_host_diagnostic_at(host, door, count - 1) : NULL;
    bool is = d && d->line == line && d->message.len == strlen(words) && !memcmp(d->message.ptr, words, d->message.len);
    if (!is) printf("  said %u \"%.*s\"\n", d ? (unsigned)d->line : 0, d ? (int)d->message.len : 0, d ? d->message.ptr : "");
    return is;
}

/* ------------------------------------------------------------------ the tests */

static size_t tick(fx_graph_clock *clock, double seconds) { return fx_graph_tick(rt, clock, seconds, NULL, NULL); }

/* Two worlds: each its own time, and one that is gone. */
static void test_clocks(void) {
    fx_graph_clock *first, *second;
    OK(fx_graph_clock_create(rt, &first));
    OK(fx_graph_clock_create(rt, &second));
    fx_graph_instance *a = instance(1, first), *b = instance(2, second), *own = instance(3, NULL);
    start(a, "timed", 1, 1);
    start(b, "timed", 2, 1);
    start(own, "timed", 3, 1);
    FX_CHECK(fx_graph_waiting(rt) == 3);
    FX_CHECK(tick(first, 0.6) == 0 && tick(second, 0.6) == 0 && tick(second, 0.6) == 1 && LOGGED(2));
    FX_CHECK(tick(first, 0.6) == 1 && LOGGED(1) && tick(NULL, 0.9) == 0 && tick(NULL, 0.2) == 1 && LOGGED(3));

    /* In the order they began, whichever is over first; those not over stand. */
    start(a, "timed", 1, 0.3f);
    start(a, "timed", 2, 5);
    start(b, "timed", 9, 0);
    start(a, "timed", 3, 0.1f);
    start(a, "timed", 4, NAN);
    FX_CHECK(tick(first, 0.4) == 3 && LOGGED(1, 3, 4));
    /* No time, or none that is a number, is still a tick. */
    start(a, "timed", 5, -1);
    FX_CHECK(tick(first, -7) == 1 && tick(first, NAN) == 0 && LOGGED(5));

    /* A clock gone: its waits end, and its instances are on the runtime's own. */
    fx_graph_clock_destroy(first);
    FX_CHECK(fx_graph_waiting(rt) == 1 && tick(NULL, 100) == 0);
    start(a, "timed", 6, 1);
    FX_CHECK(tick(NULL, 1) == 1 && tick(second, 0) == 1 && LOGGED(6, 9));

    /* The one that is being ticked, by a call it let go on. */
    ticked = second;
    start(b, "last", 7, 0);
    start(b, "timed", 8, 0);
    FX_CHECK(tick(second, 1) == 1 && log_count == 0);
    FX_CHECK(fx_graph_waiting(rt) == 1 && tick(NULL, 0) == 1 && LOGGED(7));

    fx_graph_instance_destroy(a);
    fx_graph_instance_destroy(b);
    fx_graph_instance_destroy(own);
}

/* A wait of nought is a tick, one at a time; and what began before the
 * frame's tick is passed over by it, when the host says frames. */
static void test_frames(void) {
    fx_graph_instance *a = instance(1, NULL);
    start(a, "frames", 1, 0);
    for (int i = 0; i < 3; i++) FX_CHECK(tick(NULL, 0.1) == 1 && LOGGED(1));
    fx_graph_instance_destroy(a);

    fx_graph_clock *clock;
    OK(fx_graph_clock_create(rt, &clock));
    a = instance(1, clock);
    fx_graph_begin_frame(rt, clock);
    start(a, "timed", 1, 0);
    start(a, "timed", 2, 0.1f);
    FX_CHECK(tick(clock, 0.1) == 0);
    start(a, "timed", 3, 0);
    fx_graph_begin_frame(rt, clock);
    start(a, "timed", 4, 0);
    FX_CHECK(tick(clock, 0.11) == 3 && LOGGED(1, 2, 3));
    /* No more frames said: each tick counts all. */
    FX_CHECK(tick(clock, 0) == 1 && LOGGED(4));

    /* Ticked from a call its own tick lets go on. */
    ticked = clock;
    start(a, "nested", 5, 0);
    start(a, "timed", 6, 0);
    FX_CHECK(tick(clock, 0) == 2 && LOGGED(5, 6));
    fx_graph_clock_destroy(clock);
    fx_graph_instance_destroy(a);
}

static void tag_says(void *context, fx_graph_asked *asked, size_t count) {
    *(int *)context += (int)count;
    for (size_t i = 0; i < count; i++) asked[i].may_run = !asked[i].tag || *(bool *)asked[i].tag;
}

/* Switched off, a wait stands still: its time does not pass, and what came waits. */
static void test_standing_still(void) {
    fx_graph_instance *a = instance(1, NULL), *b = instance(2, NULL);
    bool runs = true;
    int asked = 0;
    fx_graph_instance_set_tag(a, &runs);
#define TICK(seconds) fx_graph_tick(rt, NULL, seconds, tag_says, &asked)
    start(a, "timed", 1, 1);
    start(b, "timed", 2, 1);
    FX_CHECK(TICK(0.5) == 0 && asked == 2);
    runs = false;
    FX_CHECK(TICK(10) == 1 && LOGGED(2) && TICK(10) == 0);
    runs = true;
    FX_CHECK(TICK(0.4) == 0 && TICK(0.2) == 1 && LOGGED(1));

    start(a, "hearing", 3, 1);
    runs = false;
    float three = 3;
    fx_scripting_emit(events, hit, &three);
    FX_CHECK(TICK(10) == 0);
    runs = true;
    FX_CHECK(TICK(10) == 1 && LOGGED(3) && amount_of(a) == 3);
    fx_graph_instance_destroy(a);
    fx_graph_instance_destroy(b);
}

static void test_events(void) {
    fx_graph_instance *a = instance(1, NULL), *b = instance(2, NULL);
    float x = 1.5f, y = 9;
    /* It came, and what it carried; the first counts, and a wait begun later has missed it. */
    start(a, "hearing", 1, 1);
    fx_scripting_emit(events, hit, &x);
    fx_scripting_emit(events, hit, &y);
    start(a, "hearing", 2, 1);
    FX_CHECK(tick(NULL, 5) == 2 && LOGGED(1, -2) && amount_of(a) == 0);
    start(a, "hearing", 1, 1);
    FX_CHECK(tick(NULL, 0.5) == 0);
    fx_scripting_emit(events, hit, &x);
    FX_CHECK(tick(NULL, 0) == 1 && LOGGED(1) && amount_of(a) == 1.5f);

    /* One instance's own message. */
    start(a, "hearing", 3, 1);
    start(b, "hearing", 4, 1);
    FX_CHECK(fx_graph_instance_hear(b, named, NULL) == 0 && fx_graph_instance_hear(b, hit, &x) == 1);
    FX_CHECK(tick(NULL, 0) == 1 && LOGGED(4) && tick(NULL, 1) == 1 && LOGGED(-3));

    /* As long as it takes, with text that is gone when it goes on; and the
     * handler that begins to wait for the next one does not hear this one. */
    start(a, "told", 0, 0);
    char room[8] = "first";
    label l = {6, {room, 5}};
    FX_CHECK(tick(NULL, 1e9) == 0);
    fx_scripting_emit(events, named, &l);
    memset(room, 'x', sizeof room);
    FX_CHECK(fx_graph_waiting(rt) == 3 && tick(NULL, 0) == 1 && LOGGED(6) && note_is(a, "first"));
    l = (label){7, {NULL, 0}};
    fx_graph_instance_destroy(b);
    fx_scripting_emit(events, named, &l);
    FX_CHECK(tick(NULL, 0) == 1 && LOGGED(-7));

    /* Which events the code waits for: two of its imports, and no function. */
    uint32_t heard = 0;
    const fx_graph_header *image = fx_graph_module_image(rt, door);
    for (uint32_t i = 0; i < image->imports.count + 2; i++) heard += fx_graph_module_hears(rt, door, i);
    FX_CHECK(heard == 2);
    fx_graph_instance_destroy(a);
}

static void test_functions(void) {
    fx_graph_instance *a = instance(1, NULL);
    other_instance = instance(2, NULL);
    /* Done later: at the tick after, and once. */
    done = LATER;
    start(a, "loading", 1, 0);
    uint64_t one = last_number;
    start(a, "loading", 2, 0);
    uint64_t two = last_number;
    FX_CHECK(one && two && one != two && tick(NULL, 1e9) == 0);
    char room[8] = "second";
    fx_reflect_str s = {room, 6};
    FX_CHECK(fx_graph_finish(rt, two, &s) && !fx_graph_finish(rt, two, &s) && !fx_graph_fail(rt, two, S("late")));
    memset(room, 'x', sizeof room);
    FX_CHECK(log_count == 0 && tick(NULL, 0) == 1 && LOGGED(2) && note_is(a, "second"));
    FX_CHECK(fx_graph_finish(rt, one, NULL) && tick(NULL, 0) == 1 && LOGGED(1) && note_is(a, ""));
    FX_CHECK(!fx_graph_finish(rt, 0, NULL) && !fx_graph_finish(rt, 12345, NULL) && !fx_graph_later(rt));

    /* The place of one that is done is used again: by another number, which the old one is not. */
    start(a, "loading", 1, 0);
    one = last_number;
    FX_CHECK(fx_graph_finish(rt, one, NULL) && tick(NULL, 0) == 1 && LOGGED(1));
    start(a, "loading", 2, 0);
    two = last_number;
    FX_CHECK((uint32_t)one == (uint32_t)two && one != two && !fx_graph_finish(rt, one, NULL) && !fx_graph_fail(rt, one, S("late")));
    FX_CHECK(tick(NULL, 0) == 0 && fx_graph_waiting(rt) == 1 && fx_graph_finish(rt, two, &s) && tick(NULL, 0) == 1 && LOGGED(2));

    /* However much time passes, it is not done by that. */
    start(a, "loading", 3, 0);
    start(a, "told", 0, 0);
    start(a, "timed", 4, 1e30f);
    start(a, "hearing", 5, 1e30f);
    FX_CHECK(tick(NULL, INFINITY) == 2 && LOGGED(4, -5) && tick(NULL, INFINITY) == 0 && tick(NULL, INFINITY) == 0 && fx_graph_waiting(rt) == 2);
    const label came = {6, {"it", 2}};
    FX_CHECK(fx_graph_finish(rt, last_number, NULL) && fx_graph_instance_hear(a, named, &came) == 1 && tick(NULL, 0) == 2 && LOGGED(3, 6));

    /* Done when it returns, in either way: the graph goes on at once. */
    done = AT_ONCE;
    start(a, "loading", 3, 0);
    FX_CHECK(LOGGED(3) && note_is(a, "file 3"));
    done = BEFORE_IT_RETURNS;
    start(a, "loading", 4, 0);
    FX_CHECK(LOGGED(4) && note_is(a, "file 4") && fx_graph_waiting(rt) == 0);

    /* It fails, before and after: an error at the node that called it. */
    fx_scripting_error e;
    int32_t id = 5;
    done = FAILS_BEFORE_IT_RETURNS;
    FX_CHECK(call(a, "loading", (void *[]){&id}, NULL) == FX_SCRIPTING_RAISED && fx_scripting_take_error(&e) && e.line == 11 && e.code == FX_GRAPH_ERROR_FAILED);
    done = RAISES;
    FX_CHECK(call(a, "loading", (void *[]){&id}, NULL) == FX_SCRIPTING_RAISED && fx_scripting_take_error(&e) && e.line == 11 && e.code == 7);
    done = LATER;
    start(a, "loading", 6, 0);
    FX_CHECK(fx_graph_fail(rt, last_number, S("the disk is gone")) && said(11, "the disk is gone") && fx_graph_waiting(rt) == 0);

    /* A number is meant for the call it was asked in, not for a graph run inside of it. */
    done = ASKS_IN_ANOTHER;
    start(a, "loading", 7, 0);
    FX_CHECK(fx_graph_waiting(rt) == 1 && fx_graph_finish(rt, last_number, NULL) && tick(NULL, 0) == 1 && LOGGED(7));
    done = LATER;
    float x;
    FX_CHECK(call(a, "hasty", NULL, &x) == FX_SCRIPTING_RAISED && fx_scripting_take_error(&e) && e.code == 8);

    /* One that gives nothing; and a number of a call that is gone. */
    start(a, "pause", 0, 0);
    FX_CHECK(fx_graph_finish(rt, last_number, NULL) && tick(NULL, 0) == 1 && LOGGED(5));
    start(a, "pause", 0, 0);
    fx_graph_instance_destroy(a);
    FX_CHECK(!fx_graph_finish(rt, last_number, NULL) && fx_graph_waiting(rt) == 0);
    fx_graph_instance_destroy(other_instance);
}

/* How a call that waited ended, and with what. */
typedef struct ending {
    int count;
    fx_graph_outcome how;
    float result;
} ending;

static void note_ending(void *context, fx_graph_outcome how, const void *result) {
    ending *e = context;
    e->count++;
    e->how = how;
    e->result = result ? *(const float *)result : -1;
}

static fx_scripting_entry entry_of(const char *name) {
    fx_scripting_entry e;
    OK(fx_scripting_host_entry(host, door, name, strlen(name), &e));
    return e;
}

static void test_calls_from_outside(void) {
    fx_graph_instance *a = instance(1, NULL);
    ending e = {0};
    float x = 7;
    fx_scripting_entry twice = entry_of("double"), broken = entry_of("broken");
    /* Through a wait for a function and one for time, to its result. What waits gives nothing at once. */
    done = LATER;
    FX_CHECK(fx_graph_call(a, &twice, NULL, &x, note_ending, &e) == FX_GRAPH_WAITS && x == 0 && e.count == 0);
    float four = 4;
    FX_CHECK(fx_graph_finish(rt, last_number, &four) && tick(NULL, 0) == 1 && e.count == 0 && tick(NULL, 2) == 1);
    FX_CHECK(e.count == 1 && e.how == FX_GRAPH_RETURNED && e.result == 8);
    x = 7;
    OK(call(a, "number", NULL, &x));
    FX_CHECK(x == 0 && fx_graph_finish(rt, last_number, &four) && tick(NULL, 0) == 1 && e.count == 1);

    /* An error after the wait, said at its node. */
    FX_CHECK(fx_graph_call(a, &broken, NULL, NULL, note_ending, &e) == FX_GRAPH_WAITS && tick(NULL, 0) == 1);
    FX_CHECK(e.count == 2 && e.how == FX_GRAPH_RAISED && said(21, "division by zero"));
    done = LATER;
    fx_graph_call(a, &twice, NULL, &x, note_ending, &e);
    fx_graph_fail(rt, last_number, S("no"));
    FX_CHECK(e.count == 3 && e.how == FX_GRAPH_RAISED);

    /* Not begun at all. */
    fx_scripting_error error;
    fx_scripting_entry none = {0};
    FX_CHECK(fx_graph_call(a, &none, NULL, NULL, note_ending, &e) == FX_GRAPH_RAISED && fx_scripting_take_error(&error) && e.count == 3);

    /* Its instance goes. */
    fx_graph_call(a, &twice, NULL, &x, note_ending, &e);
    fx_graph_instance_destroy(a);
    FX_CHECK(e.count == 4 && e.how == FX_GRAPH_CANCELLED && fx_graph_waiting(rt) == 0);

    /* Its code is changed: told, and said how many. */
    a = instance(1, NULL);
    fx_graph_call(a, &twice, NULL, &x, note_ending, &e);
    start(a, "timed", 1, 0);
    size_t len;
    void *image = door_graph(&len);
    OK(fx_scripting_host_reload(host, door, image, len));
    FX_CHECK(e.count == 5 && e.how == FX_GRAPH_CANCELLED && fx_graph_waiting(rt) == 0 && said(0, "a reload ended 2 waiting calls") && fx_graph_cut(rt, door) == 2);
    start(a, "timed", 2, 0);
    FX_CHECK(tick(NULL, 0) == 1 && LOGGED(2));
    OK(fx_scripting_host_reload(host, door, image, len));
    FX_CHECK(fx_scripting_host_diagnostic_count(host, door) == 0 && fx_graph_cut(rt, door) == 0 && fx_graph_cut(rt, 0) == 0);
    free(image);
    fx_graph_instance_destroy(a);
}

/* Many are asked for at once, and still a call that goes on decides for those
 * behind it: one it switches off stands still in that very tick. */
static void test_switched_off_meanwhile(void) {
    fx_graph_instance *sleeper = instance(1, NULL), *a = instance(2, NULL), *b = instance(3, NULL), *c = instance(4, NULL);
    bool runs = true;
    int asked = 0;
    fx_graph_instance_set_tag(b, &runs);
    for (int32_t i = 0; i < 200; i++) start(sleeper, "timed", 100 + i, 1000);
    start(a, "timed", 1, 1);
    start(b, "timed", 2, 1);
    start(c, "timed", 3, 1);
    FX_CHECK(TICK(0.5) == 0 && asked == 203);
    to_switch_off = &runs;
    FX_CHECK(TICK(0.6) == 2 && LOGGED(1, 3));
    runs = true;
    FX_CHECK(TICK(0.4) == 0 && TICK(0.2) == 1 && LOGGED(2));
    /* A tag given while calls wait counts for all of them. */
    bool never = false;
    start(a, "timed", 1, 0);
    start(c, "timed", 3, 0);
    start(a, "timed", 2, 0);
    fx_graph_instance_set_tag(a, &never);
    FX_CHECK(TICK(0) == 1 && LOGGED(3));
    fx_graph_instance_set_tag(a, NULL);
    FX_CHECK(TICK(0) == 2 && LOGGED(1, 2));
    /* The same with one that is gone. */
    start(a, "timed", 1, 0);
    start(b, "timed", 2, 0);
    fx_graph_instance_destroy(b);
    FX_CHECK(TICK(0) == 1 && LOGGED(1));
    fx_graph_instance_destroy(sleeper);
    fx_graph_instance_destroy(a);
    fx_graph_instance_destroy(c);
    FX_CHECK(fx_graph_waiting(rt) == 0);
}

/* A graph destroys the instance it runs on: it runs to its end, or to where it would wait. */
static void test_ending_itself(void) {
    by_self[1] = instance(1, NULL);
    start(by_self[1], "doomed", 1, 0);
    FX_CHECK(!by_self[1] && LOGGED(1, 1) && fx_graph_waiting(rt) == 0 && tick(NULL, 1) == 0);
    by_self[2] = instance(2, NULL);
    ending e = {0};
    int32_t id = 2;
    fx_scripting_entry doomed = entry_of("doomed");
    FX_CHECK(fx_graph_call(by_self[2], &doomed, (void *[]){&id}, NULL, note_ending, &e) == FX_GRAPH_CANCELLED && e.count == 0 && LOGGED(1, 2));
}

/* ------------------------------------------------------------------ at random */

static uint32_t seed = 1;
static uint32_t random_below(uint32_t n) {
    seed = seed * 1664525u + 1013904223u;
    return (seed >> 8) % n;
}

#define CLOCKS 3
#define INSTANCES 24
#define MOST_WAITS 4096

/* What must come: the waits in the order they began. */
typedef struct expected {
    int32_t id;
    int instance;
    double seconds;
    bool hears, came, begun_now;
    uint64_t number;
} expected;

static expected waits[MOST_WAITS];
static uint32_t wait_count;

static void forget(uint32_t at) { memmove(&waits[at], &waits[at + 1], (--wait_count - at) * sizeof *waits); }

static void test_at_random(void) {
    fx_graph_clock *clocks[CLOCKS] = {NULL};
    for (int i = 1; i < CLOCKS; i++) OK(fx_graph_clock_create(rt, &clocks[i]));
    fx_graph_instance *insts[INSTANCES] = {0};
    bool runs[INSTANCES];
    int32_t next_id = 1;
    uint32_t went_on = 0;
    done = LATER;
    for (int step = 0; step < 60000; step++) {
        int i = (int)random_below(INSTANCES);
        const int clock = i % CLOCKS;
        if (!insts[i]) {
            insts[i] = instance((uint64_t)i, clocks[clock]);
            runs[i] = true;
            fx_graph_instance_set_tag(insts[i], &runs[i]);
        }
        uint32_t what = random_below(100);
        if (what < 45 && wait_count < MOST_WAITS / 2) {
            float seconds = (float)random_below(64) / 16;
            expected w = {next_id++, i, seconds, false, false, true, 0};
            uint32_t kind = random_below(4);
            if (kind == 0) w.hears = true;
            start(insts[i], kind == 0 ? "hearing" : kind == 1 ? "loading" : "timed", w.id, seconds);
            if (kind == 1) w.number = last_number, w.seconds = INFINITY;
            waits[wait_count++] = w;
        } else if (what < 55) {
            runs[i] = !runs[i];
        } else if (what < 60) {
            fx_graph_instance_destroy(insts[i]);
            insts[i] = NULL;
            for (uint32_t k = wait_count; k--;)
                if (waits[k].instance == i) forget(k);
        } else if (what < 66) {
            float x = 1;
            size_t heard = 0;
            for (uint32_t k = 0; k < wait_count; k++)
                if (waits[k].instance == i && waits[k].hears && !waits[k].came) waits[k].came = true, heard++;
            FX_REQUIRE(fx_graph_instance_hear(insts[i], hit, &x) == heard);
        } else if (what < 80 && wait_count) {
            uint32_t k = random_below(wait_count);
            if (!waits[k].number) continue;
            if (random_below(5)) {
                FX_REQUIRE(fx_graph_finish(rt, waits[k].number, NULL));
                waits[k].came = true;
                waits[k].number = 0;
            } else {
                FX_REQUIRE(fx_graph_fail(rt, waits[k].number, S("failed")));
                forget(k);
            }
        } else if (what >= 80) {
            int32_t want[MOST_WAITS];
            uint32_t count = 0;
            const bool frames = random_below(2);
            double seconds = (double)random_below(32) / 16;
            if (frames) fx_graph_begin_frame(rt, clocks[clock]);
            for (uint32_t k = 0; k < wait_count;) {
                expected *w = &waits[k];
                bool mine = w->instance % CLOCKS == clock && runs[w->instance];
                if (!mine || (!w->came && w->seconds > 0 && (w->seconds -= seconds) > 0)) {
                    k++;
                    continue;
                }
                want[count++] = w->hears && !w->came ? -w->id : w->id;
                forget(k);
            }
            log_count = 0;
            int asked = 0;
            FX_REQUIRE(fx_graph_tick(rt, clocks[clock], seconds, tag_says, &asked) == count && log_count == count);
            FX_REQUIRE(!memcmp(logged, want, count * sizeof *want));
            went_on += count;
        }
        FX_REQUIRE(fx_graph_waiting(rt) == wait_count);
    }
    FX_CHECK(went_on > 5000);
    for (int i = 0; i < INSTANCES; i++) fx_graph_instance_destroy(insts[i]);
    FX_CHECK(fx_graph_waiting(rt) == 0);
    wait_count = log_count = 0;
    /* The clocks go with the runtime. */
}

/* HEAR and AWAIT are checked as the rest. */
static void test_refused(void) {
    static const struct {
        uint32_t code[8];
        uint32_t size;
    } bad[] = {
        {{OP(HEAR), 0, NONE, 0, NONE, OP(RET), NONE}, 7},  /* a function */
        {{OP(HEAR), 1, 2, 0, NONE, OP(RET), NONE}, 7},     /* seconds out of place */
        {{OP(HEAR), 1, NONE, 16, NONE, OP(RET), NONE}, 7}, /* came past the frame */
        {{OP(HEAR), 1, NONE, 0, 13, OP(RET), NONE}, 7},    /* its payload too */
        {{OP(AWAIT), 1, NONE, 0, OP(RET), NONE}, 6},       /* an event */
        {{OP(AWAIT), 0, NONE, 0, OP(RET), NONE}, 6},       /* a result nowhere */
        {{OP(AWAIT), 0, 0, 1, 0, OP(RET), NONE}, 7},       /* too many arguments */
    };
    for (size_t i = 0; i < sizeof bad / sizeof *bad; i++) {
        static gasm g;
        memset(&g, 0, sizeof g);
        gasm_import(&g, FX_GRAPH_IMPORT_FUNCTION, "load.number", ":float");
        gasm_import(&g, FX_GRAPH_IMPORT_EVENT, "hit", "float");
        gasm_function(&g, "f", ":", 16, NULL, 0, NULL, 0, 0);
        gasm_emit(&g, bad[i].code, bad[i].size);
        gasm_end(&g);
        size_t len;
        void *image = gasm_image(&g, &len);
        fx_scripting_module m;
        FX_CHECK(fx_scripting_host_load(host, S("res://bad.fxgb"), image, len, &m) == FX_SCRIPTING_LOAD_FAILED);
        fx_scripting_host_unload(host, m);
        free(image);
    }
}

int main(void) {
    FX_REQUIRE(fx_reflect_registry_create(&types) == FX_REFLECT_OK);
    FX_REQUIRE(fx_reflect_registry_add_c_types(types) == FX_REFLECT_OK);
    const fx_reflect_type *f32 = fx_reflect_registry_find(types, S("float")), *i32 = fx_reflect_registry_find(types, S("int32_t"));
    const fx_reflect_type *u64 = fx_reflect_registry_find(types, S("uint64_t")), *text, *label_type;
    FX_REQUIRE(fx_reflect_registry_define_string(types, "text", sizeof(fx_reflect_str), _Alignof(fx_reflect_str), NULL, &text) == FX_REFLECT_OK);
    fx_reflect_field_desc fields[] = {{.name = "id", .type = i32, .offset = offsetof(label, id)},
                                      {.name = "name", .type = text, .offset = offsetof(label, name)}};
    fx_reflect_record_desc label_desc = {.name = "label", .size = sizeof(label), .alignment = _Alignof(label), .fields = fields, .field_count = 2};
    FX_REQUIRE(fx_reflect_registry_define_record(types, &label_desc, &label_type) == FX_REFLECT_OK);
    OK(fx_scripting_api_create(types, &api));
    const fx_scripting_function_desc functions[] = {
        {.name = "log", .params = &i32, .param_count = 1, .invoke = log_it},
        {.name = "load.text", .params = &i32, .param_count = 1, .result = text, .invoke = load_text},
        {.name = "load.number", .result = f32, .invoke = load_number},
        {.name = "load.nothing", .invoke = load_nothing},
        {.name = "end", .params = &u64, .param_count = 1, .invoke = end_instance},
        {.name = "swap", .invoke = swap_module},
        {.name = "tick.again", .invoke = tick_again},
        {.name = "end.clock", .invoke = end_clock},
    };
    for (size_t i = 0; i < sizeof functions / sizeof *functions; i++) OK(fx_scripting_api_add_function(api, &functions[i], NULL));
    OK(fx_scripting_api_add_event(api, &(fx_scripting_event_desc){.name = "hit", .payload = f32}, &hit));
    OK(fx_scripting_api_add_event(api, &(fx_scripting_event_desc){.name = "named", .payload = label_type}, &named));
    OK(fx_scripting_events_create(api, &events));
    OK(fx_scripting_host_create(api, events, &host));
    OK(fx_graph_runtime_create(host, NULL, &rt));
    size_t len;
    void *image = door_graph(&len);
    fx_scripting_status loaded = fx_scripting_host_load(host, S("res://door.fxgb"), image, len, &door);
    if (loaded != FX_SCRIPTING_OK) said(0, "");
    OK(loaded);
    free(image);

    test_clocks();
    test_frames();
    test_standing_still();
    test_switched_off_meanwhile();
    test_events();
    test_functions();
    test_calls_from_outside();
    test_ending_itself();
    test_refused();
    test_at_random();

    fx_scripting_host_destroy(host);
    fx_graph_runtime_destroy(rt);
    fx_scripting_events_destroy(events);
    fx_scripting_api_destroy(api);
    fx_reflect_registry_destroy(types);
    return fx_test_result("fluxion-graph waiting calls");
}
