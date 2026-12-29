/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/* Graphs run in the middle of others, from C: one that sets itself off, by an
 * event or through the engine; a function that takes time, settled by a
 * handler before it returned; a listener of the host's that raises; and code
 * that goes, while an entry to it is kept or in the middle of its own call. A
 * name after the program runs that test alone. */
#include "graph_asm.h"
#include "fluxion_test.h"

#include <stdio.h>
#include <string.h>

#define OK(call) FX_REQUIRE((call) == FX_SCRIPTING_OK)
#define S(s) s, sizeof(s) - 1

static fx_scripting_events *events;
static fx_scripting_host *host;
static fx_graph_runtime *rt;
static fx_scripting_module module;
static fx_graph_instance *on;

static void *graph(size_t *len);

/* ------------------------------------------------------------------ the engine */

static int32_t logged[64];
static uint32_t log_count;

static void log_it(void *context, void *const *args, void *result) {
    (void)context, (void)result;
    if (log_count < 64) logged[log_count] = *(int32_t *)args[0];
    log_count++;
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

static fx_scripting_entry entry_of(const char *name) {
    fx_scripting_entry e;
    OK(fx_scripting_host_entry(host, module, name, strlen(name), &e));
    return e;
}

static fx_graph_outcome call(const char *name, void *const *args, void *result) {
    fx_scripting_entry e = entry_of(name);
    return fx_graph_call(on, &e, args, result, NULL, NULL);
}

/* How deep it went: the graph's function that calls this called again. */
static uint32_t depth, most_depth, tries;
static uint32_t down_to;

static void again(void *context, void *const *args, void *result) {
    (void)context, (void)args, (void)result;
    if (++depth > most_depth) most_depth = depth;
    if (depth < down_to) call("down", NULL, NULL);
    depth--;
}

/* The same, twice, by a host that takes what is raised and goes on. */
static void again_quietly(void *context, void *const *args, void *result) {
    (void)context, (void)args, (void)result;
    fx_scripting_error e;
    for (int i = 0; i < 2 && tries < 100000; i++) {
        tries++;
        call("down_quietly", NULL, NULL);
        fx_scripting_take_error(&e);
    }
}

/* A function that takes time, which tells all that it began before it returns. */
static uint64_t number;
static bool fails;
/* Whether the graph that hears so waits itself for what settles it. */
static bool heard_late;

static void take(void *context, void *const *args, void *result) {
    (void)context, (void)args, (void)result;
    number = fx_graph_later(rt);
    /* Its lower half is a place, free again once its call has ended: here two at most are taken at once. */
    FX_CHECK(number && (uint32_t)number <= 2);
    const char *event = heard_late ? "taken.late" : "taken";
    fx_scripting_emit(events, fx_scripting_api_event(fx_scripting_host_api(host), event, strlen(event)), NULL);
    FX_CHECK(!fx_scripting_raised());
}

/* What a graph that hears so does: it ends it there and then. */
static void settle(void *context, void *const *args, void *result) {
    (void)context, (void)args, (void)result;
    char room[] = "done early", why[] = "the disk is gone";
    fx_reflect_str text = {room, sizeof room - 1};
    FX_CHECK(fails ? fx_graph_fail(rt, number, why, sizeof why - 1) : fx_graph_finish(rt, number, &text));
    FX_CHECK(!fx_graph_fail(rt, number, S("twice")) && !fx_graph_finish(rt, number, &text));
    memset(room, 'x', sizeof room);
    memset(why, 'x', sizeof why);
}

static void settle_late(void *context, void *const *args, void *result) {
    const uint64_t own = fx_graph_later(rt);
    settle(context, args, result);
    FX_CHECK(own != number && fx_graph_finish(rt, own, NULL));
}

static void angry(void *context, uint32_t event, const void *payload) {
    (void)context, (void)event, (void)payload;
    fx_scripting_raise(9, S("the host's own"));
}

/* What was freed is used again by something else. */
static void use_what_is_free(void) {
    static void *room[4096];
    for (int i = 0; i < 4096; i++) memset(room[i] = malloc((size_t)16 + (size_t)i), 0x7f, (size_t)16 + (size_t)i);
    for (int i = 0; i < 4096; i++) free(room[i]);
}

/* What the engine does to the graph that is in the middle of calling it. */
typedef enum change { NOTHING, RELOAD, UNLOAD, DESTROY_AND_UNLOAD, RELOAD_AND_RAISE } change;
static change next_change;

static void change_it(void) {
    const change now = next_change;
    next_change = NOTHING;
    if (now == NOTHING) return;
    if (now == RELOAD || now == RELOAD_AND_RAISE) {
        size_t len;
        void *image = graph(&len);
        OK(fx_scripting_host_reload(host, module, image, len));
        free(image);
    }
    if (now == DESTROY_AND_UNLOAD) fx_graph_instance_destroy(on), on = NULL;
    if (now == UNLOAD || now == DESTROY_AND_UNLOAD) fx_scripting_host_unload(host, module);
    use_what_is_free();
    if (now == RELOAD_AND_RAISE) fx_scripting_raise(9, S("the host's own"));
}

static void change_by_call(void *context, void *const *args, void *result) {
    (void)context, (void)args;
    change_it();
    *(fx_reflect_str *)result = (fx_reflect_str){"changed", 7};
}

static void change_late(void *context, void *const *args, void *result) {
    (void)context, (void)args, (void)result;
    number = fx_graph_later(rt);
    change_it();
}

static void change_by_event(void *context, uint32_t event, const void *payload) {
    (void)context, (void)event, (void)payload;
    change_it();
}

/* A component of every thing's, whose one field is a property. */
static int32_t speed = 1;
static void *get_motor(void *context, uint64_t thing) { return (void)context, (void)thing, &speed; }
static void *add_motor(void *context, uint64_t thing) { return change_it(), get_motor(context, thing); }
static bool remove_motor(void *context, uint64_t thing) { return (void)context, (void)thing, change_it(), true; }
static void get_speed(void *context, const void *object, void *out) { (void)context, *(int32_t *)out = *(const int32_t *)object, change_it(); }
static void set_speed(void *context, void *object, const void *in) { (void)context, *(int32_t *)object = *(const int32_t *)in, change_it(); }

static bool there(void *context, uint64_t thing) { return (void)context, (void)thing, change_it(), true; }
static void hear(void *context, const fx_graph_said *said) { (void)context, (void)said, change_it(); }
static void look(void *context, const fx_graph_mark *mark) { (void)context, (void)mark, change_it(); }

/* ------------------------------------------------------------------ the graph */

static uint32_t handler(gasm *a, const char *name, uint32_t event) {
    static const int32_t numbers[] = {1, 2, 3, 4, 5, 6, 7, 8};
    uint32_t f = gasm_function(a, name, ":", 64, numbers, sizeof numbers, NULL, 0, 0);
    if (event != NONE) a->fns[f].flags = FX_GRAPH_FUNCTION_HANDLER, a->fns[f].event = event;
    return f;
}
/* Where a number is in each frame. */
#define NUMBER(n) (((n) - 1) * 4u)
/* The ways a graph calls the engine. */
#define WAYS 10

static void *graph(size_t *len) {
    static gasm g;
    gasm *a = &g;
    memset(a, 0, sizeof *a);
    uint32_t note = a->nvar;
    gasm_variable(a, "note", "text", 16, NULL);
    uint32_t ping = gasm_import(a, FX_GRAPH_IMPORT_EVENT, "ping", ""), pong = gasm_import(a, FX_GRAPH_IMPORT_EVENT, "pong", "");
    uint32_t taken = gasm_import(a, FX_GRAPH_IMPORT_EVENT, "taken", ""), hit = gasm_import(a, FX_GRAPH_IMPORT_EVENT, "hit", "");
    uint32_t go = gasm_import(a, FX_GRAPH_IMPORT_EVENT, "go", "");
    uint32_t log = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "log", "int32_t:"), again_ = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "again", ":");
    uint32_t quietly = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "again.quietly", ":"), take_ = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "take", ":text");
    uint32_t settle_ = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "settle", ":"), change_ = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "change", ":text");
    uint32_t late = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "change.late", ":"), taken_late = gasm_import(a, FX_GRAPH_IMPORT_EVENT, "taken.late", "");
    uint32_t settle_late_ = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "settle.late", ":");
    uint32_t motor = gasm_import(a, FX_GRAPH_IMPORT_COMPONENT, "Motor", ""), speed_ = gasm_import(a, FX_GRAPH_IMPORT_FIELD, "Motor", "speed:int32_t");
    uint32_t said = gasm_message(a, "Said", ":", 0);

    /* A handler of ping that sends ping, and one of pong that sends it twice. */
    handler(a, "on_ping", ping);
    gasm_line(a, 1);
    E(a, OP(EMIT), ping, NONE);
    E(a, OP(RET), NONE);
    gasm_end(a);
    handler(a, "on_pong", pong);
    gasm_line(a, 2);
    E(a, OP(EMIT), pong, NONE);
    E(a, OP(EMIT), pong, NONE);
    E(a, OP(RET), NONE);
    gasm_end(a);

    handler(a, "down", NONE);
    gasm_line(a, 3);
    E(a, OP(CALL), again_, NONE, 0);
    E(a, OP(RET), NONE);
    gasm_end(a);
    handler(a, "down_quietly", NONE);
    E(a, OP(CALL), quietly, NONE, 0);
    E(a, OP(RET), NONE);
    gasm_end(a);

    /* note = take(), log(2); and who hears that it began: settle(), log(3) */
    handler(a, "taking", NONE);
    gasm_line(a, 11);
    E(a, OP(AWAIT), take_, 32, 0);
    E(a, OP(OUT_TEXT), note, 32);
    E(a, OP(CALL), log, NONE, 1, NUMBER(2));
    E(a, OP(RET), NONE);
    gasm_end(a);
    handler(a, "on_taken", taken);
    gasm_line(a, 21);
    E(a, OP(CALL), settle_, NONE, 0);
    E(a, OP(CALL), log, NONE, 1, NUMBER(3));
    E(a, OP(RET), NONE);
    gasm_end(a);
    handler(a, "on_taken_late", taken_late);
    E(a, OP(AWAIT), settle_late_, NONE, 0);
    E(a, OP(CALL), log, NONE, 1, NUMBER(3));
    E(a, OP(RET), NONE);
    gasm_end(a);

    /* hit sent, log(4); and heard: log(5) */
    handler(a, "relay", NONE);
    gasm_line(a, 31);
    E(a, OP(EMIT), hit, NONE);
    E(a, OP(CALL), log, NONE, 1, NUMBER(4));
    E(a, OP(RET), NONE);
    gasm_end(a);
    handler(a, "on_hit", hit);
    E(a, OP(CALL), log, NONE, 1, NUMBER(5));
    E(a, OP(RET), NONE);
    gasm_end(a);

    handler(a, "six", NONE);
    E(a, OP(CALL), log, NONE, 1, NUMBER(6));
    E(a, OP(RET), NONE);
    gasm_end(a);

    /* log(7), the engine called in each way there is, log(8): it changes the graph meanwhile. */
    static const char *const names[WAYS] = {"by_call", "by_await", "by_event", "by_getting", "by_setting",
                                            "by_adding", "by_removing", "by_there", "by_saying", "by_mark"};
    const uint32_t first = a->nfn;
    for (uint32_t way = 0; way < WAYS; way++) {
        handler(a, names[way], NONE);
        gasm_line(a, 41);
        E(a, OP(CALL), log, NONE, 1, NUMBER(7));
        switch (way) {
        case 0:
            E(a, OP(CALL), change_, 32, 0);
            E(a, OP(OUT_TEXT), note, 32);
            break;
        case 1: E(a, OP(AWAIT), late, NONE, 0); break;
        case 2: E(a, OP(EMIT), go, NONE); break;
        case 3: E(a, OP(GETF), speed_, NONE, 32); break;
        case 4: E(a, OP(SETF), speed_, NONE, 0); break;
        case 5: E(a, OP(ADDC), motor, NONE); break;
        case 6: E(a, OP(DROPC), motor, NONE); break;
        case 7: E(a, OP(THERE), 32, NONE); break;
        case 8: E(a, OP(SAY), said, 0); break;
        default: E(a, OP(MARK), FX_GRAPH_MARK_RAN, 41, 0, 0); break;
        }
        E(a, OP(CALL), log, NONE, 1, NUMBER(8));
        E(a, OP(RET), NONE);
        gasm_end(a);
    }
    /* The first of them further in, and after a wait. */
    handler(a, "further_in", NONE);
    E(a, OP(CALLG), first, NONE, 0);
    E(a, OP(CALL), log, NONE, 1, NUMBER(8));
    E(a, OP(RET), NONE);
    gasm_end(a);
    handler(a, "after_a_wait", NONE);
    E(a, OP(WAIT), 40);
    E(a, OP(CALLG), first, NONE, 0);
    E(a, OP(RET), NONE);
    gasm_end(a);
    return gasm_image(a, len);
}

