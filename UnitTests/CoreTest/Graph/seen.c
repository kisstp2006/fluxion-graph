/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/* What is seen of instances without a call for each mark, from C: how often
 * each mark was come to, the last value of each socket with its text and what
 * was cut off, whose call it was; the watch told only at stops and at every
 * step; and all of it let go of in the middle of a call, by a reload and with
 * the instance. */
#include "graph_asm.h"
#include "fluxion_test.h"

#include <stdio.h>
#include <string.h>

#define OK(call) FX_REQUIRE((call) == FX_SCRIPTING_OK)
#define S(s) s, sizeof(s) - 1

typedef struct tag {
    int32_t id;
    fx_reflect_str name, note;
} tag;
typedef struct numbers {
    int32_t *items;
    size_t count, capacity;
} numbers;

static fx_reflect_registry *types;
static fx_scripting_api *api;
static fx_scripting_host *host;
static fx_graph_runtime *rt;
static fx_scripting_module module;
static fx_graph_instance *on, *other;
/* What the host knows the two by. */
static char on_tag, other_tag, another_tag;

/* ------------------------------------------------------------------ the host's memory */

/* The marks by their places in the code, and the sockets by theirs. */
enum { BEGINS, GOES, SUMMED, TAGGED, LISTED, INNER, MARKS };
enum { BY, SUM, NAME, TAG, LIST, SOCKETS };
enum { SHOW, TWICE, FUNCTIONS };

static uint32_t times[MARKS];
static fx_graph_seen_value values[SOCKETS];
static fx_graph_seen_function functions[FUNCTIONS];
static uint8_t stops[MARKS];
static _Alignas(16) uint8_t room[SOCKETS][64];
static fx_graph_seen seen;

static void clean(void) {
    memset(times, 0, sizeof times), memset(functions, 0, sizeof functions), memset(stops, 0, sizeof stops), memset(room, 0xcc, sizeof room);
    for (int i = 0; i < SOCKETS; i++) values[i] = (fx_graph_seen_value){.at = room[i], .room = sizeof room[i]};
    seen = (fx_graph_seen){.mark_count = MARKS, .socket_count = SOCKETS, .function_count = FUNCTIONS, .times = times, .values = values, .functions = functions, .stops = stops};
}

static bool times_are(uint32_t begins, uint32_t goes, uint32_t summed, uint32_t tagged, uint32_t listed, uint32_t inner) {
    const uint32_t want[] = {begins, goes, summed, tagged, listed, inner};
    const bool are = !memcmp(times, want, sizeof want);
    if (!are) printf("  times %u %u %u %u %u %u\n", (unsigned)times[0], (unsigned)times[1], (unsigned)times[2], (unsigned)times[3], (unsigned)times[4], (unsigned)times[5]);
    memset(times, 0, sizeof times);
    return are;
}

static bool is(fx_reflect_str s, const char *want) {
    const bool yes = s.len == strlen(want) && !memcmp(s.ptr, want, s.len);
    if (!yes) printf("  \"%.*s\" for \"%s\"\n", (int)s.len, s.ptr, want);
    return yes;
}

/* Whether a text lies in the room of its value, behind the value's own bytes. */
static bool lies_in(fx_reflect_str s, int socket, size_t size) {
    return (const uint8_t *)s.ptr >= room[socket] + size && (const uint8_t *)s.ptr + s.len <= room[socket] + values[socket].room;
}

/* ------------------------------------------------------------------ the engine */

static char named[128] = "door";
static int32_t some[] = {1, 2, 3};

static void get_tag(void *context, void *const *args, void *result) {
    (void)context, (void)args;
    *(tag *)result = (tag){7, {named, strlen(named)}, {"oak", 3}};
}

static void view_numbers(const void *list, void **items, size_t *count) { *items = ((const numbers *)list)->items, *count = ((const numbers *)list)->count; }

static void get_list(void *context, void *const *args, void *result) {
    (void)context, (void)args;
    *(numbers *)result = (numbers){some, 3, 3};
}

typedef enum deed { NOTHING, TAKE_OFF, TAKE_OFF_ALL, DESTROY, GIVE_ANOTHER, GIVE_THE_OTHER, SHOW_WITHIN } deed;
static deed next_deed;
static fx_graph_seen second;
static uint32_t second_times[MARKS];

static void show(fx_graph_instance *on_one, int32_t by, const char *name);

