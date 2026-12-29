/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/* What runs, told to who watches it: the marks of an image compiled so, on
 * the instances that are watched. And what graphs say, told to who hears. */

/* The MARK at ip told; false if the watch raised. */
static FX_NOINLINE bool tell_watch(unit *u, fx_graph_instance *inst, const uint8_t *base, uint32_t fo, const uint32_t *ip) {
    const fx_graph_runtime *rt = u->rt;
    if (!rt->watch) return true;
    const frame_head *head = (const frame_head *)(base + fo);
    const uint32_t function = head->function, pc = (uint32_t)(ip - (u->code + u->fns[function].code));
    uint32_t depth = 0;
    for (const frame_head *h = head; h->caller != FX_GRAPH_NONE; h = (const frame_head *)(base + h->caller)) depth++;
    const fx_graph_mark mark = {.instance = inst, .tag = inst->tag, .module = u->module, .kind = (fx_graph_mark_kind)ip[1], .number = ip[2],
                                .function = function, .pc = pc, .depth = depth, .values = ip[4], .frame = (const uint8_t *)(head + 1),
                                .socket = ip[3], .calls = base};
    rt->watch(rt->watch_context, &mark);
    if (FX_LIKELY(!fx_scripting_raised())) return true;
    locate_raise(u, function, pc);
    return false;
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

/* The SAY at ip told; false if who heard it raised. */
static bool tell_said(unit *u, fx_graph_instance *inst, uint8_t *base, uint32_t fo, const uint32_t *ip) {
    const fx_graph_runtime *rt = u->rt;
    if (!rt->said || !inst->clock) return true;
    void *args[MAX_ARGS];
    for (uint32_t i = 0; i < ip[2]; i++) args[i] = base + fo + sizeof(frame_head) + ip[3 + i];
    const fx_graph_said said = {inst, inst->tag, u->module, ip[1], ip[2], args};
    rt->said(rt->said_context, &said);
    if (FX_LIKELY(!fx_scripting_raised())) return true;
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
