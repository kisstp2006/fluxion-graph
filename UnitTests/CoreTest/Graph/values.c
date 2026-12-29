/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/* What the machine works out besides sums, from C: values as text and texts
 * together, texts compared, sines and their like, chance, the time and
 * whether a thing is still there; and what of it must not load. */
#include "graph_asm.h"
#include "fluxion_test.h"

#include <math.h>
#include <stdio.h>
#include <string.h>

#define OK(call) FX_REQUIRE((call) == FX_SCRIPTING_OK)
#define S(s) s, sizeof(s) - 1

typedef struct vec2 {
    float x, y;
} vec2;

typedef struct row {
    fx_reflect_str name;
    int8_t place;
    vec2 at;
} row;

static fx_reflect_registry *types;
static fx_scripting_api *api;
static fx_scripting_host *host;
static fx_graph_runtime *rt;
static fx_scripting_module module;

/* An image loaded in place of the one before. */
static bool load(gasm *g) {
    size_t len;
    void *image = gasm_image(g, &len);
    fx_scripting_host_unload(host, module);
    bool ok = fx_scripting_host_load(host, S("res://values.fxgb"), image, len, &module) == FX_SCRIPTING_OK;
    free(image);
    return ok;
}

static bool call(fx_graph_instance *on, const void *arg, void *result) {
    fx_scripting_entry e;
    OK(fx_scripting_host_entry(host, module, S("f"), &e));
    void *args[] = {(void *)(uintptr_t)arg};
    fx_scripting_error error;
    e.call(e.context, on, args, result);
    return !fx_scripting_take_error(&error);
}

/* A value as TEXT_OF says it. */
static bool says(const char *type, const void *value, uint32_t size, uint32_t digits, const char *want) {
    static gasm g;
    memset(&g, 0, sizeof g);
    char signature[64];
    snprintf(signature, sizeof signature, "%s:text", type);
    const gasm_slot param = {32, size};
    gasm_function(&g, "f", signature, 96, NULL, 0, &param, 1, sizeof(fx_reflect_str));
    gasm_socket(&g, "", type, 32);
    E(&g, OP(TEXT_OF), 0, 0, digits);
    E(&g, OP(RET), 0);
    gasm_end(&g);
    FX_REQUIRE(load(&g));
    fx_graph_instance *on;
    OK(fx_graph_instance_create(rt, module, 1, NULL, &on));
    fx_reflect_str said;
    bool ok = call(on, value, &said) && said.len == strlen(want) && !memcmp(said.ptr, want, said.len);
    if (!ok) printf("  %s: wanted \"%s\", got \"%.*s\"\n", type, want, (int)said.len, said.ptr);
    fx_graph_instance_destroy(on);
    return ok;
}

static void test_text_of(void) {
#define SAYS(type, T, value, digits, want) FX_CHECK(says(type, &(T){value}, sizeof(T), digits, want))
    SAYS("float", float, 1, NONE, "1");
    SAYS("float", float, 0.1f, NONE, "0.1");
    SAYS("float", float, 16777216, NONE, "16777216");
    SAYS("float", float, 1.0f / 3, NONE, "0.33333334");
    SAYS("float", float, 1e-7f, NONE, "1e-07");
    SAYS("float", float, 2.345f, 1, "2.3");
    SAYS("float", float, 2, 2, "2.00");
    SAYS("float", float, -0.001f, 2, "0.00");
    SAYS("float", float, -0.0f, NONE, "0");
    SAYS("float", float, -2.5f, 0, "-2");
    SAYS("float", float, NAN, NONE, "nan");
    SAYS("float", float, -INFINITY, 2, "-infinity");
    SAYS("double", double, 0.1, NONE, "0.1");
    SAYS("double", double, 1.0 / 3, NONE, "0.3333333333333333");
    FX_CHECK(says("double", &(double){-1e300}, 8, 15, "") == false); /* Long, and whole: no more is asked of it here. */
    SAYS("int32_t", int32_t, INT32_MIN, 3, "-2147483648");
    SAYS("int8_t", int8_t, -5, NONE, "-5");
    SAYS("uint8_t", uint8_t, 250, NONE, "250");
    SAYS("uint64_t", uint64_t, UINT64_MAX, NONE, "18446744073709551615");
    SAYS("bool", uint8_t, 1, NONE, "true");
    SAYS("mood", int8_t, -1, NONE, "Sad");
    SAYS("mood", int8_t, 7, NONE, "7");
    FX_CHECK(says("vec2", &(vec2){1, -2.5f}, sizeof(vec2), NONE, "(1, -2.5)"));
    FX_CHECK(says("row", &(row){{"Ana", 3}, 2, {0.5f, 1}}, sizeof(row), 1, "(Ana, 2, (0.5, 1.0))"));
    /* Longer than all the text a call begins with. */
    static char lots[10001];
    memset(lots, 'x', sizeof lots - 1);
    FX_CHECK(says("text", &(fx_reflect_str){lots, sizeof lots - 1}, sizeof(fx_reflect_str), NONE, lots));
}