/* What the host does in the middle of a call. */
static void act(void) {
    const deed now = next_deed;
    next_deed = NOTHING;
    if (now == TAKE_OFF) FX_CHECK(fx_graph_instance_set_seen(on, NULL) == FX_SCRIPTING_OK);
    if (now == TAKE_OFF_ALL) fx_graph_seen_end(rt, &seen);
    if (now == DESTROY) {
        fx_graph_instance_destroy(on);
        /* It is there until its call is over, but nobody looks at it again. */
        FX_CHECK(fx_graph_instance_set_seen(on, &seen) == FX_SCRIPTING_NO_CODE);
        on = NULL;
    }
    if (now == GIVE_ANOTHER) {
        second = (fx_graph_seen){.mark_count = MARKS, .times = second_times};
        FX_CHECK(fx_graph_instance_set_seen(on, &second) == FX_SCRIPTING_OK);
    }
    if (now == GIVE_THE_OTHER) FX_CHECK(fx_graph_instance_set_seen(other, &seen) == FX_SCRIPTING_OK);
    if (now == SHOW_WITHIN) show(on, 3, "within");
    /* The memory is the host's again. */
    if (now == TAKE_OFF || now == TAKE_OFF_ALL || now == DESTROY) seen = (fx_graph_seen){.times = (uint32_t *)16, .values = (fx_graph_seen_value *)16};
}

static void act_in_a_call(void *context, void *const *args, void *result) { (void)context, (void)args, (void)result, act(); }

static char told[256];

static void tell(void *context, const fx_graph_mark *mark) {
    (void)context;
    const size_t at = strlen(told);
    snprintf(told + at, sizeof told - at, "%s%s%u", at ? " " : "", (const char *[]){"ran", "seen", "took"}[mark->kind], (unsigned)mark->number);
    act();
}

static bool was_told(const char *want) {
    const bool yes = !strcmp(told, want);
    if (!yes) printf("  told \"%s\"\n", told);
    told[0] = 0;
    return yes;
}

/* ------------------------------------------------------------------ the graph */

static void *graph(size_t *len) {
    static gasm g;
    gasm *a = &g;
    memset(a, 0, sizeof *a);
    const uint32_t get_tag_ = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "tag.get", ":Tag"), get_list_ = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "list.get", ":list<int32_t>");
    const uint32_t act_ = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "act", ":");
    /* show(by, name): twice(by), act, a tag and a list of the engine's */
    gasm_function(a, "show", "int32_t,text:", 112, NULL, 0, (gasm_slot[]){{0, 4}, {16, 16}}, 2, 0);
    gasm_line(a, 1);
    uint32_t by = gasm_socket(a, "by", "int32_t", 0);
    E(a, OP(MARK), FX_GRAPH_MARK_RAN, 1, by, 1);
    E(a, OP(MARK), FX_GRAPH_MARK_TOOK, 0, 0, 0);
    E(a, OP(CALLG), TWICE, 4, 1, 0);
    E(a, OP(CALL), act_, NONE, 0);
    uint32_t sum = gasm_socket(a, "sum", "int32_t", 4);
    gasm_socket(a, "name", "text", 16);
    E(a, OP(MARK), FX_GRAPH_MARK_SEEN, 2, sum, 2);
    E(a, OP(CALL), get_tag_, 32, 0);
    uint32_t tag_ = gasm_socket(a, "tag", "Tag", 32);
    E(a, OP(MARK), FX_GRAPH_MARK_RAN, 3, tag_, 1);
    E(a, OP(CALL), get_list_, 80, 0);
    uint32_t list = gasm_socket(a, "list", "list<int32_t>", 80);
    E(a, OP(MARK), FX_GRAPH_MARK_RAN, 4, list, 1);
    E(a, OP(RET), NONE);
    gasm_end(a);
    /* twice(n): 2 n, its mark behind those of show in the code */
    gasm_function(a, "twice", "int32_t:int32_t", 32, NULL, 0, (gasm_slot[]){{0, 4}}, 1, 4);
    E(a, OP(MARK), FX_GRAPH_MARK_RAN, 21, 0, 0);
    E(a, OP(ADD_I32), 4, 0, 0);
    E(a, OP(RET), 4);
    gasm_end(a);
    a->flags = FX_GRAPH_HAS_MARKS;
    return gasm_image(a, len);
}

