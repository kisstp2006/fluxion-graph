/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/* Components from a graph, from C: fields read and set in place, through a
 * record in them and as properties, text among them; a component asked for,
 * added and taken off; things that have none, are gone or are nothing;
 * images whose component is no longer what it was, and images broken at
 * random. */
#include "graph_asm.h"
#include "fluxion_test.h"

#include <stddef.h>
#include <stdio.h>
#include <string.h>

#define OK(call) FX_REQUIRE((call) == FX_SCRIPTING_OK)
#define S(s) s, sizeof(s) - 1
#define THINGS 4
/* A thing the engine raises for. */
#define GONE 99

typedef struct vec2 {
    float x, y;
} vec2;

typedef struct lamp {
    float energy;
    double watts;
    vec2 at;
    int32_t made;
    fx_reflect_str name;
    uint8_t on;
    /* What the property "colour" is kept in, and how often it was set. */
    int32_t colour, told;
    char label[16];
    float bits;
    uint8_t list[16];
} lamp;

static fx_reflect_registry *types;
static fx_scripting_api *api;
static fx_scripting_host *host;
static fx_graph_runtime *rt;
static lamp lamps[THINGS];
static bool lit[THINGS];

/* ------------------------------------------------------------------ the engine */

static bool is_gone(uint64_t thing) {
    if (thing == GONE) fx_scripting_raise(5, S("the thing is gone"));
    return thing >= THINGS;
}

static void *get_lamp(void *context, uint64_t thing) {
    (void)context;
    return is_gone(thing) || !lit[thing] ? NULL : &lamps[thing];
}

/* One lamp in three components: the first two found by the same function, the
 * last two for the same context. */
static void *get_behind(void *context, uint64_t thing) { return is_gone(thing) ? NULL : &lamps[thing + *(int *)context]; }
static void *get_before(void *context, uint64_t thing) { return is_gone(thing) ? NULL : &lamps[thing - *(int *)context]; }
static int none = 0, one = 1;

static void *add_lamp(void *context, uint64_t thing) {
    (void)context;
    if (is_gone(thing)) return NULL;
    if (!lit[thing]) lamps[thing] = (lamp){.energy = 1};
    lit[thing] = true;
    return &lamps[thing];
}

static bool remove_lamp(void *context, uint64_t thing) {
    (void)context;
    if (is_gone(thing)) return false;
    bool had = lit[thing];
    lit[thing] = false;
    return had;
}

static void get_colour(void *context, const void *object, void *out) {
    (void)context;
    *(int32_t *)out = ((const lamp *)object)->colour;
}

static void set_colour(void *context, void *object, const void *in) {
    (void)context;
    lamp *l = object;
    if (*(const int32_t *)in < 0) {
        fx_scripting_raise(6, S("no such colour"));
        return;
    }
    l->colour = *(const int32_t *)in;
    l->told++;
}

/* The label as text in one room, as an engine gives text. */
static void get_label(void *context, const void *object, void *out) {
    (void)context;
    static char room[16];
    memcpy(room, ((const lamp *)object)->label, sizeof room);
    *(fx_reflect_str *)out = (fx_reflect_str){room, strlen(room)};
}

static void set_label(void *context, void *object, const void *in) {
    (void)context;
    const fx_reflect_str *s = in;
    lamp *l = object;
    memset(l->label, 0, sizeof l->label);
    memcpy(l->label, s->ptr, s->len < sizeof l->label - 1 ? s->len : sizeof l->label - 1);
}

/* ------------------------------------------------------------------ the graph */

