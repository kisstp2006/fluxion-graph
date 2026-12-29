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
 *   a watch       told what runs, node by node and wire by wire, with the
 *                 values there, on the instances an editor looks at; or only
 *                 where a call is to stand still, the rest counted and copied
 *                 into the host's memory.
 *   a clock       the time the waits of some instances are counted by: a
 *                 host with several worlds gives each its own.
 *   said          told what graphs say: messages of their own, to pass on
 *                 to who listens.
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
#define FX_GRAPH_ABI_VERSION 6
FX_GRAPH_API uint32_t fx_graph_abi_version(void);

/* ------------------------------------------------------------------ the image */

/* An image is checked as it loads: every place, size, type, jump and call in
 * it, so one that is broken or older than the engine is refused. It is code
 * all the same, to be trusted like a DLL: a place in a frame has no type, so
 * nobody finds out that the text an instruction reads there is none. Two that
 * cost nothing to see are refused: a place too small for text, and a constant
 * taken for it. */

/* "FXGB", as the first four bytes of an image. */
#define FX_GRAPH_MAGIC 0x42475846u
/* The image format this reads: an image of another is refused. */
#define FX_GRAPH_FORMAT 3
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

/* The image has marks (MARK), so what runs on it can be watched. */
#define FX_GRAPH_HAS_MARKS 1u

typedef struct fx_graph_header {
    uint32_t magic, format;
    /* The whole image, in bytes. */
    uint32_t size;
    /* FX_GRAPH_HAS_MARKS. */
    uint32_t flags;
    /* An instance's variables: bytes, and their alignment (a power of two,
     * at most 16). */
    uint32_t instance_size, instance_align;
    fx_graph_section strings;   /* bytes */
    fx_graph_section imports;   /* fx_graph_import */
    fx_graph_section functions; /* fx_graph_function */
    fx_graph_section slots;     /* fx_graph_slot: functions' and messages' parameters */
    fx_graph_section variables; /* fx_graph_variable */
    fx_graph_section constants; /* bytes, 16-aligned */
    fx_graph_section code;      /* uint32_t words, 4-aligned */
    fx_graph_section lines;     /* fx_graph_line, by function then pc */
    fx_graph_section sockets;   /* fx_graph_socket: what the marks show */
    fx_graph_section messages;  /* fx_graph_message: what the graph says */
} fx_graph_header;

typedef enum fx_graph_import_kind {
    /* A function of the scripting API's; signature: its parameters' type
     * names, comma-separated, ':' and its result's ("float,float:float",
     * "Vec3:"). A method's handle is its first parameter. */
    FX_GRAPH_IMPORT_FUNCTION = 0,
    /* An event; signature: its payload's type name, or empty. */
    FX_GRAPH_IMPORT_EVENT = 1,
    /* A field of a component of the API's: name is the component's, signature
     * the field's and its type's ("energy:float"). A field within a field that
     * is a record is named through it: "position.x:float". Where it lies in
     * memory is found when the image loads. */
    FX_GRAPH_IMPORT_FIELD = 2,
    /* A component as a whole; no signature. */
    FX_GRAPH_IMPORT_COMPONENT = 3,
} fx_graph_import_kind;

typedef struct fx_graph_import {
    uint32_t kind;
    fx_graph_name name;
    fx_graph_name signature;
} fx_graph_import;

/* A function a hook, an event or another function calls. */
#define FX_GRAPH_FUNCTION_HANDLER 1u /* event names the event it handles */
/* Its author offers it to others, to be called when something happens to them.
 * The VM makes nothing of it. */
#define FX_GRAPH_FUNCTION_CONNECTABLE 4u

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
    /* Its parameters: slots params .. params + param_count - 1. */
    uint32_t params, param_count;
    /* Where RET leaves its result and how big it is; 0 for none. */
    uint32_t result_size;
} fx_graph_function;

/* A parameter of a function, or of a message. */
typedef struct fx_graph_slot {
    /* In the function's frame; a message's has no place, and 0. */
    uint32_t offset, size;
    /* What its author calls it, or empty. */
    fx_graph_name name;
    /* What it is where a caller is given nothing for it: bytes from the constant
     * section's start, with text as in a variable's; FX_GRAPH_NONE for zero. The
     * VM only checks it: who calls gives every argument. */
    uint32_t initial;
} fx_graph_slot;

