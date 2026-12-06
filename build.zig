// SPDX-License-Identifier: BSD-2-Clause

const std = @import("std");

pub fn build(b: *std.Build) void {
    const target = b.standardTargetOptions(.{});
    const optimize = b.standardOptimizeOption(.{});

    const json = b.dependency("fluxion_json", .{ .target = target, .optimize = optimize });
    const script = b.dependency("fluxion_script", .{ .target = target, .optimize = optimize });

    // The graphs, what is in them, how they are written and the nodes there
    // are: no interface, so a game's runtime can read them as the editor
    // does. A program that has fluxion-script and fluxion-json already
    // builds `src/root.zig` over its own, so that a type is one type.
    const mod = b.addModule("fluxion_graph", .{
        .root_source_file = b.path("src/root.zig"),
        .target = target,
        .optimize = optimize,
        .imports = &.{
            .{ .name = "fluxion_json", .module = json.module("fluxion_json") },
            .{ .name = "fluxion_script", .module = script.module("fluxion_script") },
        },
    });

    // The editor's widget: a graph drawn with fluxion-ui. Built over a
    // program's own fluxion-ui in the same way.
    const ui = b.dependency("fluxion_ui", .{ .target = target, .optimize = optimize });
    const ui_mod = b.addModule("fluxion_graph_ui", .{
        .root_source_file = b.path("src/ui/root.zig"),
        .target = target,
        .optimize = optimize,
        .imports = &.{
            .{ .name = "fluxion_graph", .module = mod },
            .{ .name = "fluxion_ui", .module = ui.module("fluxion_ui") },
            .{ .name = "fluxion_json", .module = json.module("fluxion_json") },
            .{ .name = "fluxion_script", .module = script.module("fluxion_script") },
        },
    });

    // The Flux a graph is made into, for a terminal.
    const to_flux = b.addExecutable(.{ .name = "fluxion-graph-flux", .root_module = b.createModule(.{
        .root_source_file = b.path("tools/to_flux.zig"),
        .target = target,
        .optimize = optimize,
        .imports = &.{.{ .name = "fluxion_graph", .module = mod }},
    }) });
    b.installArtifact(to_flux);

    // zig build bench [-- --out graph.json]: building, writing, reading,
    // checking and compiling graphs of thousands of nodes, made the same way
    // every run. Always optimised: a debug build's timings say nothing.
    const bench_optimize: std.lang.Optimize = if (optimize == .debug) .fast else optimize;
    const bench_json = b.dependency("fluxion_json", .{ .target = target, .optimize = bench_optimize });
    const bench_script = b.dependency("fluxion_script", .{ .target = target, .optimize = bench_optimize });
    const bench_graph = b.createModule(.{
        .root_source_file = b.path("src/root.zig"),
        .target = target,
        .optimize = bench_optimize,
        .imports = &.{
            .{ .name = "fluxion_json", .module = bench_json.module("fluxion_json") },
            .{ .name = "fluxion_script", .module = bench_script.module("fluxion_script") },
        },
    });
    const bench = b.addExecutable(.{ .name = "fluxion-graph-bench", .root_module = b.createModule(.{
        .root_source_file = b.path("bench/bench.zig"),
        .target = target,
        .optimize = bench_optimize,
        .imports = &.{
            .{ .name = "fluxion_graph", .module = bench_graph },
            .{ .name = "fluxion_script", .module = bench_script.module("fluxion_script") },
        },
    }) });
    const run_bench = b.addRunArtifact(bench);
    run_bench.addPassthruArgs();
    b.step("bench", "Time building, reading, writing and compiling large graphs").dependOn(&run_bench.step);

    const test_step = b.step("test", "Run the tests");
    const tests = b.addTest(.{ .name = "fluxion-graph-tests", .root_module = mod });
    test_step.dependOn(&b.addRunArtifact(tests).step);
    const ui_tests = b.addTest(.{ .name = "fluxion-graph-ui-tests", .root_module = ui_mod });
    test_step.dependOn(&b.addRunArtifact(ui_tests).step);
}