static void show(fx_graph_instance *on_one, int32_t by, const char *name) {
    fx_scripting_entry e;
    OK(fx_scripting_host_entry(host, module, S("show"), &e));
    char mine[128];
    fx_reflect_str text = {strcpy(mine, name), strlen(name)};
    void *args[] = {&by, &text};
    e.call(e.context, on_one, args, NULL);
    FX_CHECK(!fx_scripting_raised());
    /* What a call was given is gone behind it. */
    memset(mine, 'x', sizeof mine);
}

static void setup(void) {
    size_t len;
    void *image = graph(&len);
    OK(fx_scripting_host_load(host, S("res://seen.fxgb"), image, len, &module));
    free(image);
    OK(fx_graph_instance_create(rt, module, 1, NULL, &on));
    OK(fx_graph_instance_create(rt, module, 2, NULL, &other));
    fx_graph_instance_set_tag(on, &on_tag);
    fx_graph_instance_set_tag(other, &other_tag);
    clean();
    told[0] = 0;
    strcpy(named, "door");
}

static void teardown(void) {
    fx_graph_instance_destroy(on);
    fx_graph_instance_destroy(other);
    fx_scripting_host_unload(host, module);
}

/* ------------------------------------------------------------------ the tests */

/* Where each mark is, for who counts by it. */
static void test_marks(void) {
    size_t count;
    const fx_graph_mark_info *marks = fx_graph_module_marks(rt, module, &count);
    FX_REQUIRE(marks && count == MARKS);
    const fx_graph_mark_info want[MARKS] = {{SHOW, FX_GRAPH_MARK_RAN, 1, BY, 1}, {SHOW, FX_GRAPH_MARK_TOOK, 0, 0, 0}, {SHOW, FX_GRAPH_MARK_SEEN, 2, SUM, 2},
                                            {SHOW, FX_GRAPH_MARK_RAN, 3, TAG, 1}, {SHOW, FX_GRAPH_MARK_RAN, 4, LIST, 1}, {TWICE, FX_GRAPH_MARK_RAN, 21, 0, 0}};
    FX_CHECK(!memcmp(marks, want, sizeof want));
    FX_CHECK(!fx_graph_module_marks(rt, 12345, &count) && count == 0);
    fx_reflect_str pin;
    const fx_reflect_type *type;
    FX_CHECK(fx_graph_module_socket(rt, module, TAG, &pin, &type) && is(pin, "tag") && type == fx_reflect_registry_find(types, S("Tag")));
    FX_CHECK(!fx_graph_module_socket(rt, module, SOCKETS, &pin, &type) && !fx_graph_module_socket(rt, 12345, 0, &pin, &type));
}

static void test_counted(void) {
    show(on, 1, "nobody looks");
    FX_CHECK(times_are(0, 0, 0, 0, 0, 0));
    OK(fx_graph_instance_set_seen(on, &seen));
    show(on, 4, "a name");
    show(other, 5, "of the other");
    FX_CHECK(times_are(1, 1, 1, 1, 1, 1) && was_told(""));
    FX_CHECK(*(int32_t *)room[BY] == 4 && *(int32_t *)room[SUM] == 8 && values[BY].is == FX_GRAPH_SEEN && values[SUM].is == FX_GRAPH_SEEN);
    /* Text is there though its call is over: in the value's own room. */
    const fx_reflect_str name = *(fx_reflect_str *)room[NAME];
    FX_CHECK(is(name, "a name") && lies_in(name, NAME, sizeof name) && values[NAME].is == FX_GRAPH_SEEN);
    memset(named, 'x', 4);
    const tag *t = (const tag *)room[TAG];
    FX_CHECK(t->id == 7 && is(t->name, "door") && lies_in(t->name, TAG, sizeof *t) && is(t->note, "oak") && lies_in(t->note, TAG, sizeof *t) && values[TAG].is == FX_GRAPH_SEEN);
    /* A list's items are the engine's. */
    const numbers none = {0};
    FX_CHECK(!memcmp(room[LIST], &none, sizeof none) && values[LIST].is == (FX_GRAPH_SEEN | FX_GRAPH_SEEN_CUT));
    /* It counts on, and says what is new since the host took it. */
    for (int i = 0; i < SOCKETS; i++) values[i].is = 0;
    for (int i = 0; i < 3; i++) show(on, i, "");
    FX_CHECK(times_are(3, 3, 3, 3, 3, 3) && *(int32_t *)room[SUM] == 4 && values[SUM].is == FX_GRAPH_SEEN && ((fx_reflect_str *)room[NAME])->len == 0);
    OK(fx_graph_instance_set_seen(on, NULL));
    show(on, 9, "nobody looks");
    FX_CHECK(times_are(0, 0, 0, 0, 0, 0) && *(int32_t *)room[SUM] == 4);
}

