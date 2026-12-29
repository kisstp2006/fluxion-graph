/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/*
 * The interpreter. Its frames are on the thread's stack, one after
 * another from rb, each a frame_head and the function's frame; a frame's
 * place is its offset from rb, so a waiting call's frames are copied off
 * and back anywhere. Operands were checked when the image loaded: nothing
 * here checks one. Dispatch is threaded where the compiler has computed
 * goto, a switch elsewhere.
 */

typedef int32_t i32;
typedef int64_t i64;
typedef uint64_t u64;
typedef float f32;
typedef double f64;
typedef uint8_t bl;

#define LOADER(T, name) \
    static FX_ALWAYS_INLINE T ld_##name(const uint8_t *p) { T v; memcpy(&v, p, sizeof v); return v; } \
    static FX_ALWAYS_INLINE void st_##name(uint8_t *p, T v) { memcpy(p, &v, sizeof v); }
LOADER(int32_t, i32)
LOADER(int64_t, i64)
LOADER(uint64_t, u64)
LOADER(float, f32)
LOADER(double, f64)
LOADER(uint8_t, bl)
#undef LOADER

static FX_ALWAYS_INLINE int32_t to_i32(double x) {
    return x != x ? 0 : x <= -2147483648.0 ? INT32_MIN : x >= 2147483647.0 ? INT32_MAX : (int32_t)x;
}

static FX_ALWAYS_INLINE int64_t to_i64(double x) {
    return x != x ? 0 : x <= -9223372036854775808.0 ? INT64_MIN : x >= 9223372036854775808.0 ? INT64_MAX : (int64_t)x;
}

#if defined(__GNUC__) || defined(__clang__)
# define THREADED 1
/* Where its jumps lie to the lines of the cache is as fast as it is timed,
 * whatever stands before it: by chance, a mark cost twice as much. */
# define ON_A_LINE __attribute__((aligned(64)))
#else
# define THREADED 0
# define ON_A_LINE
#endif

#include "fluxion_graph_values.inl"

