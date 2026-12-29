/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/*
 * The runtime: images loaded and checked, instances and their event
 * handlers. The interpreter is in fluxion_graph_vm.inl, what it does with
 * components in fluxion_graph_components.inl, sines, text and chance in
 * fluxion_graph_values.inl, what it tells who watches and what it counts for
 * them in fluxion_graph_watch.inl, where that goes in fluxion_graph_seen.inl,
 * the calls that wait in fluxion_graph_waits.inl.
 */
#include "fluxion_graph.h"

#include <assert.h>
#include <float.h>
#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>
#if !defined(__GNUC__) && !defined(__clang__)
# include <intrin.h>
#endif

uint32_t fx_graph_abi_version(void) { return FX_GRAPH_ABI_VERSION; }

/* Each thread that runs graphs has a stack this big, made the first time:
 * a fixed one, so a pointer into it outlives a call that runs a graph
 * again, and recursion that never ends raises instead of eating memory. */
#define STACK_SIZE (1u << 20)
/* The most arguments a CALL or CALLG gives. */
#define MAX_ARGS 32u

/* ------------------------------------------------------------------ helpers */

/* A literal and its length. */
#define S(s) s, sizeof(s) - 1

/* Memory aligned to 16 bytes, whatever malloc gives. */
static void *aalloc(size_t size) {
    uint8_t *raw = malloc(size + 16);
    if (!raw) return NULL;
    uint8_t *p = (uint8_t *)(((uintptr_t)raw + 16) & ~(uintptr_t)15);
    p[-1] = (uint8_t)(p - raw);
    return p;
}

static void afree(void *p) {
    if (p) free((uint8_t *)p - ((uint8_t *)p)[-1]);
}

static bool grow(void **items, uint32_t *capacity, uint32_t count, size_t size) {
    if (count < *capacity) return true;
    uint32_t next = *capacity ? *capacity * 2 : 8;
    void *p = realloc(*items, (size_t)next * size);
    if (!p) return false;
    *items = p;
    *capacity = next;
    return true;
}

/* Room for count items. */
static bool reserve(void **items, uint32_t *capacity, uint32_t count, size_t size) {
    if (count <= *capacity) return true;
    uint32_t next = *capacity ? *capacity : 8;
    while (next < count) next *= 2;
    void *p = realloc(*items, (size_t)next * size);
    if (!p) return false;
    *items = p;
    *capacity = next;
    return true;
}

/* A value's bytes: the sizes graphs move most, without a call to memcpy. */
static FX_ALWAYS_INLINE void copy(uint8_t *to, const uint8_t *from, uint32_t n) {
    if (FX_LIKELY(n == 4)) memcpy(to, from, 4);
    else if (n == 8) memcpy(to, from, 8);
    else {
        for (; n >= 8; n -= 8, to += 8, from += 8) memcpy(to, from, 8);
        for (; n; n--) *to++ = *from++;
    }
}

static bool same(const char *a, size_t alen, const char *b, size_t blen) { return alen == blen && memcmp(a, b, alen) == 0; }

/* ------------------------------------------------------------------ the runtime's state */

typedef struct unit unit;
typedef struct fiber fiber;
typedef struct open_call open_call;

/* An entry's context says which function of which unit it is in numbers, for a
 * host may keep an entry longer than its unit is there: the unit's in the upper
 * half, the function's in the lower. */
#define FUNCTION_BITS (sizeof(uintptr_t) * 4)
#define FUNCTION_MASK (((uintptr_t)1 << FUNCTION_BITS) - 1)

/* What an import is found as: a function's call, or an event some code waits
 * for. */
typedef struct callee {
    fx_reflect_invoke_fn invoke;
    void *context;
    /* The text of its result, or of what the event carries, in the unit's
     * texts; and how many bytes that is. */
    uint32_t text_first, text_count, size;
    bool heard;
} callee;

/* What an import of a component, or of a field of one, is found as. */
typedef struct component {
    fx_scripting_component_ops ops;
    void *context;
    /* The field: where it is in the component and how big, or its calls if it
     * is a property; and its text, in the unit's texts. */
    uint32_t offset, size;
    const fx_reflect_field *property;
    uint32_t text_first, text_count;
    bool settable;
    /* A field that is copied as it is: no property, and no text in it. */
    bool plain;
} component;

/* Some of the unit's texts. */
typedef struct text_span {
    uint32_t first, count;
} text_span;

/* A socket's value in its frame, and the text in it. */
typedef struct socket_place {
    uint32_t offset, size;
    text_span texts;
    /* It holds a list or a map: its bytes lead to what is another's. Or it is 4
     * bytes and no more, as most values are. */
    bool lists, is_number;
} socket_place;

struct unit {
    fx_graph_runtime *rt;
    /* No other unit of the process has it, nor had: the upper half of its
     * entries' contexts. */
    uintptr_t serial;
    fx_scripting_module module;
    uint8_t *bytes;
    const fx_graph_header *h;
    const char *strings;
    const fx_graph_import *imports;
    const fx_graph_function *fns;
    const fx_graph_slot *slots;
    const fx_graph_variable *vars;
    const uint8_t *consts;
    const uint32_t *code;
    const fx_graph_line *lines;
    const fx_graph_socket *sockets;
    const fx_graph_message *messages;
    /* Per import: a function's invoke, an event's id, a component. */
    callee *calls;
    uint32_t *events;
    component *components;
    const fx_reflect_type **var_types, **socket_types, **slot_types;
    /* Where text is: in a call's result, a function's frame from its
     * parameters, the instance from its variables, each variable's in order. */
    uint32_t *texts;
    uint32_t text_count, text_capacity;
    text_span *fn_texts, *var_texts;
    /* What the marks are, once somebody asks: in the code's order, and the
     * place of each in that order by the word it stands at. */
    fx_graph_mark_info *marks;
    uint32_t *mark_at;
    uint32_t mark_count;
    socket_place *sockets_at;
    /* Calls that waited in the code before, ended when this took its place. */
    size_t cut;
    char *path;
    size_t path_len;
    /* In the runtime's list of those unloaded while a graph ran. */
    unit *next_gone;
};

typedef struct listener {
    fx_graph_instance *inst;
    /* The handler, or FX_GRAPH_NONE: the calls that wait hear it. */
    uint32_t function;
} listener;

struct fx_graph_instance {
    /* What each call needs stands together. */
    unit *u;
    uint8_t *memory;
    uint64_t self;
    /* In the runtime's list: the one made next, and the one made before it. */
    fx_graph_instance *prev, *next;
    /* NULL once it is destroyed: while a graph runs, which may be its own, it
     * is freed later. */
    fx_graph_clock *clock;
    void *tag;
    /* Its marks come to something: the watch is told of each, or they are
     * counted in seen. */
    bool watched, told;
    const fx_graph_seen *seen;
    fx_graph_runtime *rt;
    fx_scripting_module module;
    /* Its calls that wait, the newest first. */
    fiber *waits;
    listener *listeners;
    fx_scripting_subscription *subs;
    uint32_t sub_count;
    /* A byte for each variable, 1 for one that keeps what it holds as a reload
     * gives it another initial value; NULL while there is none. */
    uint8_t *kept;
    /* What NOW says: the seconds of this clock, and what the clocks before it
     * had counted more. */
    fx_graph_clock *time;
    double ahead;
};


typedef struct text_chunk text_chunk;

/* What a call waits for. */
typedef enum wait_kind { WAIT_FOR_TIME, WAIT_FOR_EVENT, WAIT_FOR_FUNCTION } wait_kind;

/* A call that waits: its frames, copied off the stack, and the text they
 * may point at. What each wait needs first, what few do after it. */
struct fiber {
    unit *u;
    fx_graph_instance *inst;
    /* In its instance's list: the one that began next, and the one before
     * it. That one is also the next in a list of those let go of. */
    fiber *newer, *next;
    uint8_t *frames;
    uint32_t size, capacity, frame, pc;
    /* Its place in its clock's line. */
    uint32_t place;
    uint32_t text_count;
    wait_kind kind;
    /* What it waits for came. */
    bool came;
    uint32_t text_capacity;
    text_chunk **texts;
    uint32_t import, came_at, given_at;
    /* What came with it, if it gave anything. */
    uint8_t *given;
    uint64_t number;
    fx_graph_ended_fn ended;
    void *ended_context;
    /* The stack that made its text, if it has any: a thread's alone. */
    const void *thread;
};

/* A place in a clock's line: kept apart from the call, so a tick that lets
 * none go on reads the line alone. */
typedef struct waiting {
    /* NULL: a gap. */
    fiber *call;
    /* Its instance's. */
    void *tag;
    /* Left to wait. */
    double seconds;
    /* The clock's, when it began. */
    uint32_t frame;
    /* It may be over before its seconds are: the call knows. */
    bool listens;
} waiting;

struct fx_graph_clock {
    fx_graph_runtime *rt;
    /* In the order they began waiting. */
    waiting *line;
    uint32_t count, capacity, gaps;
    uint32_t frame;
    /* All that it counted. */
    double seconds;
    /* A frame begun and not ticked yet. */
    bool frame_begun;
    bool ticking, gone;
    fx_graph_clock *next;
};

/* A number an engine function that takes time is finished by: its place
 * here, and how often the place was used before. */
typedef struct later {
    uint32_t generation, next_free;
    bool taken;
    /* NULL while the function has not returned. */
    fiber *call;
} later;

