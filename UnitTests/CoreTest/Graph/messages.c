/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/* What a graph says, from C: its own messages told with their values, by an
 * instance that a listener may end, and passed on as a call of another; the
 * names and defaults an image gives parameters, and which functions others
 * may connect to; and messages and slots that must not load. */
#include "graph_asm.h"
#include "fluxion_test.h"

#include <stddef.h>
#include <stdio.h>
#include <string.h>

#define OK(call) FX_REQUIRE((call) == FX_SCRIPTING_OK)
#define S(s) s, sizeof(s) - 1

static fx_reflect_registry *types;
static fx_scripting_api *api;
static fx_scripting_host *host;
static fx_graph_runtime *rt;
static fx_scripting_module module;

static bool text_is(fx_reflect_str s, const char *want) { return s.len == strlen(want) && (!s.len || memcmp(s.ptr, want, s.len) == 0); }

/* A text's initial value: the name of its text in the strings. */
static fx_graph_name named(gasm *a, const char *s) { return gasm_name(a, s); }

enum { OPENED, CLOSED };

static void *graph(size_t *len) {
    static gasm g;
    gasm *a = &g;
    memset(a, 0, sizeof *a);
    /* Opened(by: int32_t = 5, words: text = "hello"), Closed() */
    gasm_message(a, "Opened", "int32_t,text:", 2);
    int32_t five = 5;
    fx_graph_name hello[2] = {named(a, "hello"), {0, 0}};
    gasm_named(a, gasm_value(a, 4), "by", &five, 4);
    gasm_named(a, gasm_value(a, 16), "words", hello, 16);
    gasm_message(a, "Closed", ":", 0);

    /* open(by = 7, words = "come in", gap): says Opened(by, words), then Closed; gives by + gap */
    int32_t seven = 7;
    fx_graph_name come[2] = {named(a, "come in"), {0, 0}};
    gasm_function(a, "open", "int32_t,text,int32_t:int32_t", 48, NULL, 0, (gasm_slot[]){{0, 4}, {16, 16}, {4, 4}}, 3, 4);
    a->fns[0].flags = FX_GRAPH_FUNCTION_CONNECTABLE;
    gasm_named(a, a->fns[0].params, "by", &seven, 4);
    gasm_named(a, a->fns[0].params + 1, "words", come, 16);
    gasm_named(a, a->fns[0].params + 2, "gap", NULL, 0);
    gasm_line(a, 11);
    E(a, OP(SAY), OPENED, 2, 0, 16);
    gasm_line(a, 12);
    E(a, OP(SAY), CLOSED, 0);
    E(a, OP(ADD_I32), 0, 0, 4);
    E(a, OP(RET), 0);
    gasm_end(a);

    /* shut(who): says Closed */
    gasm_function(a, "shut", "int32_t:", 16, NULL, 0, (gasm_slot[]){{0, 4}}, 1, 0);
    gasm_line(a, 21);
    E(a, OP(SAY), CLOSED, 0);
    E(a, OP(RET), NONE);
    gasm_end(a);
    return gasm_image(a, len);
}

/* ------------------------------------------------------------------ who hears */

static char told[256];
static bool raises;
/* Told on the first message: its values as the arguments of shut, on this. */
static fx_graph_instance *to_end, *connected;

static fx_scripting_entry entry_of(const char *name) {
    fx_scripting_entry e;
    OK(fx_scripting_host_entry(host, module, name, strlen(name), &e));
    return e;
}

static void hear(void *context, const fx_graph_said *said) {
    FX_CHECK(context == &told && said->module == module && fx_graph_instance_module(said->instance) == module);
    size_t at = strlen(told);
    at += (size_t)snprintf(told + at, sizeof told - at, "%s%d:%u", at ? " " : "", (int)(intptr_t)said->tag, (unsigned)said->message);
    fx_reflect_str name;
    fx_reflect_value v;
    uint32_t i = 0;
    for (; fx_graph_said_value(said, i, &name, &v); i++) {
        at += (size_t)snprintf(told + at, sizeof told - at, " %.*s=", (int)name.len, name.ptr);
        if (fx_reflect_type_kind(v.type) == FX_REFLECT_STRING) {
            fx_reflect_str s = *(const fx_reflect_str *)v.ptr;
            at += (size_t)snprintf(told + at, sizeof told - at, "%.*s", (int)s.len, s.ptr);
        } else {
            at += (size_t)snprintf(told + at, sizeof told - at, "%d", (int)*(const int32_t *)v.ptr);
        }
    }
    FX_CHECK(i == said->values);
    if (connected && said->message == OPENED) {
        fx_scripting_entry shut = entry_of("shut");
        FX_CHECK(fx_graph_call(connected, &shut, said->args, NULL, NULL, NULL) == FX_GRAPH_RETURNED);
    }
    if (raises) fx_scripting_raise(8, S("deaf"));
    fx_graph_instance_destroy(to_end);
    to_end = NULL;
}