static ON_A_LINE fx_graph_outcome execute(vm_stack *st, unit *u, fx_graph_instance *inst, uint8_t *base, uint32_t fo, uint32_t pc, void *result) {
    fx_graph_runtime *rt = u->rt;
    uint32_t fi = ((frame_head *)(base + fo))->function;
    const fx_graph_function *fn = &u->fns[fi];
    const uint32_t *code = u->code + fn->code, *ip = code + pc;
    uint8_t *f = base + fo + sizeof(frame_head);
    uint64_t left = rt->budget ? rt->budget : UINT64_MAX;
/* Before anything that may run a graph again on this thread: where the
 * stack is free from. */
#define STACK_FREE_FROM_HERE() (st->top = (size_t)(base - st->base) + fo + sizeof(frame_head) + fn->frame_size)
/* And before anything that may move components. */
#define CALLING_OUT() (st->thing = 0, STACK_FREE_FROM_HERE())

#if THREADED
    static const void *const labels[] = {
# define FX_GRAPH_OP_LABEL(name, operands) &&op_##name,
        FX_GRAPH_OPS(FX_GRAPH_OP_LABEL)
# undef FX_GRAPH_OP_LABEL
    };
# define CASE(name) op_##name:
# define NEXT() goto *labels[*ip]
    NEXT();
#else
# define CASE(name) case FX_GRAPH_OP_##name:
# define NEXT() goto dispatch
dispatch:
    switch (*ip) {
#endif

/* Operand k's place in the frame. */
#define AT(k) (f + ip[k])
#define BIN(name, T, expr) CASE(name) { T a = ld_##T(AT(2)), b = ld_##T(AT(3)); st_##T(AT(1), (expr)); ip += 4; NEXT(); }
#define CMP(name, T, expr) CASE(name) { T a = ld_##T(AT(2)), b = ld_##T(AT(3)); st_bl(AT(1), (uint8_t)(expr)); ip += 4; NEXT(); }
#define UN(name, D, S, expr) CASE(name) { st_##D(AT(1), (expr)(ld_##S(AT(2)))); ip += 3; NEXT(); }
#define INTS(T, W, U)                                                                     \
    BIN(ADD_##W, T, (int##U##_t)((uint##U##_t)a + (uint##U##_t)b))                        \
    BIN(SUB_##W, T, (int##U##_t)((uint##U##_t)a - (uint##U##_t)b))                        \
    BIN(MUL_##W, T, (int##U##_t)((uint##U##_t)a * (uint##U##_t)b))                        \
    CASE(DIV_##W) CASE(MOD_##W) {                                                         \
        int##U##_t a = ld_##T(AT(2)), b = ld_##T(AT(3));                                  \
        if (FX_UNLIKELY(b == 0)) {                                                        \
            raise_at_node(u, fi, (uint32_t)(ip - code), FX_GRAPH_ERROR_DIVIDE, "division by zero"); \
            goto raised;                                                                  \
        }                                                                                 \
        bool is_div = *ip == FX_GRAPH_OP_DIV_##W;                                         \
        int##U##_t r = b == -1 ? (is_div ? (int##U##_t)(0u - (uint##U##_t)a) : 0) : is_div ? a / b : a % b; \
        st_##T(AT(1), r);                                                                 \
        ip += 4;                                                                          \
        NEXT();                                                                           \
    }                                                                                     \
    BIN(MIN_##W, T, a < b ? a : b)                                                        \
    BIN(MAX_##W, T, a > b ? a : b)                                                        \
    CASE(NEG_##W) { st_##T(AT(1), (int##U##_t)(0u - (uint##U##_t)ld_##T(AT(2)))); ip += 3; NEXT(); } \
    CMP(EQ_##W, T, a == b) CMP(NE_##W, T, a != b) CMP(LT_##W, T, a < b) CMP(LE_##W, T, a <= b)
#define FLOATS(T, W, SQRT, FLOOR, CEIL, ABS)                                              \
    BIN(ADD_##W, T, a + b) BIN(SUB_##W, T, a - b) BIN(MUL_##W, T, a * b) BIN(DIV_##W, T, a / b) \
    BIN(MIN_##W, T, a < b ? a : b) BIN(MAX_##W, T, a > b ? a : b)                         \
    CASE(NEG_##W) { st_##T(AT(1), -ld_##T(AT(2))); ip += 3; NEXT(); }                    \
    CMP(EQ_##W, T, a == b) CMP(NE_##W, T, a != b) CMP(LT_##W, T, a < b) CMP(LE_##W, T, a <= b) \
    UN(ABS_##W, T, T, ABS) UN(SQRT_##W, T, T, SQRT) UN(FLOOR_##W, T, T, FLOOR) UN(CEIL_##W, T, T, CEIL)

    INTS(i32, I32, 32)
    INTS(i64, I64, 64)
    FLOATS(f32, F32, sqrtf, floorf, ceilf, fabsf)
    FLOATS(f64, F64, sqrt, floor, ceil, fabs)

    CASE(NOT_B) { st_bl(AT(1), !ld_bl(AT(2))); ip += 3; NEXT(); }
    BIN(AND_B, bl, a & b)
    BIN(OR_B, bl, a | b)
    BIN(XOR_B, bl, a ^ b)

#define CONV(name, D, S, expr) CASE(name) { st_##D(AT(1), (expr)); ip += 3; NEXT(); }
    CONV(I32_I64, i64, i32, (int64_t)ld_i32(AT(2)))
    CONV(I32_F32, f32, i32, (float)ld_i32(AT(2)))
    CONV(I32_F64, f64, i32, (double)ld_i32(AT(2)))
    CONV(I64_I32, i32, i64, (int32_t)(uint32_t)(uint64_t)ld_i64(AT(2)))
    CONV(I64_F32, f32, i64, (float)ld_i64(AT(2)))
    CONV(I64_F64, f64, i64, (double)ld_i64(AT(2)))
    CONV(F32_I32, i32, f32, to_i32(ld_f32(AT(2))))
    CONV(F32_I64, i64, f32, to_i64(ld_f32(AT(2))))
    CONV(F32_F64, f64, f32, (double)ld_f32(AT(2)))
    CONV(F64_I32, i32, f64, to_i32(ld_f64(AT(2))))
    CONV(F64_I64, i64, f64, to_i64(ld_f64(AT(2))))
    CONV(F64_F32, f32, f64, (float)ld_f64(AT(2)))
    CONV(B_I32, i32, bl, (int32_t)ld_bl(AT(2)))
    CONV(I32_B, bl, i32, (uint8_t)(ld_i32(AT(2)) != 0))

#define VEC(name, expr)                                    \
    CASE(name) {                                           \
        float r[4], a[4], b[4];                            \
        uint32_t n = ip[4];                                \
        memcpy(a, AT(2), 4 * n), memcpy(b, AT(3), 4 * n);  \
        for (uint32_t i = 0; i < n; i++) r[i] = (expr);    \
        memcpy(AT(1), r, 4 * n);                           \
        ip += 5;                                           \
        NEXT();                                            \
    }
    VEC(VADD, a[i] + b[i])
    VEC(VSUB, a[i] - b[i])
    VEC(VMUL, a[i] * b[i])
    VEC(VDIV, a[i] / b[i])
#undef VEC
    CASE(VSCALE) {
        float r[4], a[4], s = ld_f32(AT(3));
        uint32_t n = ip[4];
        memcpy(a, AT(2), 4 * n);
        for (uint32_t i = 0; i < n; i++) r[i] = a[i] * s;
        memcpy(AT(1), r, 4 * n);
        ip += 5;
        NEXT();
    }
    CASE(VDOT) {
        float a[4], b[4], d = 0;
        uint32_t n = ip[4];
        memcpy(a, AT(2), 4 * n), memcpy(b, AT(3), 4 * n);
        for (uint32_t i = 0; i < n; i++) d += a[i] * b[i];
        st_f32(AT(1), d);
        ip += 5;
        NEXT();
    }
    CASE(VNEG) {
        float a[4];
        uint32_t n = ip[3];
        memcpy(a, AT(2), 4 * n);
        for (uint32_t i = 0; i < n; i++) a[i] = -a[i];
        memcpy(AT(1), a, 4 * n);
        ip += 4;
        NEXT();
    }
    CASE(VLEN) {
        float a[4], d = 0;
        uint32_t n = ip[3];
        memcpy(a, AT(2), 4 * n);
        for (uint32_t i = 0; i < n; i++) d += a[i] * a[i];
        st_f32(AT(1), sqrtf(d));
        ip += 4;
        NEXT();
    }

    CASE(NOP) { ip += 1; NEXT(); }
    CASE(MOV4) { memcpy(AT(1), AT(2), 4); ip += 3; NEXT(); }
    CASE(MOV8) { memcpy(AT(1), AT(2), 8); ip += 3; NEXT(); }
    CASE(MOVN) { memmove(AT(1), AT(2), ip[3]); ip += 4; NEXT(); }
    CASE(IN) { copy(AT(1), inst->memory + ip[2], ip[3]); ip += 4; NEXT(); }
    CASE(OUT) { copy(inst->memory + ip[1], AT(2), ip[3]); ip += 4; NEXT(); }
    CASE(SELF) { st_u64(AT(1), inst->self); ip += 2; NEXT(); }
    CASE(TEXT) {
        fx_reflect_str text = {u->strings + ip[2], ip[3]};
        memcpy(AT(1), &text, sizeof text);
        ip += 4;
        NEXT();
    }
    CASE(IN_TEXT) {
        const fx_graph_variable *v = &u->vars[ip[2]];
        const text_span t = u->var_texts[ip[2]];
        copy(AT(1), inst->memory + v->offset, v->size);
        if (FX_UNLIKELY(!keep_texts(st, AT(1), u->texts + t.first, t.count, v->offset))) goto no_text;
        ip += 3;
        NEXT();
    }
    CASE(OUT_TEXT) {
        if (FX_UNLIKELY(!assign_variable(u, ip[1], inst->memory, AT(2)))) goto no_text;
        ip += 3;
        NEXT();
    }

/* A jump back counts against the budget: a loop that never ends raises. */
#define JUMP(to)                                                                          \
    do {                                                                                  \
        const uint32_t *t_ = code + (to);                                                 \
        if (t_ <= ip && FX_UNLIKELY(--left == 0)) {                                       \
            raise_at_node(u, fi, (uint32_t)(ip - code), FX_GRAPH_ERROR_BUDGET, "a loop ran past the budget"); \
            goto raised;                                                                  \
        }                                                                                 \
        ip = t_;                                                                          \
    } while (0)
    CASE(JMP) { JUMP(ip[1]); NEXT(); }
    CASE(JT) { if (ld_bl(AT(1))) JUMP(ip[2]); else ip += 3; NEXT(); }
    CASE(JF) { if (!ld_bl(AT(1))) JUMP(ip[2]); else ip += 3; NEXT(); }

    CASE(CALL) {
        const callee *c = &u->calls[ip[1]];
        uint32_t n = ip[3];
        void *args[MAX_ARGS];
        for (uint32_t i = 0; i < n; i++) args[i] = f + ip[4 + i];
        CALLING_OUT();
        c->invoke(c->context, args, ip[2] == FX_GRAPH_NONE ? NULL : AT(2));
        if (FX_UNLIKELY(must_end(u, inst))) {
            locate_raise(u, fi, (uint32_t)(ip - code));
            goto ended;
        }
        /* Text the engine gives lasts until its next text: kept for the calls running. */
        if (FX_UNLIKELY(c->text_count) && !keep_texts(st, AT(2), u->texts + c->text_first, c->text_count, 0)) goto no_text;
        ip += 4 + n;
        NEXT();
    }
    CASE(CALLG) {
        const fx_graph_function *g = &u->fns[ip[1]];
        uint32_t n = ip[3], nfo = fo + (uint32_t)sizeof(frame_head) + fn->frame_size;
        if (FX_UNLIKELY((size_t)(base - st->base) + nfo + sizeof(frame_head) + g->frame_size > STACK_SIZE)) {
            raise_at_node(u, fi, (uint32_t)(ip - code), FX_GRAPH_ERROR_STACK, "calls nested deeper than the graph stack holds");
            goto raised;
        }
        frame_head *h = (frame_head *)(base + nfo);
        *h = (frame_head){ip[1], (uint32_t)(ip - code) + 4 + n, ip[2], fo};
        uint8_t *nf = (uint8_t *)(h + 1);
        copy(nf, u->consts + g->constants, g->constants_size);
        const fx_graph_slot *params = u->slots + g->params;
        for (uint32_t i = 0; i < n; i++) copy(nf + params[i].offset, f + ip[4 + i], params[i].size);
        fi = ip[1];
        fn = g;
        fo = nfo;
        f = nf;
        code = ip = u->code + g->code;
        NEXT();
    }
    CASE(RET) {
        const frame_head *h = (const frame_head *)(base + fo);
        uint32_t src = ip[1];
        if (h->caller == FX_GRAPH_NONE) {
            if (result && src != FX_GRAPH_NONE) copy(result, f + src, fn->result_size);
            return FX_GRAPH_RETURNED;
        }
        uint8_t *cf = base + h->caller + sizeof(frame_head);
        if (h->ret_result != FX_GRAPH_NONE) copy(cf + h->ret_result, f + src, fn->result_size);
        fo = h->caller;
        fi = ((const frame_head *)(base + fo))->function;
        fn = &u->fns[fi];
        code = u->code + fn->code;
        ip = code + h->ret_pc;
        f = cf;
        NEXT();
    }
    CASE(EMIT) {
        if (rt->events) {
            CALLING_OUT();
            fx_scripting_emit(rt->events, u->events[ip[1]], ip[2] == FX_GRAPH_NONE ? NULL : AT(2));
            if (FX_UNLIKELY(must_end(u, inst))) {
                locate_raise(u, fi, (uint32_t)(ip - code));
                goto ended;
            }
        }
        ip += 3;
        NEXT();
    }
    CASE(WAIT) CASE(HEAR) return suspend(u, inst, base, fo, ip, 0);
    CASE(AWAIT) {
        CALLING_OUT();
        fx_graph_outcome how = begin_call(u, inst, st, base, fo, ip);
        if (how == FX_GRAPH_WAITS) return suspend(u, inst, base, fo, ip, rt->begun);
        if (FX_UNLIKELY(how == FX_GRAPH_RAISED)) goto ended;
        ip += 4 + ip[3];
        NEXT();
    }
    CASE(MARK) {
        if (FX_UNLIKELY(inst->watched)) {
            STACK_FREE_FROM_HERE();
            if (FX_UNLIKELY(!(inst->seen ? see_mark : tell_mark)(st, u, inst, base, fo, ip))) goto ended;
        }
        ip += 5;
        NEXT();
    }
    CASE(GETF) {
        const component *c = &u->components[ip[1]];
        const uint8_t *at = at_hand(st, c, thing_of(inst, f, ip[2]));
        if (FX_UNLIKELY(!at)) goto reach;
        copy(AT(3), at, c->size);
        ip += 4;
        NEXT();
    }
    CASE(SETF) {
        const component *c = &u->components[ip[1]];
        uint8_t *at = at_hand(st, c, thing_of(inst, f, ip[2]));
        if (FX_UNLIKELY(!at)) goto reach;
        copy(at, AT(3), c->size);
        ip += 4;
        NEXT();
    }
reach:
    STACK_FREE_FROM_HERE();
    if (FX_UNLIKELY(!reach_field(st, u, inst, base, fo, ip))) goto ended;
    ip += 4;
    NEXT();
    CASE(HASC) CASE(ADDC) CASE(DROPC) {
        CALLING_OUT();
        if (FX_UNLIKELY(!reach_component(u, inst, base, fo, ip))) goto ended;
        ip += *ip == FX_GRAPH_OP_HASC ? 4 : 3;
        NEXT();
    }

    /* One body for all of them: with one for each, calls took a third longer. */
    CASE(NOW) CASE(RAND) CASE(THERE) CASE(EQ_TEXT) CASE(TEXT_OF) CASE(JOIN) CASE(CALC_F32) CASE(CALC_F64) CASE(SAY) {
        STACK_FREE_FROM_HERE();
        const uint32_t length = work_out(st, u, inst, base, fo, ip);
        if (FX_UNLIKELY(!length)) goto ended;
        ip += length;
        NEXT();
    }

#if !THREADED
    }
#endif
no_text:
    raise_at_node(u, fi, (uint32_t)(ip - code), FX_GRAPH_ERROR_OUT_OF_MEMORY, "no memory for text");
raised:
    return FX_GRAPH_RAISED;
/* By what the engine did: it raised, or the code went. */
ended:
    return fx_scripting_raised() ? FX_GRAPH_RAISED : FX_GRAPH_CANCELLED;

#undef CASE
#undef NEXT
#undef AT
#undef BIN
#undef CMP
#undef UN
#undef INTS
#undef FLOATS
#undef CONV
#undef JUMP
#undef CALLING_OUT
#undef STACK_FREE_FROM_HERE
}