/* What the graph says to who listens: SAY. */
typedef struct fx_graph_message {
    fx_graph_name name;
    /* Its parameters' type names, as a function's, with no result: "float:". */
    fx_graph_name signature;
    /* Slots params .. params + param_count - 1. */
    uint32_t params, param_count;
} fx_graph_message;

#define FX_GRAPH_VARIABLE_EXPORTED 1u
/* The compiler's own, for what a node keeps between calls: not one of the
 * graph's to show. */
#define FX_GRAPH_VARIABLE_HIDDEN 2u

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

/* An input or an output of a node, as a mark shows it. */
typedef struct fx_graph_socket {
    fx_graph_name pin;
    /* As the reflection registry names it. */
    fx_graph_name type;
    /* In the frame of the mark's function. */
    uint32_t offset;
} fx_graph_socket;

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
 *   WAIT F seconds (F32)
 *   MARK kind, number, N socket, N count
 *                                 tells the watch, nothing else: an
 *                                 fx_graph_mark_kind and what it is about,
 *                                 with count sockets of the image from socket
 *   AWAIT import, F result|NONE, N argc, F arg...
 *                                 as CALL, of a function that may take time:
 *                                 goes on at once if it is done when it
 *                                 returns, else a tick after fx_graph_finish
 *   HEAR import, F seconds|NONE, F came, F payload|NONE
 *                                 waits for an event its instance hears, for
 *                                 so long at most: came (B) says whether it
 *                                 did; if not, the payload is all zero
 *   SAY message, N argc, F arg...  tells fx_graph_said_fn a message of the
 *                                 image, at once: it goes on when who listens
 *                                 has heard
 *   GETF import, F thing|NONE, F dst
 *   SETF import, F thing|NONE, F src
 *                                 a field of a component on a thing, a handle
 *                                 (8 bytes), or NONE for what SELF gives; one
 *                                 without the component raises
 *   HASC import, F thing|NONE, F dst (B)
 *   ADDC/DROPC import, F thing|NONE
 *                                 whether a thing has the component; it added
 *                                 if it has none, or taken off if it has one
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
 *   TEXT_OF F dst, N socket, N digits|NONE
 *                                 the value where a socket of the image says,
 *                                 as text: an enum by its name, a record as
 *                                 "(1, 2)", floats with as many digits behind
 *                                 the point, at most 15, or as few as say them
 *   JOIN F dst, N count, F text... count texts, at most 32, one after another
 *   EQ_TEXT F dst (B), F a, F b   whether two texts are the same, byte by byte
 *   CALC_T F dst, F a, F b, N which
 *                                 for F32 and F64: an fx_graph_calc of a, or
 *                                 of a and b
 *   NOW F dst (F64)               the seconds the instance's clock has counted,
 *                                 or another: see fx_graph_instance_set_time
 *   RAND F dst (F64)              by chance, from 0 up to but never 1
 *   THERE F dst (B), F thing|NONE whether a thing still is: see fx_graph_set_there
 *
 * A field that is a property is read and set by its calls: how a host is told
 * that a component changed. Its setter copies what text it is given. Text of
 * a plain field is read, and never set: it would not outlast the call.
 *
 * A component stays where its get found it until something of the host runs
 * again (a function, an event, a property, a callback, a component added or
 * taken off) or the call ends: until then its fields are reached there, and
 * get is not asked again for the same thing.
 *
 * A call that waits keeps its frames, and the text in them, and nothing else
 * that lies elsewhere: a list is its owner's, who lets go of it meanwhile. So
 * an event with a list in it is refused in HEAR, a result with one in AWAIT,
 * and a parameter with one in a function that waits, itself or in one it
 * calls. A type on boundaries of more than 16 bytes is refused everywhere.
 *
 * An integer wraps; division by zero raises; a float converted to an
 * integer it does not fit is clamped (NaN is 0). A comparison gives B.
 *
 * Text a call is given, an engine function gives or IN_TEXT reads is copied
 * for the calls running on the thread: it lasts until the outermost of them
 * returns and the next outermost call starts, so a result's text is the
 * caller's to read until then - as an argument of the next call too - and a
 * call that waits takes its text along. IN and OUT never reach a variable's
 * text.
 *
 * A runtime, and the calls it runs, are one thread's at a time. Another may
 * have it once no graph runs and no call waits: one that waits goes on by the
 * thread it began on.
 */