static void test_join(void) {
    static gasm g;
    memset(&g, 0, sizeof g);
    const gasm_slot param = {16, sizeof(fx_reflect_str)};
    gasm_function(&g, "f", "text:text", 64, NULL, 0, &param, 1, sizeof(fx_reflect_str));
    fx_graph_name dash = gasm_name(&g, "-");
    E(&g, OP(TEXT), 32, dash.offset, dash.len);
    E(&g, OP(JOIN), 16, 4, 16, 32, 16, 32); /* Onto one of what it joins. */
    E(&g, OP(JOIN), 48, 0); /* Of none: text without letters. */
    E(&g, OP(JOIN), 16, 2, 16, 48);
    E(&g, OP(RET), 16);
    gasm_end(&g);
    FX_REQUIRE(load(&g));
    fx_graph_instance *on;
    OK(fx_graph_instance_create(rt, module, 1, NULL, &on));
    fx_reflect_str said;
    FX_CHECK(call(on, &(fx_reflect_str){"a", 1}, &said) && said.len == 4 && !memcmp(said.ptr, "a-a-", 4));
    FX_CHECK(call(on, &(fx_reflect_str){NULL, 0}, &said) && said.len == 2 && !memcmp(said.ptr, "--", 2));
    fx_graph_instance_destroy(on);
}

static void test_equal(void) {
    static gasm g;
    memset(&g, 0, sizeof g);
    const gasm_slot param = {16, sizeof(fx_reflect_str)};
    gasm_function(&g, "f", "text:bool", 64, NULL, 0, &param, 1, 1);
    fx_graph_name word = gasm_name(&g, "door");
    E(&g, OP(TEXT), 32, word.offset, word.len);
    E(&g, OP(EQ_TEXT), 0, 16, 32);
    E(&g, OP(RET), 0);
    gasm_end(&g);
    FX_REQUIRE(load(&g));
    fx_graph_instance *on;
    OK(fx_graph_instance_create(rt, module, 1, NULL, &on));
    const struct { fx_reflect_str text; bool same; } all[] = {{{"door", 4}, true}, {{"dooR", 4}, false}, {{"doors", 5}, false}, {{NULL, 0}, false}};
    for (size_t i = 0; i < 4; i++) {
        uint8_t is = 9;
        FX_CHECK(call(on, &all[i].text, &is) && is == all[i].same);
    }
    fx_graph_instance_destroy(on);
}

static double calculated(uint32_t which, double a, double b, bool is_double) {
    static gasm g;
    memset(&g, 0, sizeof g);
    const gasm_slot param = {16, 8};
    const float single = (float)b;
    double constants[1] = {b};
    if (!is_double) memcpy(constants, &single, 4);
    gasm_function(&g, "f", "double:double", 64, constants, 8, &param, 1, 8);
    if (is_double) {
        E(&g, OP(CALC_F64), 24, 16, 0, which);
    } else {
        E(&g, OP(F64_F32), 32, 16);
        E(&g, OP(CALC_F32), 36, 32, 0, which);
        E(&g, OP(F32_F64), 24, 36);
    }
    E(&g, OP(RET), 24);
    gasm_end(&g);
    FX_REQUIRE(load(&g));
    fx_graph_instance *on;
    OK(fx_graph_instance_create(rt, module, 1, NULL, &on));
    double r = 0;
    FX_CHECK(call(on, &a, &r));
    fx_graph_instance_destroy(on);
    return r;
}