static void *lamp_graph(size_t *len) {
    static gasm g;
    gasm *a = &g;
    memset(a, 0, sizeof *a);
    uint32_t energy = gasm_import(a, FX_GRAPH_IMPORT_FIELD, "Lamp", "energy:float");
    uint32_t watts = gasm_import(a, FX_GRAPH_IMPORT_FIELD, "Lamp", "watts:double");
    uint32_t at = gasm_import(a, FX_GRAPH_IMPORT_FIELD, "Lamp", "at:vec2");
    uint32_t at_y = gasm_import(a, FX_GRAPH_IMPORT_FIELD, "Lamp", "at.y:float");
    uint32_t colour = gasm_import(a, FX_GRAPH_IMPORT_FIELD, "Lamp", "colour:int32_t");
    uint32_t label = gasm_import(a, FX_GRAPH_IMPORT_FIELD, "Lamp", "label:text");
    uint32_t name = gasm_import(a, FX_GRAPH_IMPORT_FIELD, "Lamp", "name:text");
    uint32_t whole = gasm_import(a, FX_GRAPH_IMPORT_COMPONENT, "Lamp", "");
    uint32_t raised_to = gasm_socket(a, "value", "float", 12);
    uint32_t here = gasm_import(a, FX_GRAPH_IMPORT_FIELD, "Here", "energy:float");
    uint32_t behind = gasm_import(a, FX_GRAPH_IMPORT_FIELD, "Behind", "energy:float");
    uint32_t before = gasm_import(a, FX_GRAPH_IMPORT_FIELD, "Before", "energy:float");

    /* brighten(thing, by): energy += by; watts = energy; gives energy */
    gasm_function(a, "brighten", "uint64_t,float:float", 32, NULL, 0, (gasm_slot[]){{0, 8}, {8, 4}}, 2, 4);
    gasm_line(a, 7);
    E(a, OP(GETF), energy, 0, 12);
    E(a, OP(ADD_F32), 12, 12, 8);
    gasm_line(a, 8);
    E(a, OP(SETF), energy, 0, 12);
    E(a, OP(F32_F64), 16, 12);
    E(a, OP(SETF), watts, 0, 16);
    E(a, OP(MARK), FX_GRAPH_MARK_SEEN, 8, raised_to, 1);
    E(a, OP(RET), 12);
    gasm_end(a);

    /* own(): energy of SELF */
    gasm_function(a, "own", ":float", 16, NULL, 0, NULL, 0, 4);
    gasm_line(a, 9);
    E(a, OP(GETF), energy, NONE, 0);
    E(a, OP(RET), 0);
    gasm_end(a);

    /* move(thing): at.y = 5; gives at */
    float five = 5;
    gasm_function(a, "move", "uint64_t:vec2", 32, &five, 4, (gasm_slot[]){{8, 8}}, 1, 8);
    E(a, OP(SETF), at_y, 8, 0);
    E(a, OP(GETF), at, 8, 16);
    E(a, OP(RET), 16);
    gasm_end(a);

    /* paint(thing, colour): the property set, and read back */
    gasm_function(a, "paint", "uint64_t,int32_t:int32_t", 16, NULL, 0, (gasm_slot[]){{0, 8}, {8, 4}}, 2, 4);
    gasm_line(a, 10);
    E(a, OP(SETF), colour, 0, 8);
    E(a, OP(GETF), colour, 0, 12);
    E(a, OP(RET), 12);
    gasm_end(a);

    /* swap(a, b): two things' labels, each read before either is set */
    gasm_function(a, "swap", "uint64_t,uint64_t:", 48, NULL, 0, (gasm_slot[]){{0, 8}, {8, 8}}, 2, 0);
    E(a, OP(GETF), label, 0, 16);
    E(a, OP(GETF), label, 8, 32);
    E(a, OP(SETF), label, 0, 32);
    E(a, OP(SETF), label, 8, 16);
    E(a, OP(RET), NONE);
    gasm_end(a);

    /* around(thing): the energies of the same thing's Here, Behind and Before, each read after another's */
    gasm_function(a, "around", "uint64_t:four", 32, NULL, 0, (gasm_slot[]){{0, 8}}, 1, 16);
    E(a, OP(GETF), here, 0, 16);
    E(a, OP(GETF), behind, 0, 20);
    E(a, OP(GETF), before, 0, 24);
    E(a, OP(GETF), here, 0, 28);
    E(a, OP(RET), 16);
    gasm_end(a);

    /* called(thing): the text of a plain field */
    gasm_function(a, "called", "uint64_t:text", 32, NULL, 0, (gasm_slot[]){{0, 8}}, 1, 16);
    E(a, OP(GETF), name, 0, 16);
    E(a, OP(RET), 16);
    gasm_end(a);

    /* has(thing), light(thing), put_out(thing) */
    gasm_function(a, "has", "uint64_t:bool", 16, NULL, 0, (gasm_slot[]){{0, 8}}, 1, 1);
    E(a, OP(HASC), whole, 0, 8);
    E(a, OP(RET), 8);
    gasm_end(a);
    gasm_function(a, "light", "uint64_t:", 16, NULL, 0, (gasm_slot[]){{0, 8}}, 1, 0);
    E(a, OP(ADDC), whole, 0);
    E(a, OP(RET), NONE);
    gasm_end(a);
    gasm_function(a, "put_out", "uint64_t:", 16, NULL, 0, (gasm_slot[]){{0, 8}}, 1, 0);
    E(a, OP(DROPC), whole, 0);
    E(a, OP(RET), NONE);
    gasm_end(a);
    return gasm_image(a, len);
}

