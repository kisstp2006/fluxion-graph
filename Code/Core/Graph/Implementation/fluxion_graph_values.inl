/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/*
 * The instructions that work out what is seldom wanted, or takes a while
 * whoever does it: sines and their like, text put together and compared,
 * chance, the time, and whether a thing is still there.
 */

/* Where text is written: counted alone while there is no room for it. */
typedef struct text_out {
    char *at;
    size_t len;
} text_out;

static void put(text_out *o, const char *s, size_t len) {
    if (o->at) memcpy(o->at + o->len, s, len);
    o->len += len;
}

/* A number as short as says it whole: a float that is a whole number without
 * a point, up to where it no longer counts by ones. digits: how many behind
 * the point, or FX_GRAPH_NONE. */
static void put_number(text_out *o, double x, bool is_single, uint32_t digits) {
    char s[400]; /* The largest double has 309 digits before its point. */
    int len;
    if (x != x || x - x != 0) len = snprintf(s, sizeof s, "%s", x != x ? "nan" : x < 0 ? "-infinity" : "infinity");
    else if (digits != FX_GRAPH_NONE) len = snprintf(s, sizeof s, "%.*f", (int)digits, x);
    else if (x == floor(x) && fabs(x) < 1e15) len = snprintf(s, sizeof s, "%.0f", x);
    else {
        int precision = 6;
        const int most = is_single ? 9 : 17;
        do len = snprintf(s, sizeof s, "%.*g", precision, x);
        while (precision++ < most && (is_single ? strtof(s, NULL) != (float)x : strtod(s, NULL) != x));
    }
    /* Nothing that is nought is less than nought. */
    size_t from = s[0] == '-' && strspn(s + 1, "0.") == (size_t)len - 1;
    put(o, s + from, (size_t)len - from);
}

static void put_whole(text_out *o, const fx_reflect_type *t, const uint8_t *at) {
    const size_t size = fx_reflect_type_size(t);
    const bool is_enum = fx_reflect_type_kind(t) == FX_REFLECT_ENUM;
    const fx_reflect_type *number = is_enum ? fx_reflect_type_child(t) : t;
    uint64_t bits = 0;
    memcpy(&bits, at, size < 8 ? size : 8);
    const bool is_signed = fx_reflect_type_is_signed(number);
    if (is_signed && size < 8 && (bits >> (size * 8 - 1)) & 1) bits |= ~0ull << (size * 8);
    for (size_t i = 0, n = is_enum ? fx_reflect_type_member_count(t) : 0; i < n; i++) {
        const fx_reflect_member *m = fx_reflect_type_member_at(t, i);
        if ((uint64_t)m->value == bits) {
            put(o, m->name.ptr, m->name.len);
            return;
        }
    }
    char s[24];
    int len = is_signed ? snprintf(s, sizeof s, "%lld", (long long)bits) : snprintf(s, sizeof s, "%llu", (unsigned long long)bits);
    put(o, s, (size_t)len);
}

/* A value as a person reads it: an enum by its name, a record's fields one
 * after another, "(1, 2)". */
static void put_value(text_out *o, const fx_reflect_type *t, const uint8_t *at, uint32_t digits) {
    const size_t size = fx_reflect_type_size(t);
    switch (fx_reflect_type_kind(t)) {
    case FX_REFLECT_BOOL: *at ? put(o, S("true")) : put(o, S("false")); return;
    case FX_REFLECT_INT: case FX_REFLECT_ENUM: put_whole(o, t, at); return;
    case FX_REFLECT_FLOAT:
        if (size == 4) {
            put_number(o, (double)ld_f32(at), true, digits);
            return;
        }
        if (size == 8) {
            put_number(o, ld_f64(at), false, digits);
            return;
        }
        break;
    case FX_REFLECT_STRING: {
        fx_reflect_str s;
        memcpy(&s, at, sizeof s);
        if (s.len) put(o, s.ptr, s.len);
        return;
    }
    case FX_REFLECT_RECORD: {
        put(o, S("("));
        bool is_first = true;
        for (size_t i = 0, n = fx_reflect_type_field_count(t); i < n; i++) {
            const fx_reflect_field *f = fx_reflect_type_field_at(t, i);
            if (f->get || f->bit_size) continue;
            if (!is_first) put(o, S(", "));
            is_first = false;
            put_value(o, f->type, at + f->offset, digits);
        }
        put(o, S(")"));
        return;
    }
    case FX_REFLECT_ARRAY: {
        const fx_reflect_type *item = fx_reflect_type_child(t);
        for (size_t i = 0, n = fx_reflect_type_count(t); i < n; i++) {
            if (i) put(o, S(", "));
            put_value(o, item, at + i * fx_reflect_type_size(item), digits);
        }
        return;
    }
    default: break;
    }
    fx_reflect_str name = fx_reflect_type_name(t);
    put(o, name.ptr, name.len);
}

/* Room for text of len bytes, for the calls running; NULL when there is no
 * memory for it. */
static char *text_room(vm_stack *st, size_t len) {
    if ((!st->fill || st->fill->capacity - st->used < len) && !next_chunk(st, len)) return NULL;
    char *at = st->fill->bytes + st->used;
    st->used += (uint32_t)len;
    return at;
}