static void test_calc(void) {
    const struct { uint32_t which; double a, b, want; } all[] = {
        {FX_GRAPH_CALC_SIN, 0.5, 0, sin(0.5)}, {FX_GRAPH_CALC_COS, 0.5, 0, cos(0.5)}, {FX_GRAPH_CALC_TAN, 0.5, 0, tan(0.5)},
        {FX_GRAPH_CALC_ASIN, 0.5, 0, asin(0.5)}, {FX_GRAPH_CALC_ASIN, 1.5, 0, asin(1)}, {FX_GRAPH_CALC_ACOS, 0.25, 0, acos(0.25)}, {FX_GRAPH_CALC_ACOS, -3, 0, acos(-1)},
        {FX_GRAPH_CALC_ATAN, 2, 0, atan(2)}, {FX_GRAPH_CALC_ATAN2, 1, -2, atan2(1, -2)}, {FX_GRAPH_CALC_EXP, 1.5, 0, exp(1.5)}, {FX_GRAPH_CALC_LOG, 1.5, 0, log(1.5)},
        {FX_GRAPH_CALC_POW, 2, 0.5, sqrt(2)}, {FX_GRAPH_CALC_MOD, -5.5, 2, -1.5}, {FX_GRAPH_CALC_ROUND, -2.5, 0, -3},
    };
    uint32_t seen = 0;
    for (size_t i = 0; i < sizeof all / sizeof *all; i++) {
        seen |= 1u << all[i].which;
        FX_CHECK(fabs(calculated(all[i].which, all[i].a, all[i].b, true) - all[i].want) < 1e-14);
        FX_CHECK(fabs(calculated(all[i].which, all[i].a, all[i].b, false) - all[i].want) < 1e-6);
    }
    FX_CHECK(seen == (1u << FX_GRAPH_CALC_COUNT) - 1);
}

static bool is_there(void *context, uint64_t thing) {
    if (thing == 9) fx_scripting_raise(4, S("asked"));
    return *(uint64_t *)context == thing;
}