static fx_scripting_module module;
static fx_graph_instance *on;

static bool call(const char *name, uint64_t thing, void *more, void *result) {
    fx_scripting_entry e;
    OK(fx_scripting_host_entry(host, module, name, strlen(name), &e));
    void *args[] = {&thing, more};
    e.call(e.context, on, args, result);
    return !fx_scripting_raised();
}

/* The error a call ended with, at this node. */
static bool raised(int32_t code, uint32_t node, const char *message) {
    fx_scripting_error e;
    if (!fx_scripting_take_error(&e)) return false;
    bool is = e.code == code && e.line == node && e.message.len == strlen(message) && !memcmp(e.message.ptr, message, e.message.len);
    if (!is) printf("  raised %d at %u: %.*s\n", (int)e.code, (unsigned)e.line, (int)e.message.len, e.message.ptr);
    return is;
}

static void test_fields(void) {
    float by = 0.5f, energy = 0;
    lit[1] = lit[2] = true;
    lamps[1] = (lamp){.energy = 2, .at = {3, 4}, .label = "one", .name = {"kitchen", 7}};
    lamps[2] = (lamp){.energy = 7, .label = "two"};
    FX_CHECK(call("brighten", 1, &by, &energy) && energy == 2.5f && lamps[1].energy == 2.5f && lamps[1].watts == 2.5 && lamps[1].at.x == 3);
    FX_CHECK(call("own", 0, NULL, &energy) && energy == 7);
    vec2 v = {0};
    FX_CHECK(call("move", 1, NULL, &v) && v.x == 3 && v.y == 5 && lamps[1].at.y == 5 && lamps[1].made == 0);

    /* A property: its calls, and what they raise. */
    int32_t colour = 6, now = 0;
    FX_CHECK(call("paint", 1, &colour, &now) && now == 6 && lamps[1].told == 1);
    colour = -1;
    FX_CHECK(!call("paint", 1, &colour, &now) && raised(6, 10, "no such colour") && lamps[1].colour == 6);

    /* Text: what the engine gave first is kept while it gives more. */
    uint64_t two = 2;
    FX_CHECK(call("swap", 1, &two, NULL) && !strcmp(lamps[1].label, "two") && !strcmp(lamps[2].label, "one"));
    fx_reflect_str name = {0};
    FX_CHECK(call("called", 1, NULL, &name) && name.len == 7 && !memcmp(name.ptr, "kitchen", 7) && name.ptr != lamps[1].name.ptr);
}

/* Where one component was found is not where another is, though they share the
 * function that finds them, or what it is given. */
static void test_found_alike(void) {
    for (int i = 0; i < THINGS; i++) lamps[i].energy = (float)(10 + i);
    float around[4] = {0};
    FX_CHECK(call("around", 1, NULL, around) && around[0] == 11 && around[1] == 12 && around[2] == 10 && around[3] == 11);
}