#define FX_GRAPH_OPS(X) \
    X(NOP, 0) X(MOV4, 2) X(MOV8, 2) X(MOVN, 3) X(IN, 3) X(OUT, 3) X(SELF, 1) \
    X(JMP, 1) X(JT, 2) X(JF, 2) X(CALL, 3) X(CALLG, 3) X(EMIT, 2) X(RET, 1) X(WAIT, 1) X(MARK, 4) \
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
    X(VADD, 4) X(VSUB, 4) X(VMUL, 4) X(VDIV, 4) X(VSCALE, 4) X(VDOT, 4) X(VNEG, 3) X(VLEN, 3) \
    X(TEXT, 3) X(IN_TEXT, 2) X(OUT_TEXT, 2) X(AWAIT, 3) X(HEAR, 4) \
    X(GETF, 3) X(SETF, 3) X(HASC, 3) X(ADDC, 2) X(DROPC, 2) \
    X(NOW, 1) X(RAND, 1) X(THERE, 2) X(EQ_TEXT, 3) X(TEXT_OF, 3) X(JOIN, 2) X(CALC_F32, 4) X(CALC_F64, 4) X(SAY, 2)

typedef enum fx_graph_op {
#define FX_GRAPH_OP_ENUM(name, operands) FX_GRAPH_OP_##name,
    FX_GRAPH_OPS(FX_GRAPH_OP_ENUM)
#undef FX_GRAPH_OP_ENUM
    FX_GRAPH_OP_COUNT
} fx_graph_op;

/* What CALC_F32 and CALC_F64 work out: angles in radians; of a number past 1,
 * ASIN and ACOS give what 1 does; a half is rounded away from 0. */
typedef enum fx_graph_calc {
    FX_GRAPH_CALC_SIN, FX_GRAPH_CALC_COS, FX_GRAPH_CALC_TAN, FX_GRAPH_CALC_ASIN, FX_GRAPH_CALC_ACOS, FX_GRAPH_CALC_ATAN,
    FX_GRAPH_CALC_ATAN2, FX_GRAPH_CALC_EXP, FX_GRAPH_CALC_LOG, FX_GRAPH_CALC_POW, FX_GRAPH_CALC_MOD, FX_GRAPH_CALC_ROUND,
    FX_GRAPH_CALC_COUNT
} fx_graph_calc;

/* An opcode's name ("ADD_F32") and how many operand words follow it
 * before a call's arguments; NULL and 0 past the last. */
FX_GRAPH_API const char *fx_graph_op_name(uint32_t op);
FX_GRAPH_API uint32_t fx_graph_op_operands(uint32_t op);

/* What an error the VM raises carries as its code. */
typedef enum fx_graph_error {
    FX_GRAPH_ERROR_DIVIDE = 1,
    /* More backward jumps than the budget allows in one call. */
    FX_GRAPH_ERROR_BUDGET = 2,
    /* An instance of another module, or of none; or an entry to code that was
     * reloaded or unloaded since the host gave it. */
    FX_GRAPH_ERROR_INSTANCE = 3,
    FX_GRAPH_ERROR_OUT_OF_MEMORY = 4,
    /* Calls nested deeper than a thread's graph stack (1 MiB) holds, or more
     * than FX_GRAPH_MOST_NESTED runs in one another. */
    FX_GRAPH_ERROR_STACK = 5,
    /* What a call waited for failed: fx_graph_fail says why. */
    FX_GRAPH_ERROR_FAILED = 6,
    /* A component that the thing does not have, or no thing. */
    FX_GRAPH_ERROR_COMPONENT = 7,
} fx_graph_error;

/* As many runs of graphs may be inside a first one on a thread, each called by
 * the engine that the one around it called. A graph that sets itself off - its
 * handler of an event sends that event - raises FX_GRAPH_ERROR_STACK then, and
 * every run up to the first ends with it, whoever takes the error between
 * them. On a thread with 1 MiB of stack that leaves 16 KiB for each run and
 * what the engine does between two; a turn through C and back takes 1.2 KiB,
 * one through C# 1.9. */