/* Chance, the time and a thing, one function each time. */
static void test_the_rest(void) {
    static gasm g;
    memset(&g, 0, sizeof g);
    const gasm_slot param = {16, 8};
    gasm_function(&g, "f", "uint64_t:double", 48, NULL, 0, &param, 1, 8);
    E(&g, OP(RAND), 24);
    E(&g, OP(RET), 24);
    gasm_end(&g);
    FX_REQUIRE(load(&g));
    fx_graph_instance *on;
    OK(fx_graph_instance_create(rt, module, 1, NULL, &on));
    double x, first[3], sum = 0;
    uint64_t none = 0;
    fx_graph_set_seed(rt, 42);
    for (int i = 0; i < 3; i++) FX_CHECK(call(on, &none, &first[i]));
    FX_CHECK(first[0] != first[1] && first[1] != first[2]);
    fx_graph_set_seed(rt, 42);
    for (int i = 0; i < 3; i++) FX_CHECK(call(on, &none, &x) && x == first[i]);
    double least = 1, most = 0;
    for (int i = 0; i < 20000; i++) {
        call(on, &none, &x);
        sum += x;
        if (x < least) least = x;
        if (x > most) most = x;
    }
    FX_CHECK(least >= 0 && least < 0.01 && most < 1 && most > 0.99 && fabs(sum / 20000 - 0.5) < 0.02);
    fx_graph_instance_destroy(on);

    memset(&g, 0, sizeof g);
    gasm_function(&g, "f", "uint64_t:double", 48, NULL, 0, &param, 1, 8);
    E(&g, OP(NOW), 24);
    E(&g, OP(RET), 24);
    gasm_end(&g);
    FX_REQUIRE(load(&g));
    fx_graph_clock *clock;
    OK(fx_graph_clock_create(rt, &clock));
    fx_graph_instance *other;
    OK(fx_graph_instance_create(rt, module, 1, NULL, &on));
    OK(fx_graph_instance_create(rt, module, 1, clock, &other));
    double before;
    FX_CHECK(call(on, &none, &before) && call(other, &none, &x) && x == 0);
    fx_graph_tick(rt, NULL, 0.25, NULL, NULL);
    fx_graph_tick(rt, NULL, -3, NULL, NULL);
    fx_graph_tick(rt, clock, 2, NULL, NULL);
    FX_CHECK(call(on, &none, &x) && x == before + 0.25 && call(other, &none, &x) && x == 2);
    /* The time of another clock goes on from what the last one said, and stands while that stands. */
    fx_graph_instance_set_time(other, NULL);
    FX_CHECK(call(other, &none, &x) && fabs(x - 2) < 1e-9);
    fx_graph_tick(rt, clock, 5, NULL, NULL);
    FX_CHECK(call(other, &none, &x) && fabs(x - 2) < 1e-9);
    fx_graph_tick(rt, NULL, 0.5, NULL, NULL);
    FX_CHECK(call(other, &none, &x) && fabs(x - 2.5) < 1e-9);
    fx_graph_instance_set_time(on, clock);
    fx_graph_instance_set_time(other, clock);
    fx_graph_tick(rt, NULL, 7, NULL, NULL);
    fx_graph_tick(rt, clock, 1, NULL, NULL);
    FX_CHECK(call(on, &none, &x) && fabs(x - before - 1.75) < 1e-9 && call(other, &none, &x) && fabs(x - 3.5) < 1e-9);
    /* Its clock gone it goes on by the runtime's own. */
    fx_graph_clock_destroy(clock);
    fx_graph_tick(rt, NULL, 1, NULL, NULL);
    FX_CHECK(call(on, &none, &x) && fabs(x - before - 2.75) < 1e-9 && call(other, &none, &x) && fabs(x - 4.5) < 1e-9);
    fx_graph_instance_destroy(on);
    fx_graph_instance_destroy(other);

    memset(&g, 0, sizeof g);
    gasm_function(&g, "f", "uint64_t:uint64_t", 48, (uint8_t[8]){0}, 8, &param, 1, 8);
    E(&g, OP(THERE), 0, 16);
    E(&g, OP(THERE), 1, NONE);
    E(&g, OP(RET), 0);
    gasm_end(&g);
    FX_REQUIRE(load(&g));
    OK(fx_graph_instance_create(rt, module, 5, NULL, &on));
    uint8_t there[8];
    uint64_t thing = 5, alive = 5;
    FX_CHECK(call(on, &none, there) && !there[0] && there[1]);
    FX_CHECK(call(on, &thing, there) && there[0]);
    fx_graph_set_there(rt, is_there, &alive);
    FX_CHECK(call(on, &thing, there) && there[0] && there[1]);
    alive = 6;
    FX_CHECK(call(on, &thing, there) && !there[0] && !there[1]);
    thing = 9;
    FX_CHECK(!call(on, &thing, there));
    fx_graph_set_there(rt, NULL, NULL);
    fx_graph_instance_destroy(on);
}

