/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/*
 * The calls that wait. One that does has its frames copied off the stack
 * into a fiber, which stands in two places: in its instance's own list, so
 * what ends the instance finds them, and in the line of the instance's
 * clock, which a tick goes over from its beginning.
 *
 * A line keeps the order the calls began waiting in. One that leaves it
 * leaves a gap, closed when there are many: so neither a tick that lets a
 * few go on nor the end of an instance moves all the others.
 */

/* ------------------------------------------------------------------ a clock's line */

/* The line is closed up once one in this many places of it is a gap. */
#define GAPS_KEPT 4u

static void close_gaps(fx_graph_clock *clock) {
    uint32_t kept = 0;
    for (uint32_t i = 0; i < clock->count; i++) {
        if (!clock->line[i].call) continue;
        if (kept != i) {
            clock->line[kept] = clock->line[i];
            clock->line[kept].call->place = kept;
        }
        kept++;
    }
    clock->count = kept;
    clock->gaps = 0;
}

static void tidy(fx_graph_clock *clock) {
    if (clock->gaps && !clock->ticking && clock->gaps * GAPS_KEPT >= clock->count) close_gaps(clock);
}

/* The call w last in the line of its instance's clock, and in its instance's
 * list; false when there is no memory for it. */
static bool stand_in_line(fiber *w, double seconds) {
    fx_graph_instance *inst = w->inst;
    fx_graph_clock *clock = inst->clock;
    if (clock->count == clock->capacity) tidy(clock);
    if (!grow((void **)&clock->line, &clock->capacity, clock->count, sizeof *clock->line)) return false;
    w->place = clock->count;
    clock->line[clock->count++] = (waiting){w, inst->tag, seconds, clock->frame, w->kind != WAIT_FOR_TIME};
    w->next = inst->waits;
    w->newer = NULL;
    if (inst->waits) inst->waits->newer = w;
    inst->waits = w;
    inst->rt->waiting++;
    return true;
}

static void leave_line(fiber *w) {
    fx_graph_instance *inst = w->inst;
    inst->clock->line[w->place].call = NULL;
    inst->clock->gaps++;
    if (w->newer) w->newer->next = w->next;
    else inst->waits = w->next;
    if (w->next) w->next->newer = w->newer;
    inst->rt->waiting--;
}

/* ------------------------------------------------------------------ functions that take time */

/* The call of an engine function an AWAIT is in the middle of. */
struct open_call {
    const unit *u;
    const callee *function;
    uint8_t *result;
    /* What fx_graph_later gave for it; 0 if it was not asked, or is done. */
    uint64_t number;
    bool done;
    /* An fx_graph_error once it failed, and what is said of it: raised when the
     * function returns, for a graph run inside of it may have told so. */
    int32_t failed;
    char *why;
    size_t why_len;
    /* The thread's stack as the call left it: a graph run inside of the call,
     * whose own calls no number is meant for, has it higher. */
    size_t top;
    open_call *outer;
};

/* The numbered place, or NULL if the number was used. */
static later *later_of(const fx_graph_runtime *rt, uint64_t number) {
    uint32_t index = (uint32_t)number;
    if (!index || index > rt->later_count) return NULL;
    later *l = &rt->laters[index - 1];
    return l->taken && l->generation == (uint32_t)(number >> 32) ? l : NULL;
}

static void free_later(fx_graph_runtime *rt, uint64_t number) {
    later *l = later_of(rt, number);
    if (!l) return;
    *l = (later){l->generation + 1, rt->free_later, false, NULL};
    rt->free_later = (uint32_t)number;
}

/* The call a number was given in, which has not returned. */
static open_call *open_of(const fx_graph_runtime *rt, uint64_t number) {
    open_call *o = rt->open;
    while (o && o->number != number) o = o->outer;
    return o;
}