static bool was_told(const char *want) {
    bool is = !strcmp(told, want);
    if (!is) printf("  told \"%s\"\n", told);
    told[0] = 0;
    return is;
}

static void test_said(void) {
    fx_graph_instance *on;
    OK(fx_graph_instance_create(rt, module, 1, NULL, &on));
    fx_graph_instance_set_tag(on, (void *)(intptr_t)3);
    fx_scripting_entry open = entry_of("open");
    int32_t by = 40, gap = 2, sum = 0;
    fx_reflect_str words = {"knock", 5};
    void *args[] = {&by, &words, &gap};
    /* Nobody listens. */
    FX_CHECK(fx_graph_call(on, &open, args, &sum, NULL, NULL) == FX_GRAPH_RETURNED && sum == 42 && was_told(""));
    fx_graph_set_said(rt, hear, told);
    FX_CHECK(fx_graph_call(on, &open, args, &sum, NULL, NULL) == FX_GRAPH_RETURNED && sum == 42 && was_told("3:0 by=40 words=knock 3:1"));

    /* A connection: what is said calls a function of another, in the middle of the call. */
    OK(fx_graph_instance_create(rt, module, 2, NULL, &connected));
    fx_graph_instance_set_tag(connected, (void *)(intptr_t)4);
    FX_CHECK(fx_graph_call(on, &open, args, &sum, NULL, NULL) == FX_GRAPH_RETURNED && sum == 42 && was_told("3:0 by=40 words=knock 4:1 3:1"));
    fx_graph_instance_destroy(connected);
    connected = NULL;

    /* What a listener raises ends the call at the node. */
    raises = true;
    FX_CHECK(fx_graph_call(on, &open, args, &sum, NULL, NULL) == FX_GRAPH_RAISED);
    raises = false;
    fx_scripting_error e;
    FX_CHECK(was_told("3:0 by=40 words=knock") && fx_scripting_take_error(&e) && e.code == 8 && e.line == 11);

    /* One that is ended says no more, though its call runs on. */
    to_end = on;
    FX_CHECK(fx_graph_call(on, &open, args, &sum, NULL, NULL) == FX_GRAPH_RETURNED && sum == 42 && was_told("3:0 by=40 words=knock"));
    fx_graph_set_said(rt, NULL, NULL);
}

static void test_described(void) {
    const fx_graph_header *h = fx_graph_module_image(rt, module);
    const uint8_t *at = (const uint8_t *)h;
    const fx_graph_function *fns = (const fx_graph_function *)(at + h->functions.offset);
    const fx_graph_message *messages = (const fx_graph_message *)(at + h->messages.offset);
    const fx_graph_slot *slots = (const fx_graph_slot *)(at + h->slots.offset);
    const char *strings = (const char *)at + h->strings.offset;
    FX_CHECK(h->messages.count == 2 && messages[OPENED].param_count == 2 && messages[CLOSED].param_count == 0);
    FX_CHECK(fns[0].flags == FX_GRAPH_FUNCTION_CONNECTABLE && fns[1].flags == 0);
    const fx_graph_slot *by = &slots[fns[0].params], *gap = by + 2;
    int32_t initial;
    memcpy(&initial, at + h->constants.offset + by->initial, 4);
    FX_CHECK(initial == 7 && text_is((fx_reflect_str){strings + by->name.offset, by->name.len}, "by"));
    FX_CHECK(gap->initial == NONE && text_is((fx_reflect_str){strings + gap->name.offset, gap->name.len}, "gap"));
}

/* ------------------------------------------------------------------ what must not load */

/* An image of one function that says a message, with one thing wrong. */
typedef enum wrong {
    NOTHING_WRONG, NO_SUCH_MESSAGE, TOO_FEW, TOO_MANY_WORDS, OUT_OF_THE_FRAME, UNEVEN, SLOTS_OUT_OF_BOUNDS, ANOTHER_COUNT, WITH_A_RESULT,
    NO_SUCH_TYPE, ANOTHER_SIZE, NAME_OUT_OF_BOUNDS, SLOT_NAME_OUT_OF_BOUNDS, INITIAL_OUT_OF_BOUNDS, INITIAL_TEXT_OUT_OF_BOUNDS, SECTION_OUT_OF_BOUNDS,
    CUT_SHORT, TWO_TYPES, WRONG_COUNT
} wrong;

