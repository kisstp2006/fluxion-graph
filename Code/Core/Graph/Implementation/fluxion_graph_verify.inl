/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/*
 * Every instruction checked once, when the image loads, so the VM checks
 * nothing as it runs: an opcode it has, operands that fit the frame or the
 * instance and are aligned for their type, jumps onto instructions, calls
 * that give what the callee takes, and no way to run off a function's end.
 */

static const uint8_t operand_count[FX_GRAPH_OP_COUNT] = {
#define FX_GRAPH_OP_OPERANDS(name, operands) operands,
    FX_GRAPH_OPS(FX_GRAPH_OP_OPERANDS)
#undef FX_GRAPH_OP_OPERANDS
};

/* A value of size bytes at offset in a frame of frame bytes, aligned to align. */
static bool fits(uint32_t offset, uint64_t size, uint32_t align, uint32_t frame) {
    return size <= frame && offset <= frame - size && (align <= 1 || offset % align == 0);
}

/* The most digits behind the point TEXT_OF writes. */
#define MOST_DIGITS 15u

static uint32_t type_size(const fx_reflect_type *t) { return t ? (uint32_t)fx_reflect_type_size(t) : 0; }
static uint32_t type_align(const fx_reflect_type *t) { return t ? (uint32_t)fx_reflect_type_alignment(t) : 1; }