static void test_cut(void) {
    OK(fx_graph_instance_set_seen(on, &seen));
    /* As much text as there is room for, and no half of a letter; not a byte behind it. */
    values[NAME].room = sizeof(fx_reflect_str) + 5;
    show(on, 1, "Caf\xc3\xa9 door");
    FX_CHECK(is(*(fx_reflect_str *)room[NAME], "Caf\xc3\xa9") && values[NAME].is == (FX_GRAPH_SEEN | FX_GRAPH_SEEN_CUT) && room[NAME][21] == 0xcc);
    values[NAME].room--;
    show(on, 1, "Caf\xc3\xa9 door");
    FX_CHECK(is(*(fx_reflect_str *)room[NAME], "Caf") && values[NAME].is == (FX_GRAPH_SEEN | FX_GRAPH_SEEN_CUT));
    show(on, 1, "Cafe");
    FX_CHECK(is(*(fx_reflect_str *)room[NAME], "Cafe") && values[NAME].is == FX_GRAPH_SEEN);
    /* The first text has what it needs, the second the rest. */
    values[TAG].room = sizeof(tag) + 6;
    show(on, 1, "");
    FX_CHECK(is(((tag *)room[TAG])->name, "door") && is(((tag *)room[TAG])->note, "oa") && values[TAG].is == (FX_GRAPH_SEEN | FX_GRAPH_SEEN_CUT));
    /* No room for text at all, and none for the value itself: then there is no pointer to what is gone. */
    values[TAG].room = sizeof(tag);
    show(on, 1, "");
    FX_CHECK(((tag *)room[TAG])->id == 7 && ((tag *)room[TAG])->name.len == 0 && ((tag *)room[TAG])->note.len == 0 && values[TAG].is == (FX_GRAPH_SEEN | FX_GRAPH_SEEN_CUT));
    memset(room[TAG], 0xcc, sizeof room[TAG]);
    values[TAG].room = sizeof(tag) - 1;
    show(on, 1, "");
    FX_CHECK(room[TAG][0] == 0 && room[TAG][sizeof(tag) - 2] == 0 && room[TAG][sizeof(tag) - 1] == 0xcc && values[TAG].is == (FX_GRAPH_SEEN | FX_GRAPH_SEEN_CUT));
    /* Of a value without text the bytes that go in. */
    memset(room[BY], 0xcc, sizeof room[BY]);
    values[BY].room = 2;
    show(on, 0x01020304, "");
    FX_CHECK(room[BY][0] == 4 && room[BY][1] == 3 && room[BY][2] == 0xcc && values[BY].is == (FX_GRAPH_SEEN | FX_GRAPH_SEEN_CUT));
    /* Nobody asks for this one. */
    values[SUM] = (fx_graph_seen_value){0};
    show(on, 1, "");
    FX_CHECK(values[SUM].is == 0);
}