#define FX_GRAPH_MOST_NESTED 64

/* ------------------------------------------------------------------ the runtime */

typedef struct fx_graph_runtime fx_graph_runtime;
typedef struct fx_graph_instance fx_graph_instance;
typedef struct fx_graph_clock fx_graph_clock;

typedef struct fx_graph_mark fx_graph_mark;

/* A watched instance came to a mark: see "watching". */
typedef void (*fx_graph_watch_fn)(void *context, const fx_graph_mark *mark);

typedef struct fx_graph_options {
    /* The runtime's name in the host: NULL for "graph". */
    const char *name;
    /* What the images it loads end in: none for ".fxgb". */
    const char *const *extensions;
    size_t extension_count;
    /* Backward jumps one call may take before it raises; 0 for no limit. */
    uint32_t budget;
    fx_graph_watch_fn watch;
    void *watch_context;
} fx_graph_options;

/* Adds itself to the host as a runtime. The host is destroyed first: it
 * unloads every module, then the runtime goes, and what is left of its
 * instances and clocks with it. Neither does while a graph runs. options may
 * be NULL.
 *
 * A module may be unloaded or reloaded in the middle of a call of its own, by
 * an engine function or whatever else of the host's the graph set off - a
 * game's switch from one script to another: the call ends where it was
 * (FX_GRAPH_CANCELLED), and what it was given of the old code is not to be
 * read any more. */
FX_GRAPH_API fx_scripting_status fx_graph_runtime_create(fx_scripting_host *host, const fx_graph_options *options,
                                                         fx_graph_runtime **out);
FX_GRAPH_API void fx_graph_runtime_destroy(fx_graph_runtime *runtime);
/* Its id in the host. */
FX_GRAPH_API uint32_t fx_graph_runtime_id(const fx_graph_runtime *runtime);
FX_GRAPH_API void fx_graph_set_watch(fx_graph_runtime *runtime, fx_graph_watch_fn watch, void *context);
FX_GRAPH_API void fx_graph_set_budget(fx_graph_runtime *runtime, uint32_t budget);
/* What RAND gives from here on: the same after the same seed. A runtime begins
 * with another one each time. */
FX_GRAPH_API void fx_graph_set_seed(fx_graph_runtime *runtime, uint64_t seed);
/* Whether a thing, never 0, still is: what THERE asks. Without one, every
 * thing is. */
typedef bool (*fx_graph_there_fn)(void *context, uint64_t thing);
FX_GRAPH_API void fx_graph_set_there(fx_graph_runtime *runtime, fx_graph_there_fn there, void *context);

/* What an instance says (SAY), in the middle of its call, which goes on when
 * this returns: good until then. */
typedef struct fx_graph_said {
    fx_graph_instance *instance;
    /* The instance's. */
    void *tag;
    fx_scripting_module module;
    /* Which of its image's messages, how many values it has, and where each is:
     * as a call's arguments, so a function with the same parameters is called
     * with them as they are. */
    uint32_t message, values;
    void *const *args;
} fx_graph_said;

/* It may read, call the engine and graphs, and destroy instances. If it unloads
 * or reloads the graph the call ends there, and the message is gone. What it
 * raises ends the call too, with an error at the node. An instance that is
 * destroyed says no more, though its call runs on. */
typedef void (*fx_graph_said_fn)(void *context, const fx_graph_said *said);
/* NULL: nobody hears. */
FX_GRAPH_API void fx_graph_set_said(fx_graph_runtime *runtime, fx_graph_said_fn said, void *context);
/* Value index of a message's, from 0: its name, and itself, to be read now.
 * False past the last. */
FX_GRAPH_API bool fx_graph_said_value(const fx_graph_said *said, uint32_t index, fx_reflect_str *name, fx_reflect_value *out);

/* A graph on an object: its variables at their initial values, and its
 * event handlers subscribed. self is what SELF gives it: an entity's
 * handle, or 0. clock counts its waits: NULL for the runtime's own. The
 * module may be one whose load failed: it gets its variables when a reload
 * works. */
FX_GRAPH_API fx_scripting_status fx_graph_instance_create(fx_graph_runtime *runtime, fx_scripting_module module, uint64_t self,
                                                          fx_graph_clock *clock, fx_graph_instance **out);