static void load(void) {
    size_t len;
    void *image = graph(&len);
    OK(fx_scripting_host_load(host, S("res://nested.fxgb"), image, len, &module));
    free(image);
    OK(fx_graph_instance_create(rt, module, 1, NULL, &on));
}

static void send(const char *event) {
    fx_scripting_emit(events, fx_scripting_api_event(fx_scripting_host_api(host), event, strlen(event)), NULL);
}

/* All that is said of the graph since it was loaded: so often, the first where and by which code. */
static bool said_all(size_t times, uint32_t line, int32_t code) {
    size_t count = fx_scripting_host_diagnostic_count(host, module);
    const fx_scripting_diagnostic *d = count ? fx_scripting_host_diagnostic_at(host, module, 0) : NULL;
    const bool is = count == times && d->line == line && d->code == code;
    if (!is) printf("  said %u times: %u %d \"%.*s\"\n", (unsigned)count, d ? (unsigned)d->line : 0, d ? (int)d->code : 0, d ? (int)d->message.len : 0, d ? d->message.ptr : "");
    return is;
}

/* ------------------------------------------------------------------ the tests */

/* A graph that sets itself off raises, said once, and all is as before then. */
static void test_ping(void) {
    send("ping");
    FX_CHECK(!fx_scripting_raised() && said_all(1, 1, FX_GRAPH_ERROR_STACK));
    FX_CHECK(call("six", NULL, NULL) == FX_GRAPH_RETURNED && LOGGED(6));
}