static void test_whole(void) {
    float by = 1, energy = 0;
    uint8_t has = 9;
    lit[3] = false;
    FX_CHECK(call("has", 3, NULL, &has) && has == 0);
    FX_CHECK(!call("brighten", 3, &by, &energy) && raised(FX_GRAPH_ERROR_COMPONENT, 7, "it has no Lamp"));
    FX_CHECK(call("light", 3, NULL, NULL) && lit[3] && lamps[3].energy == 1);
    FX_CHECK(call("has", 3, NULL, &has) && has == 1);
    FX_CHECK(call("brighten", 3, &by, &energy) && energy == 2);
    FX_CHECK(call("light", 3, NULL, NULL) && lamps[3].energy == 2);
    FX_CHECK(call("put_out", 3, NULL, NULL) && !lit[3] && call("put_out", 3, NULL, NULL));

    /* No thing at all, and one the engine says is gone. */
    FX_CHECK(call("has", 0, NULL, &has) && has == 0 && call("put_out", 0, NULL, NULL));
    FX_CHECK(!call("brighten", 0, &by, &energy) && raised(FX_GRAPH_ERROR_COMPONENT, 7, "there is no thing here that could have a Lamp"));
    FX_CHECK(!call("light", 0, NULL, NULL) && raised(FX_GRAPH_ERROR_COMPONENT, 0, "there is no thing here that could have a Lamp"));
    const char *const all[] = {"has", "light", "put_out", "called"};
    fx_reflect_str any;
    for (size_t i = 0; i < 4; i++) FX_CHECK(!call(all[i], GONE, NULL, &any) && raised(5, 0, "the thing is gone"));
}

/* ------------------------------------------------------------------ what must not load */

static void refused(uint32_t kind, const char *component, const char *signature, const uint32_t *code, size_t count, const char *says) {
    static gasm g;
    memset(&g, 0, sizeof g);
    gasm_import(&g, kind, component, signature);
    gasm_function(&g, "f", ":", 32, NULL, 0, NULL, 0, 0);
    if (code) gasm_emit(&g, code, count);
    E(&g, OP(RET), NONE);
    gasm_end(&g);
    size_t len;
    void *image = gasm_image(&g, &len);
    fx_scripting_module m;
    FX_CHECK(fx_scripting_host_load(host, S("res://bad.fxgb"), image, len, &m) == FX_SCRIPTING_LOAD_FAILED);
    const fx_scripting_diagnostic *d = fx_scripting_host_diagnostic_at(host, m, 0);
    char message[256] = "";
    if (d) snprintf(message, sizeof message, "%.*s", (int)d->message.len, d->message.ptr);
    FX_CHECK(strstr(message, says) != NULL);
    if (!strstr(message, says)) printf("  %s: wanted \"%s\", got \"%s\"\n", signature, says, message);
    fx_scripting_host_unload(host, m);
    free(image);
}

