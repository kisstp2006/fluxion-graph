// SPDX-License-Identifier: BSD-2-Clause

//! Graphs, timed in bulk: built through the API an editor uses, written,
//! read back, checked, compiled to Flux, checked against a catalog, and
//! copied and pasted.
//!
//!   zig build bench                              timings, printed
//!   zig build bench -- --out graph.json          and written as fluxion-bench-v1
//!   zig build bench -- --only compile --rounds 5 some of them, fewer times
//!
//! Two graphs of about the same number of nodes: `wide`, thirty-two
//! functions of a hundred and forty nodes, as a game script is, and `deep`,
//! one function of four thousand, which is where anything that looks at
//! every node for each node shows. Both are made the same way every run.
//! Each round repeats its operation until it has taken at least 30 ms; the
//! figure reported is per operation, the median and the 95th percentile of
//! the rounds.

const std = @import("std");
const builtin = @import("builtin");
const graph_lib = @import("fluxion_graph");
const service = @import("fluxion_script").service;

const Allocator = std.mem.Allocator;
const Io = std.Io;
const Graph = graph_lib.Graph;
const model = graph_lib.model;
const compile = graph_lib.compile;
const catalog = graph_lib.catalog;

const variable_count = 8;
/// A function's entry node: the first id `addFunction` gives.
const entry_node: u32 = 1;

/// A graph's shape: how many functions, and how many steps along each one's
/// run. A step is three to five nodes.
const Shape = struct {
    name: []const u8,
    functions: usize,
    steps: usize,
};

const shapes = [_]Shape{
    .{ .name = "wide", .functions = 32, .steps = 32 },
    .{ .name = "deep", .functions = 1, .steps = 1024 },
};