/* Its subscriptions and waiting calls go with it. A graph may do so to the
 * instance it runs on, through an engine function: the call runs on to its
 * end, or to where it would wait. */
FX_GRAPH_API void fx_graph_instance_destroy(fx_graph_instance *instance);
FX_GRAPH_API fx_scripting_module fx_graph_instance_module(const fx_graph_instance *instance);
/* What the host knows it by, told to fx_graph_may_run_fn: NULL until set. */
FX_GRAPH_API void fx_graph_instance_set_tag(fx_graph_instance *instance, void *tag);
/* Its variables: as the image lays them out, until the next reload. Their
 * text is read here, and written only by fx_graph_instance_set. */
FX_GRAPH_API void *fx_graph_instance_memory(const fx_graph_instance *instance);
/* A variable by name, as a reflection value; false if there is none. */
FX_GRAPH_API bool fx_graph_instance_variable(const fx_graph_instance *instance, const char *name, size_t len, fx_reflect_value *out);
/* A variable by name given the value at value, laid out as its type is: its
 * text copied as the instance's own, the text it held before freed. The value
 * may hold the variable's own text. */
FX_GRAPH_API fx_scripting_status fx_graph_instance_set(fx_graph_instance *instance, const char *name, size_t len, const void *value);
/* Whether a variable holds its initial value: its text by what it says.
 * False if there is no variable by that name. */
FX_GRAPH_API bool fx_graph_instance_at_initial(const fx_graph_instance *instance, const char *name, size_t len);
/* A reload gives a variable that holds its initial value the new code's: also
 * one that the graph moved away and back, as nothing takes note of each write.
 * One that keeps what it holds has it still, over every reload: for what a
 * level or a person gave it, whatever that is. */
FX_GRAPH_API fx_scripting_status fx_graph_instance_keep(fx_graph_instance *instance, const char *name, size_t len, bool keeps);
FX_GRAPH_API bool fx_graph_instance_keeps(const fx_graph_instance *instance, const char *name, size_t len);

/* ------------------------------------------------------------------ waiting
 *
 * A call that waits belongs to its instance: it goes when the instance or
 * its code does, and counts the seconds of the instance's clock while the
 * instance may run. It goes on inside fx_graph_tick and nowhere else, those
 * that go on in the order they began waiting; one that waits again there
 * waits for a later tick, if only for 0 seconds.
 */

/* Instances still on a clock that is destroyed are on the runtime's own
 * from then; the calls that wait by it end. */
FX_GRAPH_API fx_scripting_status fx_graph_clock_create(fx_graph_runtime *runtime, fx_graph_clock **out);
FX_GRAPH_API void fx_graph_clock_destroy(fx_graph_clock *clock);
/* From here on NOW says the time of this clock in the instance, NULL for the
 * runtime's own, whichever counts its waits: for a host in whose worlds time
 * stands still for some, as in a pause. It goes on from what it said before. */
FX_GRAPH_API void fx_graph_instance_set_time(fx_graph_instance *instance, fx_graph_clock *clock);

/* An instance with a call that waits, and whether it may run now. If not, the
 * wait stands still: neither its time passes nor does it go on. */
typedef struct fx_graph_asked {
    /* The instance's: what the host knows it by. */
    void *tag;
    /* To be answered. */
    bool may_run;
} fx_graph_asked;

/* Answers for some of them at once, in the order they began waiting, after all
 * that this tick let go on before them. It only answers: it makes and destroys
 * nothing. An instance may be asked for more than once. */
typedef void (*fx_graph_may_run_fn)(void *context, fx_graph_asked *asked, size_t count);

/* Time passes for a clock, NULL for the runtime's own: the calls that
 * waited it out, and those whose event or function came, go on. How many
 * did. may_run may be NULL: every instance may. A clock ticked by a call its
 * own tick lets go on does nothing. */
FX_GRAPH_API size_t fx_graph_tick(fx_graph_runtime *runtime, fx_graph_clock *clock, double seconds, fx_graph_may_run_fn may_run,
                                  void *context);
/* A frame begins. For a host that runs graphs in a frame before it ticks:
 * what begins to wait from here on is passed over by the frame's first tick,
 * so a wait of 0 seconds comes back in the next frame and no wait is a frame
 * short. A clock never told so counts every wait at each tick. */