uint64_t fx_graph_later(fx_graph_runtime *rt) {
    open_call *o = rt->open;
    if (!o || o->done || o->top != stack.top) return 0;
    if (o->number) return o->number;
    uint32_t index = rt->free_later;
    if (index) {
        rt->free_later = rt->laters[index - 1].next_free;
    } else {
        if (!grow((void **)&rt->laters, &rt->later_capacity, rt->later_count, sizeof *rt->laters)) return 0;
        rt->laters[rt->later_count] = (later){0};
        index = ++rt->later_count;
    }
    later *l = &rt->laters[index - 1];
    l->taken = true;
    l->call = NULL;
    return o->number = (uint64_t)l->generation << 32 | index;
}

/* The AWAIT at ip: its function called. WAITS: rt->begun is what it will be
 * finished by. */
static FX_NOINLINE fx_graph_outcome begin_call(unit *u, const fx_graph_instance *inst, vm_stack *st, uint8_t *base, uint32_t fo, const uint32_t *ip) {
    fx_graph_runtime *rt = u->rt;
    const uint32_t function = ((const frame_head *)(base + fo))->function;
    const uint32_t pc = (uint32_t)(ip - (u->code + u->fns[function].code));
    uint8_t *f = base + fo + sizeof(frame_head), *result = ip[2] == FX_GRAPH_NONE ? NULL : f + ip[2];
    const callee *c = &u->calls[ip[1]];
    void *args[MAX_ARGS];
    for (uint32_t i = 0; i < ip[3]; i++) args[i] = f + ip[4 + i];
    open_call o = {.u = u, .function = c, .result = result, .top = st->top, .outer = rt->open};
    rt->open = &o;
    c->invoke(c->context, args, result);
    rt->open = o.outer;
    rt->begun = o.number;
    if (FX_UNLIKELY(o.failed || must_end(u, inst))) {
        free_later(rt, o.number);
        if (o.failed && !fx_scripting_raised()) raise_text(u, function, pc, o.failed, o.why ? o.why : "", o.why_len);
        else locate_raise(u, function, pc);
        free(o.why);
        return FX_GRAPH_RAISED;
    }
    if (o.number) return FX_GRAPH_WAITS;
    /* What fx_graph_finish was given is kept already. */
    if (o.done || !c->text_count || keep_texts(st, result, u->texts + c->text_first, c->text_count, 0)) return FX_GRAPH_RETURNED;
    raise_at_node(u, function, pc, FX_GRAPH_ERROR_OUT_OF_MEMORY, "no memory for text");
    return FX_GRAPH_RAISED;
}

/* ------------------------------------------------------------------ a call that waits */

/* A value of size bytes and the text it has, in one piece of memory; NULL
 * when there is none. */
static uint8_t *pack(const uint8_t *value, uint32_t size, const uint32_t *places, uint32_t count) {
    size_t total = size;
    for (uint32_t i = 0; i < count; i++) {
        fx_reflect_str s;
        memcpy(&s, value + places[i], sizeof s);
        total += s.len;
    }
    uint8_t *p = malloc(total ? total : 1), *end = p + size;
    if (!p) return NULL;
    memcpy(p, value, size);
    for (uint32_t i = 0; i < count; i++) {
        fx_reflect_str s;
        memcpy(&s, value + places[i], sizeof s);
        if (!s.len) continue;
        memcpy(end, s.ptr, s.len);
        s.ptr = (const char *)end;
        end += s.len;
        memcpy(p + places[i], &s, sizeof s);
    }
    return p;
}

/* Kept for the next wait, what it held let go of. */
static void drop_fiber(fx_graph_runtime *rt, fiber *w) {
    for (uint32_t i = 0; i < w->text_count; i++) release_chunk(w->texts[i]);
    w->text_count = 0;
    if (w->kind != WAIT_FOR_TIME) {
        free(w->given);
        w->given = NULL;
        free_later(rt, w->number);
        w->number = 0;
    }
    w->next = rt->spare;
    rt->spare = w;
}