pub fn main(init: std.process.Init) !void {
    const gpa = init.gpa;
    const io = init.io;
    const arena = init.arena.allocator();
    const args = try init.minimal.args.toSlice(arena);

    var options: Options = .{};
    var out_path: ?[]const u8 = null;
    var i: usize = 1;
    while (i < args.len) : (i += 1) {
        const a = args[i];
        const value = if (i + 1 < args.len) args[i + 1] else "";
        if (std.mem.eql(u8, a, "--out")) {
            out_path = value;
            i += 1;
        } else if (std.mem.eql(u8, a, "--only")) {
            options.only = value;
            i += 1;
        } else if (std.mem.eql(u8, a, "--rounds")) {
            options.rounds = std.math.clamp(try std.fmt.parseInt(usize, value, 10), 1, max_rounds);
            i += 1;
        } else if (std.mem.eql(u8, a, "--quick")) {
            options.rounds = 5;
        } else {
            std.debug.print("unknown argument: {s}\n", .{a});
            return error.BadArgument;
        }
    }

    var stdout_buffer: [4096]u8 = undefined;
    var stdout: Io.File.Writer = .init(.stdout(), io, &stdout_buffer);
    const out = &stdout.interface;
    defer out.flush() catch {};

    var report: Report = .{ .gpa = arena, .out = out, .options = options };
    try out.print("{s:<34}{s:>12}{s:>12}{s:>8}  {s}\n", .{ "case", "median", "p95", "spread", "figures" });

    // What scripts have, as the engine's catalog says it: a hundred host
    // types of a dozen members, one of them the component the graphs call.
    const found = try sampleService(arena);

    for (shapes) |shape| {
        var graph = try makeGraph(gpa, shape);
        defer graph.deinit();
        const nodes = nodeCount(&graph);
        const links = linkCount(&graph);
        const text = try graph.write(gpa);
        defer gpa.free(text);

        const counts = try std.fmt.allocPrint(arena, "\"functions\": {d}, \"nodes\": {d}, \"links\": {d}", .{ shape.functions, nodes, links });

        var name = try std.fmt.allocPrint(arena, "graph-build-{s}", .{shape.name});
        if (report.wants(name)) {
            var ctx: BuildCase = .{ .gpa = gpa, .shape = shape };
            const t = try timeRepeated(io, options.rounds, &ctx, BuildCase.run);
            try report.add(name, t, 0, try std.fmt.allocPrint(arena, "{s}, \"ns_per_node\": {d:.1}", .{ counts, nsPer(t, nodes) }));
        }

        name = try std.fmt.allocPrint(arena, "graph-write-{s}", .{shape.name});
        if (report.wants(name)) {
            var ctx: GraphCase = .{ .gpa = gpa, .graph = &graph, .text = text };
            const t = try timeRepeated(io, options.rounds, &ctx, GraphCase.write);
            try report.add(name, t, text.len, try std.fmt.allocPrint(arena, "{s}, \"ns_per_node\": {d:.1}, \"mb_s\": {d:.1}", .{ counts, nsPer(t, nodes), mbPerSecond(t, text.len) }));
        }

        name = try std.fmt.allocPrint(arena, "graph-read-{s}", .{shape.name});
        if (report.wants(name)) {
            var ctx: GraphCase = .{ .gpa = gpa, .graph = &graph, .text = text };
            const t = try timeRepeated(io, options.rounds, &ctx, GraphCase.read);
            try report.add(name, t, text.len, try std.fmt.allocPrint(arena, "{s}, \"ns_per_node\": {d:.1}, \"mb_s\": {d:.1}", .{ counts, nsPer(t, nodes), mbPerSecond(t, text.len) }));
        }

        name = try std.fmt.allocPrint(arena, "graph-check-{s}", .{shape.name});
        if (report.wants(name)) {
            var ctx: GraphCase = .{ .gpa = gpa, .graph = &graph, .text = text };
            const t = try timeRepeated(io, options.rounds, &ctx, GraphCase.check);
            try report.add(name, t, 0, try std.fmt.allocPrint(arena, "{s}, \"ns_per_node\": {d:.1}", .{ counts, nsPer(t, nodes) }));
        }

        name = try std.fmt.allocPrint(arena, "graph-compile-{s}", .{shape.name});
        if (report.wants(name)) {
            var ctx: GraphCase = .{ .gpa = gpa, .graph = &graph, .text = text };
            defer ctx.deinit();
            const t = try timeRepeated(io, options.rounds, &ctx, GraphCase.compileFlux);
            try report.add(name, t, ctx.flux_bytes, try std.fmt.allocPrint(arena, "{s}, \"ns_per_node\": {d:.1}, \"problems\": {d}", .{ counts, nsPer(t, nodes), ctx.problems }));
        }

        name = try std.fmt.allocPrint(arena, "catalog-check-{s}", .{shape.name});
        if (report.wants(name)) {
            var ctx: GraphCase = .{ .gpa = gpa, .graph = &graph, .text = text, .found = found };
            defer ctx.deinit();
            const t = try timeRepeated(io, options.rounds, &ctx, GraphCase.catalogCheck);
            try report.add(name, t, 0, try std.fmt.allocPrint(arena, "{s}, \"ns_per_node\": {d:.1}, \"entries\": {d}, \"problems\": {d}", .{ counts, nsPer(t, nodes), ctx.entries, ctx.problems }));
        }
    }

    // The catalog alone: every node there is, from what scripts have.
    if (report.wants("catalog-build")) {
        var ctx: GraphCase = .{ .gpa = gpa, .graph = undefined, .text = "", .found = found };
        defer ctx.deinit();
        const t = try timeRepeated(io, options.rounds, &ctx, GraphCase.catalogBuild);
        try report.add("catalog-build", t, 0, try std.fmt.allocPrint(arena, "\"entries\": {d}, \"ns_per_entry\": {d:.1}", .{ ctx.entries, nsPer(t, ctx.entries) }));
    }

    // Copy every node of a function of 64 steps and paste them into a new
    // one, as an editor's Ctrl+C, Ctrl+V.
    if (report.wants("graph-copy-paste-64steps")) {
        const t = try timeWithSetup(io, options.rounds, PasteCase{ .gpa = gpa }, PasteCase.setup, PasteCase.run, PasteCase.teardown);
        var probe: PasteCase = .{ .gpa = gpa };
        try probe.setup();
        const nodes = probe.ids.len;
        probe.teardown();
        try report.add("graph-copy-paste-64steps", t, 0, try std.fmt.allocPrint(arena, "\"nodes\": {d}, \"ns_per_node\": {d:.1}", .{ nodes, nsPer(t, nodes) }));
    }

    if (out_path) |path| try report.write(io, path, "graph");
}

// -------------------------------------------------------------------------
// Graphs
// -------------------------------------------------------------------------

fn nodeCount(graph: *const Graph) usize {
    var n: usize = 0;
    for (graph.file.functions.items) |f| n += f.nodes.items.len;
    return n;
}

