/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/* Images that must not load, from C, and what the module is told: values that
 * would be gone when a wait is over, that the frame cannot hold where their
 * type wants them, text that is none; and operands out of place. Beside each
 * stands the like that is right, so that it is this and nothing else. */
#include "graph_asm.h"
#include "fluxion_test.h"

#include <stdio.h>
#include <string.h>

#define OK(call) FX_REQUIRE((call) == FX_SCRIPTING_OK)
#define S(s) s, sizeof(s) - 1

typedef struct wide {
    _Alignas(32) float v[8];
} wide;
typedef struct floats {
    float *items;
    size_t count;
} floats;
typedef struct bag {
    int32_t id;
    floats in;
} bag;

static fx_scripting_host *host;

static void view_floats(const void *list, void **items, size_t *count) { *items = ((const floats *)list)->items, *count = ((const floats *)list)->count; }
static void nothing(void *context, void *const *args, void *result) { (void)context, (void)args, (void)result; }
static void *no_component(void *context, uint64_t thing) { return (void)context, (void)thing, NULL; }
/* Text held in 8 bytes: a pointer to what ends in a zero. */
static void view_text(const void *string, const char **text, size_t *len) { *text = *(char *const *)string, *len = *text ? strlen(*text) : 0; }
static fx_reflect_status assign_text(void *string, const char *text, size_t len, fx_reflect_arena *arena) {
    return (void)string, (void)text, (void)len, (void)arena, FX_REFLECT_UNSUPPORTED;
}

/* The image's one function "f" and more; what says it is wrong, or NULL. */
static void loads(const gasm *g, const char *what, const char *wrong) {
    size_t len;
    void *image = gasm_image(g, &len);
    fx_scripting_module m;
    const bool ok = fx_scripting_host_load(host, S("res://refused.fxgb"), image, len, &m) == FX_SCRIPTING_OK;
    const fx_scripting_diagnostic *d = ok ? NULL : fx_scripting_host_diagnostic_at(host, m, 0);
    const bool right = wrong ? d && strstr(d->message.ptr, wrong) != NULL : ok;
    if (!right) printf("  %s: %s\n", what, ok ? "loads" : d ? d->message.ptr : "refused without a word");
    FX_CHECK(right);
    fx_scripting_host_unload(host, m);
    free(image);
}

static gasm g;
enum { FLOATS_EVENT, BAG_EVENT, WIDE_EVENT, HIT_EVENT, FLOATS_OF, FLOATS_LATER, BAG_LATER, NUMBER_LATER, ADD, ADD_LATER, WIDE_OF, WIDE_FIELD, TEXT_IN };

/* An image with all there is to import, and f begun. */
static gasm *begin(const char *signature, uint32_t frame, const gasm_slot *params, uint32_t count, uint32_t result) {
    memset(&g, 0, sizeof g);
    static const struct {
        uint32_t kind;
        const char *name, *signature;
    } imports[] = {
        {FX_GRAPH_IMPORT_EVENT, "floats", "list<float>"}, {FX_GRAPH_IMPORT_EVENT, "bags", "bag"}, {FX_GRAPH_IMPORT_EVENT, "wides", "wide"},
        {FX_GRAPH_IMPORT_EVENT, "hit", "float"}, {FX_GRAPH_IMPORT_FUNCTION, "floats.of", ":list<float>"},
        {FX_GRAPH_IMPORT_FUNCTION, "floats.later", ":list<float>"}, {FX_GRAPH_IMPORT_FUNCTION, "bag.later", ":bag"},
        {FX_GRAPH_IMPORT_FUNCTION, "number.later", ":float"}, {FX_GRAPH_IMPORT_FUNCTION, "add", "float,float:float"},
        {FX_GRAPH_IMPORT_FUNCTION, "add.later", "float,float:float"}, {FX_GRAPH_IMPORT_FUNCTION, "wide.of", ":wide"},
        {FX_GRAPH_IMPORT_FIELD, "Case", "wide:wide"}, {FX_GRAPH_IMPORT_FUNCTION, "text.in", "text:"},
    };
    for (size_t i = 0; i < sizeof imports / sizeof *imports; i++) gasm_import(&g, imports[i].kind, imports[i].name, imports[i].signature);
    gasm_function(&g, "f", signature, frame, NULL, 0, params, count, result);
    return &g;
}