struct fx_graph_runtime {
    fx_scripting_host *host;
    fx_scripting_events *events;
    uint32_t id;
    uint64_t budget;
    fx_graph_watch_fn watch;
    void *watch_context;
    fx_graph_said_fn said;
    void *said_context;
    fx_graph_there_fn there;
    void *there_context;
    /* What its next number by chance comes from. */
    uint64_t chance;
    fx_graph_instance *instances;
    /* Those destroyed while a graph ran, which may be one of theirs; and code
     * unloaded then. */
    fx_graph_instance *gone;
    unit *gone_units;
    /* The runtime's own, and the host's. */
    fx_graph_clock clock, *clocks;
    size_t waiting;
    /* The call that began to wait last. */
    fiber *suspended;
    /* What the function called last is to be finished by. */
    uint64_t begun;
    /* Fibers done with, their frames kept for the next wait. */
    fiber *spare;
    later *laters;
    uint32_t later_count, later_capacity;
    /* The first free one, counted from 1; 0 for none. */
    uint32_t free_later;
    open_call *open;
    char *name;
    char **extensions;
    size_t extension_count;
};

typedef struct frame_head {
    uint32_t function;
    /* The caller's: where it goes on, where the result goes, its frame;
     * FX_GRAPH_NONE for the call's first frame. */
    uint32_t ret_pc, ret_result, caller;
} frame_head;

/* Text copied for the calls running on a thread, one after another. A
 * chunk goes when neither the thread nor a waiting call holds it. */
struct text_chunk {
    uint32_t holders, capacity;
    char bytes[];
};

#define FIRST_TEXT_CHUNK 4096u

typedef struct vm_stack {
    uint8_t *base;
    /* Where it is free from; 0 when no graph runs on the thread. */
    size_t top;
    /* The runs in the middle of another; and that one more was too many. */
    uint32_t nested;
    bool too_deep;
    /* Where the component a field was last reached in is, and on which thing; 0
     * once anything ran that may have moved it. */
    uint64_t thing;
    uint8_t *found;
    const component *found_as;
    /* The instance made after the one the host called last. Only compared: it
     * may be gone. */
    const fx_graph_instance *following;
    /* The chunk text is copied into, and how much of it is taken. */
    text_chunk *fill;
    uint32_t used;
    /* Chunks filled before it, and the ones resumed calls brought back:
     * held until the next outermost call starts. */
    text_chunk **held;
    uint32_t held_count, held_capacity;
    /* The biggest let go of, for the next fill. */
    text_chunk *spare;
} vm_stack;

static _Thread_local vm_stack stack;

static void release_chunk(text_chunk *c) {
    if (--c->holders) return;
    if (!stack.spare || stack.spare->capacity < c->capacity) {
        free(stack.spare);
        stack.spare = c;
    } else {
        free(c);
    }
}

/* An outermost call begins, or goes on: the text of the calls before goes. */
static FX_NOINLINE void forget_text(vm_stack *st) {
    for (uint32_t i = 0; i < st->held_count; i++) release_chunk(st->held[i]);
    st->held_count = 0;
    if (st->fill && st->fill->holders > 1) release_chunk(st->fill), st->fill = NULL;
    st->used = 0;
}

/* A chunk to fill with at least len bytes free, the one filled held. */
static FX_NOINLINE bool next_chunk(vm_stack *st, size_t len) {
    if (len > UINT32_MAX / 4) return false;
    uint32_t want = st->fill && st->fill->capacity > FIRST_TEXT_CHUNK / 2 ? st->fill->capacity * 2 : FIRST_TEXT_CHUNK;
    if (want < len) want = (uint32_t)len;
    if (st->fill && !grow((void **)&st->held, &st->held_capacity, st->held_count, sizeof *st->held)) return false;
    text_chunk *c = st->spare;
    if (c && c->capacity >= len) {
        st->spare = NULL;
    } else if ((c = malloc(sizeof *c + want))) {
        c->capacity = want;
    } else {
        return false;
    }
    c->holders = 1;
    if (st->fill) st->held[st->held_count++] = st->fill;
    st->fill = c;
    st->used = 0;
    return true;
}

/* Each text at at + places[i] - from copied for the calls running; false
 * when there is no memory for it. */
static FX_NOINLINE bool keep_texts(vm_stack *st, uint8_t *at, const uint32_t *places, uint32_t count, uint32_t from) {
    for (uint32_t i = 0; i < count; i++) {
        uint8_t *p = at + places[i] - from;
        fx_reflect_str s;
        memcpy(&s, p, sizeof s);
        if (!s.len) continue;
        if (FX_UNLIKELY(!st->fill || st->fill->capacity - st->used < s.len) && !next_chunk(st, s.len)) return false;
        char *kept = st->fill->bytes + st->used;
        memcpy(kept, s.ptr, s.len);
        st->used += (uint32_t)s.len;
        s.ptr = kept;
        memcpy(p, &s, sizeof s);
    }
    return true;
}

/* Whether a text at frame + places[i] is one that the calls before made. */
static bool is_of_before(const vm_stack *st, const uint8_t *frame, const uint32_t *places, uint32_t count) {
    if (st->held_count) return true;
    for (uint32_t i = 0; i < count; i++) {
        fx_reflect_str s;
        memcpy(&s, frame + places[i], sizeof s);
        if ((uintptr_t)s.ptr - (uintptr_t)st->fill->bytes < st->fill->capacity) return true;
    }
    return false;
}

/* The text an outermost call is given, copied before the text of the calls
 * before it goes: it may be what one of them gave. */
static FX_NOINLINE bool keep_arguments(vm_stack *st, uint8_t *frame, const uint32_t *places, uint32_t count) {
    if (!(st->used | st->held_count)) return keep_texts(st, frame, places, count, 0);
    if (!is_of_before(st, frame, places, count)) {
        forget_text(st);
        return keep_texts(st, frame, places, count, 0);
    }
    if (st->used) {
        if (!grow((void **)&st->held, &st->held_capacity, st->held_count, sizeof *st->held)) return false;
        st->held[st->held_count++] = st->fill;
        st->fill = NULL;
        st->used = 0;
    }
    const uint32_t before = st->held_count;
    const bool ok = keep_texts(st, frame, places, count, 0);
    for (uint32_t i = 0; i < before; i++) release_chunk(st->held[i]);
    st->held_count -= before;
    if (st->held_count) memmove(st->held, st->held + before, st->held_count * sizeof *st->held);
    return ok;
}

/* A variable's text: bytes of its own, none for empty text; empty when
 * there is no memory for it. */
static bool own_text(fx_reflect_str *s) {
    char *p = s->len ? malloc(s->len) : NULL;
    if (p) memcpy(p, s->ptr, s->len);
    bool ok = p || !s->len;
    *s = p ? (fx_reflect_str){p, s->len} : (fx_reflect_str){"", 0};
    return ok;
}

static void free_text(fx_reflect_str s) {
    if (s.len) free((void *)s.ptr);
}

uint32_t fx_graph_node_at(const fx_graph_header *image, uint32_t function, uint32_t pc) {
    if (!image) return FX_GRAPH_NONE;
    const fx_graph_line *lines = (const fx_graph_line *)((const uint8_t *)image + image->lines.offset);
    /* The last line at or before pc, in this function. */
    size_t lo = 0, hi = image->lines.count;
    while (lo < hi) {
        size_t mid = (lo + hi) / 2;
        const fx_graph_line *l = &lines[mid];
        if (l->function < function || (l->function == function && l->pc <= pc)) lo = mid + 1;
        else hi = mid;
    }
    return lo && lines[lo - 1].function == function ? lines[lo - 1].node : FX_GRAPH_NONE;
}

/* The VM raising, where: the module's file and the node as the line. */
static FX_NOINLINE void raise_text(unit *u, uint32_t function, uint32_t pc, int32_t code, const char *message, size_t len) {
    uint32_t node = fx_graph_node_at(u->h, function, pc);
    fx_scripting_raise_at(code, u->path, u->path_len, node == FX_GRAPH_NONE ? 0 : node, 0, message, len);
}

static FX_NOINLINE void raise_at_node(unit *u, uint32_t function, uint32_t pc, int32_t code, const char *message) {
    raise_text(u, function, pc, code, message, strlen(message));
}

/* An engine function raised: say which node called it, if it did not say where. */
static FX_NOINLINE void locate_raise(unit *u, uint32_t function, uint32_t pc) {
    fx_scripting_error e;
    if (!fx_scripting_take_error(&e)) return;
    if (e.file.len) {
        fx_scripting_raise_at(e.code, e.file.ptr, e.file.len, e.line, e.column, e.message.ptr, e.message.len);
        return;
    }
    uint32_t node = fx_graph_node_at(u->h, function, pc);
    char message[1024];
    size_t len = e.message.len < sizeof message ? e.message.len : sizeof message;
    memcpy(message, e.message.ptr, len);
    fx_scripting_raise_at(e.code, u->path, u->path_len, node == FX_GRAPH_NONE ? 0 : node, 0, message, len);
}

/* What a call raised, as the module's diagnostic: for the calls no one
 * waits on - event handlers, resumed waits. */
static void report_raise(fx_graph_runtime *rt, fx_scripting_module module) {
    fx_scripting_error e;
    if (!fx_scripting_take_error(&e)) return;
    fx_scripting_diagnostic d = {FX_SCRIPTING_ERROR, e.line, e.column, e.file, e.message, e.code};
    fx_scripting_report(rt->host, module, &d);
}