fn linkCount(graph: *const Graph) usize {
    var n: usize = 0;
    for (graph.file.functions.items) |f| n += f.links.items.len;
    return n;
}

const variable_names = [variable_count][]const u8{ "v0", "v1", "v2", "v3", "v4", "v5", "v6", "v7" };

/// A graph of `shape`, the same every time: variables, a signal, and each
/// function a run of steps that set variables from sums of others, emit
/// the signal from inside a branch, and call a component's method.
fn makeGraph(gpa: Allocator, shape: Shape) !Graph {
    var graph: Graph = try .init(gpa);
    errdefer graph.deinit();
    const a = graph.allocator();
    for (variable_names, 0..) |v, k| {
        _ = try graph.addVariable(.{ .name = v, .type = "float", .default = .{ .float = @floatFromInt(k) }, .exported = k % 2 == 0 });
    }
    _ = try graph.addSignal("hit", &.{.{ .name = "amount", .type = "float" }});

    for (0..shape.functions) |fi| {
        const fname = if (fi == 0) "update" else try std.fmt.allocPrint(a, "step_{d}", .{fi});
        const f = try graph.addFunction(fname, if (fi == 0) .event else .function);
        try f.params.append(a, .{ .name = "dt", .type = "float" });
        const entry = entry_node;

        var run: model.End = .{ .node = entry, .pin = compile.run_out };
        const x0: f32 = 200;
        for (0..shape.steps) |s| {
            const x = x0 + @as(f32, @floatFromInt(s)) * 220;
            const target = variable_names[(s + fi) % variable_count];
            const source = variable_names[(s * 3 + fi + 1) % variable_count];
            switch (s % 4) {
                // target = source + dt * k
                0, 1 => {
                    const set = try graph.addNode(f, "var.set", .{ x, 0 });
                    f.node(set).?.member = target;
                    const add = try graph.addNode(f, "math.add", .{ x - 100, 80 });
                    const get = try graph.addNode(f, "var.get", .{ x - 200, 80 });
                    f.node(get).?.member = source;
                    const times = try graph.addNode(f, "math.multiply", .{ x - 200, 160 });
                    try graph.setValue(f, times, "b", .{ .float = @floatFromInt(s + 1) });
                    try graph.connect(f, run, .{ .node = set, .pin = compile.run_in });
                    try graph.connect(f, .{ .node = add, .pin = "out" }, .{ .node = set, .pin = "value" });
                    try graph.connect(f, .{ .node = get, .pin = "out" }, .{ .node = add, .pin = "a" });
                    try graph.connect(f, .{ .node = times, .pin = "out" }, .{ .node = add, .pin = "b" });
                    try graph.connect(f, .{ .node = entry, .pin = "dt" }, .{ .node = times, .pin = "a" });
                    run = .{ .node = set, .pin = compile.run_out };
                },
                // first: if source > 90, emit hit(source); then: go on
                2 => {
                    const sequence = try graph.addNode(f, "flow.sequence", .{ x, 0 });
                    const branch = try graph.addNode(f, "flow.branch", .{ x + 60, -80 });
                    const more = try graph.addNode(f, "compare.greater", .{ x - 40, -160 });
                    const get = try graph.addNode(f, "var.get", .{ x - 140, -160 });
                    f.node(get).?.member = source;
                    try graph.setValue(f, more, "b", .{ .float = 90 });
                    const emit = try graph.addNode(f, "signal.emit", .{ x + 160, -80 });
                    f.node(emit).?.member = "hit";
                    try graph.connect(f, run, .{ .node = sequence, .pin = compile.run_in });
                    try graph.connect(f, .{ .node = sequence, .pin = "then_0" }, .{ .node = branch, .pin = compile.run_in });
                    try graph.connect(f, .{ .node = get, .pin = "out" }, .{ .node = more, .pin = "a" });
                    try graph.connect(f, .{ .node = more, .pin = "out" }, .{ .node = branch, .pin = "condition" });
                    try graph.connect(f, .{ .node = branch, .pin = "true" }, .{ .node = emit, .pin = compile.run_in });
                    try graph.connect(f, .{ .node = get, .pin = "out" }, .{ .node = emit, .pin = "amount" });
                    run = .{ .node = sequence, .pin = "then_1" };
                },
                // self.entity.get(Transform2D).rotate(dt * source)
                else => {
                    const rotate = try graph.addNode(f, "call", .{ x, 0 });
                    var call_args: std.ArrayList([]const u8) = .empty;
                    try call_args.append(a, "by");
                    f.node(rotate).?.call = .{ .on = .component, .of = "Transform2D", .name = "rotate", .args = call_args };
                    const times = try graph.addNode(f, "math.multiply", .{ x - 100, 80 });
                    const get = try graph.addNode(f, "var.get", .{ x - 200, 120 });
                    f.node(get).?.member = source;
                    try graph.connect(f, run, .{ .node = rotate, .pin = compile.run_in });
                    try graph.connect(f, .{ .node = entry, .pin = "dt" }, .{ .node = times, .pin = "a" });
                    try graph.connect(f, .{ .node = get, .pin = "out" }, .{ .node = times, .pin = "b" });
                    try graph.connect(f, .{ .node = times, .pin = "out" }, .{ .node = rotate, .pin = "by" });
                    run = .{ .node = rotate, .pin = compile.run_out };
                },
            }
        }
    }
    return graph;
}