FX_GRAPH_API void fx_graph_begin_frame(fx_graph_runtime *runtime, fx_graph_clock *clock);
/* How many calls are waiting, by any clock. */
FX_GRAPH_API size_t fx_graph_waiting(const fx_graph_runtime *runtime);

/* A function in the middle of a call. */
typedef struct fx_graph_place {
    uint32_t function, node;
} fx_graph_place;

/* Where the calls of an instance wait, for an editor that shows it: the node
 * of each, and of every one of the graph's own calls that it is in, which wait
 * as well. As many as there is room for, the call that began waiting last
 * first; how many there are. */
FX_GRAPH_API size_t fx_graph_instance_waits(const fx_graph_instance *instance, fx_graph_place *out, size_t room);

/* For a host that keeps something for the calls that look at it, by numbers
 * like handles, and is to let go of what no call can reach any more: held[i]
 * is whether a call that waits has numbers[i] in its frames, at a place of 8
 * bytes. The numbers in rising order. What only looks like one counts as it,
 * and a call that runs just now is not looked at. */
FX_GRAPH_API void fx_graph_find_held(const fx_graph_runtime *runtime, const uint64_t *numbers, size_t count, bool *held);

/* How many the module's last reload ended: its new code cannot go on where the
 * old one stood. 0 before its first. */
FX_GRAPH_API size_t fx_graph_cut(const fx_graph_runtime *runtime, fx_scripting_module module);

/* For an engine function that takes time, inside the call a graph makes of
 * it (AWAIT): the number to finish it by, once it is done. It returns then
 * without writing its result. 0 when no graph can wait for it: it was
 * called by something else, or by a CALL. */
FX_GRAPH_API uint64_t fx_graph_later(fx_graph_runtime *runtime);
/* It is done, its result laid out as the function's (copied, its text too;
 * NULL: all zero): the call goes on at the next tick, or once the function
 * returns if it has not yet. Or it failed: the call ends then with an error
 * at its node. False, and nothing done, when the call is gone or the number
 * was used. On the runtime's thread, as everything here. */
FX_GRAPH_API bool fx_graph_finish(fx_graph_runtime *runtime, uint64_t number, const void *result);
FX_GRAPH_API bool fx_graph_fail(fx_graph_runtime *runtime, uint64_t number, const char *message, size_t len);
/* The bytes of the result a number's function gives: what fx_graph_finish
 * reads. 0 for one that gives nothing, and for a number that was used. */
FX_GRAPH_API size_t fx_graph_later_size(const fx_graph_runtime *runtime, uint64_t number);

/* An event for this instance alone: its calls that wait for it (HEAR) have
 * their event, the payload copied. How many. The host's events do so by
 * themselves; this is for a host whose objects have messages of their own.
 * Tell it before the handlers, so that a handler that waits for the next
 * one does not get this one again. */
FX_GRAPH_API size_t fx_graph_instance_hear(fx_graph_instance *instance, uint32_t event, const void *payload);
/* Whether the module's code waits for the event of an import of its image. */
FX_GRAPH_API bool fx_graph_module_hears(const fx_graph_runtime *runtime, fx_scripting_module module, uint32_t import);

/* How a call stands, or ended. */
typedef enum fx_graph_outcome {
    FX_GRAPH_RETURNED = 0,
    /* It waits: its result comes later. */
    FX_GRAPH_WAITS = 1,
    FX_GRAPH_RAISED = 2,
    /* Its instance, its code or its clock went while it waited, or its code
     * while it ran. */
    FX_GRAPH_CANCELLED = 3,
} fx_graph_outcome;

/* A call that waited has ended: result is its function's when it RETURNED,
 * good until this returns, its text too, else NULL. An error was reported to
 * the host. For one that is CANCELLED it only takes note: it calls no graph
 * and destroys nothing. */
typedef void (*fx_graph_ended_fn)(void *context, fx_graph_outcome how, const void *result);

/* An entry the host gave (fx_scripting_host_entry), good until its module is
 * reloaded, called for who wants its result though it waits: ended is told
 * once if this says WAITS, else never.
 * What a call gives that waits is all zero in result, here and through the
 * host. RAISED: the error is fx_scripting_take_error's. ended may be NULL. */