static void test_refused(void) {
    static gasm g;
    const struct { bool loads; uint32_t code[8], count; } all[] = {
        {true, {OP(JOIN), 0, 2, 16, 32}, 5}, {false, {OP(JOIN), 0, 2, 16, 40}, 5}, {false, {OP(JOIN), 4, 1, 16}, 4}, {false, {OP(JOIN), 0, 33, 16}, 4},
        {false, {OP(JOIN), 0, 9, 16}, 4}, {true, {OP(JOIN), 0, 0}, 3}, {true, {OP(TEXT_OF), 0, 0, 15}, 4}, {false, {OP(TEXT_OF), 0, 0, 16}, 4},
        {false, {OP(TEXT_OF), 0, 1, 0}, 4}, {false, {OP(TEXT_OF), 40, 0, 0}, 4}, {true, {OP(EQ_TEXT), 47, 0, 32}, 4}, {false, {OP(EQ_TEXT), 48, 0, 32}, 4},
        {false, {OP(EQ_TEXT), 0, 4, 32}, 4}, {true, {OP(CALC_F32), 44, 4, 8, FX_GRAPH_CALC_COUNT - 1}, 5}, {false, {OP(CALC_F32), 0, 4, 8, FX_GRAPH_CALC_COUNT}, 5},
        {false, {OP(CALC_F64), 4, 0, 8, 0}, 5}, {false, {OP(CALC_F64), 0, 48, 8, 0}, 5}, {true, {OP(NOW), 40}, 2}, {false, {OP(NOW), 44}, 2}, {false, {OP(RAND), 48}, 2},
        {true, {OP(THERE), 0, NONE}, 3}, {false, {OP(THERE), 48, NONE}, 3}, {false, {OP(THERE), 0, 4}, 3},
    };
    for (size_t i = 0; i < sizeof all / sizeof *all; i++) {
        memset(&g, 0, sizeof g);
        gasm_function(&g, "f", ":", 48, NULL, 0, NULL, 0, 0);
        gasm_socket(&g, "", "int32_t", 44);
        gasm_emit(&g, all[i].code, all[i].count);
        E(&g, OP(RET), NONE);
        gasm_end(&g);
        bool loads = load(&g);
        FX_CHECK(loads == all[i].loads);
        if (loads != all[i].loads) printf("  instruction %d\n", (int)i);
    }
}

int main(void) {
    FX_REQUIRE(fx_reflect_registry_create(&types) == FX_REFLECT_OK);
    FX_REQUIRE(fx_reflect_registry_add_c_types(types) == FX_REFLECT_OK);
#define TYPE(name) fx_reflect_registry_find(types, S(name))
    const fx_reflect_type *f32 = TYPE("float"), *i8 = TYPE("int8_t"), *text, *vec2_type, *made;
    FX_REQUIRE(fx_reflect_registry_define_string(types, "text", sizeof(fx_reflect_str), _Alignof(fx_reflect_str), NULL, &text) == FX_REFLECT_OK);
    fx_reflect_field_desc xy[] = {FX_REFLECT_FIELD(vec2, x, f32), FX_REFLECT_FIELD(vec2, y, f32)};
    fx_reflect_record_desc vec2_desc = {.name = "vec2", .size = sizeof(vec2), .alignment = _Alignof(vec2), .fields = xy, .field_count = 2};
    FX_REQUIRE(fx_reflect_registry_define_record(types, &vec2_desc, &vec2_type) == FX_REFLECT_OK);
    fx_reflect_field_desc fields[] = {FX_REFLECT_FIELD(row, name, text), FX_REFLECT_FIELD(row, place, i8), FX_REFLECT_FIELD(row, at, vec2_type)};
    fx_reflect_record_desc row_desc = {.name = "row", .size = sizeof(row), .alignment = _Alignof(row), .fields = fields, .field_count = 3};
    FX_REQUIRE(fx_reflect_registry_define_record(types, &row_desc, &made) == FX_REFLECT_OK);
    const fx_reflect_member_desc moods[] = {{.name = "Sad", .value = -1}, {.name = "Glad", .value = 1}};
    const fx_reflect_enum_desc mood = {.name = "mood", .tag = i8, .members = moods, .member_count = 2};
    FX_REQUIRE(fx_reflect_registry_define_enum(types, &mood, &made) == FX_REFLECT_OK);
    OK(fx_scripting_api_create(types, &api));
    OK(fx_scripting_host_create(api, NULL, &host));
    OK(fx_graph_runtime_create(host, NULL, &rt));

    test_text_of();
    test_join();
    test_equal();
    test_calc();
    test_the_rest();
    test_refused();

    fx_scripting_host_destroy(host);
    fx_graph_runtime_destroy(rt);
    fx_scripting_api_destroy(api);
    fx_reflect_registry_destroy(types);
    return fx_test_result("fluxion-graph values");
}