/// A catalog as the engine's script service gives one: a hundred host
/// types of a dozen members each, `Transform2D` among them.
fn sampleService(arena: Allocator) !service.Catalog {
    const float_param = try arena.dupe(service.CatalogParam, &.{.{ .name = "by", .type = "float" }});
    var types: std.ArrayList(service.CatalogType) = .empty;
    for (0..100) |t| {
        var members: std.ArrayList(service.CatalogMember) = .empty;
        for (0..12) |m| {
            const kind: service.CatalogMember.Kind = if (m % 3 == 0) .field else .method;
            try members.append(arena, .{
                .name = if (t == 0 and m == 1) "rotate" else try std.fmt.allocPrint(arena, "member_{d}", .{m}),
                .kind = kind,
                .type = if (kind == .field) "float" else "",
                .params = if (kind == .method) float_param else &.{},
            });
        }
        try types.append(arena, .{
            .name = if (t == 0) "Transform2D" else try std.fmt.allocPrint(arena, "HostType{d}", .{t}),
            .kind = .host,
            .members = members.items,
        });
    }
    return .{
        .types = types.items,
        .globals = try arena.dupe(service.CatalogGlobal, &.{.{ .name = "app", .type = "HostType1" }}),
        .hooks = try arena.dupe(service.CatalogHook, &.{
            .{ .name = "update", .params = try arena.dupe(service.CatalogParam, &.{.{ .name = "dt", .type = "float" }}) },
            .{ .name = "ready" },
        }),
        .builtins = try arena.dupe(service.CatalogMember, &.{.{ .name = "clamp", .kind = .function, .type = "float", .params = try arena.dupe(service.CatalogParam, &.{ .{ .name = "x", .type = "float" }, .{ .name = "lo", .type = "float" }, .{ .name = "hi", .type = "float" } }) }}),
        .modules = &.{},
    };
}

// -------------------------------------------------------------------------
// Operations
// -------------------------------------------------------------------------

const BuildCase = struct {
    gpa: Allocator,
    shape: Shape,

    fn run(self: *BuildCase) !void {
        var graph = try makeGraph(self.gpa, self.shape);
        std.mem.doNotOptimizeAway(graph.file.functions.items.ptr);
        graph.deinit();
    }
};

const GraphCase = struct {
    gpa: Allocator,
    graph: *Graph,
    text: []const u8,
    found: service.Catalog = undefined,
    scratch: std.heap.ArenaAllocator = undefined,
    scratch_ready: bool = false,
    flux_bytes: usize = 0,
    problems: usize = 0,
    entries: usize = 0,

    fn deinit(self: *GraphCase) void {
        if (self.scratch_ready) self.scratch.deinit();
    }

    fn scratchArena(self: *GraphCase) Allocator {
        if (!self.scratch_ready) {
            self.scratch = .init(self.gpa);
            self.scratch_ready = true;
        }
        _ = self.scratch.reset(.retain_capacity);
        return self.scratch.allocator();
    }

    fn write(self: *GraphCase) !void {
        const text = try self.graph.write(self.gpa);
        std.mem.doNotOptimizeAway(text.ptr);
        self.gpa.free(text);
    }

    fn read(self: *GraphCase) !void {
        var again: Graph = try .read(self.gpa, self.text, null);
        std.mem.doNotOptimizeAway(again.file.functions.items.ptr);
        again.deinit();
    }

    fn check(self: *GraphCase) !void {
        try self.graph.check();
    }

    fn compileFlux(self: *GraphCase) !void {
        const made = try compile.compile(self.scratchArena(), &self.graph.file, .{ .path = "res://bench/big.fxgraph" });
        self.flux_bytes = made.text.len;
        self.problems = made.problems.len;
        std.mem.doNotOptimizeAway(made.text.ptr);
    }

    fn catalogBuild(self: *GraphCase) !void {
        const made = try catalog.build(self.scratchArena(), self.found, null, .{ .components = &.{"Transform2D"} });
        self.entries = made.entries.len;
        std.mem.doNotOptimizeAway(made.entries.ptr);
    }

    /// The catalog for this graph, and every link checked against it.
    fn catalogCheck(self: *GraphCase) !void {
        const arena = self.scratchArena();
        const made = try catalog.build(arena, self.found, &self.graph.file, .{ .components = &.{"Transform2D"} });
        const problems = try catalog.check(arena, &self.graph.file, &made);
        self.entries = made.entries.len;
        self.problems = problems.len;
        std.mem.doNotOptimizeAway(problems.ptr);
    }
};