/* Several of a graph into one memory: each function says whose call it was, and which values are that call's. */
static void test_shared(void) {
    OK(fx_graph_instance_set_seen(on, &seen));
    OK(fx_graph_instance_set_seen(other, &seen));
    show(on, 1, "");
    FX_CHECK(functions[SHOW].tag == &on_tag && functions[TWICE].tag == &on_tag && functions[SHOW].frame && functions[TWICE].frame > functions[SHOW].frame);
    const uint32_t call = functions[SHOW].call, inner = functions[TWICE].call;
    FX_CHECK(values[BY].call == call && values[LIST].call == call);
    show(on, 1, "");
    FX_CHECK(functions[SHOW].call == call + 1 && functions[TWICE].call == inner + 1 && values[BY].call == call + 1 && values[LIST].call == call + 1);
    show(other, 2, "");
    FX_CHECK(functions[SHOW].tag == &other_tag && functions[SHOW].call == call + 2 && times_are(3, 3, 3, 3, 3, 3));
    /* The one before looks away, and this one's name stays. */
    OK(fx_graph_instance_set_seen(on, NULL));
    FX_CHECK(functions[SHOW].tag == &other_tag && functions[TWICE].tag == &other_tag);
    OK(fx_graph_instance_set_seen(on, &seen));
    /* Known by another name: the old one is not there any more. */
    fx_graph_instance_set_tag(other, &another_tag);
    FX_CHECK(!functions[SHOW].tag && !functions[TWICE].tag);
    show(other, 2, "");
    FX_CHECK(functions[SHOW].tag == &another_tag && times_are(1, 1, 1, 1, 1, 1));
    /* One that goes is named no more. */
    fx_graph_instance_destroy(other);
    other = NULL;
    FX_CHECK(!functions[SHOW].tag && !functions[TWICE].tag);
    show(on, 1, "");
    FX_CHECK(functions[SHOW].tag == &on_tag);
    /* All of them at once let go of it. */
    fx_graph_seen_end(rt, &seen);
    FX_CHECK(!functions[SHOW].tag);
    times_are(0, 0, 0, 0, 0, 0);
    show(on, 1, "");
    FX_CHECK(times_are(0, 0, 0, 0, 0, 0));
}

/* Another call, though what is seen of it does not begin at its beginning: one
 * that is seen from its middle on, and one that goes on after another within it. */
static void test_calls_in_the_middle(void) {
    OK(fx_graph_instance_set_seen(on, &seen));
    show(on, 1, "");
    const uint32_t call = functions[SHOW].call;
    next_deed = GIVE_THE_OTHER;
    show(other, 2, "");
    FX_CHECK(times_are(1, 1, 2, 2, 2, 1) && functions[SHOW].tag == &other_tag && functions[SHOW].call == call + 1 && functions[TWICE].tag == &on_tag);
    FX_CHECK(values[BY].call == call && values[SUM].call == call + 1 && *(int32_t *)room[SUM] == 4);
    next_deed = SHOW_WITHIN;
    show(on, 1, "");
    FX_CHECK(functions[SHOW].call == call + 4 && values[BY].call == call + 3 && values[SUM].call == call + 4);
    FX_CHECK(*(int32_t *)room[BY] == 3 && *(int32_t *)room[SUM] == 2);
}

/* The watch is told where the call is to stand still, and with a step on everywhere. */
static void test_stops(void) {
    OK(fx_graph_instance_set_seen(on, &seen));
    show(on, 1, "");
    FX_CHECK(was_told(""));
    stops[TAGGED] = 1;
    show(on, 1, "");
    FX_CHECK(was_told("ran3"));
    seen.step = true;
    show(on, 1, "");
    FX_CHECK(was_told("ran1 took0 ran21 seen2 ran3 ran4"));
    seen.step = false;
    stops[TAGGED] = 0;
    show(on, 1, "");
    FX_CHECK(was_told("") && times_are(4, 4, 4, 4, 4, 4));
    /* Beside who wants each mark, seen or not. */
    fx_graph_instance_set_watched(on, true);
    show(on, 1, "");
    FX_CHECK(was_told("ran1 took0 ran21 seen2 ran3 ran4") && times_are(1, 1, 1, 1, 1, 1));
    OK(fx_graph_instance_set_seen(on, NULL));
    show(on, 1, "");
    FX_CHECK(was_told("ran1 took0 ran21 seen2 ran3 ran4") && times_are(0, 0, 0, 0, 0, 0));
    OK(fx_graph_instance_set_seen(on, &seen));
    fx_graph_seen_end(rt, &seen);
    show(on, 1, "");
    FX_CHECK(was_told("ran1 took0 ran21 seen2 ran3 ran4") && times_are(0, 0, 0, 0, 0, 0));
    OK(fx_graph_instance_set_seen(on, &seen));
    fx_graph_instance_set_watched(on, false);
    show(on, 1, "");
    FX_CHECK(was_told("") && times_are(1, 1, 1, 1, 1, 1));
}