/* After the engine ran in the middle of a call of inst, whose code is u's:
 * whether the call ends there. Something was raised, or the engine unloaded or
 * reloaded that very code, and inst's variables lie elsewhere now. */
static FX_ALWAYS_INLINE bool must_end(const unit *u, const fx_graph_instance *inst) { return fx_scripting_raised() || inst->u != u; }

/* The thread's stack, made the first time it runs a graph; NULL if there
 * is no memory for it. */
static vm_stack *thread_stack(void) {
    vm_stack *st = &stack;
    if (FX_UNLIKELY(!st->base) && !(st->base = aalloc(STACK_SIZE))) return NULL;
    return st;
}

/* The rare instructions, kept out of the interpreter's function: it is the slower the more it holds. */
static FX_NOINLINE fx_graph_outcome suspend(unit *u, fx_graph_instance *inst, const uint8_t *base, uint32_t fo, const uint32_t *ip, uint64_t number);
static FX_NOINLINE fx_graph_outcome begin_call(unit *u, const fx_graph_instance *inst, vm_stack *st, uint8_t *base, uint32_t fo, const uint32_t *ip);
static FX_NOINLINE bool assign_variable(const unit *u, uint32_t i, uint8_t *memory, const uint8_t *value);

#include "fluxion_graph_components.inl"
#include "fluxion_graph_watch.inl"
#include "fluxion_graph_vm.inl"

/* ------------------------------------------------------------------ calls */

/* A run begins at pc, in the middle of another on this thread. False, and
 * raised, when as many are in one another as may be; from then on none more
 * begins until all but the first have ended, or two that set each other off
 * twice would take turns for ever. */
static bool go_deeper(vm_stack *st, unit *u, uint32_t function, uint32_t pc) {
    if (st->nested == FX_GRAPH_MOST_NESTED) st->too_deep = true;
    if (!st->too_deep) return st->nested++, true;
    raise_at_node(u, function, pc, FX_GRAPH_ERROR_STACK, "graphs that set each other off, too deep in one another");
    return false;
}

static void come_back(vm_stack *st) {
    if (!--st->nested) st->too_deep = false;
}

/* function of u on inst, from its first instruction; before: the stack's top. */
static FX_ALWAYS_INLINE fx_graph_outcome run_from(vm_stack *st, const size_t before, unit *u, fx_graph_instance *inst, uint32_t function,
                                                  void *const *args, void *result) {
    const fx_graph_function *fn = &u->fns[function];
    const size_t rb = (before + 15) & ~(size_t)15;
    if (FX_UNLIKELY(rb + sizeof(frame_head) + fn->frame_size > STACK_SIZE)) {
        raise_at_node(u, function, 0, FX_GRAPH_ERROR_STACK, "the graph stack is full");
        return FX_GRAPH_RAISED;
    }
    uint8_t *base = st->base + rb;
    *(frame_head *)base = (frame_head){function, FX_GRAPH_NONE, FX_GRAPH_NONE, FX_GRAPH_NONE};
    uint8_t *f = base + sizeof(frame_head);
    copy(f, u->consts + fn->constants, fn->constants_size);
    const fx_graph_slot *params = u->slots + fn->params;
    for (uint32_t i = 0; i < fn->param_count; i++) copy(f + params[i].offset, args[i], params[i].size);
    /* Text the caller gave, which may not outlast a wait, kept. */
    const text_span t = u->fn_texts[function];
    if (FX_UNLIKELY(t.count)) {
        if (!(before ? keep_texts(st, f, u->texts + t.first, t.count, 0) : keep_arguments(st, f, u->texts + t.first, t.count))) {
            raise_at_node(u, function, 0, FX_GRAPH_ERROR_OUT_OF_MEMORY, "no memory for the text a call is given");
            return FX_GRAPH_RAISED;
        }
    } else if (FX_UNLIKELY(!before && (st->used | st->held_count))) {
        forget_text(st);
    }
    fx_graph_outcome how = execute(st, u, inst, base, 0, 0, result);
    st->top = before;
    st->thing = 0;
    /* What it gives comes too late for who called it: nothing rather than what was there. */
    if (FX_UNLIKELY(how == FX_GRAPH_WAITS || how == FX_GRAPH_CANCELLED) && result) memset(result, 0, fn->result_size);
    return how;
}

/* In the middle of another run. */
static FX_NOINLINE fx_graph_outcome run_nested(vm_stack *st, unit *u, fx_graph_instance *inst, uint32_t function, void *const *args, void *result) {
    if (!go_deeper(st, u, function, 0)) return FX_GRAPH_RAISED;
    const fx_graph_outcome how = run_from(st, st->top, u, inst, function, args, result);
    come_back(st);
    return how;
}

static FX_ALWAYS_INLINE fx_graph_outcome run(unit *u, fx_graph_instance *inst, uint32_t function, void *const *args, void *result) {
    vm_stack *st = thread_stack();
    if (FX_UNLIKELY(!st)) {
        raise_at_node(u, function, 0, FX_GRAPH_ERROR_OUT_OF_MEMORY, "no memory for the graph stack");
        return FX_GRAPH_RAISED;
    }
    if (FX_UNLIKELY(st->top)) return run_nested(st, u, inst, function, args, result);
    return run_from(st, 0, u, inst, function, args, result);
}

/* Memory on its way into the cache, where the compiler has a word for it. */
#if defined(__GNUC__) || defined(__clang__)
# define FETCH(p) __builtin_prefetch(p)
#else
# define FETCH(p) ((void)(p))
#endif

/* What a call needs of an instance, which may lie on two lines of the cache. */
#define FETCH_INSTANCE(inst) (FETCH(inst), FETCH(&(inst)->tag))

/* A host with thousands of things calls them mostly in the order they were
 * made. While it does, what the next calls need is on its way from memory as
 * this one runs: the variables of the next, and the instance after it. */
static FX_ALWAYS_INLINE void fetch_ahead(const fx_graph_instance *inst) {
    const fx_graph_instance *next = inst->prev;
    const bool in_order = stack.following == inst;
    stack.following = next;
    if (!in_order || !next) return;
    FETCH(next->memory);
    if (next->prev) FETCH_INSTANCE(next->prev);
}

/* Whether inst has the code an entry's context is of; raised if not. */
static FX_ALWAYS_INLINE bool fits_instance(const void *context, const fx_graph_instance *inst) {
    if (FX_LIKELY(inst && inst->u && inst->u->serial == ((uintptr_t)context & ~FUNCTION_MASK))) return true;
    fx_scripting_raise(FX_GRAPH_ERROR_INSTANCE, S("a call of code that is no longer there, or on an instance of another module"));
    return false;
}

/* The host calls a hook, or an entry it was given. */
static void call_entry(void *context, void *instance, void *const *args, void *result) {
    fx_graph_instance *inst = instance;
    if (FX_UNLIKELY(!fits_instance(context, inst))) return;
    fetch_ahead(inst);
    run(inst->u, inst, (uint32_t)((uintptr_t)context & FUNCTION_MASK), args, result);
}

size_t fx_graph_call_each(fx_graph_instance *const *instances, size_t count, const fx_scripting_entry *entry, void *const *args,
                          const uint64_t *changes, fx_graph_outcome *how) {
    *how = FX_GRAPH_RETURNED;
    if (!entry || entry->call != call_entry) {
        fx_scripting_raise(FX_GRAPH_ERROR_INSTANCE, S("a call of no graph's function"));
        *how = FX_GRAPH_RAISED;
        return count;
    }
    const uint32_t function = (uint32_t)((uintptr_t)entry->context & FUNCTION_MASK);
    const uint64_t was = changes ? *changes : 0;
    for (size_t i = 0; i < count; i++) {
        /* What those next need is on its way from memory while this one runs. */
        if (i + 2 < count && instances[i + 2]) FETCH(instances[i + 2]->memory);
        if (i + 5 < count && instances[i + 5]) FETCH_INSTANCE(instances[i + 5]);
        fx_graph_instance *inst = instances[i];
        if (FX_UNLIKELY(!inst || !inst->clock)) continue;
        *how = FX_LIKELY(fits_instance(entry->context, inst)) ? run(inst->u, inst, function, args, NULL) : FX_GRAPH_RAISED;
        if (FX_UNLIKELY(*how != FX_GRAPH_RETURNED || (changes && *changes != was))) return i + 1;
    }
    return count;
}

static void on_event(void *context, uint32_t event, const void *payload) {
    const listener *l = context;
    fx_graph_instance *inst = l->inst;
    /* What a listener before it raised is the sender's. */
    if (!inst->u || FX_UNLIKELY(fx_scripting_raised())) return;
    if (l->function == FX_GRAPH_NONE) {
        fx_graph_instance_hear(inst, event, payload);
        return;
    }
    const void *args[1] = {payload};
    if (run(inst->u, inst, l->function, (void *const *)args, NULL) != FX_GRAPH_RAISED) return;
    /* Too many in one another: those between end with it, and the first of them tells. */
    if (!stack.too_deep) report_raise(inst->rt, inst->module);
}

/* What went while a graph ran, freed: for when none does. */
static void free_gone(fx_graph_runtime *rt);

#include "fluxion_graph_waits.inl"

/* ------------------------------------------------------------------ checking an image */

typedef struct checker {
    unit *u;
    const fx_scripting_api *api;
    fx_reflect_registry *types;
    const char *why;
    uint32_t function, pc;
    /* Per import, once found: its parameters, or its payload, and result. */
    const fx_reflect_type **import_types;
    uint32_t *import_params;
} checker;