FX_GRAPH_API fx_graph_outcome fx_graph_call(fx_graph_instance *instance, const fx_scripting_entry *entry, void *const *args, void *result,
                                            fx_graph_ended_fn ended, void *context);

/* The entry called on many instances of its module, one after another with the
 * same arguments, for one step from the host into this. The list is the
 * host's: a slot is read just before its turn, so that whoever is not to be
 * called any more is taken out of it (NULL) in the middle, and stays where it
 * is until this returns. One destroyed by a call before it has no turn, whether
 * it was taken out or not - but before the host goes on with the rest it takes
 * out who is gone; one made meanwhile is not in the list.
 *
 * It gives how many slots it is done with. That is all of them, or up to a
 * call that did not just return, which how tells: the host does what is to be
 * done - takes the error (RAISED), asks for the entry anew (CANCELLED) - and
 * goes on behind it.
 *
 * changes: a number of the host's, or NULL. Behind a call that made it another
 * one it stops as well, and how says RETURNED: for a host that has to see anew
 * who may run, when something was switched off or taken away. */
FX_GRAPH_API size_t fx_graph_call_each(fx_graph_instance *const *instances, size_t count, const fx_scripting_entry *entry,
                                       void *const *args, const uint64_t *changes, fx_graph_outcome *how);

/* ------------------------------------------------------------------ watching
 *
 * An image compiled to be watched has marks in its code. One costs a jump
 * until its instance is watched; then the runtime's watch is told of it, in
 * the middle of the call, which goes on when the watch returns. A watch may
 * so hold a game still at a node as long as it likes, and answer an editor
 * meanwhile. It may read, call the engine and destroy instances. If it
 * unloads or reloads the graph the call ends there, and the mark is gone.
 * What it raises ends the call too, with an error at the node.
 */

typedef enum fx_graph_mark_kind {
    /* The node begins, and what it is given is ready: its inputs. */
    FX_GRAPH_MARK_RAN = 0,
    /* What the node gives is in its place: its outputs. */
    FX_GRAPH_MARK_SEEN = 1,
    /* The run goes along a wire. */
    FX_GRAPH_MARK_TOOK = 2,
} fx_graph_mark_kind;

/* Good until the watch returns. */
struct fx_graph_mark {
    fx_graph_instance *instance;
    /* The instance's. */
    void *tag;
    fx_scripting_module module;
    fx_graph_mark_kind kind;
    /* The node, or the wire by its place in the function's list of them. */
    uint32_t number;
    /* Where the call is. */
    uint32_t function, pc;
    /* How many of the graph's own calls the function is in. */
    uint32_t depth;
    /* How many values it shows. */
    uint32_t values;
    /* Where the call's values are: of two calls that both still run on a
     * thread, the inner one's are higher. */
    const uint8_t *frame;
    /* The image's first socket it shows, and the VM's own. */
    uint32_t socket;
    const uint8_t *calls;
};

/* Whether the watch is told of an instance: no, until this says so. Kept
 * through a reload; one destroyed is told of no more, though its call runs on. */
FX_GRAPH_API void fx_graph_instance_set_watched(fx_graph_instance *instance, bool watched);
/* Value index of those a mark shows, from 0: its pin's name, and itself, to
 * be read now. False past the last. */
FX_GRAPH_API bool fx_graph_mark_value(const fx_graph_mark *mark, uint32_t index, fx_reflect_str *pin, fx_reflect_value *out);
/* The graph's own calls a mark is in, the innermost first: 0 is the mark's
 * function, mark->depth the one called from outside. False past that. */
FX_GRAPH_API bool fx_graph_mark_place(const fx_graph_mark *mark, uint32_t up, fx_graph_place *out);

/* What is seen of an instance without a call of the watch for each mark: for
 * an editor that shows many of them a few times a second. The VM counts and
 * copies by itself, into memory of the host's; a mark costs some nanoseconds
 * then. The host reads it whenever no graph runs, or in a call of its own that
 * a graph makes. */

/* A mark in a module's code, by its place in the list of them. What the
 * compiler writes twice has two that say the same. */
typedef struct fx_graph_mark_info {
    uint32_t function;
    /* An fx_graph_mark_kind, and the node or the wire, as in fx_graph_mark. */
    uint32_t kind, number;
    /* The image's first socket it shows, and how many. */
    uint32_t socket, values;
} fx_graph_mark_info;