/* One that does so twice each time ends as soon: not the whole tree of them is
 * run, and it is said for each of the first one's two. */
static void test_pong(void) {
    send("pong");
    FX_CHECK(!fx_scripting_raised() && said_all(2, 2, FX_GRAPH_ERROR_STACK));
}

/* Through the engine: as many runs in one another as the header says, and no more. */
static void test_depth(void) {
    depth = most_depth = 0;
    /* The first is in no other. */
    down_to = FX_GRAPH_MOST_NESTED + 1;
    FX_CHECK(call("down", NULL, NULL) == FX_GRAPH_RETURNED && most_depth == down_to);
    down_to++;
    fx_scripting_error e;
    FX_CHECK(call("down", NULL, NULL) == FX_GRAPH_RAISED && fx_scripting_take_error(&e) && e.code == FX_GRAPH_ERROR_STACK && e.line == 3);
    /* A host that swallows the error does not make it endless. */
    tries = 0;
    FX_CHECK(call("down_quietly", NULL, NULL) == FX_GRAPH_RETURNED && tries >= FX_GRAPH_MOST_NESTED && tries <= 4 * FX_GRAPH_MOST_NESTED + 2);
    most_depth = 0;
    down_to = FX_GRAPH_MOST_NESTED + 1;
    FX_CHECK(call("down", NULL, NULL) == FX_GRAPH_RETURNED && most_depth == down_to);
}