const PasteCase = struct {
    gpa: Allocator,
    graph: Graph = undefined,
    ids: []u32 = &.{},
    clip: []u8 = &.{},

    fn setup(self: *PasteCase) !void {
        self.graph = try makeGraph(self.gpa, .{ .name = "paste", .functions = 1, .steps = 64 });
        const f = &self.graph.file.functions.items[0];
        self.ids = try self.gpa.alloc(u32, f.nodes.items.len - 1);
        var k: usize = 0;
        for (f.nodes.items) |n| {
            if (n.id == entry_node) continue;
            self.ids[k] = n.id;
            k += 1;
        }
        _ = try self.graph.addFunction("pasted", .function);
    }

    fn run(self: *PasteCase) !void {
        const from = &self.graph.file.functions.items[0];
        const into = &self.graph.file.functions.items[1];
        self.clip = try Graph.copy(self.gpa, from, self.ids, &.{});
        const made = try self.graph.paste(into, self.clip, .{ 0, 0 });
        std.mem.doNotOptimizeAway(made.ptr);
    }

    fn teardown(self: *PasteCase) void {
        self.gpa.free(self.clip);
        self.clip = &.{};
        self.gpa.free(self.ids);
        self.graph.deinit();
    }
};

// -------------------------------------------------------------------------
// Timing and the report
// -------------------------------------------------------------------------

const max_rounds = 32;
const round_ns = 30 * std.time.ns_per_ms;

const Options = struct {
    rounds: usize = 9,
    only: ?[]const u8 = null,
};

const Timing = struct {
    ns_median: u64,
    ns_p95: u64,
    iters: u64,
};

fn nanosSince(io: Io, start: Io.Timestamp) u64 {
    const elapsed = start.durationTo(Io.Timestamp.now(io, .awake));
    return @intCast(elapsed.nanoseconds);
}

/// `op` run back to back: enough times a round to take 30 ms, once first
/// to warm up and to find how many that is.
fn timeRepeated(io: Io, rounds: usize, ctx: anytype, comptime op: anytype) !Timing {
    const start = Io.Timestamp.now(io, .awake);
    try op(ctx);
    const once = @max(nanosSince(io, start), 1);
    const reps: u64 = @max(1, round_ns / once);

    var samples: [max_rounds]u64 = undefined;
    for (samples[0..rounds]) |*sample| {
        const t = Io.Timestamp.now(io, .awake);
        for (0..reps) |_| try op(ctx);
        sample.* = nanosSince(io, t) / reps;
    }
    return summarise(samples[0..rounds], reps * rounds);
}

/// `op` timed alone, with `setup` before and `teardown` after each one left
/// out of the clock: for an operation that uses up what it works on.
fn timeWithSetup(
    io: Io,
    rounds: usize,
    initial: anytype,
    comptime setup: anytype,
    comptime op: anytype,
    comptime teardown: anytype,
) !Timing {
    var ctx = initial;
    const once = blk: {
        try setup(&ctx);
        defer teardown(&ctx);
        const t = Io.Timestamp.now(io, .awake);
        try op(&ctx);
        break :blk @max(nanosSince(io, t), 1);
    };
    const reps: u64 = @max(1, round_ns / once);

    var samples: [max_rounds]u64 = undefined;
    for (samples[0..rounds]) |*sample| {
        var total: u64 = 0;
        for (0..reps) |_| {
            try setup(&ctx);
            defer teardown(&ctx);
            const t = Io.Timestamp.now(io, .awake);
            try op(&ctx);
            total += nanosSince(io, t);
        }
        sample.* = total / reps;
    }
    return summarise(samples[0..rounds], reps * rounds);
}