/* The module's marks in the order of its functions and their code, good until
 * its next reload; NULL if it has none. */
FX_GRAPH_API const fx_graph_mark_info *fx_graph_module_marks(const fx_graph_runtime *runtime, fx_scripting_module module, size_t *count);

/* A socket of the module's image, for who makes room for its values: its pin's
 * name and its type. False past the last. */
FX_GRAPH_API bool fx_graph_module_socket(const fx_graph_runtime *runtime, fx_scripting_module module, uint32_t socket, fx_reflect_str *pin,
                                         const fx_reflect_type **type);

/* In fx_graph_seen_value's is. A value came since the host took this back. */
#define FX_GRAPH_SEEN 1u
/* And not all of it had room, or it holds a list. */
#define FX_GRAPH_SEEN_CUT 2u

/* The last value of a socket.
 *
 * It is laid out as its type is, and good until the socket is come to again.
 * Text in it is copied as well, for it goes with its call: behind the value's
 * own bytes, as much as there is room for up to a whole letter, and the
 * copy's text leads there. A handle is the number it was: whether its thing
 * still is, the engine says. A list or a map is its owner's, who may let go of
 * it: a value that is one or holds one is all zero, and cut. A value with less
 * room than its own bytes has as many as go in, or zeros if it holds text. */
typedef struct fx_graph_seen_value {
    /* The host's to say: where it goes, on a boundary its type wants (16 is
     * one for all), and how many bytes there are. 0: nobody asks for it. */
    void *at;
    uint32_t room;
    /* FX_GRAPH_SEEN and FX_GRAPH_SEEN_CUT; the host's to set to 0. */
    uint32_t is;
    /* The call it is of: its function's, as numbered there. */
    uint32_t call;
} fx_graph_seen_value;

/* Whose call of a function was seen last. */
typedef struct fx_graph_seen_function {
    /* The instance's tag; NULL again once the instance is destroyed or not
     * seen any more. */
    void *tag;
    /* As in fx_graph_mark. */
    const uint8_t *frame;
    /* Counted on when another call of it comes to a mark: the values with the
     * same number are of this one. Two calls on one instance that wait in turn
     * are taken for one. */
    uint32_t call;
} fx_graph_seen_function;

/* Where it goes: the host's memory, for one instance or for several of a
 * module, there until they are let go of. What is NULL nobody asks for; what
 * is not has as many places as the module's image has marks, sockets and
 * functions. */
typedef struct fx_graph_seen {
    uint32_t mark_count, socket_count, function_count;
    /* How often each mark was come to: counted on, the host's to set to 0. */
    uint32_t *times;
    fx_graph_seen_value *values;
    fx_graph_seen_function *functions;
    /* The marks the watch is told of, not 0 where it is: the nodes to stand
     * still at. The mark's own values are in their places by then. */
    const uint8_t *stops;
    /* It is told of every mark: for a step from node to node. */
    bool step;
} fx_graph_seen;

/* What is seen of an instance goes there from now on, NULL for nowhere; the
 * host may do so in the middle of the instance's call. It ends by itself when
 * the instance is destroyed or its module reloaded or unloaded: the new code's
 * marks are others. FX_SCRIPTING_INVALID_ARGUMENT: places for another graph.
 * fx_graph_instance_set_watched is beside it: who asks so is told each mark. */
FX_GRAPH_API fx_scripting_status fx_graph_instance_set_seen(fx_graph_instance *instance, const fx_graph_seen *seen);
/* No instance writes there any more: the memory is the host's alone. */
FX_GRAPH_API void fx_graph_seen_end(fx_graph_runtime *runtime, const fx_graph_seen *seen);

/* The module's image as loaded: its header and sections; NULL if it has no
 * code or is no graph's. */
FX_GRAPH_API const fx_graph_header *fx_graph_module_image(const fx_graph_runtime *runtime, fx_scripting_module module);
/* The node an instruction came from: FX_GRAPH_NONE if none. */
FX_GRAPH_API uint32_t fx_graph_node_at(const fx_graph_header *image, uint32_t function, uint32_t pc);

#ifdef __cplusplus
}
#endif
#endif