static bool fail(checker *c, const char *why) {
    if (!c->why) c->why = why;
    return false;
}

static bool section_ok(const fx_graph_header *h, fx_graph_section s, size_t item, size_t align) {
    if (!s.count) return s.offset <= h->size;
    return s.offset >= sizeof *h && s.offset % align == 0 && (uint64_t)s.offset + (uint64_t)s.count * item <= h->size;
}

static bool name_ok(const unit *u, fx_graph_name n) { return (uint64_t)n.offset + n.len <= u->h->strings.count; }
static const char *text(const unit *u, fx_graph_name n) { return u->strings + n.offset; }

/* Where text is in a value of type t that starts at at, added to the
 * unit's texts. */
static bool text_places(checker *c, const fx_reflect_type *t, uint32_t at) {
    unit *u = c->u;
    switch (fx_reflect_type_kind(t)) {
    case FX_REFLECT_STRING:
        if (fx_reflect_type_size(t) != sizeof(fx_reflect_str)) return fail(c, "a string not held as text");
        if (!grow((void **)&u->texts, &u->text_capacity, u->text_count, sizeof *u->texts)) return fail(c, "out of memory");
        u->texts[u->text_count++] = at;
        return true;
    case FX_REFLECT_RECORD:
        for (size_t i = 0, n = fx_reflect_type_field_count(t); i < n; i++) {
            const fx_reflect_field *f = fx_reflect_type_field_at(t, i);
            if (!f->get && !f->bit_size && !text_places(c, f->type, at + (uint32_t)f->offset)) return false;
        }
        return true;
    case FX_REFLECT_ARRAY: {
        const fx_reflect_type *item = fx_reflect_type_child(t);
        uint32_t before = u->text_count, size = (uint32_t)fx_reflect_type_size(item);
        if (!text_places(c, item, at)) return false;
        for (size_t i = 1, n = fx_reflect_type_count(t); u->text_count != before && i < n; i++)
            if (!text_places(c, item, at + (uint32_t)i * size)) return false;
        return true;
    }
    default:
        return true;
    }
}

/* "a,b:r" from a FUNCTION type's parameters and result, as an import's or a
 * function's signature says them; false if it does not fit. */
static bool signature_of(const fx_reflect_type *fn, size_t skip, char *out, size_t capacity, size_t *len) {
    size_t n = 0, count = fx_reflect_type_param_count(fn);
    for (size_t i = skip; i < count; i++) {
        fx_reflect_str name = fx_reflect_type_name(fx_reflect_type_param_at(fn, i)->type);
        if (n + name.len + 2 > capacity) return false;
        if (i > skip) out[n++] = ',';
        memcpy(out + n, name.ptr, name.len);
        n += name.len;
    }
    out[n++] = ':';
    const fx_reflect_type *r = fx_reflect_type_result(fn);
    if (r) {
        fx_reflect_str name = fx_reflect_type_name(r);
        if (n + name.len > capacity) return false;
        memcpy(out + n, name.ptr, name.len);
        n += name.len;
    }
    *len = n;
    return true;
}

/* The type of each name in a signature's list, before or after its ':'. */
static bool signature_types(checker *c, const char *s, size_t len, const fx_reflect_type **params, uint32_t *count,
                            const fx_reflect_type **result) {
    const char *colon = memchr(s, ':', len), *end = s + len;
    if (!colon) return fail(c, "a signature with no ':'");
    *count = 0;
    for (const char *p = s; p < colon;) {
        const char *comma = memchr(p, ',', (size_t)(colon - p));
        const char *stop = comma ? comma : colon;
        if (*count == MAX_ARGS) return fail(c, "more than 32 parameters");
        const fx_reflect_type *t = fx_reflect_registry_find(c->types, p, (size_t)(stop - p));
        if (!t) return fail(c, "a type the registry does not know");
        params[(*count)++] = t;
        p = comma ? comma + 1 : colon;
    }
    *result = NULL;
    if (colon + 1 < end && !(*result = fx_reflect_registry_find(c->types, colon + 1, (size_t)(end - colon - 1))))
        return fail(c, "a result type the registry does not know");
    return true;
}

/* What a value keeps outside of its own bytes. */
#define KEEPS_TEXT 1u
/* Items, or text that text_places does not find: a copy of its bytes is no copy. */
#define KEEPS_MORE 2u

static uint32_t kept_outside(const fx_reflect_type *t) {
    uint32_t kept = 0;
    switch (fx_reflect_type_kind(t)) {
    case FX_REFLECT_STRING: return KEEPS_TEXT;
    case FX_REFLECT_LIST: case FX_REFLECT_MAP: return KEEPS_MORE;
    case FX_REFLECT_ARRAY: return kept_outside(fx_reflect_type_child(t));
    case FX_REFLECT_OPTIONAL: return kept_outside(fx_reflect_type_child(t)) ? KEEPS_MORE : 0;
    case FX_REFLECT_RECORD: case FX_REFLECT_VARIANT:
        for (size_t i = 0, n = fx_reflect_type_field_count(t); i < n; i++) {
            const fx_reflect_field *f = fx_reflect_type_field_at(t, i);
            if (!f->get) kept |= kept_outside(f->type);
        }
        return kept && fx_reflect_type_kind(t) == FX_REFLECT_VARIANT ? KEEPS_MORE : kept;
    default: return 0;
    }
}

/* An import of a component, or of a field of it: field is "position.x:float",
 * its type kept in type. */
static bool resolve_component(checker *c, component *out, const char *name, size_t name_len, bool whole, const char *field, size_t field_len,
                              const fx_reflect_type **type) {
    uint32_t id = fx_scripting_api_component(c->api, name, name_len);
    if (id == FX_SCRIPTING_NONE) return fail(c, "it uses a component the engine does not have");
    const fx_scripting_component *found = fx_scripting_api_component_at(c->api, id);
    out->ops = found->ops;
    out->context = found->context;
    out->settable = true;
    if (whole) return true;
    const char *colon = memchr(field, ':', field_len), *end = field + field_len;
    if (!colon) return fail(c, "a field with no type");
    const fx_reflect_type *t = found->type;
    const fx_reflect_field *f = NULL;
    size_t offset = 0;
    for (const char *p = field; p <= colon;) {
        const char *dot = memchr(p, '.', (size_t)(colon - p)), *stop = dot ? dot : colon;
        size_t i = fx_reflect_type_kind(t) == FX_REFLECT_RECORD && !(f && f->get) ? fx_reflect_type_field_index(t, p, (size_t)(stop - p)) : SIZE_MAX;
        if (i == SIZE_MAX) return fail(c, "it uses a field its component does not have");
        f = fx_reflect_type_field_at(t, i);
        if (f->bit_size) return fail(c, "it uses a field of single bits");
        t = f->type;
        offset += f->offset;
        out->settable &= f->get ? f->set != NULL : !(f->flags & FX_REFLECT_READ_ONLY_FIELD);
        p = stop + 1;
    }
    fx_reflect_str is = fx_reflect_type_name(t);
    if (!same(is.ptr, is.len, colon + 1, (size_t)(end - colon - 1))) return fail(c, "it uses a field whose type has changed");
    uint32_t kept = kept_outside(t);
    if (kept & KEEPS_MORE) return fail(c, "it uses a field that is a list or holds one");
    *type = t;
    out->offset = (uint32_t)(offset - (f->get ? f->offset : 0));
    out->size = (uint32_t)fx_reflect_type_size(t);
    out->property = f->get ? f : NULL;
    out->settable &= f->get || !kept;
    out->text_first = c->u->text_count;
    if (!text_places(c, t, 0)) return false;
    out->text_count = c->u->text_count - out->text_first;
    out->plain = !out->property && !out->text_count;
    return true;
}

