/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/* Images by hand, for the tests and the benchmark: what the compiler
 * writes, a section at a time. */
#ifndef GRAPH_ASM_H
#define GRAPH_ASM_H

#include "fluxion_graph.h"

#include <stdlib.h>
#include <string.h>

/* A parameter's place in the frame, and its size. */
typedef struct gasm_slot {
    uint32_t offset, size;
} gasm_slot;

typedef struct gasm {
    char strings[4096];
    uint32_t nstr;
    fx_graph_import imports[16];
    uint32_t nimp;
    fx_graph_function fns[16];
    uint32_t nfn;
    fx_graph_slot slots[64];
    uint32_t nslot;
    fx_graph_variable vars[16];
    uint32_t nvar;
    uint8_t consts[1024];
    uint32_t nconst;
    uint32_t code[8192];
    uint32_t ncode;
    fx_graph_line lines[256];
    uint32_t nline;
    fx_graph_socket sockets[64];
    uint32_t nsocket;
    fx_graph_message messages[8];
    uint32_t nmessage;
    uint32_t instance_size, instance_align, flags;
} gasm;

#define OP(name) FX_GRAPH_OP_##name
#define NONE FX_GRAPH_NONE
#define E(a, ...) gasm_emit(a, (uint32_t[]){__VA_ARGS__}, sizeof((uint32_t[]){__VA_ARGS__}) / 4)

static fx_graph_name gasm_name(gasm *a, const char *s) {
    uint32_t len = (uint32_t)strlen(s);
    fx_graph_name n = {a->nstr, len};
    memcpy(a->strings + a->nstr, s, len);
    a->nstr += len;
    return n;
}

static inline uint32_t gasm_import(gasm *a, uint32_t kind, const char *name, const char *signature) {
    a->imports[a->nimp] = (fx_graph_import){kind, gasm_name(a, name), gasm_name(a, signature)};
    return a->nimp++;
}

/* A variable after the last, aligned to its size; its initial value copied in. */
static inline uint32_t gasm_variable(gasm *a, const char *name, const char *type, uint32_t size, const void *initial) {
    uint32_t align = size >= 8 ? 8 : size;
    uint32_t at = (a->instance_size + align - 1) / align * align;
    uint32_t init = NONE;
    if (initial) {
        a->nconst = (a->nconst + 15) & ~15u;
        init = a->nconst;
        memcpy(a->consts + a->nconst, initial, size);
        a->nconst += size;
    }
    a->vars[a->nvar++] = (fx_graph_variable){gasm_name(a, name), gasm_name(a, type), at, size, init, 0};
    a->instance_size = at + size;
    if (align > a->instance_align) a->instance_align = align;
    return at;
}

/* A function begins: its constants first in its frame, params where they say. */
static uint32_t gasm_function(gasm *a, const char *name, const char *signature, uint32_t frame, const void *constants, uint32_t constants_size,
                              const gasm_slot *params, uint32_t param_count, uint32_t result_size) {
    a->nconst = (a->nconst + 15) & ~15u;
    fx_graph_function *f = &a->fns[a->nfn];
    *f = (fx_graph_function){gasm_name(a, name), gasm_name(a, signature), 0, NONE, a->ncode, 0, frame, a->nconst, constants_size,
                             a->nslot, param_count, result_size};
    if (constants_size) memcpy(a->consts + a->nconst, constants, constants_size);
    a->nconst += constants_size;
    for (uint32_t i = 0; i < param_count; i++) a->slots[a->nslot++] = (fx_graph_slot){params[i].offset, params[i].size, {0, 0}, NONE};
    return a->nfn++;
}

/* A slot given a name, and an initial value of size bytes. */
static inline void gasm_named(gasm *a, uint32_t slot, const char *name, const void *initial, uint32_t size) {
    a->slots[slot].name = gasm_name(a, name);
    if (!initial) return;
    a->nconst = (a->nconst + 15) & ~15u;
    a->slots[slot].initial = a->nconst;
    memcpy(a->consts + a->nconst, initial, size);
    a->nconst += size;
}

/* A message whose parameters are the next count slots, to be given after it. */
static inline uint32_t gasm_message(gasm *a, const char *name, const char *signature, uint32_t count) {
    a->messages[a->nmessage] = (fx_graph_message){gasm_name(a, name), gasm_name(a, signature), a->nslot, count};
    return a->nmessage++;
}