/* A function's end told by a graph that runs inside of it is the function's, not that graph's. */
static void test_settled_inside(void) {
    fx_scripting_error e;
    fx_reflect_value v;
    FX_REQUIRE(fx_graph_instance_set(on, S("note"), &(fx_reflect_str){NULL, 0}) == FX_SCRIPTING_OK);
    fails = true;
    FX_CHECK(call("taking", NULL, NULL) == FX_GRAPH_RAISED && fx_scripting_take_error(&e) && e.code == FX_GRAPH_ERROR_FAILED && e.line == 11 &&
             e.message.len == 16 && !memcmp(e.message.ptr, "the disk is gone", 16));
    FX_CHECK(LOGGED(3) && fx_graph_waiting(rt) == 0 && fx_scripting_host_diagnostic_count(host, module) == 0);
    for (int i = 0; i < 3; i++) FX_CHECK(call("taking", NULL, NULL) == FX_GRAPH_RAISED && fx_scripting_take_error(&e) && LOGGED(3));
    fails = false;
    FX_CHECK(call("taking", NULL, NULL) == FX_GRAPH_RETURNED && LOGGED(3, 2) && fx_graph_waiting(rt) == 0);
    FX_REQUIRE(fx_graph_instance_variable(on, S("note"), &v));
    const fx_reflect_str *note = v.ptr;
    FX_CHECK(note->len == 10 && !memcmp(note->ptr, "done early", 10));
}

/* And so when that graph waits itself just then, for the function that tells it. */
static void test_settled_by_another(void) {
    heard_late = true;
    test_settled_inside();
    heard_late = false;
}

