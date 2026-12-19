/* SPDX-License-Identifier: MIT OR Apache-2.0 */
/*
 * Fluxion Graph: scripts drawn as graphs of nodes, compiled to bytecode and
 * run by this VM as a runtime of Fluxion Scripting's host.
 *
 *   the image     what a compiler writes: a graph's functions as bytecode,
 *                 the engine functions and events it uses by name, its
 *                 variables, constants, and which node each instruction
 *                 came from. Laid out below, little-endian, versioned.
 *   the runtime   loads images as modules of the host - their imports
 *                 found in the scripting API by name and type, every
 *                 instruction checked once - runs their hooks and event
 *                 handlers, and resumes those that wait.
 *   an instance   a graph on an object: its variables, the value SELF
 *                 gives (an entity's handle), its event subscriptions; it
 *                 outlives a reload, its variables carried over by name.
 *
 * Nothing about an engine is built in: what a graph can call and emit is
 * the scripting API's, and its types are the reflection registry's.
 *
 * The compiler (C#) and the editor are beside this core; a program that
 * only runs graphs needs this and Fluxion Scripting alone.
 */
#ifndef FLUXION_GRAPH_H
#define FLUXION_GRAPH_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "fluxion_basics.h"
#include "fluxion_scripting.h"

#if !defined(FX_GRAPH_SHARED)
# define FX_GRAPH_API
#elif defined(FX_GRAPH_BUILD)
# define FX_GRAPH_API FX_EXPORT
#else
# define FX_GRAPH_API FX_IMPORT
#endif

