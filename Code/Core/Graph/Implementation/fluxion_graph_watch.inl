/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/* What runs, told to who watches it: the marks of an image compiled so, on
 * the instances that are watched. And what graphs say, told to who hears. */

/* A value copied to where the host wants it, its text behind it. */
static FX_NOINLINE void copy_seen(const unit *u, const socket_place *place, const uint8_t *from, fx_graph_seen_value *value) {
    uint8_t *to = value->at;
    const uint32_t size = place->size < value->room ? place->size : value->room;
    value->is = FX_GRAPH_SEEN;
    if (size < place->size || place->lists) value->is |= FX_GRAPH_SEEN_CUT;
    if (place->lists || (size < place->size && place->texts.count)) {
        /* No pointer to what is gone by the time it is read. */
        memset(to, 0, size);
        return;
    }
    copy(to, from, size);
    uint32_t at = size;
    for (uint32_t i = 0; i < place->texts.count; i++) {
        uint8_t *p = to + u->texts[place->texts.first + i];
        fx_reflect_str s;
        memcpy(&s, p, sizeof s);
        size_t len = s.len < value->room - at ? s.len : value->room - at;
        if (len < s.len) {
            value->is |= FX_GRAPH_SEEN_CUT;
            /* Not the first bytes of a letter without its last. */
            while (len && ((uint8_t)s.ptr[len] & 0xc0) == 0x80) len--;
        }
        if (len) memcpy(to + at, s.ptr, len);
        s = (fx_reflect_str){(const char *)to + at, len};
        memcpy(p, &s, sizeof s);
        at += (uint32_t)len;
    }
}

/* The MARK at ip counted, and its values kept, for who asked so; whether the
 * watch is told of it too. */
static bool see(const unit *u, const fx_graph_instance *inst, const frame_head *head, const uint32_t *ip) {
    const fx_graph_seen *seen = inst->seen;
    const uint8_t *frame = (const uint8_t *)(head + 1);
    const uint32_t mark = u->mark_at[ip - u->code];
    if (seen->times) seen->times[mark]++;
    uint32_t call = 0;
    if (seen->functions) {
        fx_graph_seen_function *f = &seen->functions[head->function];
        /* Another call: of another instance, or elsewhere on the stack, or at the function's first mark again. */
        if (f->tag != inst->tag || f->frame != frame || !mark || u->marks[mark - 1].function != head->function) {
            f->tag = inst->tag;
            f->frame = frame;
            f->call++;
        }
        call = f->call;
    }
    const uint32_t count = ip[4];
    if (count && seen->values) {
        fx_graph_seen_value *value = seen->values + ip[3];
        const socket_place *place = u->sockets_at + ip[3];
        for (const socket_place *end = place + count; place < end; place++, value++) {
            if (!value->room) continue;
            value->call = call;
            /* A number, or whatever else it is. */
            if (FX_LIKELY(place->is_number && value->room >= 4)) {
                memcpy(value->at, frame + place->offset, 4);
                value->is = FX_GRAPH_SEEN;
            } else {
                copy_seen(u, place, frame + place->offset, value);
            }
        }
    }
    return seen->step || (seen->stops && seen->stops[mark]);
}

/* What was seen of inst goes nowhere from now on, and it is named no more. */
static void look_away(fx_graph_instance *inst) {
    const fx_graph_seen *seen = inst->seen;
    if (!seen) return;
    inst->seen = NULL;
    inst->watched = inst->told;
    for (uint32_t i = 0; seen->functions && i < seen->function_count; i++)
        if (seen->functions[i].tag == inst->tag) seen->functions[i].tag = NULL;
}

/* The MARK at ip told, of an instance that is watched; false if the call ends
 * there. */
static FX_NOINLINE bool tell_mark(vm_stack *st, unit *u, fx_graph_instance *inst, const uint8_t *base, uint32_t fo, const uint32_t *ip) {
    const fx_graph_runtime *rt = u->rt;
    if (!rt->watch) return true;
    /* The host may move components now. */
    st->thing = 0;
    const frame_head *head = (const frame_head *)(base + fo);
    const uint32_t function = head->function, pc = (uint32_t)(ip - (u->code + u->fns[function].code));
    uint32_t depth = 0;
    for (const frame_head *h = head; h->caller != FX_GRAPH_NONE; h = (const frame_head *)(base + h->caller)) depth++;
    const fx_graph_mark mark = {.instance = inst, .tag = inst->tag, .module = u->module, .kind = (fx_graph_mark_kind)ip[1], .number = ip[2],
                                .function = function, .pc = pc, .depth = depth, .values = ip[4], .frame = (const uint8_t *)(head + 1),
                                .socket = ip[3], .calls = base};
    rt->watch(rt->watch_context, &mark);
    if (FX_LIKELY(!must_end(u, inst))) return true;
    locate_raise(u, function, pc);
    return false;
}

/* The same of one that is seen. */
static FX_NOINLINE bool see_mark(vm_stack *st, unit *u, fx_graph_instance *inst, const uint8_t *base, uint32_t fo, const uint32_t *ip) {
    if (!see(u, inst, (const frame_head *)(base + fo), ip) && !inst->told) return true;
    return tell_mark(st, u, inst, base, fo, ip);
}

bool fx_graph_mark_value(const fx_graph_mark *mark, uint32_t index, fx_reflect_str *pin, fx_reflect_value *out) {
    if (index >= mark->values) return false;
    const unit *u = mark->instance->u;
    const uint32_t i = mark->socket + index;
    const fx_graph_socket *s = &u->sockets[i];
    *pin = (fx_reflect_str){u->strings + s->pin.offset, s->pin.len};
    *out = fx_reflect_value_of_const(u->socket_types[i], mark->frame + s->offset);
    return true;
}

bool fx_graph_mark_place(const fx_graph_mark *mark, uint32_t up, fx_graph_place *out) {
    const frame_head *head = (const frame_head *)mark->frame - 1;
    uint32_t pc = mark->pc;
    for (; up; up--) {
        if (head->caller == FX_GRAPH_NONE) return false;
        /* It goes on after the call: the instruction before is the call. */
        pc = head->ret_pc - 1;
        head = (const frame_head *)(mark->calls + head->caller);
    }
    *out = (fx_graph_place){head->function, fx_graph_node_at(mark->instance->u->h, head->function, pc)};
    return true;
}

/* The SAY at ip told; false if the call ends there. */
static bool tell_said(unit *u, fx_graph_instance *inst, uint8_t *base, uint32_t fo, const uint32_t *ip) {
    const fx_graph_runtime *rt = u->rt;
    if (!rt->said || !inst->clock) return true;
    void *args[MAX_ARGS];
    for (uint32_t i = 0; i < ip[2]; i++) args[i] = base + fo + sizeof(frame_head) + ip[3 + i];
    const fx_graph_said said = {inst, inst->tag, u->module, ip[1], ip[2], args};
    rt->said(rt->said_context, &said);
    if (FX_LIKELY(!must_end(u, inst))) return true;
    const uint32_t function = ((const frame_head *)(base + fo))->function;
    locate_raise(u, function, (uint32_t)(ip - (u->code + u->fns[function].code)));
    return false;
}

bool fx_graph_said_value(const fx_graph_said *said, uint32_t index, fx_reflect_str *name, fx_reflect_value *out) {
    if (index >= said->values) return false;
    const unit *u = said->instance->u;
    const uint32_t slot = u->messages[said->message].params + index;
    *name = (fx_reflect_str){u->strings + u->slots[slot].name.offset, u->slots[slot].name.len};
    *out = fx_reflect_value_of_const(u->slot_types[slot], said->args[index]);
    return true;
}