/* Let go of while the instance runs, by the engine it calls and at a stop: nothing is written from then on. */
static void test_let_go_inside(void) {
    for (deed how = TAKE_OFF; how <= GIVE_ANOTHER; how++) {
        for (int at_a_stop = 0; at_a_stop < 2; at_a_stop++) {
            clean();
            memset(second_times, 0, sizeof second_times);

            OK(fx_graph_instance_set_seen(on, &seen));
            if (at_a_stop) stops[BEGINS] = 1;
            next_deed = how;
            show(on, 1, "still there");
            if (at_a_stop) FX_CHECK(was_told("ran1") && times_are(1, 0, 0, 0, 0, 0));
            else FX_CHECK(was_told("") && times_are(1, 1, 0, 0, 0, 1));
            FX_CHECK(!functions[SHOW].tag);
            if (how == GIVE_ANOTHER) {
                FX_CHECK(second_times[LISTED] == 1 && second_times[BEGINS] == 0 && second_times[INNER] == (uint32_t)at_a_stop);
                fx_graph_seen_end(rt, &second);
            }
            if (!on) {
                OK(fx_graph_instance_create(rt, module, 1, NULL, &on));
                fx_graph_instance_set_tag(on, &on_tag);
            }
        }
    }
}

/* The new code has other marks: what was given for the old is let go of. */
static void test_reload(void) {
    OK(fx_graph_instance_set_seen(on, &seen));
    show(on, 1, "");
    FX_CHECK(times_are(1, 1, 1, 1, 1, 1) && functions[SHOW].tag);
    size_t len;
    void *image = graph(&len);
    OK(fx_scripting_host_reload(host, module, image, len));
    free(image);
    FX_CHECK(!functions[SHOW].tag);
    show(on, 1, "");
    FX_CHECK(times_are(0, 0, 0, 0, 0, 0));
    OK(fx_graph_instance_set_seen(on, &seen));
    show(on, 1, "");
    FX_CHECK(times_are(1, 1, 1, 1, 1, 1));
    fx_scripting_host_unload(host, module);
    FX_CHECK(!functions[SHOW].tag && fx_graph_instance_set_seen(on, &seen) == FX_SCRIPTING_NO_CODE);
}

/* Room for another graph's marks is refused, and what was there stays. */
static void test_refused(void) {
    OK(fx_graph_instance_set_seen(on, &seen));
    fx_graph_seen wrong = seen;
    wrong.mark_count--;
    FX_CHECK(fx_graph_instance_set_seen(on, &wrong) == FX_SCRIPTING_INVALID_ARGUMENT);
    wrong = seen, wrong.socket_count++;
    FX_CHECK(fx_graph_instance_set_seen(on, &wrong) == FX_SCRIPTING_INVALID_ARGUMENT);
    wrong = seen, wrong.function_count = 0;
    FX_CHECK(fx_graph_instance_set_seen(on, &wrong) == FX_SCRIPTING_INVALID_ARGUMENT);
    const fx_graph_seen stops_alone = {.mark_count = MARKS + 1, .stops = stops};
    FX_CHECK(fx_graph_instance_set_seen(on, &stops_alone) == FX_SCRIPTING_INVALID_ARGUMENT);
    show(on, 1, "");
    FX_CHECK(times_are(1, 1, 1, 1, 1, 1));
    /* What ends for one place goes on for the others. */
    second = (fx_graph_seen){.mark_count = MARKS, .times = second_times};
    OK(fx_graph_instance_set_seen(other, &second));
    fx_graph_seen_end(rt, &second);
    show(on, 1, "");
    FX_CHECK(times_are(1, 1, 1, 1, 1, 1));
    /* Of what is not given nothing is asked. */
    fx_graph_seen few = {.mark_count = MARKS, .times = times};
    OK(fx_graph_instance_set_seen(on, &few));
    show(on, 1, "");
    few = (fx_graph_seen){.socket_count = SOCKETS, .values = values};
    OK(fx_graph_instance_set_seen(on, &few));
    values[SUM].is = 0;
    show(on, 21, "");
    FX_CHECK(times_are(1, 1, 1, 1, 1, 1) && values[SUM].is == FX_GRAPH_SEEN && *(int32_t *)room[SUM] == 42 && values[SUM].call == 0);
    fx_graph_seen_end(rt, &few);
}

static int ended;

/* The memory is the host's by the first call that is told of: it names the two there again. */
static void end(void *context, fx_graph_outcome how, const void *result) {
    (void)context, (void)result;
    FX_CHECK(how == FX_GRAPH_CANCELLED && functions[0].tag == (ended ? &another_tag : NULL));
    functions[0].tag = &another_tag;
    ended++;
}