/* What a listener of the host's raises is the sender's, and no graph's behind it. */
static void test_listener_raises(void) {
    fx_scripting_error e;
    FX_CHECK(call("relay", NULL, NULL) == FX_GRAPH_RAISED && fx_scripting_take_error(&e) && e.code == 9 && e.line == 31 && log_count == 0);
    send("hit");
    FX_CHECK(fx_scripting_take_error(&e) && e.code == 9 && log_count == 0);
    FX_CHECK(fx_scripting_host_diagnostic_count(host, module) == 0);
    log_count = 0;
}

/* An entry to code that went calls nothing. */
static void test_kept_entry(void) {
    const fx_scripting_entry six = entry_of("six");
    FX_CHECK(fx_graph_call(on, &six, NULL, NULL, NULL, NULL) == FX_GRAPH_RETURNED && LOGGED(6));
    size_t len;
    void *image = graph(&len);
    OK(fx_scripting_host_reload(host, module, image, len));
    free(image);
    use_what_is_free();
    fx_scripting_error e;
    FX_CHECK(fx_graph_call(on, &six, NULL, NULL, NULL, NULL) == FX_GRAPH_RAISED && fx_scripting_take_error(&e) && e.code == FX_GRAPH_ERROR_INSTANCE);
    six.call(six.context, on, NULL, NULL);
    FX_CHECK(fx_scripting_take_error(&e) && e.code == FX_GRAPH_ERROR_INSTANCE);
    const fx_scripting_entry newer = entry_of("six");
    FX_CHECK(fx_graph_call(on, &newer, NULL, NULL, NULL, NULL) == FX_GRAPH_RETURNED && LOGGED(6));
    fx_scripting_host_unload(host, module);
    use_what_is_free();
    FX_CHECK(fx_graph_call(on, &newer, NULL, NULL, NULL, NULL) == FX_GRAPH_RAISED && fx_scripting_take_error(&e) && log_count == 0);
    fx_graph_instance_destroy(on);
    load();
}

static uint32_t endings;
static fx_graph_outcome ended_how;
static void note_ending(void *context, fx_graph_outcome how, const void *result) { (void)context, (void)result, endings++, ended_how = how; }

/* The engine changes a graph in the middle of its call: the call ends there, for its variables lie elsewhere now. */
static void test_changed_inside(void) {
    static const char *const names[] = {"by_call", "by_await", "by_event", "by_getting", "by_setting", "by_adding",
                                        "by_removing", "by_there", "by_saying", "by_mark", "further_in"};
    uint32_t place = 0;
    for (uint32_t i = 0; i < sizeof names / sizeof *names; i++) {
        for (change how = RELOAD; how <= UNLOAD; how++) {
            fx_graph_instance_set_watched(on, true);
            number = 0;
            next_change = how;
            const fx_graph_outcome is = call(names[i], NULL, NULL);
            const bool right = is == FX_GRAPH_CANCELLED && LOGGED(7) && !fx_scripting_raised() && fx_graph_waiting(rt) == 0 && next_change == NOTHING;
            if (!right) printf("  %s, %s: %d\n", names[i], how == RELOAD ? "reloaded" : "unloaded", (int)is);
            FX_CHECK(right && !fx_graph_finish(rt, number, NULL));
            /* The number is free for another call: its lower half, the place, comes again. */
            FX_CHECK(!number || !place || (uint32_t)number == place);
            if (number) place = (uint32_t)number;
            fx_scripting_error e;
            fx_scripting_take_error(&e);
            if (how == UNLOAD) {
                FX_CHECK(!fx_graph_instance_memory(on));
                fx_graph_instance_destroy(on);
                load();
            }
            FX_CHECK(call("six", NULL, NULL) == FX_GRAPH_RETURNED && LOGGED(6));
        }
    }
    /* What was raised as well is told, at the node. */
    fx_scripting_error e;
    next_change = RELOAD_AND_RAISE;
    FX_CHECK(call("by_call", NULL, NULL) == FX_GRAPH_RAISED && fx_scripting_take_error(&e) && e.code == 9 && e.line == 41 && LOGGED(7));

    /* One that is destroyed as well runs on to its end, with what it had. */
    next_change = DESTROY_AND_UNLOAD;
    FX_CHECK(call("by_call", NULL, NULL) == FX_GRAPH_RETURNED && LOGGED(7, 8));
    use_what_is_free();
    FX_CHECK(fx_graph_tick(rt, NULL, 1, NULL, NULL) == 0);
    load();

    /* And one that waited, told to who called it. */
    const fx_scripting_entry waits = entry_of("after_a_wait");
    FX_CHECK(fx_graph_call(on, &waits, NULL, NULL, note_ending, NULL) == FX_GRAPH_WAITS);
    next_change = RELOAD;
    FX_CHECK(fx_graph_tick(rt, NULL, 1, NULL, NULL) == 1 && LOGGED(7) && endings == 1 && ended_how == FX_GRAPH_CANCELLED);
    FX_CHECK(fx_scripting_host_diagnostic_count(host, module) == 0);
}