/* f, with no parameters and a frame of 64 bytes. */
#define CODE(what, wrong, ...)                    \
    do {                                          \
        gasm *a = begin(":", 64, NULL, 0, 0);     \
        E(a, __VA_ARGS__);                        \
        E(a, OP(RET), NONE);                      \
        gasm_end(a);                              \
        loads(a, what, wrong);                    \
    } while (0)

/* A list is its owner's, who lets go of it once told: gone after a wait. */
static void test_gone_after_a_wait(void) {
    CODE("a list waited for", "list", OP(HEAR), FLOATS_EVENT, NONE, 0, 16);
    CODE("a list within what is waited for", "list", OP(HEAR), BAG_EVENT, NONE, 0, 16);
    CODE("the event alone", NULL, OP(HEAR), FLOATS_EVENT, NONE, 0, NONE);
    CODE("a list given late", "list", OP(AWAIT), FLOATS_LATER, 16, 0);
    CODE("a list within what is given late", "list", OP(AWAIT), BAG_LATER, 16, 0);
    CODE("a list given at once", NULL, OP(CALL), FLOATS_OF, 16, 0);

    const gasm_slot list = {16, sizeof(floats)};
    static const uint32_t waits[][5] = {{OP(NOP)}, {OP(WAIT), 0}, {OP(HEAR), HIT_EVENT, NONE, 0, NONE}, {OP(AWAIT), NUMBER_LATER, 0, 0}};
    static const uint32_t sizes[] = {1, 2, 5, 4};
    for (uint32_t w = 0; w < 4; w++) {
        /* By itself, as what handles the event, and through two functions it calls. */
        for (int way = 0; way < 3; way++) {
            gasm *a = begin("list<float>:", 64, &list, 1, 0);
            if (way == 1) a->fns[0].flags = FX_GRAPH_FUNCTION_HANDLER, a->fns[0].event = FLOATS_EVENT;
            if (way == 2) E(a, OP(CALLG), 2, NONE, 0);
            else gasm_emit(a, waits[w], sizes[w]);
            E(a, OP(RET), NONE);
            gasm_end(a);
            gasm_function(a, "last", ":", 32, NULL, 0, NULL, 0, 0);
            gasm_emit(a, waits[w], sizes[w]);
            E(a, OP(RET), NONE);
            gasm_end(a);
            /* A function that calls one before it and itself: the order they are in does not matter. */
            gasm_function(a, "between", ":", 32, NULL, 0, NULL, 0, 0);
            E(a, OP(CALLG), 2, NONE, 0);
            E(a, OP(CALLG), 1, NONE, 0);
            E(a, OP(RET), NONE);
            gasm_end(a);
            loads(a, way == 0 ? "a list and a wait" : way == 1 ? "a handler of lists and a wait" : "a list and a wait further in", w ? "list" : NULL);
        }
    }
}

/* A frame holds nothing on a boundary of more than 16. */
static void test_too_wide(void) {
    const gasm_slot slot = {32, sizeof(wide)};
    gasm *a = begin("wide:", 96, &slot, 1, 0);
    E(a, OP(RET), NONE);
    gasm_end(a);
    loads(a, "a parameter", "16");
    CODE("one that is given", "16", OP(CALL), WIDE_OF, 32, 0);
    CODE("one that is sent", "16", OP(EMIT), WIDE_EVENT, 32);
    CODE("one that is heard", "16", OP(HEAR), WIDE_EVENT, NONE, 0, 32);
    CODE("a field", "16", OP(GETF), WIDE_FIELD, NONE, 32);
    a = begin(":", 96, NULL, 0, 0);
    const uint32_t said = gasm_message(a, "Said", "wide:", 1);
    gasm_value(a, sizeof(wide));
    E(a, OP(SAY), said, 1, 32);
    E(a, OP(RET), NONE);
    gasm_end(a);
    loads(a, "one that is said", "16");
}