/* A call out of the line has ended: who wanted to know is told. */
static void end_call(fx_graph_runtime *rt, fiber *w, fx_graph_outcome how) {
    const fx_graph_ended_fn ended = w->ended;
    w->ended = NULL;
    if (ended) {
        /* The text of its result is there until this returns: no graph run
         * meanwhile is the outermost, which would drop it. */
        const size_t before = stack.top;
        stack.top = before + 1;
        ended(w->ended_context, how, how == FX_GRAPH_RETURNED ? w->frames : NULL);
        stack.top = before;
    }
    drop_fiber(rt, w);
}

/* The calls of inst that wait out of the line, put before those cut off
 * already: told and dropped by end_all, once the instance is as it will be. */
static fiber *cut_off(fx_graph_instance *inst, fiber *cut) {
    for (fiber *w; (w = inst->waits) != NULL; cut = w) {
        leave_line(w);
        w->next = cut;
    }
    return cut;
}

static void end_all(fx_graph_runtime *rt, fiber *cut) {
    for (fiber *next; cut; cut = next) {
        next = cut->next;
        end_call(rt, cut, FX_GRAPH_CANCELLED);
    }
}

/* A call that waits ends with an error, at the node it waits at. */
static void fail_call(fx_graph_runtime *rt, fiber *w, int32_t code, const char *message, size_t len) {
    leave_line(w);
    /* Said and not raised: something else may be, by who tells this. */
    const unit *u = w->u;
    const uint32_t node = fx_graph_node_at(u->h, ((const frame_head *)(w->frames + w->frame))->function, w->pc - 1);
    fx_scripting_diagnostic d = {FX_SCRIPTING_ERROR, node == FX_GRAPH_NONE ? 0 : node, 0, {u->path, u->path_len}, {message, len}, code};
    fx_scripting_report(rt->host, w->inst->module, &d);
    end_call(rt, w, FX_GRAPH_RAISED);
}

/* Seconds as a graph gives them: 0 for less, and for what is no number. */
static double at_least_0(const uint8_t *at) {
    float seconds;
    memcpy(&seconds, at, sizeof seconds);
    return seconds > 0 ? seconds : 0;
}

/* Whether what lies in these frames points into a chunk: a text may be at any
 * place, and a number that only looks like one holds a chunk for nothing. */
static bool points_into(const uint8_t *frames, uint32_t size, const text_chunk *c) {
    const uintptr_t first = (uintptr_t)c->bytes;
    for (uint32_t i = 0; i + sizeof(uintptr_t) <= size; i++) {
        uintptr_t p;
        memcpy(&p, frames + i, sizeof p);
        if (p - first < c->capacity) return true;
    }
    return false;
}

/* A call waits at ip, a WAIT, a HEAR or an AWAIT: its frames, from base,
 * copied off the stack into a fiber, one let go of before if there is one. */