fn summarise(samples: []u64, iters: u64) Timing {
    std.mem.sort(u64, samples, {}, std.sort.asc(u64));
    const p95_index = @min(samples.len - 1, (samples.len * 95 + 99) / 100 - 1);
    return .{ .ns_median = samples[samples.len / 2], .ns_p95 = samples[p95_index], .iters = iters };
}

fn nsPer(t: Timing, n: u64) f64 {
    return @as(f64, @floatFromInt(t.ns_median)) / @as(f64, @floatFromInt(n));
}

fn mbPerSecond(t: Timing, bytes: u64) f64 {
    return @as(f64, @floatFromInt(bytes)) / (@as(f64, @floatFromInt(@max(t.ns_median, 1))) / 1e9) / 1e6;
}

fn perEntity(arena: Allocator, t: Timing, n: u64) ![]const u8 {
    const per_second = @as(f64, @floatFromInt(n)) / (@as(f64, @floatFromInt(@max(t.ns_median, 1))) / 1e9);
    return std.fmt.allocPrint(arena, "\"entities\": {d}, \"ns_per_entity\": {d:.2}, \"entities_per_s\": {d:.0}", .{ n, nsPer(t, n), per_second });
}

const Result = struct {
    name: []const u8,
    timing: Timing,
    bytes: u64,
    /// JSON members for `extra`, past `spread_pct`.
    extra: []const u8,
};

const Report = struct {
    gpa: Allocator,
    out: *Io.Writer,
    options: Options,
    results: std.ArrayList(Result) = .empty,

    fn wants(self: *const Report, name: []const u8) bool {
        const o = self.options.only orelse return true;
        return std.mem.indexOf(u8, name, o) != null;
    }

    fn add(self: *Report, name: []const u8, timing: Timing, bytes: u64, extra: []const u8) !void {
        try self.results.append(self.gpa, .{ .name = name, .timing = timing, .bytes = bytes, .extra = extra });
        try self.out.print("{s:<34}{d:>9.3} ms{d:>9.3} ms{d:>7.1}%  {s}\n", .{
            name,
            @as(f64, @floatFromInt(timing.ns_median)) / 1e6,
            @as(f64, @floatFromInt(timing.ns_p95)) / 1e6,
            spreadPct(timing),
            extra,
        });
        try self.out.flush();
    }

    fn write(self: *const Report, io: Io, path: []const u8, lib: []const u8) !void {
        var j: Io.Writer.Allocating = .init(self.gpa);
        defer j.deinit();
        const w = &j.writer;
        try w.print("{{\"schema\": \"fluxion-bench-v1\", \"lib\": \"{s}\", \"machine\": {{\"cpu\": \"{s}\", \"arch\": \"{s}\", \"threads\": {d}}}, \"optimize\": \"{s}\", \"rounds\": {d},\n \"results\": [\n", .{
            lib, builtin.cpu.model.name, @tagName(builtin.cpu.arch), std.Thread.getCpuCount() catch 1, @tagName(builtin.mode), self.options.rounds,
        });
        for (self.results.items, 0..) |r, k| {
            try w.print("  {{\"lib\": \"{s}\", \"case\": \"{s}\", \"better\": \"lower\", \"ns_median\": {d}, \"ns_p95\": {d}, \"bytes\": {d}, \"iters\": {d}, \"extra\": {{\"spread_pct\": {d:.2}{s}{s}}}}}{s}\n", .{
                lib,                 r.name,                             r.timing.ns_median, r.timing.ns_p95,                                 r.bytes, r.timing.iters,
                spreadPct(r.timing), if (r.extra.len != 0) ", " else "", r.extra,            if (k + 1 < self.results.items.len) "," else "",
            });
        }
        try w.writeAll(" ]}\n");
        try Io.Dir.cwd().writeFile(io, .{ .sub_path = path, .data = j.written() });
        try self.out.print("wrote {s}\n", .{path});
    }
};

fn spreadPct(t: Timing) f64 {
    const median: f64 = @floatFromInt(@max(t.ns_median, 1));
    return 100 * (@as(f64, @floatFromInt(t.ns_p95)) - median) / median;
}
