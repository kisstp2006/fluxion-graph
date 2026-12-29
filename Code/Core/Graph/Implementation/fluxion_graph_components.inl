/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/*
 * What a graph does with the components of things: reads and sets their
 * fields, asks for them, adds them and takes them off. Where a component is
 * holds from one field to the next, as long as nothing else of the engine ran:
 * it may have moved it since.
 */

/* Why the call ends at an instruction: what the engine raised, that the code is
 * no longer there, or that the thing has no such component. */
static FX_NOINLINE bool unreached(unit *u, const fx_graph_instance *inst, const uint8_t *base, uint32_t fo, const uint32_t *ip, uint64_t thing) {
    const uint32_t function = ((const frame_head *)(base + fo))->function, pc = (uint32_t)(ip - (u->code + u->fns[function].code));
    if (must_end(u, inst)) {
        locate_raise(u, function, pc);
        return false;
    }
    const fx_graph_name name = u->imports[ip[1]].name;
    const char *what = !thing ? "there is no thing here that could have a " : ip[0] == FX_GRAPH_OP_ADDC ? "it was not given a " : "it has no ";
    char message[256];
    int len = snprintf(message, sizeof message, "%s%.*s", what, (int)(name.len < 200 ? name.len : 200), u->strings + name.offset);
    raise_text(u, function, pc, FX_GRAPH_ERROR_COMPONENT, message, (size_t)len);
    return false;
}

/* The thing an instruction is about: the handle in its frame, or what SELF gives. */
static FX_ALWAYS_INLINE uint64_t thing_of(const fx_graph_instance *inst, const uint8_t *frame, uint32_t place) {
    uint64_t thing = inst->self;
    if (place != FX_GRAPH_NONE) memcpy(&thing, frame + place, sizeof thing);
    return thing;
}

/* Whether the component is the one that a field was reached in last, on the same thing. */
static FX_ALWAYS_INLINE bool is_found(const vm_stack *st, const component *c, uint64_t thing) {
    return thing && st->thing == thing && st->found_as->context == c->context && st->found_as->ops.get == c->ops.get;
}

/* Where the field of a GETF or SETF is if it is at hand, to be copied and no more; else reach_field has to look. */
static FX_ALWAYS_INLINE uint8_t *at_hand(const vm_stack *st, const component *c, uint64_t thing) {
    return FX_LIKELY(c->plain && is_found(st, c, thing)) ? st->found + c->offset : NULL;
}

/* The GETF or SETF at ip; false if the call ends there. */
static FX_NOINLINE bool reach_field(vm_stack *st, unit *u, const fx_graph_instance *inst, uint8_t *base, uint32_t fo, const uint32_t *ip) {
    const component *c = &u->components[ip[1]];
    const bool gets = ip[0] == FX_GRAPH_OP_GETF;
    uint8_t *frame = base + fo + sizeof(frame_head), *value = frame + ip[3];
    const uint64_t thing = thing_of(inst, frame, ip[2]);
    uint8_t *at = st->found;
    if (!is_found(st, c, thing)) {
        st->thing = 0;
        at = thing ? c->ops.get(c->context, thing) : NULL;
        if (FX_UNLIKELY(!at)) return unreached(u, inst, base, fo, ip, thing);
        /* A property's own code runs next, which may move it. */
        if (!c->property) {
            st->found = at;
            st->found_as = c;
            st->thing = thing;
        }
    }

    at += c->offset;
    if (FX_LIKELY(!c->property)) {
        copy(gets ? value : at, gets ? at : value, c->size);
    } else {
        st->thing = 0;
        if (gets) c->property->get(c->property->context, at, value);
        else c->property->set(c->property->context, at, value);
        if (must_end(u, inst)) return unreached(u, inst, base, fo, ip, thing);
    }
    /* Text it gave is the engine's: kept for the calls running. */
    if (FX_LIKELY(!c->text_count || !gets) || keep_texts(st, value, u->texts + c->text_first, c->text_count, 0)) return true;
    const uint32_t function = ((const frame_head *)(base + fo))->function;
    raise_at_node(u, function, (uint32_t)(ip - (u->code + u->fns[function].code)), FX_GRAPH_ERROR_OUT_OF_MEMORY, "no memory for text");
    return false;
}

/* The HASC, ADDC or DROPC at ip; false if the call ends there. */
static FX_NOINLINE bool reach_component(unit *u, const fx_graph_instance *inst, uint8_t *base, uint32_t fo, const uint32_t *ip) {
    const component *c = &u->components[ip[1]];
    uint8_t *frame = base + fo + sizeof(frame_head);
    const uint64_t thing = thing_of(inst, frame, ip[2]);
    bool reached = true;
    if (ip[0] == FX_GRAPH_OP_ADDC) {
        reached = thing && c->ops.add(c->context, thing);
    } else if (ip[0] == FX_GRAPH_OP_DROPC) {
        /* No thing has no component, and none to take off. */
        if (thing) c->ops.remove(c->context, thing);
    } else {
        frame[ip[3]] = thing && c->ops.get(c->context, thing);
    }
    return (reached && !must_end(u, inst)) || unreached(u, inst, base, fo, ip, thing);
}