static FX_NOINLINE fx_graph_outcome suspend(unit *u, fx_graph_instance *inst, const uint8_t *base, uint32_t fo, const uint32_t *ip, uint64_t number) {
    fx_graph_runtime *rt = u->rt;
    if (!inst->clock) {
        free_later(rt, number);
        return FX_GRAPH_CANCELLED;
    }
    const uint32_t function = ((const frame_head *)(base + fo))->function;
    const uint32_t pc = (uint32_t)(ip - (u->code + u->fns[function].code));
    const uint8_t *f = base + fo + sizeof(frame_head);
    uint32_t size = fo + (uint32_t)sizeof(frame_head) + u->fns[function].frame_size;
    fiber *w = rt->spare;
    if (w) rt->spare = w->next;
    else w = calloc(1, sizeof *w);
    if (w && w->capacity < size) {
        afree(w->frames);
        w->capacity = (size + 255) & ~255u;
        if (!(w->frames = aalloc(w->capacity))) w->capacity = 0;
    }
    vm_stack *st = &stack;
    /* Those with text in them: mostly none, and nothing to look for. */
    uint32_t held = st->held_count + (st->used != 0);
    bool ok = w && w->frames && (!held || reserve((void **)&w->texts, &w->text_capacity, held, sizeof *w->texts));
    if (ok) {
        w->u = u;
        w->inst = inst;
        w->size = size;
        w->frame = fo;
        w->came = false;
        double seconds = INFINITY;
        if (*ip == FX_GRAPH_OP_WAIT) {
            w->kind = WAIT_FOR_TIME;
            w->pc = pc + 2;
            seconds = at_least_0(f + ip[1]);
        } else if (*ip == FX_GRAPH_OP_HEAR) {
            w->kind = WAIT_FOR_EVENT;
            w->pc = pc + 5;
            w->import = ip[1], w->came_at = ip[3], w->given_at = ip[4];
            if (ip[2] != FX_GRAPH_NONE) seconds = at_least_0(f + ip[2]);
        } else {
            w->kind = WAIT_FOR_FUNCTION;
            w->pc = pc + 4 + ip[3];
            w->import = ip[1], w->came_at = FX_GRAPH_NONE, w->given_at = ip[2];
        }
        ok = stand_in_line(w, seconds);
    }
    if (!ok) {
        if (w) drop_fiber(rt, w);
        free_later(rt, number);
        raise_at_node(u, function, pc, FX_GRAPH_ERROR_OUT_OF_MEMORY, "no memory to wait");
        return FX_GRAPH_RAISED;
    }
    memcpy(w->frames, base, size);
    /* The text it will still read, and no more: one that waits again and again
     * would gather all it ever made. */
    w->text_count = 0;

    for (uint32_t i = 0; i < held; i++) {
        text_chunk *c = i < st->held_count ? st->held[i] : st->fill;
        if (points_into(w->frames, size, c)) c->holders++, w->texts[w->text_count++] = c, w->thread = st;
    }
    if (number) {
        w->number = number;
        later_of(rt, number)->call = w;
    }
    rt->suspended = w;
    return FX_GRAPH_WAITS;
}

/* What it waited for put where its instruction says: whether it came, and
 * what came or all zero. */
static bool give(vm_stack *st, const fiber *w, uint8_t *frame) {
    if (w->kind == WAIT_FOR_TIME) return true;
    if (w->came_at != FX_GRAPH_NONE) st_bl(frame + w->came_at, w->came);
    if (w->given_at == FX_GRAPH_NONE) return true;
    const callee *c = &w->u->calls[w->import];
    uint8_t *to = frame + w->given_at;
    if (!w->given) {
        memset(to, 0, c->size);
        return true;
    }
    memcpy(to, w->given, c->size);
    return !c->text_count || keep_texts(st, to, w->u->texts + c->text_first, c->text_count, 0);
}

/* The frames of a call that waited, in function, back on the stack, and run to
 * its end or to its next wait. */
static fx_graph_outcome go_on(vm_stack *st, fiber *w, uint32_t function) {
    const size_t before = st->top, rb = (before + 15) & ~(size_t)15;
    if (rb + w->size > STACK_SIZE) {
        raise_at_node(w->u, function, w->pc - 1, FX_GRAPH_ERROR_STACK, "the graph stack is full");
        return FX_GRAPH_RAISED;
    }
    if (!before && (st->used | st->held_count)) forget_text(st);
    /* Its text the thread's now, which a wait again holds as well. */
    assert((!w->text_count || w->thread == st) && "a runtime changes threads only while none of its calls that wait has text");
    if (w->text_count && !reserve((void **)&st->held, &st->held_capacity, st->held_count + w->text_count, sizeof *st->held)) goto no_memory;
    for (uint32_t i = 0; i < w->text_count; i++) st->held[st->held_count++] = w->texts[i];
    w->text_count = 0;
    uint8_t *base = st->base + rb;
    memcpy(base, w->frames, w->size);
    if (!give(st, w, base + w->frame + sizeof(frame_head))) goto no_memory;
    /* Its frames are on the stack: where they were has room for its result. */
    const fx_graph_outcome how = execute(st, w->u, w->inst, base, w->frame, w->pc, w->ended ? w->frames : NULL);
    st->top = before;
    st->thing = 0;
    return how;
no_memory:
    raise_at_node(w->u, function, w->pc - 1, FX_GRAPH_ERROR_OUT_OF_MEMORY, "no memory to go on after a wait");
    return FX_GRAPH_RAISED;
}