int main(int argc, char **argv) {
    fx_reflect_registry *types;
    fx_scripting_api *api;
    FX_REQUIRE(fx_reflect_registry_create(&types) == FX_REFLECT_OK);
    FX_REQUIRE(fx_reflect_registry_add_c_types(types) == FX_REFLECT_OK);
    const fx_reflect_type *i32 = fx_reflect_registry_find(types, S("int32_t")), *text, *motor;
    FX_REQUIRE(fx_reflect_registry_define_string(types, "text", sizeof(fx_reflect_str), _Alignof(fx_reflect_str), NULL, &text) == FX_REFLECT_OK);
    fx_reflect_field_desc field = {.name = "speed", .type = i32, .get = get_speed, .set = set_speed};
    fx_reflect_record_desc motor_desc = {.name = "Motor", .size = 4, .alignment = 4, .fields = &field, .field_count = 1};
    FX_REQUIRE(fx_reflect_registry_define_record(types, &motor_desc, &motor) == FX_REFLECT_OK);
    OK(fx_scripting_api_create(types, &api));
    const fx_scripting_function_desc functions[] = {
        {.name = "log", .params = &i32, .param_count = 1, .invoke = log_it},
        {.name = "again", .invoke = again},
        {.name = "again.quietly", .invoke = again_quietly},
        {.name = "take", .result = text, .invoke = take},
        {.name = "settle", .invoke = settle},
        {.name = "settle.late", .invoke = settle_late},
        {.name = "change", .result = text, .invoke = change_by_call},
        {.name = "change.late", .invoke = change_late},
    };
    for (size_t i = 0; i < sizeof functions / sizeof *functions; i++) OK(fx_scripting_api_add_function(api, &functions[i], NULL));
    const fx_scripting_component_ops ops = {get_motor, add_motor, remove_motor};
    OK(fx_scripting_api_add_component(api, &(fx_scripting_component_desc){.name = "Motor", .type = motor, .ops = &ops}, NULL));
    static const char *const names[] = {"ping", "pong", "taken", "hit", "go", "taken.late"};
    uint32_t ids[6];
    for (int i = 0; i < 6; i++) OK(fx_scripting_api_add_event(api, &(fx_scripting_event_desc){.name = names[i]}, &ids[i]));
    OK(fx_scripting_events_create(api, &events));
    fx_scripting_subscription heard;
    OK(fx_scripting_subscribe(events, ids[3], angry, NULL, 0, &heard));
    OK(fx_scripting_subscribe(events, ids[4], change_by_event, NULL, 0, &heard));
    OK(fx_scripting_host_create(api, events, &host));
    OK(fx_graph_runtime_create(host, NULL, &rt));
    fx_graph_set_there(rt, there, NULL);
    fx_graph_set_said(rt, hear, NULL);
    fx_graph_set_watch(rt, look, NULL);

    static const struct {
        const char *name;
        void (*run)(void);
    } tests[] = {{"ping", test_ping}, {"pong", test_pong}, {"depth", test_depth}, {"settled", test_settled_inside},
                 {"settled_late", test_settled_by_another},
                 {"listener", test_listener_raises}, {"entry", test_kept_entry}, {"changed", test_changed_inside}};
    for (size_t i = 0; i < sizeof tests / sizeof *tests; i++) {
        if (argc > 1 && strcmp(argv[1], tests[i].name)) continue;
        load();
        tests[i].run();
        fx_graph_instance_destroy(on);
        fx_scripting_host_unload(host, module);
    }

    fx_scripting_host_destroy(host);
    fx_graph_runtime_destroy(rt);
    fx_scripting_events_destroy(events);
    fx_scripting_api_destroy(api);
    fx_reflect_registry_destroy(types);
    return fx_test_result("fluxion-graph runs in one another");
}