/* All of it ends while two that are seen wait: both are let go of before anybody is told. */
static void test_the_end(void) {
    static gasm g;
    gasm_function(&g, "wait", "float:", 32, NULL, 0, (gasm_slot[]){{16, 4}}, 1, 0);
    E(&g, OP(MARK), FX_GRAPH_MARK_RAN, 1, 0, 0);
    E(&g, OP(WAIT), 16);
    E(&g, OP(RET), NONE);
    gasm_end(&g);
    g.flags = FX_GRAPH_HAS_MARKS;
    size_t len;
    void *image = gasm_image(&g, &len);
    OK(fx_scripting_host_load(host, S("res://end.fxgb"), image, len, &module));
    free(image);
    fx_scripting_entry e;
    OK(fx_scripting_host_entry(host, module, S("wait"), &e));
    clean();
    second = (fx_graph_seen){.mark_count = 1, .function_count = 1, .times = times, .functions = functions};
    float seconds = 1;
    for (int i = 0; i < 2; i++) {
        OK(fx_graph_instance_create(rt, module, 1, NULL, &on));
        fx_graph_instance_set_tag(on, &another_tag);
        OK(fx_graph_instance_set_seen(on, &second));
        FX_CHECK(fx_graph_call(on, &e, (void *[]){&seconds}, NULL, end, NULL) == FX_GRAPH_WAITS);
    }
    FX_CHECK(times[0] == 2 && functions[0].tag == &another_tag);
    fx_scripting_host_destroy(host);
    fx_graph_runtime_destroy(rt);
    FX_CHECK(ended == 2 && functions[0].tag == &another_tag);
}

int main(void) {
    FX_REQUIRE(fx_reflect_registry_create(&types) == FX_REFLECT_OK);
    FX_REQUIRE(fx_reflect_registry_add_c_types(types) == FX_REFLECT_OK);
    const fx_reflect_type *i32 = fx_reflect_registry_find(types, S("int32_t")), *text, *tag_type, *list_type;
    FX_REQUIRE(fx_reflect_registry_define_string(types, "text", sizeof(fx_reflect_str), _Alignof(fx_reflect_str), NULL, &text) == FX_REFLECT_OK);
    fx_reflect_field_desc fields[] = {{.name = "id", .type = i32, .offset = offsetof(tag, id)}, {.name = "name", .type = text, .offset = offsetof(tag, name)}, {.name = "note", .type = text, .offset = offsetof(tag, note)}};
    FX_REQUIRE(fx_reflect_registry_define_record(types, &(fx_reflect_record_desc){.name = "Tag", .size = sizeof(tag), .alignment = _Alignof(tag), .fields = fields, .field_count = 3}, &tag_type) == FX_REFLECT_OK);
    static const fx_reflect_list_ops list_ops = {.view = view_numbers};
    FX_REQUIRE(fx_reflect_registry_list_of(types, i32, sizeof(numbers), _Alignof(numbers), &list_ops, &list_type) == FX_REFLECT_OK);
    FX_REQUIRE(fx_reflect_registry_alias(types, S("list<int32_t>"), list_type) == FX_REFLECT_OK);
    OK(fx_scripting_api_create(types, &api));
    OK(fx_scripting_api_add_function(api, &(fx_scripting_function_desc){.name = "tag.get", .result = tag_type, .invoke = get_tag}, NULL));
    OK(fx_scripting_api_add_function(api, &(fx_scripting_function_desc){.name = "list.get", .result = list_type, .invoke = get_list}, NULL));
    OK(fx_scripting_api_add_function(api, &(fx_scripting_function_desc){.name = "act", .invoke = act_in_a_call}, NULL));
    OK(fx_scripting_host_create(api, NULL, &host));
    OK(fx_graph_runtime_create(host, NULL, &rt));
    fx_graph_set_watch(rt, tell, NULL);
    static void (*const tests[])(void) = {test_marks, test_counted, test_cut, test_shared, test_calls_in_the_middle, test_stops, test_let_go_inside, test_reload, test_refused};
    for (size_t i = 0; i < sizeof tests / sizeof *tests; i++) {
        setup();
        tests[i]();
        teardown();
    }
    test_the_end();
    fx_scripting_api_destroy(api);
    fx_reflect_registry_destroy(types);
    return fx_test_result("fluxion-graph what is seen");
}