/* A call out of the line goes on. */
static void resume(fx_graph_runtime *rt, vm_stack *st, fiber *w) {
    const fx_scripting_module module = w->inst->module;
    const uint32_t function = ((const frame_head *)(w->frames + w->frame))->function;
    fx_graph_outcome how = FX_GRAPH_RAISED;
    const bool is_nested = st->top != 0;
    if (!is_nested || go_deeper(st, w->u, function, w->pc - 1)) {
        how = go_on(st, w, function);
        if (is_nested) come_back(st);
    }
    if (how == FX_GRAPH_WAITS) {
        rt->suspended->ended = w->ended;
        rt->suspended->ended_context = w->ended_context;
        w->ended = NULL;
        drop_fiber(rt, w);
        return;
    }
    if (how == FX_GRAPH_RAISED) report_raise(rt, module);
    end_call(rt, w, how);
}

/* ------------------------------------------------------------------ the public functions */

fx_scripting_status fx_graph_clock_create(fx_graph_runtime *rt, fx_graph_clock **out) {
    if (!rt || !out) return FX_SCRIPTING_INVALID_ARGUMENT;
    fx_graph_clock *clock = calloc(1, sizeof *clock);
    if (!clock) return FX_SCRIPTING_OUT_OF_MEMORY;
    clock->rt = rt;
    clock->next = rt->clocks;
    rt->clocks = clock;
    *out = clock;
    return FX_SCRIPTING_OK;
}

static void free_clock(fx_graph_clock *clock) {
    free(clock->line);
    free(clock);
}

void fx_graph_clock_destroy(fx_graph_clock *clock) {
    if (!clock || clock->gone) return;
    fx_graph_runtime *rt = clock->rt;
    fiber *cut = NULL;
    for (fx_graph_instance *inst = rt->instances; inst; inst = inst->next) {
        if (inst->time == clock) fx_graph_instance_set_time(inst, NULL);
        if (inst->clock != clock) continue;
        cut = cut_off(inst, cut);
        inst->clock = &rt->clock;
    }
    fx_graph_clock **at = &rt->clocks;
    while (*at != clock) at = &(*at)->next;
    *at = clock->next;
    /* A call its tick let go on destroys it: the tick frees it. */
    clock->gone = true;
    if (!clock->ticking) free_clock(clock);
    end_all(rt, cut);
}

void fx_graph_instance_set_time(fx_graph_instance *inst, fx_graph_clock *clock) {
    if (!clock) clock = &inst->rt->clock;
    inst->ahead += inst->time->seconds - clock->seconds;
    inst->time = clock;
}

void fx_graph_begin_frame(fx_graph_runtime *rt, fx_graph_clock *clock) {
    if (!clock) clock = &rt->clock;
    clock->frame++;
    clock->frame_begun = true;
}

/* As many are asked for at once, when none goes on: so asking for ten thousand
 * is not ten thousand calls, each waiting for memory by itself. */
#define MOST_ASKED 64u

/* Those from place i of the line on, most at most, asked whether they may run:
 * how many. */
static uint32_t ask(const fx_graph_clock *clock, uint32_t i, uint32_t count, bool pass_over_new, uint32_t frame, fx_graph_asked *asked,
                    uint32_t most, fx_graph_may_run_fn may_run, void *context) {
    uint32_t n = 0;
    for (; i < count && n < most; i++) {
        const waiting *w = &clock->line[i];
        if (w->call && !(pass_over_new && w->frame == frame)) asked[n++] = (fx_graph_asked){w->tag, false};
    }
    may_run(context, asked, n);
    return n;
}