static inline uint32_t gasm_value(gasm *a, uint32_t size) {
    a->slots[a->nslot] = (fx_graph_slot){0, size, {0, 0}, NONE};
    return a->nslot++;
}

static void gasm_end(gasm *a) {
    fx_graph_function *f = &a->fns[a->nfn - 1];
    f->code_size = a->ncode - f->code;
}

static inline uint32_t gasm_here(const gasm *a) { return a->ncode - a->fns[a->nfn - 1].code; }

static void gasm_emit(gasm *a, const uint32_t *words, size_t n) {
    memcpy(a->code + a->ncode, words, n * 4);
    a->ncode += (uint32_t)n;
}

/* What comes next came from node. */
static inline void gasm_line(gasm *a, uint32_t node) { a->lines[a->nline++] = (fx_graph_line){a->nfn - 1, gasm_here(a), node}; }

/* What the next mark shows: its number is that mark's operand. */
static inline uint32_t gasm_socket(gasm *a, const char *pin, const char *type, uint32_t offset) {
    a->sockets[a->nsocket] = (fx_graph_socket){gasm_name(a, pin), gasm_name(a, type), offset};
    return a->nsocket++;
}

static uint32_t gasm_place(uint32_t *at, uint32_t size, uint32_t align) {
    *at = (*at + align - 1) / align * align;
    uint32_t p = *at;
    *at += size;
    return p;
}

/* The image: header, then each section aligned. */
static void *gasm_image(const gasm *a, size_t *len) {
    fx_graph_header h = {.magic = FX_GRAPH_MAGIC, .format = FX_GRAPH_FORMAT, .flags = a->flags, .instance_size = a->instance_size, .instance_align = a->instance_align ? a->instance_align : 1};
    uint32_t at = sizeof h;
    h.strings = (fx_graph_section){gasm_place(&at, a->nstr, 1), a->nstr};
    h.imports = (fx_graph_section){gasm_place(&at, a->nimp * sizeof(fx_graph_import), 4), a->nimp};
    h.functions = (fx_graph_section){gasm_place(&at, a->nfn * sizeof(fx_graph_function), 4), a->nfn};
    h.slots = (fx_graph_section){gasm_place(&at, a->nslot * sizeof(fx_graph_slot), 4), a->nslot};
    h.variables = (fx_graph_section){gasm_place(&at, a->nvar * sizeof(fx_graph_variable), 4), a->nvar};
    h.constants = (fx_graph_section){gasm_place(&at, a->nconst, 16), a->nconst};
    h.code = (fx_graph_section){gasm_place(&at, a->ncode * 4, 4), a->ncode};
    h.lines = (fx_graph_section){gasm_place(&at, a->nline * sizeof(fx_graph_line), 4), a->nline};
    h.sockets = (fx_graph_section){gasm_place(&at, a->nsocket * sizeof(fx_graph_socket), 4), a->nsocket};
    h.messages = (fx_graph_section){gasm_place(&at, a->nmessage * sizeof(fx_graph_message), 4), a->nmessage};
    h.size = at;
    uint8_t *p = calloc(1, at);
    memcpy(p, &h, sizeof h);
    memcpy(p + h.strings.offset, a->strings, a->nstr);
    memcpy(p + h.imports.offset, a->imports, a->nimp * sizeof(fx_graph_import));
    memcpy(p + h.functions.offset, a->fns, a->nfn * sizeof(fx_graph_function));
    memcpy(p + h.slots.offset, a->slots, a->nslot * sizeof(fx_graph_slot));
    memcpy(p + h.variables.offset, a->vars, a->nvar * sizeof(fx_graph_variable));
    memcpy(p + h.constants.offset, a->consts, a->nconst);
    memcpy(p + h.code.offset, a->code, a->ncode * 4);
    memcpy(p + h.lines.offset, a->lines, a->nline * sizeof(fx_graph_line));
    memcpy(p + h.sockets.offset, a->sockets, a->nsocket * sizeof(fx_graph_socket));
    memcpy(p + h.messages.offset, a->messages, a->nmessage * sizeof(fx_graph_message));
    *len = at;
    return p;
}

#endif