static bool resolve_imports(checker *c) {
    unit *u = c->u;
    uint32_t count = u->h->imports.count;
    u->calls = calloc(count ? count : 1, sizeof *u->calls);
    u->events = calloc(count ? count : 1, sizeof *u->events);
    u->components = calloc(count ? count : 1, sizeof *u->components);
    c->import_types = calloc((size_t)(count ? count : 1) * (MAX_ARGS + 1), sizeof *c->import_types);
    c->import_params = calloc(count ? count : 1, sizeof *c->import_params);
    if (!u->calls || !u->events || !u->components || !c->import_types || !c->import_params) return fail(c, "out of memory");
    char sig[1024];
    for (uint32_t i = 0; i < count; i++) {
        const fx_graph_import *im = &u->imports[i];
        if (!name_ok(u, im->name) || !name_ok(u, im->signature)) return fail(c, "an import's name is out of bounds");
        const char *name = text(u, im->name), *want = text(u, im->signature);
        const fx_reflect_type **types = c->import_types + (size_t)i * (MAX_ARGS + 1);
        size_t len;
        if (im->kind == FX_GRAPH_IMPORT_FUNCTION) {
            uint32_t id = fx_scripting_api_function(c->api, name, im->name.len);
            if (id == FX_SCRIPTING_NONE) return fail(c, "it calls a function the engine does not have");
            const fx_scripting_function *f = fx_scripting_api_function_at(c->api, id);
            if (!signature_of(f->method.type, 0, sig, sizeof sig, &len) || !same(sig, len, want, im->signature.len))
                return fail(c, "it calls a function whose parameters have changed");
            uint32_t n = (uint32_t)fx_reflect_type_param_count(f->method.type);
            if (n > MAX_ARGS) return fail(c, "it calls a function of more than 32 parameters");
            c->import_params[i] = n;
            for (uint32_t k = 0; k < n; k++) types[k] = fx_reflect_type_param_at(f->method.type, k)->type;
            types[MAX_ARGS] = fx_reflect_type_result(f->method.type);
            uint32_t first = u->text_count;
            if (types[MAX_ARGS] && !text_places(c, types[MAX_ARGS], 0)) return false;
            u->calls[i] = (callee){f->method.invoke, f->method.context, first, u->text_count - first,
                                   types[MAX_ARGS] ? (uint32_t)fx_reflect_type_size(types[MAX_ARGS]) : 0, false};
        } else if (im->kind == FX_GRAPH_IMPORT_EVENT) {
            uint32_t id = fx_scripting_api_event(c->api, name, im->name.len);
            if (id == FX_SCRIPTING_NONE) return fail(c, "it uses an event the engine does not have");
            const fx_reflect_type *p = fx_scripting_api_event_at(c->api, id)->payload;
            fx_reflect_str pn = p ? fx_reflect_type_name(p) : (fx_reflect_str){"", 0};
            if (!same(pn.ptr, pn.len, want, im->signature.len)) return fail(c, "it uses an event whose payload has changed");
            types[0] = p;
            u->events[i] = id;
        } else if (im->kind == FX_GRAPH_IMPORT_FIELD || im->kind == FX_GRAPH_IMPORT_COMPONENT) {
            if (!resolve_component(c, &u->components[i], name, im->name.len, im->kind == FX_GRAPH_IMPORT_COMPONENT, want, im->signature.len, types))
                return false;
        } else {
            return fail(c, "an import of an unknown kind");
        }
    }
    return true;
}

/* Frames and instances begin on a boundary of 16 bytes. */
static bool can_lie(checker *c, const fx_reflect_type *t) {
    return fx_reflect_type_alignment(t) <= 16 || fail(c, "a value of a type that lies on boundaries of more than 16 bytes");
}

/* What a parameter is where a caller is given nothing for it, of type t. */
static bool check_parameter(checker *c, uint32_t slot, const fx_reflect_type *t) {
    unit *u = c->u;
    const fx_graph_slot *s = &u->slots[slot];
    if (!can_lie(c, t)) return false;
    if (s->size != fx_reflect_type_size(t)) return fail(c, "a parameter's size is not its type's");
    if (u->slot_types[slot] && u->slot_types[slot] != t) return fail(c, "a parameter of two types");
    u->slot_types[slot] = t;
    if (s->initial == FX_GRAPH_NONE) return true;
    const uint32_t first = u->text_count;
    if (!text_places(c, t, 0)) return false;
    for (uint32_t i = first; i < u->text_count; i++) {
        fx_graph_name n;
        memcpy(&n, u->consts + s->initial + u->texts[i], sizeof n);
        if (!name_ok(u, n)) return fail(c, "a parameter's initial text is out of bounds");
    }
    u->text_count = first;
    return true;
}

static bool check_slots(checker *c) {
    unit *u = c->u;
    const uint32_t count = u->h->slots.count;
    if (!(u->slot_types = calloc(count ? count : 1, sizeof *u->slot_types))) return fail(c, "out of memory");
    for (uint32_t i = 0; i < count; i++) {
        const fx_graph_slot *s = &u->slots[i];
        if (!name_ok(u, s->name)) return fail(c, "a parameter's name is out of bounds");
        if (s->initial != FX_GRAPH_NONE && (uint64_t)s->initial + s->size > u->h->constants.count)
            return fail(c, "a parameter's initial value is out of bounds");
    }
    return true;
}

static bool check_messages(checker *c) {
    unit *u = c->u;
    for (uint32_t i = 0; i < u->h->messages.count; i++) {
        const fx_graph_message *m = &u->messages[i];
        if (!name_ok(u, m->name) || !name_ok(u, m->signature)) return fail(c, "a message's name is out of bounds");
        if ((uint64_t)m->params + m->param_count > u->h->slots.count) return fail(c, "a message's parameters are out of bounds");
        const fx_reflect_type *params[MAX_ARGS], *result;
        uint32_t count;
        if (!signature_types(c, text(u, m->signature), m->signature.len, params, &count, &result)) return false;
        if (count != m->param_count || result) return fail(c, "a message's signature does not match its parameters");
        for (uint32_t k = 0; k < count; k++)
            if (!check_parameter(c, m->params + k, params[k])) return false;
    }
    return true;
}

static bool check_functions(checker *c) {
    unit *u = c->u;
    const fx_graph_header *h = u->h;
    if ((uint64_t)h->functions.count >> FUNCTION_BITS) return fail(c, "more functions than an entry can name");
    if (!(u->fn_texts = calloc(h->functions.count ? h->functions.count : 1, sizeof *u->fn_texts))) return fail(c, "out of memory");
    for (uint32_t i = 0; i < h->functions.count; i++) {
        const fx_graph_function *fn = &u->fns[i];
        c->function = i;
        if (!name_ok(u, fn->name) || !name_ok(u, fn->signature)) return fail(c, "a function's name is out of bounds");
        if (!fn->code_size || (uint64_t)fn->code + fn->code_size > h->code.count) return fail(c, "a function's code is out of bounds");
        if (fn->frame_size % 16 || fn->frame_size > STACK_SIZE / 4) return fail(c, "a function's frame is not a multiple of 16, or too big");
        if (fn->constants_size > fn->frame_size || (uint64_t)fn->constants + fn->constants_size > h->constants.count)
            return fail(c, "a function's constants are out of bounds");
        if ((uint64_t)fn->params + fn->param_count > h->slots.count) return fail(c, "a function's parameters are out of bounds");
        const fx_reflect_type *params[MAX_ARGS], *result;
        uint32_t count;
        if (!signature_types(c, text(u, fn->signature), fn->signature.len, params, &count, &result)) return false;
        if (count != fn->param_count) return fail(c, "a function's signature does not match its parameters");
        for (uint32_t k = 0; k < count; k++) {
            const fx_graph_slot *s = &u->slots[fn->params + k];
            if (!check_parameter(c, fn->params + k, params[k])) return false;
            if (s->offset > fn->frame_size || s->size > fn->frame_size - s->offset)
                return fail(c, "a parameter's slot does not fit its frame");
        }
        u->fn_texts[i].first = u->text_count;
        for (uint32_t k = 0; k < count; k++)
            if (!text_places(c, params[k], u->slots[fn->params + k].offset)) return false;
        u->fn_texts[i].count = u->text_count - u->fn_texts[i].first;
        if (fn->result_size != (result ? fx_reflect_type_size(result) : 0)) return fail(c, "a function's result size is not its type's");
        if (result && !can_lie(c, result)) return false;
        if (fn->flags & FX_GRAPH_FUNCTION_HANDLER) {
            if (fn->event >= h->imports.count || u->imports[fn->event].kind != FX_GRAPH_IMPORT_EVENT)
                return fail(c, "a handler of no event");
            const fx_reflect_type *payload = c->import_types[(size_t)fn->event * (MAX_ARGS + 1)];
            if (fn->param_count != (payload ? 1u : 0u) || (payload && params[0] != payload) || result)
                return fail(c, "a handler whose parameter is not its event's payload");
        }
    }
    return true;
}

static bool check_variables(checker *c) {
    unit *u = c->u;
    const fx_graph_header *h = u->h;
    if (h->instance_align == 0 || h->instance_align > 16 || (h->instance_align & (h->instance_align - 1)))
        return fail(c, "an instance alignment that is no power of two up to 16");
    u->var_types = calloc(h->variables.count ? h->variables.count : 1, sizeof *u->var_types);
    u->var_texts = calloc(h->variables.count ? h->variables.count : 1, sizeof *u->var_texts);
    if (!u->var_types || !u->var_texts) return fail(c, "out of memory");
    for (uint32_t i = 0; i < h->variables.count; i++) {
        const fx_graph_variable *v = &u->vars[i];
        if (!name_ok(u, v->name) || !name_ok(u, v->type)) return fail(c, "a variable's name is out of bounds");
        const fx_reflect_type *t = fx_reflect_registry_find(c->types, text(u, v->type), v->type.len);
        if (!t) return fail(c, "a variable of a type the registry does not know");
        if (!can_lie(c, t)) return false;
        size_t al = fx_reflect_type_alignment(t);
        if (v->size != fx_reflect_type_size(t) || v->offset > h->instance_size || v->size > h->instance_size - v->offset ||
            (al && v->offset % al) || al > h->instance_align)
            return fail(c, "a variable that does not fit the instance");
        if (v->initial != FX_GRAPH_NONE && (uint64_t)v->initial + v->size > h->constants.count)
            return fail(c, "a variable's initial value is out of bounds");
        u->var_types[i] = t;
        for (uint32_t k = 0; k < i; k++) {
            const fx_graph_variable *w = &u->vars[k];
            if (v->size && w->size && v->offset < w->offset + w->size && w->offset < v->offset + v->size)
                return fail(c, "two variables in the same place");
        }
        /* Its text in order, each named in the strings by its initial value. */
        text_span *s = &u->var_texts[i];
        s->first = u->text_count;
        if (!text_places(c, t, v->offset)) return false;
        s->count = u->text_count - s->first;
        uint32_t *places = u->texts + s->first;
        for (uint32_t k = 1; k < s->count; k++)
            for (uint32_t j = k; j && places[j - 1] > places[j]; j--) {
                uint32_t p = places[j];
                places[j] = places[j - 1], places[j - 1] = p;
            }
        for (uint32_t k = 0; k < s->count; k++) {
            if (k && places[k] - places[k - 1] < sizeof(fx_reflect_str)) return fail(c, "two texts in the same place");
            fx_graph_name n;
            if (v->initial == FX_GRAPH_NONE) continue;
            memcpy(&n, u->consts + v->initial + (places[k] - v->offset), sizeof n);
            if (!name_ok(u, n)) return fail(c, "a variable's initial text is out of bounds");
        }
    }
    return true;
}