size_t fx_graph_tick(fx_graph_runtime *rt, fx_graph_clock *clock, double seconds, fx_graph_may_run_fn may_run, void *context) {
    if (!clock) clock = &rt->clock;
    vm_stack *st = thread_stack();
    if (!st || clock->ticking) return 0;
    if (!st->top) free_gone(rt);
    const uint32_t frame = clock->frame, count = clock->count;
    const bool pass_over_new = clock->frame_begun;
    clock->frame_begun = false;
    /* Without end, no wait would have an end: infinity less infinity is no number. */
    seconds = seconds > 0 ? fmin(seconds, DBL_MAX) : 0;
    clock->ticking = true;
    clock->seconds += seconds;
    size_t resumed = 0;
    /* Asked for ahead, only as long as none goes on: a graph may change who may run. */
    fx_graph_asked asked[MOST_ASKED];
    uint32_t answers = 0, next = 0, most = 1;
    /* What begins to wait meanwhile stands behind count, and may move the line. */
    for (uint32_t i = 0; i < count; i++) {
        waiting *w = &clock->line[i];
        if (!w->call || (pass_over_new && w->frame == frame)) continue;
        if (may_run) {
            if (next == answers) {
                answers = ask(clock, i, count, pass_over_new, frame, asked, most, may_run, context);
                next = 0;
                if (most < MOST_ASKED) most *= 2;
            }
            if (!asked[next++].may_run) continue;
        }
        if (!(w->listens && w->call->came) && w->seconds > 0 && (w->seconds -= seconds) > 0) continue;
        fiber *call = w->call;
        leave_line(call);
        resume(rt, st, call);
        resumed++;
        next = answers = 0;
        most = 1;
    }
    clock->ticking = false;
    if (clock->gone) free_clock(clock);
    else tidy(clock);
    return resumed;
}

size_t fx_graph_waiting(const fx_graph_runtime *rt) { return rt->waiting; }

static void find_in_line(const fx_graph_clock *clock, const uint64_t *numbers, size_t count, bool *held) {
    const uint64_t least = numbers[0], range = numbers[count - 1] - least;
    for (uint32_t i = 0; i < clock->count; i++) {
        const fiber *w = clock->line[i].call;
        if (!w) continue;
        for (uint32_t at = 0; at + sizeof least <= w->size; at += sizeof least) {
            uint64_t number;
            memcpy(&number, w->frames + at, sizeof number);
            if (number - least > range) continue;
            size_t from = 0, to = count;
            while (to - from > 1) {
                const size_t middle = from + (to - from) / 2;
                if (numbers[middle] <= number) from = middle;
                else to = middle;
            }
            if (numbers[from] == number) held[from] = true;
        }
    }
}

void fx_graph_find_held(const fx_graph_runtime *rt, const uint64_t *numbers, size_t count, bool *held) {
    if (!count) return;
    memset(held, 0, count * sizeof *held);
    find_in_line(&rt->clock, numbers, count, held);
    for (const fx_graph_clock *clock = rt->clocks; clock; clock = clock->next) find_in_line(clock, numbers, count, held);
}

size_t fx_graph_instance_waits(const fx_graph_instance *inst, fx_graph_place *out, size_t room) {
    size_t count = 0;
    for (const fiber *w = inst->waits; w; w = w->next) {
        const frame_head *head = (const frame_head *)(w->frames + w->frame);
        /* It goes on after what it waits at, and those it was called by after the call. */
        for (uint32_t pc = w->pc - 1;; count++) {
            if (count < room) out[count] = (fx_graph_place){head->function, fx_graph_node_at(w->u->h, head->function, pc)};
            if (head->caller == FX_GRAPH_NONE) break;
            pc = head->ret_pc - 1;
            head = (const frame_head *)(w->frames + head->caller);
        }
        count++;
    }
    return count;
}

