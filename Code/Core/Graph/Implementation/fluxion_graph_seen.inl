/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/* Where the marks of a module's code are, and who writes what is seen of its
 * instances: the counting and copying itself is in fluxion_graph_watch.inl. */

/* The marks and the sockets of u laid out for see: once, when somebody first
 * asks for them. False when there is no memory for it. */
static bool find_marks(unit *u) {
    if (u->marks) return true;
    uint32_t count = 0;
    const uint32_t functions = u->h->functions.count, sockets = u->h->sockets.count, words = u->h->code.count;
    for (uint32_t i = 0; i < functions; i++) {
        const uint32_t *code = u->code + u->fns[i].code;
        for (uint32_t pc = 0; pc < u->fns[i].code_size; pc += length_at(code, pc)) count += code[pc] == FX_GRAPH_OP_MARK;
    }
    fx_graph_mark_info *marks = malloc((count ? count : 1) * sizeof *marks);
    uint32_t *mark_at = calloc(words ? words : 1, sizeof *mark_at);
    socket_place *places = calloc(sockets ? sockets : 1, sizeof *places);
    checker c = {.u = u};
    bool ok = marks && mark_at && places;
    for (uint32_t i = 0; ok && i < sockets; i++) {
        const fx_reflect_type *t = u->socket_types[i];
        const uint32_t first = u->text_count;
        ok = text_places(&c, t, 0);
        const text_span texts = {first, u->text_count - first};
        const bool lists = (kept_outside(t) & KEEPS_MORE) != 0;
        places[i] = (socket_place){u->sockets[i].offset, type_size(t), texts, lists, type_size(t) == 4 && !lists};
    }
    if (!ok) {
        free(marks), free(mark_at), free(places);
        return false;
    }
    uint32_t n = 0;
    for (uint32_t i = 0; i < functions; i++) {
        const uint32_t *code = u->code + u->fns[i].code;
        for (uint32_t pc = 0; pc < u->fns[i].code_size; pc += length_at(code, pc)) {
            if (code[pc] != FX_GRAPH_OP_MARK) continue;
            mark_at[u->fns[i].code + pc] = n;
            marks[n++] = (fx_graph_mark_info){i, code[pc + 1], code[pc + 2], code[pc + 3], code[pc + 4]};
        }
    }
    u->marks = marks;
    u->mark_at = mark_at;
    u->mark_count = n;
    u->sockets_at = places;
    return true;
}

const fx_graph_mark_info *fx_graph_module_marks(const fx_graph_runtime *rt, fx_scripting_module module, size_t *count) {
    unit *u = unit_of(rt, module);
    const bool any = u && find_marks(u) && u->mark_count;
    *count = any ? u->mark_count : 0;
    return any ? u->marks : NULL;
}

bool fx_graph_module_socket(const fx_graph_runtime *rt, fx_scripting_module module, uint32_t socket, fx_reflect_str *pin, const fx_reflect_type **type) {
    const unit *u = unit_of(rt, module);
    if (!u || socket >= u->h->sockets.count) return false;
    const fx_graph_socket *s = &u->sockets[socket];
    *pin = (fx_reflect_str){text(u, s->pin), s->pin.len};
    *type = u->socket_types[socket];
    return true;
}

fx_scripting_status fx_graph_instance_set_seen(fx_graph_instance *inst, const fx_graph_seen *seen) {
    if (seen) {
        unit *u = inst->u;
        if (!u || !inst->clock) return FX_SCRIPTING_NO_CODE;
        if (!find_marks(u)) return FX_SCRIPTING_OUT_OF_MEMORY;
        if ((seen->times || seen->stops) && seen->mark_count != u->mark_count) return FX_SCRIPTING_INVALID_ARGUMENT;
        if (seen->values && seen->socket_count != u->h->sockets.count) return FX_SCRIPTING_INVALID_ARGUMENT;
        if (seen->functions && seen->function_count != u->h->functions.count) return FX_SCRIPTING_INVALID_ARGUMENT;
    }
    look_away(inst);
    inst->seen = seen;
    inst->watched = seen || inst->told;
    return FX_SCRIPTING_OK;
}

void fx_graph_seen_end(fx_graph_runtime *rt, const fx_graph_seen *seen) {
    for (fx_graph_instance *inst = rt->instances; inst; inst = inst->next)
        if (inst->seen == seen) look_away(inst);
}