static bool loads(wrong what) {
    static gasm g;
    gasm *a = &g;
    memset(a, 0, sizeof *a);
    fx_graph_name far[2] = {{100000, 4}, {0, 0}}, near[2] = {gasm_name(a, "near"), {0, 0}};
    uint32_t m = gasm_message(a, "Said", what == WITH_A_RESULT ? "text:float" : what == NO_SUCH_TYPE ? "nothing:" : what == ANOTHER_COUNT ? "text,text:" : "text:", 1);
    uint32_t slot = gasm_value(a, what == ANOTHER_SIZE ? 8 : 16);
    gasm_named(a, slot, "words", what == INITIAL_TEXT_OUT_OF_BOUNDS ? far : near, 16);
    if (what == SLOTS_OUT_OF_BOUNDS) a->messages[m].params = 100;
    if (what == NAME_OUT_OF_BOUNDS) a->messages[m].name.offset = 100000;
    if (what == SLOT_NAME_OUT_OF_BOUNDS) a->slots[slot].name.len = 100000;
    if (what == INITIAL_OUT_OF_BOUNDS) a->slots[slot].initial = 100000;
    if (what == TWO_TYPES) {
        gasm_message(a, "Other", "pair:", 1);
        a->messages[1].params = slot;
    }
    gasm_function(a, "f", ":", 48, NULL, 0, NULL, 0, 0);
    uint32_t at = what == OUT_OF_THE_FRAME ? 40 : what == UNEVEN ? 4 : 16;
    if (what == TOO_FEW) E(a, OP(SAY), m, 0);
    else if (what == TOO_MANY_WORDS) E(a, OP(SAY), m, 33);
    else if (what == CUT_SHORT) E(a, OP(SAY), m);
    else E(a, OP(SAY), what == NO_SUCH_MESSAGE ? 5 : m, 1, at);
    if (what != CUT_SHORT) E(a, OP(RET), NONE);
    gasm_end(a);
    size_t len;
    fx_graph_header *image = gasm_image(a, &len);
    if (what == SECTION_OUT_OF_BOUNDS) image->messages.count = 50;
    fx_scripting_module loaded;
    bool ok = fx_scripting_host_load(host, S("res://said.fxgb"), image, len, &loaded) == FX_SCRIPTING_OK;
    fx_scripting_host_unload(host, loaded);
    free(image);
    return ok;
}

static void test_refused(void) {
    FX_CHECK(loads(NOTHING_WRONG));
    for (wrong what = NO_SUCH_MESSAGE; what < WRONG_COUNT; what++)
        if (loads(what)) {
            printf("  wrong %d loaded\n", (int)what);
            FX_CHECK(false);
        }
}

int main(void) {
    FX_REQUIRE(fx_reflect_registry_create(&types) == FX_REFLECT_OK);
    FX_REQUIRE(fx_reflect_registry_add_c_types(types) == FX_REFLECT_OK);
    const fx_reflect_type *text_type, *pair_type;
    FX_REQUIRE(fx_reflect_registry_define_string(types, "text", sizeof(fx_reflect_str), _Alignof(fx_reflect_str), NULL, &text_type) == FX_REFLECT_OK);
    const fx_reflect_type *u64 = fx_reflect_registry_find(types, S("uint64_t"));
    fx_reflect_field_desc pair_fields[] = {{.name = "a", .type = u64, .offset = 0}, {.name = "b", .type = u64, .offset = 8}};
    fx_reflect_record_desc pair_desc = {.name = "pair", .size = 16, .alignment = 8, .fields = pair_fields, .field_count = 2};
    FX_REQUIRE(fx_reflect_registry_define_record(types, &pair_desc, &pair_type) == FX_REFLECT_OK);
    OK(fx_scripting_api_create(types, &api));
    OK(fx_scripting_host_create(api, NULL, &host));
    OK(fx_graph_runtime_create(host, NULL, &rt));
    size_t len;
    void *image = graph(&len);
    OK(fx_scripting_host_load(host, S("res://messages.fxgb"), image, len, &module));
    free(image);

    test_said();
    test_described();
    test_refused();

    fx_scripting_host_destroy(host);
    fx_graph_runtime_destroy(rt);
    fx_scripting_api_destroy(api);
    fx_reflect_registry_destroy(types);
    return fx_test_result("fluxion-graph messages");
}