size_t fx_graph_later_size(const fx_graph_runtime *rt, uint64_t number) {
    const later *l = later_of(rt, number);
    if (!l) return 0;
    if (l->call) return l->call->u->calls[l->call->import].size;
    const open_call *o = open_of(rt, number);
    return o ? o->function->size : 0;
}

bool fx_graph_finish(fx_graph_runtime *rt, uint64_t number, const void *result) {
    later *l = later_of(rt, number);
    if (!l) return false;
    fiber *w = l->call;
    if (!w) {
        /* Done before it returned: the result goes where the function's own would. */
        open_call *o = open_of(rt, number);
        if (!o) return false;
        o->number = 0;
        o->done = true;
        free_later(rt, number);
        const callee *c = o->function;
        if (!o->result) return true;
        if (result) memcpy(o->result, result, c->size);
        else memset(o->result, 0, c->size);
        if (c->text_count && !keep_texts(&stack, o->result, o->u->texts + c->text_first, c->text_count, 0)) o->failed = FX_GRAPH_ERROR_OUT_OF_MEMORY;
        return true;
    }
    const callee *c = &w->u->calls[w->import];
    if (result && w->given_at != FX_GRAPH_NONE && !(w->given = pack(result, c->size, w->u->texts + c->text_first, c->text_count))) {
        fail_call(rt, w, FX_GRAPH_ERROR_OUT_OF_MEMORY, S("no memory for what a function gave"));
        return true;
    }
    w->came = true;
    free_later(rt, number);
    w->number = 0;
    return true;
}

bool fx_graph_fail(fx_graph_runtime *rt, uint64_t number, const char *message, size_t len) {
    later *l = later_of(rt, number);
    if (!l) return false;
    if (l->call) {
        fail_call(rt, l->call, FX_GRAPH_ERROR_FAILED, message, len);
        return true;
    }
    /* Before it returned: raised at its node once it does. */
    open_call *o = open_of(rt, number);
    if (!o) return false;
    o->number = 0;
    o->done = true;
    free_later(rt, number);
    o->failed = FX_GRAPH_ERROR_FAILED;
    if (len && (o->why = malloc(len))) memcpy(o->why, message, o->why_len = len);
    return true;
}

size_t fx_graph_instance_hear(fx_graph_instance *inst, uint32_t event, const void *payload) {
    size_t came = 0;
    for (fiber *w = inst->waits, *older; w; w = older) {
        older = w->next;
        if (w->kind != WAIT_FOR_EVENT || w->came || w->u->events[w->import] != event) continue;
        const callee *c = &w->u->calls[w->import];
        if (payload && w->given_at != FX_GRAPH_NONE && !(w->given = pack(payload, c->size, w->u->texts + c->text_first, c->text_count))) {
            fail_call(inst->rt, w, FX_GRAPH_ERROR_OUT_OF_MEMORY, S("no memory for what an event carries"));
            return came;   /* Who was told may have ended the others. */
        }
        w->came = true;
        came++;
    }
    return came;
}

fx_graph_outcome fx_graph_call(fx_graph_instance *inst, const fx_scripting_entry *entry_, void *const *args, void *result,
                               fx_graph_ended_fn ended, void *context) {
    if (!inst || !entry_ || entry_->call != call_entry) {
        fx_scripting_raise(FX_GRAPH_ERROR_INSTANCE, S("a call of no graph's function, or on no instance"));
        return FX_GRAPH_RAISED;
    }
    if (!fits_instance(entry_->context, inst)) return FX_GRAPH_RAISED;
    const fx_graph_runtime *rt = inst->rt;
    fx_graph_outcome how = run(inst->u, inst, (uint32_t)((uintptr_t)entry_->context & FUNCTION_MASK), args, result);
    if (how == FX_GRAPH_WAITS) {
        fiber *w = rt->suspended;
        w->ended = ended;
        w->ended_context = context;
    }
    return how;
}