/* The types of what the marks show; where each is, the code that has the mark
 * says. */
static bool check_sockets(checker *c) {
    unit *u = c->u;
    const uint32_t count = u->h->sockets.count;
    if (!(u->socket_types = calloc(count ? count : 1, sizeof *u->socket_types))) return fail(c, "out of memory");
    for (uint32_t i = 0; i < count; i++) {
        const fx_graph_socket *s = &u->sockets[i];
        if (!name_ok(u, s->pin) || !name_ok(u, s->type)) return fail(c, "a socket's name is out of bounds");
        if (!(u->socket_types[i] = fx_reflect_registry_find(c->types, text(u, s->type), s->type.len)))
            return fail(c, "a socket of a type the registry does not know");
        /* What reads its text takes it to be held as text is. */
        const uint32_t before = u->text_count;
        if (!text_places(c, u->socket_types[i], 0)) return false;
        u->text_count = before;
    }
    return true;
}

/* Whether bytes offset .. offset + size of the instance reach a variable's
 * text, which only IN_TEXT and OUT_TEXT may. */
static bool touches_text(const unit *u, uint32_t offset, uint32_t size) {
    for (uint32_t i = 0; i < u->h->variables.count; i++)
        for (uint32_t k = 0; k < u->var_texts[i].count; k++) {
            uint32_t p = u->texts[u->var_texts[i].first + k];
            if (p < offset + size && offset < p + sizeof(fx_reflect_str)) return true;
        }
    return false;
}

#include "fluxion_graph_verify.inl"

static void free_unit(unit *u) {
    if (!u) return;
    afree(u->bytes);
    free(u->calls);
    free(u->events);
    free(u->components);
    free(u->var_types);
    free(u->socket_types);
    free(u->slot_types);
    free(u->texts);
    free(u->fn_texts);
    free(u->var_texts);
    free(u->marks);
    free(u->mark_at);
    free(u->sockets_at);
    free(u->path);
    free(u);
}

/* ------------------------------------------------------------------ the runtime's functions for the host */

static void say(fx_graph_runtime *rt, fx_scripting_severity severity, fx_scripting_module module, fx_reflect_str path, uint32_t line,
                const char *why) {
    fx_scripting_diagnostic d = {severity, line, 0, path, {why, strlen(why)}, 0};
    fx_scripting_report(rt->host, module, &d);
}

/* Counted for all runtimes, on whatever thread they are. */
static uintptr_t next_serial(void) {
    static uint32_t last;
#if defined(__GNUC__) || defined(__clang__)
    const uint32_t next = __atomic_add_fetch(&last, 1, __ATOMIC_RELAXED);
#else
    const uint32_t next = (uint32_t)_InterlockedIncrement((volatile long *)&last);
#endif
    return (uintptr_t)next << FUNCTION_BITS;
}

static bool rt_load(void *context, fx_scripting_host *host, fx_scripting_module module, fx_reflect_str path, const void *source, size_t len,
                    void **out) {
    fx_graph_runtime *rt = context;
    const fx_graph_header *peek = source;
    if (len < sizeof(fx_graph_header) || peek->magic != FX_GRAPH_MAGIC)
        return say(rt, FX_SCRIPTING_ERROR, module, path, 0, "not a compiled graph"), false;
    if (peek->format != FX_GRAPH_FORMAT) return say(rt, FX_SCRIPTING_ERROR, module, path, 0, "a graph compiled for another version of the VM"), false;
    if (peek->size != len) return say(rt, FX_SCRIPTING_ERROR, module, path, 0, "a graph image cut short"), false;
    unit *u = calloc(1, sizeof *u);
    if (!u || !(u->bytes = aalloc(len)) || !(u->path = malloc(path.len + 1))) {
        free_unit(u);
        return say(rt, FX_SCRIPTING_ERROR, module, path, 0, "out of memory"), false;
    }
    memcpy(u->bytes, source, len);
    memcpy(u->path, path.ptr, path.len);
    u->path[path.len] = 0;
    u->path_len = path.len;
    u->rt = rt;
    u->module = module;
    const fx_graph_header *h = u->h = (const fx_graph_header *)u->bytes;
    checker c = {u, fx_scripting_host_api(host), NULL, NULL, FX_GRAPH_NONE, FX_GRAPH_NONE, NULL, NULL};
    c.types = fx_scripting_api_types(c.api);
    bool ok = section_ok(h, h->strings, 1, 1) && section_ok(h, h->imports, sizeof(fx_graph_import), 4) &&
              section_ok(h, h->functions, sizeof(fx_graph_function), 4) && section_ok(h, h->slots, sizeof(fx_graph_slot), 4) &&
              section_ok(h, h->variables, sizeof(fx_graph_variable), 4) && section_ok(h, h->constants, 1, 16) &&
              section_ok(h, h->code, 4, 4) && section_ok(h, h->lines, sizeof(fx_graph_line), 4) &&
              section_ok(h, h->sockets, sizeof(fx_graph_socket), 4) && section_ok(h, h->messages, sizeof(fx_graph_message), 4);
    if (!ok) fail(&c, "a section out of bounds");
    if (ok) {
        u->strings = (const char *)u->bytes + h->strings.offset;
        u->imports = (const fx_graph_import *)(u->bytes + h->imports.offset);
        u->fns = (const fx_graph_function *)(u->bytes + h->functions.offset);
        u->slots = (const fx_graph_slot *)(u->bytes + h->slots.offset);
        u->vars = (const fx_graph_variable *)(u->bytes + h->variables.offset);
        u->consts = u->bytes + h->constants.offset;
        u->code = (const uint32_t *)(u->bytes + h->code.offset);
        u->lines = (const fx_graph_line *)(u->bytes + h->lines.offset);
        u->sockets = (const fx_graph_socket *)(u->bytes + h->sockets.offset);
        u->messages = (const fx_graph_message *)(u->bytes + h->messages.offset);
        ok = resolve_imports(&c) && check_slots(&c) && check_functions(&c) && check_messages(&c) && check_variables(&c) && check_sockets(&c) && check_code(&c);
    }
    free(c.import_types);
    free(c.import_params);
    if (!ok) {
        uint32_t node = c.pc != FX_GRAPH_NONE ? fx_graph_node_at(u->h, c.function, c.pc) : FX_GRAPH_NONE;
        say(rt, FX_SCRIPTING_ERROR, module, path, node == FX_GRAPH_NONE ? 0 : node, c.why);
        free_unit(u);
        return false;
    }
    u->serial = next_serial();
    *out = u;
    return true;
}

/* The variables' text, of an instance of u. */
static void free_variables(const unit *u, uint8_t *memory) {
    for (uint32_t i = 0; i < u->h->variables.count; i++)
        for (uint32_t k = 0; k < u->var_texts[i].count; k++) {
            fx_reflect_str s;
            memcpy(&s, memory + u->texts[u->var_texts[i].first + k], sizeof s);
            free_text(s);
        }
}

static void unsubscribe_all(fx_graph_instance *inst) {
    if (inst->rt->events)
        for (uint32_t i = 0; i < inst->sub_count; i++) fx_scripting_unsubscribe(inst->rt->events, inst->subs[i]);
    free(inst->subs);
    free(inst->listeners);
    inst->subs = NULL;
    inst->listeners = NULL;
    inst->sub_count = 0;
}

/* An instance out of use: its variables, and itself. */
static void free_instance(fx_graph_instance *inst) {
    if (inst->u) free_variables(inst->u, inst->memory);
    afree(inst->memory);
    free(inst->kept);
    free(inst);
}

static void free_gone(fx_graph_runtime *rt) {
    for (fx_graph_instance *inst; (inst = rt->gone) != NULL;) {
        rt->gone = inst->next;
        free_instance(inst);
    }
    for (unit *u; (u = rt->gone_units) != NULL;) {
        rt->gone_units = u->next_gone;
        free_unit(u);
    }
}

/* The host has dropped what the module is subscribed to, here and before a
 * reload's migrate. */
static void rt_unload(void *context, void *unit_) {
    fx_graph_runtime *rt = context;
    unit *u = unit_;
    fiber *cut = NULL;
    for (fx_graph_instance *inst = rt->instances; inst; inst = inst->next)
        if (inst->u == u) {
            look_away(inst);
            cut = cut_off(inst, cut);
            inst->sub_count = 0;
            unsubscribe_all(inst);
            free_variables(u, inst->memory);
            afree(inst->memory);
            free(inst->kept);
            inst->memory = inst->kept = NULL;
            inst->u = NULL;
        }
    /* A graph that runs may be in the middle of this code: it ends once the
     * engine returns to it. */
    u->next_gone = rt->gone_units;
    rt->gone_units = u;
    if (!stack.top) free_gone(rt);
    end_all(rt, cut);
}