static void test_refused(void) {
#define FIELD(component, signature, says) refused(FX_GRAPH_IMPORT_FIELD, component, signature, NULL, 0, says)
    FIELD("Lantern", "energy:float", "component the engine does not have");
    FIELD("Lamp", "glow:float", "does not have");
    FIELD("Lamp", "energy:int32_t", "type has changed");
    FIELD("Lamp", "energy.x:float", "does not have");
    FIELD("Lamp", "at.z:float", "does not have");
    FIELD("Lamp", "at.:float", "does not have");
    FIELD("Lamp", ":float", "does not have");
    FIELD("Lamp", "energy", "no type");
    FIELD("Lamp", "bits:uint32_t", "single bits");
    FIELD("Lamp", "list:list<float>", "a list");
    refused(FX_GRAPH_IMPORT_COMPONENT, "Lantern", "", NULL, 0, "component the engine does not have");
#undef FIELD
#define CODE(kind, component, signature, says, ...) \
    refused(kind, component, signature, (uint32_t[]){__VA_ARGS__}, sizeof((uint32_t[]){__VA_ARGS__}) / 4, says)
    CODE(FX_GRAPH_IMPORT_FIELD, "Lamp", "made:int32_t", "only be read", OP(SETF), 0, NONE, 0);
    CODE(FX_GRAPH_IMPORT_FIELD, "Lamp", "name:text", "only be read", OP(SETF), 0, NONE, 0);
    CODE(FX_GRAPH_IMPORT_FIELD, "Lamp", "age:int32_t", "only be read", OP(SETF), 0, NONE, 0);
    CODE(FX_GRAPH_IMPORT_FIELD, "Lamp", "watts:double", "operands", OP(GETF), 0, NONE, 28);
    CODE(FX_GRAPH_IMPORT_FIELD, "Lamp", "watts:double", "operands", OP(GETF), 0, 28, 0);
    CODE(FX_GRAPH_IMPORT_FIELD, "Lamp", "watts:double", "operands", OP(GETF), 1, NONE, 0);
    CODE(FX_GRAPH_IMPORT_FIELD, "Lamp", "watts:double", "operands", OP(HASC), 0, NONE, 0);
    CODE(FX_GRAPH_IMPORT_COMPONENT, "Lamp", "", "operands", OP(GETF), 0, NONE, 0);
    CODE(FX_GRAPH_IMPORT_COMPONENT, "Lamp", "", "operands", OP(HASC), 0, NONE, 32);
    CODE(FX_GRAPH_IMPORT_COMPONENT, "Fixed", "", "adds a component", OP(ADDC), 0, NONE);
    CODE(FX_GRAPH_IMPORT_COMPONENT, "Fixed", "", "takes off a component", OP(DROPC), 0, NONE);
#undef CODE
}

/* A word or a byte of an image made another, two at a time, everywhere: it
 * loads or it is refused, and nothing is read that is not there. */
static void test_broken(void) {
    size_t len;
    uint8_t *good = lamp_graph(&len), *bad = malloc(len);
    FX_REQUIRE(bad != NULL);
    uint32_t seed = 12345, refusals = 0;
    const uint32_t telling[] = {0, 1, 3, 7, 8, 0x7fffffff, 0x80000000, 0xfffffff0, 0xffffffff, (uint32_t)len, (uint32_t)len - 4};
    for (int i = 0; i < 20000; i++) {
        memcpy(bad, good, len);
        for (int k = 0; k < 2; k++) {
            seed = seed * 1664525 + 1013904223;
            const uint32_t at = (seed >> 8) % (uint32_t)(len / 4) * 4;
            /* The magic, the format and the size are looked at first. */
            if (at < 12) continue;
            seed = seed * 1664525 + 1013904223;
            const uint32_t chosen = telling[(seed >> 16) % (sizeof telling / sizeof *telling)];
            if (seed & 0x1000) memcpy(bad + at, &chosen, 4);
            else bad[at] = (uint8_t)(seed >> 24);
        }
        fx_scripting_module m;
        refusals += fx_scripting_host_load(host, S("res://broken.fxgb"), bad, len, &m) != FX_SCRIPTING_OK;
        fx_scripting_host_unload(host, m);
    }
    FX_CHECK(refusals > 5000 && refusals < 20000);
    free(good);
    free(bad);
}