/* Text is 16 bytes, where it is and how long; and what a call begins with holds none. */
static void test_text(void) {
    static const char *const kinds[] = {"text", "short_text", "tag"};
    for (int k = 0; k < 3; k++) {
        for (int marked = 0; marked < 2; marked++) {
            gasm *a = begin(":", 64, NULL, 0, 0);
            const uint32_t socket = gasm_socket(a, "of", kinds[k], 16);
            if (marked) E(a, OP(MARK), FX_GRAPH_MARK_SEEN, 1, socket, 1);
            else E(a, OP(TEXT_OF), 32, socket, NONE);
            E(a, OP(RET), NONE);
            gasm_end(a);
            loads(a, marked ? "a mark of it" : "text of it", k ? "text" : NULL);
        }
    }
    /* A constant is no text, unless it is empty. */
    static const uint32_t reads[][6] = {
        {OP(JOIN), 32, 2, 48, 0}, {OP(EQ_TEXT), 32, 0, 48}, {OP(EQ_TEXT), 32, 48, 0}, {OP(OUT_TEXT), 0, 0}, {OP(CALL), TEXT_IN, NONE, 1, 0}, {OP(SAY), 0, 1, 0},
        {OP(TEXT_OF), 32, 0, NONE},
    };
    static const uint32_t sizes[] = {5, 4, 4, 3, 5, 4, 4};
    for (size_t i = 0; i < sizeof sizes / sizeof *sizes; i++) {
        for (int empty = 0; empty < 2; empty++) {
            gasm *a = begin(":", 64, NULL, 0, 0);
            const uint64_t numbers[2] = {0, empty ? 0 : 7};
            memcpy(a->consts, numbers, sizeof numbers);
            a->nconst = a->fns[0].constants_size = sizeof numbers;
            gasm_variable(a, "note", "text", 16, NULL);
            gasm_socket(a, "of", "text", 0);
            gasm_message(a, "Said", "text:", 1);
            gasm_value(a, 16);
            gasm_emit(a, reads[i], sizes[i]);
            E(a, OP(RET), NONE);
            gasm_end(a);
            loads(a, fx_graph_op_name(reads[i][0]), empty ? NULL : "text");
        }
    }
}

/* Each operand where it fits, and one step too far. */
static void test_operands(void) {
    CODE("a call", NULL, OP(CALL), ADD, 0, 2, 4, 60);
    CODE("a call's first argument past the frame", "operands", OP(CALL), ADD, 0, 2, 64, 4);
    CODE("a call's last argument past the frame", "operands", OP(CALL), ADD, 0, 2, 4, 64);
    CODE("a call's argument out of line", "operands", OP(CALL), ADD, 0, 2, 4, 9);
    CODE("a call that takes time", NULL, OP(AWAIT), ADD_LATER, 0, 2, 4, 60);
    CODE("its first argument past the frame", "operands", OP(AWAIT), ADD_LATER, 0, 2, 64, 4);
    CODE("its last argument past the frame", "operands", OP(AWAIT), ADD_LATER, 0, 2, 4, 64);
    CODE("its argument out of line", "operands", OP(AWAIT), ADD_LATER, 0, 2, 6, 4);

    for (uint32_t k = 0; k < 8; k++) {
        gasm *a = begin(":", 64, NULL, 0, 0);
        gasm_variable(a, "note", "text", 16, NULL);
        const uint32_t socket = gasm_socket(a, "of", "text", k == 6 ? 56 : k == 7 ? 48 : 0);
        const uint32_t all = a->nstr;
        switch (k) {
        case 0: E(a, OP(OUT_TEXT), 0, 48); break;
        case 1: E(a, OP(OUT_TEXT), 0, 56); break;
        case 2: E(a, OP(OUT_TEXT), 1, 48); break;
        case 3: E(a, OP(TEXT), 0, all - 4, 4); break;
        case 4: E(a, OP(TEXT), 0, all - 4, 5); break;
        case 5: E(a, OP(TEXT), 0, 0xFFFFFFFC, 8); break;
        default: E(a, OP(TEXT_OF), 0, socket, NONE); break;
        }
        E(a, OP(RET), NONE);
        gasm_end(a);
        static const char *const what[] = {"a variable set", "from past the frame", "a variable that is not there", "the last of the strings", "past the last",
                                           "from far past the last", "text of what is past the frame", "text of what is last in it"};
        loads(a, what[k], k == 0 || k == 3 || k == 7 ? NULL : "operands");
    }
}

