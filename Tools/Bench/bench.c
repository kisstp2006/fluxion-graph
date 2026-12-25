/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/* The VM timed: Flux's fib and loop as graphs would compile them, hooks on
 * one instance and on many, engine calls and calls of a graph's own from a
 * loop, an event to many handlers, waits resumed, and an image loaded.
 *
 *   zig build bench                  timings, printed
 *   zig build bench -- --only hook   only the cases whose name has "hook"
 *   zig build bench -- --rounds 15   more rounds (default 9)
 *
 * Each round repeats the operation until it has taken at least 30 ms; the
 * median and 95th percentile of the rounds are kept. */
#include "../../UnitTests/CoreTest/Graph/graph_asm.h"

#include <stdio.h>
#if defined(_WIN32)
# define WIN32_LEAN_AND_MEAN
# include <windows.h>
static uint64_t now_ns(void) {
    static LARGE_INTEGER f;
    LARGE_INTEGER t;
    if (!f.QuadPart) QueryPerformanceFrequency(&f);
    QueryPerformanceCounter(&t);
    return (uint64_t)((double)t.QuadPart * 1e9 / (double)f.QuadPart);
}
#else
# include <time.h>
static uint64_t now_ns(void) {
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC, &t);
    return (uint64_t)t.tv_sec * 1000000000u + (uint64_t)t.tv_nsec;
}
#endif