int main(void) {
    FX_REQUIRE(fx_reflect_registry_create(&types) == FX_REFLECT_OK);
    FX_REQUIRE(fx_reflect_registry_add_c_types(types) == FX_REFLECT_OK);
#define TYPE(name) fx_reflect_registry_find(types, S(name))
    const fx_reflect_type *f32 = TYPE("float"), *i32 = TYPE("int32_t"), *text, *vec2_type, *lamp_type, *list, *four;
    FX_REQUIRE(fx_reflect_registry_define_string(types, "text", sizeof(fx_reflect_str), _Alignof(fx_reflect_str), NULL, &text) == FX_REFLECT_OK);
    FX_REQUIRE(fx_reflect_registry_list_of(types, f32, 16, 8, NULL, &list) == FX_REFLECT_OK);
    FX_REQUIRE(fx_reflect_registry_array_of(types, f32, 4, &four) == FX_REFLECT_OK);
    FX_REQUIRE(fx_reflect_registry_alias(types, S("four"), four) == FX_REFLECT_OK);
    fx_reflect_field_desc xy[] = {FX_REFLECT_FIELD(vec2, x, f32), FX_REFLECT_FIELD(vec2, y, f32)};
    fx_reflect_record_desc vec2_desc = {.name = "vec2", .size = sizeof(vec2), .alignment = _Alignof(vec2), .fields = xy, .field_count = 2};
    FX_REQUIRE(fx_reflect_registry_define_record(types, &vec2_desc, &vec2_type) == FX_REFLECT_OK);
    fx_reflect_field_desc fields[] = {
        FX_REFLECT_FIELD(lamp, energy, f32),
        FX_REFLECT_FIELD(lamp, watts, TYPE("double")),
        FX_REFLECT_FIELD(lamp, at, vec2_type),
        {.name = "made", .type = i32, .offset = offsetof(lamp, made), .flags = FX_REFLECT_READ_ONLY_FIELD},
        FX_REFLECT_FIELD(lamp, name, text),
        {.name = "colour", .type = i32, .get = get_colour, .set = set_colour},
        {.name = "age", .type = i32, .get = get_colour},
        {.name = "label", .type = text, .get = get_label, .set = set_label},
        {.name = "bits", .type = TYPE("uint32_t"), .offset = offsetof(lamp, bits), .bit_offset = 3, .bit_size = 5},
        {.name = "list", .type = list, .offset = offsetof(lamp, list)},
    };
    fx_reflect_record_desc lamp_desc = {.name = "lamp", .size = sizeof(lamp), .alignment = _Alignof(lamp), .fields = fields,
                                        .field_count = sizeof fields / sizeof *fields};
    FX_REQUIRE(fx_reflect_registry_define_record(types, &lamp_desc, &lamp_type) == FX_REFLECT_OK);
    OK(fx_scripting_api_create(types, &api));
    const fx_scripting_component_ops ops = {get_lamp, add_lamp, remove_lamp}, get_only = {.get = get_lamp};
    OK(fx_scripting_api_add_component(api, &(fx_scripting_component_desc){.name = "Lamp", .type = lamp_type, .ops = &ops}, NULL));
    OK(fx_scripting_api_add_component(api, &(fx_scripting_component_desc){.name = "Fixed", .type = lamp_type, .ops = &get_only}, NULL));
    const fx_scripting_component_ops behind = {.get = get_behind}, before = {.get = get_before};
    OK(fx_scripting_api_add_component(api, &(fx_scripting_component_desc){.name = "Here", .type = lamp_type, .ops = &behind, .context = &none}, NULL));
    OK(fx_scripting_api_add_component(api, &(fx_scripting_component_desc){.name = "Behind", .type = lamp_type, .ops = &behind, .context = &one}, NULL));
    OK(fx_scripting_api_add_component(api, &(fx_scripting_component_desc){.name = "Before", .type = lamp_type, .ops = &before, .context = &one}, NULL));
    OK(fx_scripting_host_create(api, NULL, &host));
    OK(fx_graph_runtime_create(host, NULL, &rt));
    size_t len;
    void *image = lamp_graph(&len);
    fx_scripting_status loaded = fx_scripting_host_load(host, S("res://lamp.fxgb"), image, len, &module);
    if (loaded != FX_SCRIPTING_OK) printf("  %.*s\n", (int)fx_scripting_host_diagnostic_at(host, module, 0)->message.len, fx_scripting_host_diagnostic_at(host, module, 0)->message.ptr);
    OK(loaded);
    free(image);
    OK(fx_graph_instance_create(rt, module, 2, NULL, &on));

    test_fields();
    test_found_alike();
    test_whole();
    test_refused();
    test_broken();

    fx_graph_instance_destroy(on);
    fx_scripting_host_destroy(host);
    fx_graph_runtime_destroy(rt);
    fx_scripting_api_destroy(api);
    fx_reflect_registry_destroy(types);
    return fx_test_result("fluxion-graph components");
}