static bool rt_find(void *context, void *unit_, fx_reflect_str name, const fx_reflect_type *type, fx_scripting_entry *out) {
    (void)context;
    unit *u = unit_;
    char sig[1024];
    size_t len = 0;
    if (type && !signature_of(type, 0, sig, sizeof sig, &len)) return false;
    for (uint32_t i = 0; i < u->h->functions.count; i++) {
        const fx_graph_function *fn = &u->fns[i];
        if (!same(text(u, fn->name), fn->name.len, name.ptr, name.len)) continue;
        if (type && !same(text(u, fn->signature), fn->signature.len, sig, len)) return false;
        *out = (fx_scripting_entry){call_entry, (void *)(u->serial | i)};
        return true;
    }
    return false;
}

/* n bytes the same as at, or all zero when at is NULL. */
static bool bytes_are(const uint8_t *bytes, const uint8_t *at, size_t n) {
    if (at) return memcmp(bytes, at, n) == 0;
    for (size_t i = 0; i < n; i++)
        if (bytes[i]) return false;
    return true;
}

/* Whether variable i of u holds its initial value in memory: its text by what
 * it says. */
static bool is_initial(const unit *u, uint32_t i, const uint8_t *memory) {
    const fx_graph_variable *v = &u->vars[i];
    const text_span t = u->var_texts[i];
    const uint8_t *at = memory + v->offset, *initial = v->initial == FX_GRAPH_NONE ? NULL : u->consts + v->initial;
    uint32_t from = 0;
    for (uint32_t k = 0; k < t.count; k++) {
        uint32_t p = u->texts[t.first + k] - v->offset;
        fx_reflect_str s;
        fx_graph_name n = {0, 0};
        memcpy(&s, at + p, sizeof s);
        if (initial) memcpy(&n, initial + p, sizeof n);
        if (!bytes_are(at + from, initial ? initial + from : NULL, p - from) || s.len != n.len ||
            (s.len && memcmp(s.ptr, text(u, n), s.len) != 0))
            return false;
        from = p + (uint32_t)sizeof s;
    }
    return bytes_are(at + from, initial ? initial + from : NULL, v->size - from);
}

/* An instance's variables laid out for u: each at its initial value, or what
 * inst, if any, holds under the same name and type, where that is another than
 * its initial value there or is kept: the same type the registry gave, so one
 * a reload laid out otherwise starts at its initial value. A variable moved
 * takes its text along, which the instance no longer holds, and its mark in
 * kept. */
static uint8_t *variables_for(const unit *u, const fx_graph_instance *inst, uint8_t *kept) {
    const unit *old = inst ? inst->u : NULL;
    const fx_graph_header *h = u->h;
    uint8_t *m = aalloc(h->instance_size ? h->instance_size : 1);
    if (!m) return NULL;
    memset(m, 0, h->instance_size);
    for (uint32_t i = 0; i < h->variables.count; i++) {
        const fx_graph_variable *v = &u->vars[i];
        const text_span t = u->var_texts[i];
        uint32_t k = 0;
        while (old && k < old->h->variables.count &&
               !(u->var_types[i] == old->var_types[k] && same(text(u, v->name), v->name.len, text(old, old->vars[k].name), old->vars[k].name.len)))
            k++;
        const bool keeps = old && k < old->h->variables.count && inst->kept && inst->kept[k];
        if (keeps || (old && k < old->h->variables.count && !is_initial(old, k, inst->memory))) {
            memcpy(m + v->offset, inst->memory + old->vars[k].offset, v->size);
            const text_span moved = old->var_texts[k];
            for (uint32_t j = 0; j < moved.count; j++) memset(inst->memory + old->texts[moved.first + j], 0, sizeof(fx_reflect_str));
            if (keeps) kept[i] = 1;
            continue;
        }
        if (v->initial == FX_GRAPH_NONE) continue;
        memcpy(m + v->offset, u->consts + v->initial, v->size);
        for (uint32_t j = 0; j < t.count; j++) {
            uint8_t *p = m + u->texts[t.first + j];
            fx_graph_name n;
            memcpy(&n, p, sizeof n);
            fx_reflect_str s = {text(u, n), n.len};
            own_text(&s); /* no memory: empty */
            memcpy(p, &s, sizeof s);
        }
    }
    return m;
}

/* Variable i of u given the value at value, which may be where it is or have
 * the variable's own texts: its text copied as the instance's own, then what
 * it held before freed; false when there was no memory for some of it, which
 * is left empty. */
static FX_NOINLINE bool assign_variable(const unit *u, uint32_t i, uint8_t *memory, const uint8_t *value) {
    const fx_graph_variable *v = &u->vars[i];
    const text_span t = u->var_texts[i];
    uint8_t *at = memory + v->offset;
    uint32_t from = 0;
    fx_reflect_str few[8], *before = t.count <= sizeof few / sizeof *few ? few : malloc(t.count * sizeof *before);
    if (!before) return false;
    bool ok = true;
    for (uint32_t k = 0; k < t.count; k++) {
        uint32_t p = u->texts[t.first + k] - v->offset;
        memmove(at + from, value + from, p - from);
        fx_reflect_str now;
        memcpy(&before[k], at + p, sizeof now);
        memcpy(&now, value + p, sizeof now);
        ok &= own_text(&now);
        memcpy(at + p, &now, sizeof now);
        from = p + (uint32_t)sizeof now;
    }
    memmove(at + from, value + from, v->size - from);
    for (uint32_t k = 0; k < t.count; k++) free_text(before[k]);
    if (before != few) free(before);
    return ok;
}

static void rt_migrate(void *context, void *old_unit, void *new_unit) {
    fx_graph_runtime *rt = context;
    unit *old = old_unit, *u = new_unit;
    fiber *cut = NULL;
    size_t before = rt->waiting;
    for (fx_graph_instance *inst = rt->instances; inst; inst = inst->next) {
        if (inst->u != old) continue;
        look_away(inst);
        cut = cut_off(inst, cut);
        inst->sub_count = 0;
        uint8_t *kept = inst->kept ? calloc((size_t)u->h->variables.count + 1, 1) : NULL;
        uint8_t *m = inst->kept && !kept ? NULL : variables_for(u, inst, kept);
        if (!m) { /* out of memory: activate gives it fresh variables */
            free(kept);
            continue;
        }
        free_variables(old, inst->memory);
        afree(inst->memory);
        free(inst->kept);
        inst->memory = m;
        inst->kept = kept;
        inst->u = u;
    }
    const size_t ended = u->cut = before - rt->waiting;
    if (ended) {
        char words[64];
        snprintf(words, sizeof words, "a reload ended %zu waiting call%s", ended, ended == 1 ? "" : "s");
        say(rt, FX_SCRIPTING_WARNING, u->module, (fx_reflect_str){u->path, u->path_len}, 0, words);
    }
    end_all(rt, cut);
}

static void listen(fx_graph_instance *inst, uint32_t event, uint32_t function) {
    listener *l = &inst->listeners[inst->sub_count];
    *l = (listener){inst, function};
    if (fx_scripting_subscribe(inst->rt->events, event, on_event, l, inst->module, &inst->subs[inst->sub_count]) == FX_SCRIPTING_OK)
        inst->sub_count++;
}

/* Its handlers subscribed, owned by the module: a reload drops them. Before
 * them the calls that will wait for events, so that a handler that begins to
 * wait for the next event does not get the one it handles. */
static void subscribe(fx_graph_instance *inst) {
    unit *u = inst->u;
    fx_graph_runtime *rt = inst->rt;
    unsubscribe_all(inst);
    if (!rt->events) return;
    uint32_t n = 0;
    for (uint32_t i = 0; i < u->h->imports.count; i++) n += u->calls[i].heard;
    for (uint32_t i = 0; i < u->h->functions.count; i++) n += (u->fns[i].flags & FX_GRAPH_FUNCTION_HANDLER) != 0;
    if (!n || !(inst->listeners = malloc(sizeof *inst->listeners * n)) || !(inst->subs = malloc(sizeof *inst->subs * n))) return;
    for (uint32_t i = 0; i < u->h->imports.count; i++)
        if (u->calls[i].heard) listen(inst, u->events[i], FX_GRAPH_NONE);
    for (uint32_t i = 0; i < u->h->functions.count; i++)
        if (u->fns[i].flags & FX_GRAPH_FUNCTION_HANDLER) listen(inst, u->events[u->fns[i].event], i);
}

static void rt_activate(void *context, fx_scripting_host *host, fx_scripting_module module, void *unit_) {
    (void)host;
    fx_graph_runtime *rt = context;
    unit *u = unit_;
    for (fx_graph_instance *inst = rt->instances; inst; inst = inst->next) {
        if (inst->module != module) continue;
        if (inst->u != u) {
            uint8_t *m = variables_for(u, NULL, NULL);
            if (!m) continue;
            if (inst->u) free_variables(inst->u, inst->memory);
            afree(inst->memory);
            free(inst->kept);
            inst->memory = m;
            inst->kept = NULL;
            inst->u = u;
        }
        subscribe(inst);
    }
}

/* ------------------------------------------------------------------ the public functions */

static char *dup_c(const char *s) {
    size_t n = strlen(s) + 1;
    char *p = malloc(n);
    return p ? memcpy(p, s, n) : NULL;
}