/* The size of a scalar op's operands: dst, then the sources. */
static bool scalar_shape(uint32_t op, uint8_t *dst, uint8_t *src) {
#define G(first, last, d, s) \
    if (op >= FX_GRAPH_OP_##first && op <= FX_GRAPH_OP_##last) return *dst = d, *src = s, true;
    G(ADD_I32, NEG_I32, 4, 4) G(EQ_I32, LE_I32, 1, 4) G(ADD_I64, NEG_I64, 8, 8) G(EQ_I64, LE_I64, 1, 8)
    G(ADD_F32, NEG_F32, 4, 4) G(EQ_F32, LE_F32, 1, 4) G(ABS_F32, CEIL_F32, 4, 4)
    G(ADD_F64, NEG_F64, 8, 8) G(EQ_F64, LE_F64, 1, 8) G(ABS_F64, CEIL_F64, 8, 8) G(NOT_B, XOR_B, 1, 1)
    G(I32_I64, I32_I64, 8, 4) G(I32_F32, I32_F32, 4, 4) G(I32_F64, I32_F64, 8, 4)
    G(I64_I32, I64_I32, 4, 8) G(I64_F32, I64_F32, 4, 8) G(I64_F64, I64_F64, 8, 8)
    G(F32_I32, F32_I32, 4, 4) G(F32_I64, F32_I64, 8, 4) G(F32_F64, F32_F64, 8, 4)
    G(F64_I32, F64_I32, 4, 8) G(F64_I64, F64_I64, 8, 8) G(F64_F32, F64_F32, 4, 8) G(B_I32, B_I32, 4, 1) G(I32_B, I32_B, 1, 4)
#undef G
    return false;
}

static bool check_code(checker *c) {
    unit *u = c->u;
    const fx_graph_header *h = u->h;
    uint32_t longest = 0;
    for (uint32_t i = 0; i < h->functions.count; i++)
        if (u->fns[i].code_size > longest) longest = u->fns[i].code_size;
    uint8_t *starts = calloc(longest ? longest : 1, 1);
    if (!starts) return fail(c, "out of memory");
    bool ok = true;
    for (uint32_t fi = 0; ok && fi < h->functions.count; fi++) {
        const fx_graph_function *fn = &u->fns[fi];
        const uint32_t *code = u->code + fn->code;
        uint32_t n = fn->code_size, fs = fn->frame_size, last = 0;
        c->function = fi;
        memset(starts, 0, n);
        /* Where each instruction starts. */
        for (uint32_t pc = 0; pc < n;) {
            c->pc = pc;
            uint32_t op = code[pc];
            if (op >= FX_GRAPH_OP_COUNT) { ok = fail(c, "an opcode the VM does not have"); break; }
            uint64_t len = 1u + operand_count[op];
            if (op == FX_GRAPH_OP_CALL || op == FX_GRAPH_OP_CALLG || op == FX_GRAPH_OP_AWAIT) {
                if (pc + 3 >= n || code[pc + 3] > MAX_ARGS) { ok = fail(c, "a call of more than 32 arguments, or cut short"); break; }
                len += code[pc + 3];
            } else if (op == FX_GRAPH_OP_JOIN || op == FX_GRAPH_OP_SAY) {
                if (pc + 2 >= n || code[pc + 2] > MAX_ARGS) { ok = fail(c, "more than 32 texts joined or values said, or cut short"); break; }
                len += code[pc + 2];
            }
            if (pc + len > n) { ok = fail(c, "an instruction cut short by the function's end"); break; }
            starts[pc] = 1;
            last = pc;
            pc += (uint32_t)len;
        }
        if (!ok) break;
        if (code[last] != FX_GRAPH_OP_JMP && code[last] != FX_GRAPH_OP_RET) { c->pc = last; ok = fail(c, "a function that runs off its end"); break; }
        /* What each one's operands are. */
        for (uint32_t pc = 0; ok && pc < n; pc++) {
            if (!starts[pc]) continue;
            c->pc = pc;
            const uint32_t *a = code + pc + 1;
            uint32_t op = code[pc];
            uint8_t d, s;
            switch (op) {
            case FX_GRAPH_OP_NOP: break;
            case FX_GRAPH_OP_MARK:
                ok = a[0] <= FX_GRAPH_MARK_TOOK && a[2] <= h->sockets.count && a[3] <= h->sockets.count - a[2];
                for (uint32_t k = 0; ok && k < a[3]; k++) ok = fits(u->sockets[a[2] + k].offset, type_size(u->socket_types[a[2] + k]), 1, fs);
                break;
            case FX_GRAPH_OP_GETF: case FX_GRAPH_OP_SETF: {
                if (a[0] >= h->imports.count || u->imports[a[0]].kind != FX_GRAPH_IMPORT_FIELD) { ok = false; break; }
                const fx_reflect_type *t = c->import_types[(size_t)a[0] * (MAX_ARGS + 1)];
                ok = (a[1] == FX_GRAPH_NONE || fits(a[1], 8, 8, fs)) && fits(a[2], type_size(t), type_align(t), fs);
                if (ok && op == FX_GRAPH_OP_SETF && !u->components[a[0]].settable) ok = fail(c, "it sets a field that may only be read");
                break;
            }
            case FX_GRAPH_OP_HASC: case FX_GRAPH_OP_ADDC: case FX_GRAPH_OP_DROPC: {
                if (a[0] >= h->imports.count || u->imports[a[0]].kind != FX_GRAPH_IMPORT_COMPONENT) { ok = false; break; }
                ok = (a[1] == FX_GRAPH_NONE || fits(a[1], 8, 8, fs)) && (op != FX_GRAPH_OP_HASC || fits(a[2], 1, 1, fs));
                const fx_scripting_component_ops *ops = &u->components[a[0]].ops;
                if (ok && op == FX_GRAPH_OP_ADDC && !ops->add) ok = fail(c, "it adds a component the engine adds by itself only");
                if (ok && op == FX_GRAPH_OP_DROPC && !ops->remove) ok = fail(c, "it takes off a component the engine takes off by itself only");
                break;
            }
            case FX_GRAPH_OP_MOV4: ok = fits(a[0], 4, 4, fs) && fits(a[1], 4, 4, fs); break;
            case FX_GRAPH_OP_MOV8: ok = fits(a[0], 8, 8, fs) && fits(a[1], 8, 8, fs); break;
            case FX_GRAPH_OP_MOVN: ok = a[2] && fits(a[0], a[2], 1, fs) && fits(a[1], a[2], 1, fs); break;
            case FX_GRAPH_OP_IN: ok = a[2] && fits(a[0], a[2], 1, fs) && fits(a[1], a[2], 1, h->instance_size) && !touches_text(u, a[1], a[2]); break;
            case FX_GRAPH_OP_OUT: ok = a[2] && fits(a[0], a[2], 1, h->instance_size) && fits(a[1], a[2], 1, fs) && !touches_text(u, a[0], a[2]); break;
            case FX_GRAPH_OP_IN_TEXT: ok = a[1] < h->variables.count && fits(a[0], u->vars[a[1]].size, 1, fs); break;
            case FX_GRAPH_OP_OUT_TEXT: ok = a[0] < h->variables.count && fits(a[1], u->vars[a[0]].size, 1, fs); break;
            case FX_GRAPH_OP_SELF: ok = fits(a[0], 8, 8, fs); break;
            case FX_GRAPH_OP_JMP: ok = a[0] < n && starts[a[0]]; break;
            case FX_GRAPH_OP_JT: case FX_GRAPH_OP_JF: ok = fits(a[0], 1, 1, fs) && a[1] < n && starts[a[1]]; break;
            case FX_GRAPH_OP_WAIT: ok = fits(a[0], 4, 4, fs); break;
            case FX_GRAPH_OP_RET:
                ok = fn->result_size ? a[0] != FX_GRAPH_NONE && fits(a[0], fn->result_size, 1, fs) : a[0] == FX_GRAPH_NONE;
                break;
            case FX_GRAPH_OP_EMIT: {
                if (a[0] >= h->imports.count || u->imports[a[0]].kind != FX_GRAPH_IMPORT_EVENT) { ok = false; break; }
                const fx_reflect_type *p = c->import_types[(size_t)a[0] * (MAX_ARGS + 1)];
                ok = p ? a[1] != FX_GRAPH_NONE && fits(a[1], type_size(p), type_align(p), fs) : a[1] == FX_GRAPH_NONE;
                break;
            }
            case FX_GRAPH_OP_HEAR: {
                if (a[0] >= h->imports.count || u->imports[a[0]].kind != FX_GRAPH_IMPORT_EVENT) { ok = false; break; }
                const fx_reflect_type *p = c->import_types[(size_t)a[0] * (MAX_ARGS + 1)];
                ok = (a[1] == FX_GRAPH_NONE || fits(a[1], 4, 4, fs)) && fits(a[2], 1, 1, fs) &&
                     (a[3] == FX_GRAPH_NONE || (p && fits(a[3], type_size(p), type_align(p), fs)));
                callee *heard = &u->calls[a[0]];
                if (!ok || heard->heard) break;
                *heard = (callee){.text_first = u->text_count, .size = type_size(p), .heard = true};
                if (p && !text_places(c, p, 0)) { ok = false; break; }
                heard->text_count = u->text_count - heard->text_first;
                break;
            }
            case FX_GRAPH_OP_CALL: case FX_GRAPH_OP_AWAIT: {
                if (a[0] >= h->imports.count || u->imports[a[0]].kind != FX_GRAPH_IMPORT_FUNCTION) { ok = false; break; }
                const fx_reflect_type *const *t = c->import_types + (size_t)a[0] * (MAX_ARGS + 1);
                const fx_reflect_type *r = t[MAX_ARGS];
                ok = r ? a[1] != FX_GRAPH_NONE && fits(a[1], type_size(r), type_align(r), fs) : a[1] == FX_GRAPH_NONE;
                ok = ok && a[2] == c->import_params[a[0]];
                for (uint32_t k = 0; ok && k < a[2]; k++) ok = fits(a[3 + k], type_size(t[k]), type_align(t[k]), fs);
                break;
            }
            case FX_GRAPH_OP_CALLG: {
                if (a[0] >= h->functions.count) { ok = false; break; }
                const fx_graph_function *g = &u->fns[a[0]];
                ok = a[1] == FX_GRAPH_NONE || (g->result_size && fits(a[1], g->result_size, 1, fs));
                ok = ok && a[2] == g->param_count;
                for (uint32_t k = 0; ok && k < a[2]; k++) ok = fits(a[3 + k], u->slots[g->params + k].size, 1, fs);
                break;
            }
            case FX_GRAPH_OP_VADD: case FX_GRAPH_OP_VSUB: case FX_GRAPH_OP_VMUL: case FX_GRAPH_OP_VDIV:
                ok = a[3] >= 2 && a[3] <= 4 && fits(a[0], 4 * a[3], 4, fs) && fits(a[1], 4 * a[3], 4, fs) && fits(a[2], 4 * a[3], 4, fs);
                break;
            case FX_GRAPH_OP_VSCALE:
                ok = a[3] >= 2 && a[3] <= 4 && fits(a[0], 4 * a[3], 4, fs) && fits(a[1], 4 * a[3], 4, fs) && fits(a[2], 4, 4, fs);
                break;
            case FX_GRAPH_OP_VDOT:
                ok = a[3] >= 2 && a[3] <= 4 && fits(a[0], 4, 4, fs) && fits(a[1], 4 * a[3], 4, fs) && fits(a[2], 4 * a[3], 4, fs);
                break;
            case FX_GRAPH_OP_VNEG: ok = a[2] >= 2 && a[2] <= 4 && fits(a[0], 4 * a[2], 4, fs) && fits(a[1], 4 * a[2], 4, fs); break;
            case FX_GRAPH_OP_VLEN: ok = a[2] >= 2 && a[2] <= 4 && fits(a[0], 4, 4, fs) && fits(a[1], 4 * a[2], 4, fs); break;
            case FX_GRAPH_OP_TEXT:
                ok = fits(a[0], sizeof(fx_reflect_str), _Alignof(fx_reflect_str), fs) && (uint64_t)a[1] + a[2] <= c->u->h->strings.count;
                break;
            case FX_GRAPH_OP_TEXT_OF:
                ok = fits(a[0], sizeof(fx_reflect_str), _Alignof(fx_reflect_str), fs) && a[1] < h->sockets.count &&
                     fits(u->sockets[a[1]].offset, type_size(u->socket_types[a[1]]), 1, fs) && (a[2] == FX_GRAPH_NONE || a[2] <= MOST_DIGITS);
                break;
            case FX_GRAPH_OP_JOIN:
                ok = fits(a[0], sizeof(fx_reflect_str), _Alignof(fx_reflect_str), fs);
                for (uint32_t k = 0; ok && k < a[1]; k++) ok = fits(a[2 + k], sizeof(fx_reflect_str), _Alignof(fx_reflect_str), fs);
                break;
            case FX_GRAPH_OP_SAY: {
                if (a[0] >= h->messages.count) { ok = false; break; }
                const fx_graph_message *m = &u->messages[a[0]];
                ok = a[1] == m->param_count;
                for (uint32_t k = 0; ok && k < a[1]; k++) {
                    const fx_reflect_type *t = u->slot_types[m->params + k];
                    ok = fits(a[2 + k], type_size(t), type_align(t), fs);
                }
                break;
            }
            case FX_GRAPH_OP_EQ_TEXT:
                ok = fits(a[0], 1, 1, fs) && fits(a[1], sizeof(fx_reflect_str), _Alignof(fx_reflect_str), fs) &&
                     fits(a[2], sizeof(fx_reflect_str), _Alignof(fx_reflect_str), fs);
                break;
            case FX_GRAPH_OP_CALC_F32: case FX_GRAPH_OP_CALC_F64:
                s = op == FX_GRAPH_OP_CALC_F32 ? 4 : 8;
                ok = fits(a[0], s, s, fs) && fits(a[1], s, s, fs) && fits(a[2], s, s, fs) && a[3] < FX_GRAPH_CALC_COUNT;
                break;
            case FX_GRAPH_OP_NOW: case FX_GRAPH_OP_RAND: ok = fits(a[0], 8, 8, fs); break;
            case FX_GRAPH_OP_THERE: ok = fits(a[0], 1, 1, fs) && (a[1] == FX_GRAPH_NONE || fits(a[1], 8, 8, fs)); break;
            default:
                if (!scalar_shape(op, &d, &s)) { ok = false; break; }
                ok = fits(a[0], d, d, fs);
                for (uint32_t k = 1; ok && k < operand_count[op]; k++) ok = fits(a[k], s, s, fs);
            }
            if (!ok) fail(c, "an instruction whose operands do not fit what it does");
        }
    }
    free(starts);
    return ok;
}