#define BATCH 1024
#define WAITING 10000
#define SLEEPERS 1000
#define S(s) (s), sizeof(s) - 1
#define TRY(x)                                                       \
    do {                                                             \
        if ((x) != 0) {                                              \
            fprintf(stderr, "%s:%d: %s failed\n", __FILE__, __LINE__, #x); \
            exit(1);                                                 \
        }                                                            \
    } while (0)

static int rounds = 9;
static const char *only;

typedef void (*bench_fn)(void *context);

static int by_value(const void *a, const void *b) {
    double x = *(const double *)a, y = *(const double *)b;
    return (x > y) - (x < y);
}

static void run(const char *name, uint64_t items, bench_fn f, void *context) {
    if (only && !strstr(name, only)) return;
    f(context);
    uint64_t reps = 1;
    for (;;) {
        uint64_t t = now_ns();
        for (uint64_t i = 0; i < reps; i++) f(context);
        uint64_t took = now_ns() - t;
        if (took >= 30000000 / 16) {
            reps = (reps * 30000000 + took - 1) / took;
            break;
        }
        reps *= 2;
    }
    if (!reps) reps = 1;
    double samples[64];
    for (int r = 0; r < rounds; r++) {
        uint64_t t = now_ns();
        for (uint64_t i = 0; i < reps; i++) f(context);
        samples[r] = (double)(now_ns() - t) / (double)reps;
    }
    qsort(samples, (size_t)rounds, sizeof *samples, by_value);
    int p95 = (rounds * 95 + 99) / 100 - 1;
    double median = samples[rounds / 2], high = samples[p95 < rounds - 1 ? p95 : rounds - 1];
    printf("%-36s%11.3f us%11.3f us%7.1f%%%9.2f ns/item\n", name, median / 1e3, high / 1e3, 100 * (high - median) / median,
           median / (double)items);
    fflush(stdout);
}

/* ------------------------------------------------------------------ the engine and the graph */

static fx_reflect_registry *types;
static fx_scripting_api *api;
static fx_scripting_events *events;
static fx_scripting_host *host;
static fx_graph_runtime *rt;
static fx_scripting_module module;
static uint32_t update_hook, hit_event;
static fx_graph_instance *instances[BATCH];
static fx_graph_clock *sleeping;
static fx_scripting_entry fib_entry, loop_entry, calls_entry, own_entry, waiter_entry, sleeper_entry, nothing_entry;
static void *image;
static size_t image_len;

static void add(void *context, void *const *args, void *result) {
    (void)context;
    *(float *)result = *(float *)args[0] + *(float *)args[1];
}

static void make_graph(void) {
    static gasm g;
    gasm *a = &g;
    float zero = 0;
    uint32_t total = gasm_variable(a, "total", "float", 4, &zero);
    uint32_t math_add = gasm_import(a, FX_GRAPH_IMPORT_FUNCTION, "math.add", "float,float:float");
    uint32_t hit = gasm_import(a, FX_GRAPH_IMPORT_EVENT, "hit", "float");

    /* update(dt): total += dt */
    gasm_function(a, "update", "float:", 32, NULL, 0, (fx_graph_slot[]){{16, 4}}, 1, 0);
    E(a, OP(IN), 20, total, 4);
    E(a, OP(ADD_F32), 20, 20, 16);
    E(a, OP(OUT), total, 20, 4);
    E(a, OP(RET), NONE);
    gasm_end(a);

    /* fib(n): n < 2 ? n : fib(n - 1) + fib(n - 2) */
    int32_t k[2] = {2, 1};
    uint32_t fib = gasm_function(a, "fib", "int32_t:int32_t", 48, k, 8, (fx_graph_slot[]){{16, 4}}, 1, 4);
    E(a, OP(LT_I32), 20, 16, 0);
    E(a, OP(JF), 20, 9);
    E(a, OP(RET), 16);
    E(a, OP(SUB_I32), 24, 16, 4);
    E(a, OP(CALLG), fib, 28, 1, 24);
    E(a, OP(SUB_I32), 24, 16, 0);
    E(a, OP(CALLG), fib, 32, 1, 24);
    E(a, OP(ADD_I32), 28, 28, 32);
    E(a, OP(RET), 28);
    gasm_end(a);

    /* loop(): Flux's loop.flux, total += i * i % 7 for i below 50 million */
    int64_t lk[4] = {0, 1, 7, 50000000};
    gasm_function(a, "loop", ":int64_t", 64, lk, 32, NULL, 0, 8);
    E(a, OP(MOV8), 32, 0);
    E(a, OP(MOV8), 40, 0);
    uint32_t top = gasm_here(a);
    E(a, OP(MUL_I64), 48, 40, 40);
    E(a, OP(MOD_I64), 48, 48, 16);
    E(a, OP(ADD_I64), 32, 32, 48);
    E(a, OP(ADD_I64), 40, 40, 8);
    E(a, OP(LT_I64), 56, 40, 24);
    E(a, OP(JT), 56, top);
    E(a, OP(RET), 32);
    gasm_end(a);

    /* calls(): math.add 1024 times */
    struct { int32_t zero, one, n; float f; } ck = {0, 1, BATCH, 1};
    gasm_function(a, "calls", ":float", 48, &ck, 16, NULL, 0, 4);
    E(a, OP(MOV4), 16, 0);
    E(a, OP(MOV4), 20, 0);
    uint32_t ctop = gasm_here(a);
    E(a, OP(CALL), math_add, 20, 2, 20, 12);
    E(a, OP(ADD_I32), 16, 16, 4);
    E(a, OP(LT_I32), 24, 16, 8);
    E(a, OP(JT), 24, ctop);
    E(a, OP(RET), 20);
    gasm_end(a);

    /* inc(x): x + 1, and own(): inc 1024 times */
    float one = 1;
    uint32_t inc = gasm_function(a, "inc", "float:float", 32, &one, 4, (fx_graph_slot[]){{16, 4}}, 1, 4);
    E(a, OP(ADD_F32), 20, 16, 0);
    E(a, OP(RET), 20);
    gasm_end(a);
    gasm_function(a, "own", ":float", 48, &ck, 16, NULL, 0, 4);
    E(a, OP(MOV4), 16, 0);
    E(a, OP(MOV4), 20, 0);
    uint32_t otop = gasm_here(a);
    E(a, OP(CALLG), inc, 20, 1, 20);
    E(a, OP(ADD_I32), 16, 16, 4);
    E(a, OP(LT_I32), 24, 16, 8);
    E(a, OP(JT), 24, otop);
    E(a, OP(RET), 20);
    gasm_end(a);

    /* on_hit(amount): total += amount */
    uint32_t on_hit = gasm_function(a, "on_hit", "float:", 32, NULL, 0, (fx_graph_slot[]){{16, 4}}, 1, 0);
    a->fns[on_hit].flags = FX_GRAPH_FUNCTION_HANDLER;
    a->fns[on_hit].event = hit;
    E(a, OP(IN), 20, total, 4);
    E(a, OP(ADD_F32), 20, 20, 16);
    E(a, OP(OUT), total, 20, 4);
    E(a, OP(RET), NONE);
    gasm_end(a);

    /* nothing(): returns */
    gasm_function(a, "nothing", ":", 16, NULL, 0, NULL, 0, 0);
    E(a, OP(RET), NONE);
    gasm_end(a);

    /* waiter(): wait 0, then total += 1 */
    float wk[2] = {0, 1};
    gasm_function(a, "waiter", ":", 32, wk, 8, NULL, 0, 0);
    E(a, OP(WAIT), 0);
    E(a, OP(IN), 16, total, 4);
    E(a, OP(ADD_F32), 16, 16, 4);
    E(a, OP(OUT), total, 16, 4);
    E(a, OP(RET), NONE);
    gasm_end(a);

    /* sleeper(): waits for longer than any bench runs */
    float very_long = 1e9f;
    gasm_function(a, "sleeper", ":", 16, &very_long, 4, NULL, 0, 0);
    E(a, OP(WAIT), 0);
    E(a, OP(RET), NONE);
    gasm_end(a);
    image = gasm_image(a, &image_len);
}

static void make_engine(void) {
    TRY(fx_reflect_registry_create(&types));
    TRY(fx_reflect_registry_add_c_types(types));
    const fx_reflect_type *f32 = fx_reflect_registry_find(types, S("float"));
    TRY(fx_scripting_api_create(types, &api));
    const fx_reflect_type *two[] = {f32, f32};
    fx_scripting_function_desc add_desc = {.name = "math.add", .params = two, .param_count = 2, .result = f32, .invoke = add};
    TRY(fx_scripting_api_add_function(api, &add_desc, NULL));
    TRY(fx_scripting_api_add_event(api, &(fx_scripting_event_desc){.name = "hit", .payload = f32}, &hit_event));
    TRY(fx_scripting_api_add_hook(api, &(fx_scripting_hook_desc){.name = "update", .params = two, .param_count = 1}, &update_hook));
    TRY(fx_scripting_events_create(api, &events));
    TRY(fx_scripting_host_create(api, events, &host));
    TRY(fx_graph_runtime_create(host, NULL, &rt));
    make_graph();
    TRY(fx_scripting_host_load(host, S("res://bench.fxgb"), image, image_len, &module));
    for (int i = 0; i < BATCH; i++) TRY(fx_graph_instance_create(rt, module, (uint64_t)i, NULL, &instances[i]));
    TRY(fx_scripting_host_entry(host, module, S("fib"), &fib_entry));
    TRY(fx_scripting_host_entry(host, module, S("loop"), &loop_entry));
    TRY(fx_scripting_host_entry(host, module, S("calls"), &calls_entry));
    TRY(fx_scripting_host_entry(host, module, S("own"), &own_entry));
    TRY(fx_scripting_host_entry(host, module, S("waiter"), &waiter_entry));
    TRY(fx_scripting_host_entry(host, module, S("sleeper"), &sleeper_entry));
    TRY(fx_scripting_host_entry(host, module, S("nothing"), &nothing_entry));
}

/* ------------------------------------------------------------------ the cases */

static void fib32(void *context) {
    (void)context;
    int32_t n = 32, r;
    void *args[] = {&n};
    fib_entry.call(fib_entry.context, instances[0], args, &r);
    if (r != 2178309) exit(2);
}

static void loop50m(void *context) {
    (void)context;
    int64_t r;
    loop_entry.call(loop_entry.context, instances[0], NULL, &r);
    if (r != 99999998) exit(3);
}

static void entry_loop(void *context) {
    const fx_scripting_entry *e = context;
    float r;
    e->call(e->context, instances[0], NULL, &r);
}

static void entry_empty(void *context) {
    (void)context;
    for (int i = 0; i < BATCH; i++) nothing_entry.call(nothing_entry.context, instances[0], NULL, NULL);
}

static void hook_one(void *context) {
    (void)context;
    float dt = 0.016f;
    void *args[] = {&dt};
    for (int i = 0; i < BATCH; i++) fx_scripting_host_call_hook(host, module, update_hook, instances[0], args, NULL);
}

static void hook_all(void *context) {
    (void)context;
    float dt = 0.016f;
    void *args[] = {&dt};
    fx_scripting_host_call_hook_all(host, module, update_hook, (void *const *)instances, BATCH, args);
}

static void emit_all(void *context) {
    (void)context;
    float amount = 1;
    fx_scripting_emit(events, hit_event, &amount);
}

static void wait_resume(void *context) {
    (void)context;
    for (int i = 0; i < BATCH; i++) waiter_entry.call(waiter_entry.context, instances[i], NULL, NULL);
    if (fx_graph_tick(rt, NULL, 0, NULL, NULL) != BATCH) exit(4);
}

static bool may_run(void *context, fx_graph_instance *instance, void *tag) {
    (void)context, (void)tag;
    return instance != NULL;
}

static void waits_none_due(void *context) {
    if (fx_graph_tick(rt, sleeping, 0.001, context ? may_run : NULL, NULL)) exit(5);
}

static void load_image(void *context) {
    (void)context;
    fx_scripting_module m;
    TRY(fx_scripting_host_load(host, S("res://loaded.fxgb"), image, image_len, &m));
    fx_scripting_host_unload(host, m);
}

int main(int argc, char **argv) {
    for (int i = 1; i < argc; i++) {
        const char *value = i + 1 < argc ? argv[i + 1] : "";
        if (!strcmp(argv[i], "--only")) only = value, i++;
        else if (!strcmp(argv[i], "--rounds")) rounds = atoi(value), i++;
        else {
            fprintf(stderr, "unknown argument: %s\n", argv[i]);
            return 1;
        }
    }
    if (rounds < 1) rounds = 1;
    if (rounds > 64) rounds = 64;
    make_engine();
    printf("%-36s%14s%14s%8s%17s\n", "case", "median", "p95", "spread", "per item");
    /* fib(32) makes 7049155 calls; the loop runs 50 million times. */
    run("fib-32", 7049155, fib32, NULL);
    run("loop-50m", 50000000, loop50m, NULL);
    run("engine-call-in-loop-x1024", BATCH, entry_loop, &calls_entry);
    run("own-call-in-loop-x1024", BATCH, entry_loop, &own_entry);
    run("entry-empty-x1024", BATCH, entry_empty, NULL);
    run("hook-one-instance-x1024", BATCH, hook_one, NULL);
    run("hook-all-1024-instances", BATCH, hook_all, NULL);
    run("emit-to-1024-handlers", BATCH, emit_all, NULL);
    run("wait-resume-x1024", BATCH, wait_resume, NULL);
    /* A world where all wait and none is due. */
    TRY(fx_graph_clock_create(rt, &sleeping));
    fx_graph_instance *sleepers[SLEEPERS];
    for (int i = 0; i < SLEEPERS; i++) TRY(fx_graph_instance_create(rt, module, (uint64_t)i, sleeping, &sleepers[i]));
    for (int i = 0; i < WAITING; i++) sleeper_entry.call(sleeper_entry.context, sleepers[i % SLEEPERS], NULL, NULL);
    run("waits-none-due-x10000", WAITING, waits_none_due, NULL);
    run("waits-none-due-asked-x10000", WAITING, waits_none_due, "asked");
    for (int i = 0; i < SLEEPERS; i++) fx_graph_instance_destroy(sleepers[i]);
    run("load-image", 1, load_image, NULL);

    for (int i = 0; i < BATCH; i++) fx_graph_instance_destroy(instances[i]);
    fx_scripting_host_destroy(host);
    fx_graph_runtime_destroy(rt);
    fx_scripting_events_destroy(events);
    fx_scripting_api_destroy(api);
    fx_reflect_registry_destroy(types);
    free(image);
    return 0;
}