/* The next number of the runtime's chance: SplitMix64. */
static uint64_t chance(fx_graph_runtime *rt) {
    uint64_t x = rt->chance += 0x9E3779B97F4A7C15u;
    x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9u;
    x = (x ^ (x >> 27)) * 0x94D049BB133111EBu;
    return x ^ (x >> 31);
}

#define CALC(name, T, F)                                       \
    static T name(uint32_t which, T a, T b) {                  \
        const T sure = a < -1 ? -1 : a > 1 ? 1 : a;            \
        switch (which) {                                       \
        case FX_GRAPH_CALC_SIN: return sin##F(a);              \
        case FX_GRAPH_CALC_COS: return cos##F(a);              \
        case FX_GRAPH_CALC_TAN: return tan##F(a);              \
        case FX_GRAPH_CALC_ASIN: return asin##F(sure);         \
        case FX_GRAPH_CALC_ACOS: return acos##F(sure);         \
        case FX_GRAPH_CALC_ATAN: return atan##F(a);            \
        case FX_GRAPH_CALC_ATAN2: return atan2##F(a, b);       \
        case FX_GRAPH_CALC_EXP: return exp##F(a);              \
        case FX_GRAPH_CALC_LOG: return log##F(a);              \
        case FX_GRAPH_CALC_POW: return pow##F(a, b);           \
        case FX_GRAPH_CALC_MOD: return fmod##F(a, b);          \
        default: return round##F(a);                           \
        }                                                      \
    }
CALC(calculate_f32, float, f)
CALC(calculate_f64, double, )
#undef CALC

/* One of these at ip: how long it is, or 0 if the call ends there. */
static FX_NOINLINE uint32_t work_out(vm_stack *st, unit *u, fx_graph_instance *inst, uint8_t *base, uint32_t fo, const uint32_t *ip) {
    uint8_t *f = base + fo + sizeof(frame_head), *to = f + ip[1];
    fx_graph_runtime *rt = u->rt;
    const uint32_t length = 1 + fx_graph_op_operands(ip[0]) + (ip[0] == FX_GRAPH_OP_JOIN || ip[0] == FX_GRAPH_OP_SAY ? ip[2] : 0);
    const uint32_t function = ((const frame_head *)(base + fo))->function, pc = (uint32_t)(ip - (u->code + u->fns[function].code));
    /* These run what is the engine's; the others only work out. */
    if (ip[0] == FX_GRAPH_OP_SAY || ip[0] == FX_GRAPH_OP_THERE || ip[0] == FX_GRAPH_OP_TEXT_OF) st->thing = 0;
    switch (ip[0]) {
    case FX_GRAPH_OP_SAY: return tell_said(u, inst, base, fo, ip) ? length : 0;
    case FX_GRAPH_OP_NOW: st_f64(to, inst->clock ? inst->time->seconds + inst->ahead : 0); return length;
    case FX_GRAPH_OP_RAND: st_f64(to, (double)(chance(rt) >> 11) * 0x1p-53); return length;
    case FX_GRAPH_OP_THERE: {
        const uint64_t thing = thing_of(inst, f, ip[2]);
        *to = thing && (!rt->there || rt->there(rt->there_context, thing));
        if (FX_LIKELY(!must_end(u, inst))) return length;
        locate_raise(u, function, pc);
        return 0;
    }
    case FX_GRAPH_OP_EQ_TEXT: {
        fx_reflect_str a, b;
        memcpy(&a, f + ip[2], sizeof a);
        memcpy(&b, f + ip[3], sizeof b);
        *to = a.len == b.len && (!a.len || memcmp(a.ptr, b.ptr, a.len) == 0);
        return length;
    }
    case FX_GRAPH_OP_CALC_F32:
        st_f32(to, calculate_f32(ip[4], ld_f32(f + ip[2]), ld_f32(f + ip[3])));
        return length;
    case FX_GRAPH_OP_CALC_F64:
        st_f64(to, calculate_f64(ip[4], ld_f64(f + ip[2]), ld_f64(f + ip[3])));
        return length;
    case FX_GRAPH_OP_TEXT_OF: {
        const fx_reflect_type *t = u->socket_types[ip[2]];
        const uint8_t *value = f + u->sockets[ip[2]].offset;
        text_out o = {NULL, 0};
        put_value(&o, t, value, ip[3]);
        const size_t len = o.len;
        o = (text_out){text_room(st, len), 0};
        if (FX_UNLIKELY(!o.at)) break;
        put_value(&o, t, value, ip[3]);
        memcpy(to, &(fx_reflect_str){o.at, len}, sizeof(fx_reflect_str));
        return length;
    }
    case FX_GRAPH_OP_JOIN: {
        size_t len = 0;
        fx_reflect_str s;
        for (uint32_t i = 0; i < ip[2]; i++) memcpy(&s, f + ip[3 + i], sizeof s), len += s.len;
        text_out o = {text_room(st, len), 0};
        if (FX_UNLIKELY(!o.at)) break;
        for (uint32_t i = 0; i < ip[2]; i++) {
            memcpy(&s, f + ip[3 + i], sizeof s);
            if (s.len) put(&o, s.ptr, s.len);
        }
        memcpy(to, &(fx_reflect_str){o.at, len}, sizeof(fx_reflect_str));
        return length;
    }
    default: return length;
    }
    raise_at_node(u, function, pc, FX_GRAPH_ERROR_OUT_OF_MEMORY, "no memory for text");
    return 0;
}