#ifdef __cplusplus
extern "C" {
#endif

/* Changes whenever a declaration below does. */
#define FX_GRAPH_ABI_VERSION 2
FX_GRAPH_API uint32_t fx_graph_abi_version(void);

/* ------------------------------------------------------------------ the image */

/* "FXGB", as the first four bytes of an image. */
#define FX_GRAPH_MAGIC 0x42475846u
/* The image format this reads: an image of another is refused. */
#define FX_GRAPH_FORMAT 1
/* No import, function, offset or result. */
#define FX_GRAPH_NONE UINT32_MAX

/* Text in the string section: offset and length in bytes. */
typedef struct fx_graph_name {
    uint32_t offset, len;
} fx_graph_name;

/* Where a section starts, in bytes from the image's start, and how many it
 * holds: items, or bytes for strings and constants, or words for code. */
typedef struct fx_graph_section {
    uint32_t offset, count;
} fx_graph_section;

typedef struct fx_graph_header {
    uint32_t magic, format;
    /* The whole image, in bytes. */
    uint32_t size;
    uint32_t flags;
    /* An instance's variables: bytes, and their alignment (a power of two,
     * at most 16). */
    uint32_t instance_size, instance_align;
    fx_graph_section strings;   /* bytes */
    fx_graph_section imports;   /* fx_graph_import */
    fx_graph_section functions; /* fx_graph_function */
    fx_graph_section slots;     /* fx_graph_slot: functions' parameters */
    fx_graph_section variables; /* fx_graph_variable */
    fx_graph_section constants; /* bytes, 16-aligned */
    fx_graph_section code;      /* uint32_t words, 4-aligned */
    fx_graph_section lines;     /* fx_graph_line, by function then pc */
} fx_graph_header;

typedef enum fx_graph_import_kind {
    /* A function of the scripting API's; signature: its parameters' type
     * names, comma-separated, ':' and its result's ("float,float:float",
     * "Vec3:"). A method's handle is its first parameter. */
    FX_GRAPH_IMPORT_FUNCTION = 0,
    /* An event; signature: its payload's type name, or empty. */
    FX_GRAPH_IMPORT_EVENT = 1,
} fx_graph_import_kind;

typedef struct fx_graph_import {
    uint32_t kind;
    fx_graph_name name;
    fx_graph_name signature;
} fx_graph_import;

/* A function a hook, an event or another function calls. */
#define FX_GRAPH_FUNCTION_HANDLER 1u /* event names the event it handles */

typedef struct fx_graph_function {
    fx_graph_name name;
    /* Its parameters' and result's type names, as an import's. */
    fx_graph_name signature;
    uint32_t flags;
    /* The import of the event it handles, its payload the one parameter. */
    uint32_t event;
    /* Words, from the code section's start. */
    uint32_t code, code_size;
    /* Bytes, a multiple of 16: its constants first, then its values. */
    uint32_t frame_size;
    /* Bytes from the constant section's start, copied to the frame's start
     * when it is called. */
    uint32_t constants, constants_size;
    /* Its parameters: slots params .. params + param_count - 1, each a frame
     * offset and size. */
    uint32_t params, param_count;
    /* Where RET leaves its result and how big it is; 0 for none. */
    uint32_t result_size;
} fx_graph_function;

typedef struct fx_graph_slot {
    uint32_t offset, size;
} fx_graph_slot;

#define FX_GRAPH_VARIABLE_EXPORTED 1u

/* A variable's text - a STRING held as fx_reflect_str, as the API's text
 * is, the variable's type or anywhere in it - is the instance's own: its
 * initial value has, in each text's place, the fx_graph_name of the text in
 * the string section. */
typedef struct fx_graph_variable {
    fx_graph_name name;
    /* As the reflection registry names it. */
    fx_graph_name type;
    /* In the instance. */
    uint32_t offset, size;
    /* Bytes from the constant section's start, or FX_GRAPH_NONE: zero. */
    uint32_t initial;
    uint32_t flags;
} fx_graph_variable;

/* The node instruction pc of function came from: what an error names. */
typedef struct fx_graph_line {
    uint32_t function, pc, node;
} fx_graph_line;

/*
 * The code: each instruction an opcode word and its operands, one word
 * each. F is a byte offset in the frame, V one in the instance, T a word
 * offset in the function's code, N a count or size. A value's operand is
 * aligned to its size (at most 8); a vector's to 4. Types: I32, I64, F32,
 * F64, B (bool, one byte, 0 or 1).
 *
 *   MOV4/MOV8 F dst, F src        MOVN F dst, F src, N bytes
 *   IN F dst, V src, N            OUT V dst, F src, N        SELF F dst (8 bytes)
 *   JMP T                         JT/JF F bool, T
 *   CALL import, F result|NONE, N argc, F arg...
 *   CALLG function, F result|NONE, N argc, F arg...
 *   EMIT import, F payload|NONE   RET F result|NONE
 *   WAIT F seconds (F32)          NODE id: tells the trace, nothing else
 *   op_T F dst, F a, F b          the binary ones: ADD..LE, MOD, AND, OR, XOR
 *   op_T F dst, F a               NEG, ABS..CEIL, NOT, the conversions A_B
 *   Vop F dst, F a, F b, N        VADD..VDIV, VSCALE (b one F32), VDOT (dst F32)
 *   VNEG/VLEN F dst, F a, N       N floats: 2 to 4
 *   TEXT F dst, N offset, N len   text (fx_reflect_str) of len bytes of the
 *                                 strings section from offset: the image's,
 *                                 so it lasts as long as the code
 *   IN_TEXT F dst, N variable     the variable, of the variables section,
 *                                 that holds text: each text read as a copy
 *                                 for the calls running
 *   OUT_TEXT N variable, F src    and set: each text copied as the
 *                                 instance's own, the one before freed
 *
 * An integer wraps; division by zero raises; a float converted to an
 * integer it does not fit is clamped (NaN is 0). A comparison gives B.
 *
 * Text a call is given, an engine function gives or IN_TEXT reads is copied
 * for the calls running on the thread: it lasts until the outermost of them
 * returns and the next outermost call starts, so a result's text is the
 * caller's to read until then, and a call that waits takes its text along.
 * IN and OUT never reach a variable's text. A runtime, and the calls it
 * runs, are one thread's at a time.
 */
#define FX_GRAPH_OPS(X) \
    X(NOP, 0) X(MOV4, 2) X(MOV8, 2) X(MOVN, 3) X(IN, 3) X(OUT, 3) X(SELF, 1) \
    X(JMP, 1) X(JT, 2) X(JF, 2) X(CALL, 3) X(CALLG, 3) X(EMIT, 2) X(RET, 1) X(WAIT, 1) X(NODE, 1) \
    X(ADD_I32, 3) X(SUB_I32, 3) X(MUL_I32, 3) X(DIV_I32, 3) X(MOD_I32, 3) X(MIN_I32, 3) X(MAX_I32, 3) X(NEG_I32, 2) \
    X(EQ_I32, 3) X(NE_I32, 3) X(LT_I32, 3) X(LE_I32, 3) \
    X(ADD_I64, 3) X(SUB_I64, 3) X(MUL_I64, 3) X(DIV_I64, 3) X(MOD_I64, 3) X(MIN_I64, 3) X(MAX_I64, 3) X(NEG_I64, 2) \
    X(EQ_I64, 3) X(NE_I64, 3) X(LT_I64, 3) X(LE_I64, 3) \
    X(ADD_F32, 3) X(SUB_F32, 3) X(MUL_F32, 3) X(DIV_F32, 3) X(MIN_F32, 3) X(MAX_F32, 3) X(NEG_F32, 2) \
    X(EQ_F32, 3) X(NE_F32, 3) X(LT_F32, 3) X(LE_F32, 3) X(ABS_F32, 2) X(SQRT_F32, 2) X(FLOOR_F32, 2) X(CEIL_F32, 2) \
    X(ADD_F64, 3) X(SUB_F64, 3) X(MUL_F64, 3) X(DIV_F64, 3) X(MIN_F64, 3) X(MAX_F64, 3) X(NEG_F64, 2) \
    X(EQ_F64, 3) X(NE_F64, 3) X(LT_F64, 3) X(LE_F64, 3) X(ABS_F64, 2) X(SQRT_F64, 2) X(FLOOR_F64, 2) X(CEIL_F64, 2) \
    X(NOT_B, 2) X(AND_B, 3) X(OR_B, 3) X(XOR_B, 3) \
    X(I32_I64, 2) X(I32_F32, 2) X(I32_F64, 2) X(I64_I32, 2) X(I64_F32, 2) X(I64_F64, 2) \
    X(F32_I32, 2) X(F32_I64, 2) X(F32_F64, 2) X(F64_I32, 2) X(F64_I64, 2) X(F64_F32, 2) X(B_I32, 2) X(I32_B, 2) \
    X(VADD, 4) X(VSUB, 4) X(VMUL, 4) X(VDIV, 4) X(VSCALE, 4) X(VDOT, 4) X(VNEG, 3) X(VLEN, 3)     X(TEXT, 3) X(IN_TEXT, 2) X(OUT_TEXT, 2)

typedef enum fx_graph_op {
#define FX_GRAPH_OP_ENUM(name, operands) FX_GRAPH_OP_##name,
    FX_GRAPH_OPS(FX_GRAPH_OP_ENUM)
#undef FX_GRAPH_OP_ENUM
    FX_GRAPH_OP_COUNT
} fx_graph_op;

/* An opcode's name ("ADD_F32") and how many operand words follow it
 * before a call's arguments; NULL and 0 past the last. */
FX_GRAPH_API const char *fx_graph_op_name(uint32_t op);
FX_GRAPH_API uint32_t fx_graph_op_operands(uint32_t op);

/* What an error the VM raises carries as its code. */
typedef enum fx_graph_error {
    FX_GRAPH_ERROR_DIVIDE = 1,
    /* More backward jumps than the budget allows in one call. */
    FX_GRAPH_ERROR_BUDGET = 2,
    /* An instance of another module, or of none. */
    FX_GRAPH_ERROR_INSTANCE = 3,
    FX_GRAPH_ERROR_OUT_OF_MEMORY = 4,
    /* Calls nested deeper than a thread's graph stack (1 MiB) holds. */
    FX_GRAPH_ERROR_STACK = 5,
} fx_graph_error;

/* ------------------------------------------------------------------ the runtime */

typedef struct fx_graph_runtime fx_graph_runtime;
typedef struct fx_graph_instance fx_graph_instance;

/* A NODE instruction ran: an editor lights the node. */
typedef void (*fx_graph_trace_fn)(void *context, fx_scripting_module module, uint32_t function, uint32_t node);

typedef struct fx_graph_options {
    /* The runtime's name in the host: NULL for "graph". */
    const char *name;
    /* What the images it loads end in: none for ".fxgb". */
    const char *const *extensions;
    size_t extension_count;
    /* Backward jumps one call may take before it raises; 0 for no limit. */
    uint32_t budget;
    fx_graph_trace_fn trace;
    void *trace_context;
} fx_graph_options;

/* Adds itself to the host as a runtime. The host is destroyed first: it
 * unloads every module, then the runtime goes. options may be NULL. */
FX_GRAPH_API fx_scripting_status fx_graph_runtime_create(fx_scripting_host *host, const fx_graph_options *options,
                                                         fx_graph_runtime **out);
FX_GRAPH_API void fx_graph_runtime_destroy(fx_graph_runtime *runtime);
/* Its id in the host. */
FX_GRAPH_API uint32_t fx_graph_runtime_id(const fx_graph_runtime *runtime);
FX_GRAPH_API void fx_graph_set_trace(fx_graph_runtime *runtime, fx_graph_trace_fn trace, void *context);
FX_GRAPH_API void fx_graph_set_budget(fx_graph_runtime *runtime, uint32_t budget);

/* Time passes: the calls that waited it out go on. How many did. */
FX_GRAPH_API size_t fx_graph_tick(fx_graph_runtime *runtime, double seconds);
/* How many calls are waiting. */
FX_GRAPH_API size_t fx_graph_waiting(const fx_graph_runtime *runtime);

/* A graph on an object: its variables at their initial values, and its
 * event handlers subscribed. self is what SELF gives it: an entity's
 * handle, or 0. The module may be one whose load failed: it gets its
 * variables when a reload works. */
FX_GRAPH_API fx_scripting_status fx_graph_instance_create(fx_graph_runtime *runtime, fx_scripting_module module, uint64_t self,
                                                          fx_graph_instance **out);
/* Its subscriptions and waiting calls go with it. */
FX_GRAPH_API void fx_graph_instance_destroy(fx_graph_instance *instance);
FX_GRAPH_API fx_scripting_module fx_graph_instance_module(const fx_graph_instance *instance);
/* Its variables: as the image lays them out, until the next reload. Their
 * text is read here, and written only by fx_graph_instance_set. */
FX_GRAPH_API void *fx_graph_instance_memory(const fx_graph_instance *instance);
/* A variable by name, as a reflection value; false if there is none. */
FX_GRAPH_API bool fx_graph_instance_variable(const fx_graph_instance *instance, const char *name, size_t len, fx_reflect_value *out);
/* A variable by name given the value at value, laid out as its type is: its
 * text copied as the instance's own, the text it held before freed. */
FX_GRAPH_API fx_scripting_status fx_graph_instance_set(fx_graph_instance *instance, const char *name, size_t len, const void *value);
/* Whether a variable holds its initial value: its text by what it says.
 * False if there is no variable by that name. */
FX_GRAPH_API bool fx_graph_instance_at_initial(const fx_graph_instance *instance, const char *name, size_t len);

/* The module's image as loaded: its header and sections; NULL if it has no
 * code or is no graph's. */
FX_GRAPH_API const fx_graph_header *fx_graph_module_image(const fx_graph_runtime *runtime, fx_scripting_module module);
/* The node an instruction came from: FX_GRAPH_NONE if none. */
FX_GRAPH_API uint32_t fx_graph_node_at(const fx_graph_header *image, uint32_t function, uint32_t pc);

#ifdef __cplusplus
}
#endif
#endif