fx_scripting_status fx_graph_runtime_create(fx_scripting_host *host, const fx_graph_options *options, fx_graph_runtime **out) {
    if (!host || !out) return FX_SCRIPTING_INVALID_ARGUMENT;
    fx_graph_options o = options ? *options : (fx_graph_options){0};
    static const char *const default_extensions[] = {".fxgb"};
    if (!o.extension_count) o.extensions = default_extensions, o.extension_count = 1;
    fx_graph_runtime *rt = calloc(1, sizeof *rt);
    if (!rt) return FX_SCRIPTING_OUT_OF_MEMORY;
    rt->host = host;
    rt->clock.rt = rt;
    rt->chance = (uint64_t)time(NULL) * 1000003u ^ (uint64_t)clock() ^ (uint64_t)(uintptr_t)rt << 16;
    rt->events = fx_scripting_host_events(host);
    rt->budget = o.budget;
    rt->watch = o.watch;
    rt->watch_context = o.watch_context;
    rt->name = dup_c(o.name ? o.name : "graph");
    rt->extensions = calloc(o.extension_count, sizeof *rt->extensions);
    bool ok = rt->name && rt->extensions;
    for (size_t i = 0; ok && i < o.extension_count; i++) ok = (rt->extensions[i] = dup_c(o.extensions[i])) != NULL;
    rt->extension_count = o.extension_count;
    fx_scripting_status s = FX_SCRIPTING_OUT_OF_MEMORY;
    if (ok) {
        fx_scripting_runtime_desc d = {rt->name, (const char *const *)rt->extensions, rt->extension_count, rt, rt_load, rt_unload, rt_find,
                                       rt_migrate, rt_activate};
        s = fx_scripting_host_add_runtime(host, &d, &rt->id);
    }
    if (s != FX_SCRIPTING_OK) {
        fx_graph_runtime_destroy(rt);
        return s;
    }
    *out = rt;
    return FX_SCRIPTING_OK;
}

void fx_graph_runtime_destroy(fx_graph_runtime *rt) {
    if (!rt) return;

    while (rt->instances) fx_graph_instance_destroy(rt->instances);
    free_gone(rt);
    while (rt->clocks) fx_graph_clock_destroy(rt->clocks);
    for (fiber *w = rt->spare, *next; w; w = next) {
        next = w->next;
        afree(w->frames);
        free(w->texts);
        free(w);
    }
    free(rt->clock.line);
    free(rt->laters);
    for (size_t i = 0; rt->extensions && i < rt->extension_count; i++) free(rt->extensions[i]);
    free(rt->extensions);
    free(rt->name);
    free(rt);
}

uint32_t fx_graph_runtime_id(const fx_graph_runtime *rt) { return rt->id; }

void fx_graph_set_watch(fx_graph_runtime *rt, fx_graph_watch_fn watch, void *context) {
    rt->watch = watch;
    rt->watch_context = context;
}

void fx_graph_set_budget(fx_graph_runtime *rt, uint32_t budget) { rt->budget = budget; }

void fx_graph_set_seed(fx_graph_runtime *rt, uint64_t seed) { rt->chance = seed; }

void fx_graph_set_said(fx_graph_runtime *rt, fx_graph_said_fn said, void *context) {
    rt->said = said;
    rt->said_context = context;
}

void fx_graph_set_there(fx_graph_runtime *rt, fx_graph_there_fn there, void *context) {
    rt->there = there;
    rt->there_context = context;
}

static unit *unit_of(const fx_graph_runtime *rt, fx_scripting_module module) {
    fx_scripting_module_info info;
    if (!fx_scripting_host_module_info(rt->host, module, &info) || info.runtime != rt->id) return NULL;
    return info.unit;
}

fx_scripting_status fx_graph_instance_create(fx_graph_runtime *rt, fx_scripting_module module, uint64_t self, fx_graph_clock *clock,
                                             fx_graph_instance **out) {
    fx_scripting_module_info info;
    if (!out || !fx_scripting_host_module_info(rt->host, module, &info)) return FX_SCRIPTING_NOT_FOUND;
    if (info.runtime != rt->id) return FX_SCRIPTING_INVALID_ARGUMENT;
    fx_graph_instance *inst = calloc(1, sizeof *inst);
    if (!inst) return FX_SCRIPTING_OUT_OF_MEMORY;
    if (!clock) clock = &rt->clock;
    *inst = (fx_graph_instance){.rt = rt, .module = module, .self = self, .clock = clock, .next = rt->instances, .time = clock};
    if (info.unit && !(inst->memory = variables_for(info.unit, NULL, NULL))) {
        free(inst);
        return FX_SCRIPTING_OUT_OF_MEMORY;
    }
    inst->u = info.unit;
    if (rt->instances) rt->instances->prev = inst;
    rt->instances = inst;
    if (inst->u) subscribe(inst);
    *out = inst;
    return FX_SCRIPTING_OK;
}

void fx_graph_instance_destroy(fx_graph_instance *inst) {
    if (!inst) return;
    fx_graph_runtime *rt = inst->rt;
    fiber *cut = cut_off(inst, NULL);
    unsubscribe_all(inst);
    look_away(inst);
    if (inst->prev) inst->prev->next = inst->next;
    else rt->instances = inst->next;
    if (inst->next) inst->next->prev = inst->prev;
    /* A graph that runs on this thread is in the middle of a call out: its frames say so. */
    if (stack.top) {
        inst->clock = NULL;
        inst->watched = false;
        inst->next = rt->gone;
        rt->gone = inst;
    } else {
        free_instance(inst);
    }
    end_all(rt, cut);
}

fx_scripting_module fx_graph_instance_module(const fx_graph_instance *inst) { return inst->module; }
void *fx_graph_instance_memory(const fx_graph_instance *inst) { return inst->memory; }
void fx_graph_instance_set_tag(fx_graph_instance *inst, void *tag) {
    const fx_graph_seen *seen = inst->seen;
    look_away(inst);
    inst->tag = tag;
    if (seen) inst->seen = seen, inst->watched = true;
    for (fiber *w = inst->waits; w; w = w->next) inst->clock->line[w->place].tag = tag;
}
void fx_graph_instance_set_watched(fx_graph_instance *inst, bool watched) {
    inst->told = watched;
    inst->watched = watched || inst->seen;
}

/* A variable of the instance's by name; FX_GRAPH_NONE if there is none. */
static uint32_t variable_named(const fx_graph_instance *inst, const char *name, size_t len) {
    const unit *u = inst->u;
    for (uint32_t i = 0; u && i < u->h->variables.count; i++)
        if (same(text(u, u->vars[i].name), u->vars[i].name.len, name, len)) return i;
    return FX_GRAPH_NONE;
}

bool fx_graph_instance_variable(const fx_graph_instance *inst, const char *name, size_t len, fx_reflect_value *out) {
    uint32_t i = variable_named(inst, name, len);
    if (i == FX_GRAPH_NONE) return false;
    *out = fx_reflect_value_of(inst->u->var_types[i], inst->memory + inst->u->vars[i].offset);
    return true;
}

fx_scripting_status fx_graph_instance_set(fx_graph_instance *inst, const char *name, size_t len, const void *value) {
    uint32_t i = variable_named(inst, name, len);
    if (i == FX_GRAPH_NONE) return FX_SCRIPTING_NOT_FOUND;
    if (!value) return FX_SCRIPTING_INVALID_ARGUMENT;
    return assign_variable(inst->u, i, inst->memory, value) ? FX_SCRIPTING_OK : FX_SCRIPTING_OUT_OF_MEMORY;
}

bool fx_graph_instance_at_initial(const fx_graph_instance *inst, const char *name, size_t len) {
    uint32_t i = variable_named(inst, name, len);
    return i != FX_GRAPH_NONE && is_initial(inst->u, i, inst->memory);
}

fx_scripting_status fx_graph_instance_keep(fx_graph_instance *inst, const char *name, size_t len, bool keeps) {
    uint32_t i = variable_named(inst, name, len);
    if (i == FX_GRAPH_NONE) return FX_SCRIPTING_NOT_FOUND;
    if (!inst->kept && keeps && !(inst->kept = calloc(inst->u->h->variables.count, 1))) return FX_SCRIPTING_OUT_OF_MEMORY;
    if (inst->kept) inst->kept[i] = keeps;
    return FX_SCRIPTING_OK;
}

bool fx_graph_instance_keeps(const fx_graph_instance *inst, const char *name, size_t len) {
    uint32_t i = variable_named(inst, name, len);
    return i != FX_GRAPH_NONE && inst->kept && inst->kept[i];
}

static const char *const op_names[] = {
#define FX_GRAPH_OP_NAME(name, operands) #name,
    FX_GRAPH_OPS(FX_GRAPH_OP_NAME)
#undef FX_GRAPH_OP_NAME
};

const char *fx_graph_op_name(uint32_t op) { return op < FX_GRAPH_OP_COUNT ? op_names[op] : NULL; }
uint32_t fx_graph_op_operands(uint32_t op) { return op < FX_GRAPH_OP_COUNT ? operand_count[op] : 0; }

#include "fluxion_graph_seen.inl"

const fx_graph_header *fx_graph_module_image(const fx_graph_runtime *rt, fx_scripting_module module) {
    const unit *u = unit_of(rt, module);
    return u ? u->h : NULL;
}

bool fx_graph_module_hears(const fx_graph_runtime *rt, fx_scripting_module module, uint32_t import) {
    const unit *u = unit_of(rt, module);
    return u && import < u->h->imports.count && u->calls[import].heard;
}

size_t fx_graph_cut(const fx_graph_runtime *rt, fx_scripting_module module) {
    const unit *u = unit_of(rt, module);
    return u ? u->cut : 0;
}