int main(void) {
    fx_reflect_registry *types;
    fx_scripting_api *api;
    fx_scripting_events *events;
    fx_graph_runtime *rt;
    FX_REQUIRE(fx_reflect_registry_create(&types) == FX_REFLECT_OK);
    FX_REQUIRE(fx_reflect_registry_add_c_types(types) == FX_REFLECT_OK);
    const fx_reflect_type *f32 = fx_reflect_registry_find(types, S("float")), *i32 = fx_reflect_registry_find(types, S("int32_t"));
    const fx_reflect_type *text, *short_text, *tag, *list, *bag_type, *eight, *wide_type, *case_type;
    static const fx_reflect_list_ops list_ops = {.view = view_floats};
    FX_REQUIRE(fx_reflect_registry_define_string(types, "text", sizeof(fx_reflect_str), _Alignof(fx_reflect_str), NULL, &text) == FX_REFLECT_OK);
    FX_REQUIRE(fx_reflect_registry_define_string(types, "short_text", 8, 8, &(fx_reflect_string_ops){view_text, assign_text}, &short_text) == FX_REFLECT_OK);
    FX_REQUIRE(fx_reflect_registry_list_of(types, f32, sizeof(floats), _Alignof(floats), &list_ops, &list) == FX_REFLECT_OK);
    FX_REQUIRE(fx_reflect_registry_alias(types, S("list<float>"), list) == FX_REFLECT_OK);
    FX_REQUIRE(fx_reflect_registry_array_of(types, f32, 8, &eight) == FX_REFLECT_OK);
#define RECORD(c_type, reflected, ...)                                                                                                         \
    do {                                                                                                                                       \
        fx_reflect_field_desc fields[] = {__VA_ARGS__};                                                                                        \
        fx_reflect_record_desc desc = {.name = #c_type, .size = sizeof(c_type), .alignment = _Alignof(c_type), .fields = fields, .field_count = sizeof fields / sizeof *fields}; \
        FX_REQUIRE(fx_reflect_registry_define_record(types, &desc, &reflected) == FX_REFLECT_OK);                                              \
    } while (0)
    typedef struct tag { int32_t id; char *name; } tag_;
    typedef struct Case { wide wide; } Case;
    RECORD(bag, bag_type, {.name = "id", .type = i32, .offset = offsetof(bag, id)}, {.name = "in", .type = list, .offset = offsetof(bag, in)});
    RECORD(wide, wide_type, {.name = "v", .type = eight, .offset = 0});
    fx_reflect_field_desc tag_fields[] = {{.name = "id", .type = i32, .offset = offsetof(tag_, id)}, {.name = "name", .type = short_text, .offset = offsetof(tag_, name)}};
    fx_reflect_record_desc tag_desc = {.name = "tag", .size = sizeof(tag_), .alignment = _Alignof(tag_), .fields = tag_fields, .field_count = 2};
    FX_REQUIRE(fx_reflect_registry_define_record(types, &tag_desc, &tag) == FX_REFLECT_OK);
    RECORD(Case, case_type, {.name = "wide", .type = wide_type, .offset = 0});
    OK(fx_scripting_api_create(types, &api));
    const fx_scripting_component_ops ops = {no_component, NULL, NULL};
    OK(fx_scripting_api_add_component(api, &(fx_scripting_component_desc){.name = "Case", .type = case_type, .ops = &ops}, NULL));
    const fx_reflect_type *two[] = {f32, f32};
    const fx_scripting_function_desc functions[] = {
        {.name = "floats.of", .result = list, .invoke = nothing},  {.name = "floats.later", .result = list, .invoke = nothing},
        {.name = "bag.later", .result = bag_type, .invoke = nothing}, {.name = "number.later", .result = f32, .invoke = nothing},
        {.name = "add", .params = two, .param_count = 2, .result = f32, .invoke = nothing},
        {.name = "add.later", .params = two, .param_count = 2, .result = f32, .invoke = nothing},
        {.name = "wide.of", .result = wide_type, .invoke = nothing}, {.name = "text.in", .params = &text, .param_count = 1, .invoke = nothing},
    };
    for (size_t i = 0; i < sizeof functions / sizeof *functions; i++) OK(fx_scripting_api_add_function(api, &functions[i], NULL));
    OK(fx_scripting_api_add_event(api, &(fx_scripting_event_desc){.name = "floats", .payload = list}, NULL));
    OK(fx_scripting_api_add_event(api, &(fx_scripting_event_desc){.name = "bags", .payload = bag_type}, NULL));
    OK(fx_scripting_api_add_event(api, &(fx_scripting_event_desc){.name = "wides", .payload = wide_type}, NULL));
    OK(fx_scripting_api_add_event(api, &(fx_scripting_event_desc){.name = "hit", .payload = f32}, NULL));
    OK(fx_scripting_events_create(api, &events));
    OK(fx_scripting_host_create(api, events, &host));
    OK(fx_graph_runtime_create(host, NULL, &rt));

    test_gone_after_a_wait();
    test_too_wide();
    test_text();
    test_operands();

    fx_scripting_host_destroy(host);
    fx_graph_runtime_destroy(rt);
    fx_scripting_events_destroy(events);
    fx_scripting_api_destroy(api);
    fx_reflect_registry_destroy(types);
    return fx_test_result("fluxion-graph images refused");
}
