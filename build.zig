// SPDX-License-Identifier: MIT OR Apache-2.0

const std = @import("std");

const c_flags: []const []const u8 = &.{ "-std=c11", "-Wall", "-Wextra", "-Werror" };
/// The VM's dispatch: clang folds every `goto *` into one indirect jump and copies it back into each instruction's
/// code only for a jump of at most 16 targets, so the VM's would be shared and predicted as one. Without the limit
/// each instruction ends in its own jump, predicted from the one before it.
const vm_flags: []const []const u8 = &.{ "-mllvm", "-tail-dup-pred-size=1024", "-mllvm", "-tail-dup-succ-size=1024" };
const core_dir = "Code/Core/Graph/";
const test_dir = "UnitTests/CoreTest/Graph/";

pub fn build(b: *std.Build) void {
    const target = b.standardTargetOptions(.{ .default_target = oldestProcessor(b) });
    const optimize = b.standardOptimizeOption(.{});
    // The core is always optimised: a Debug build of it says nothing.
    const core_optimize: std.lang.Optimize = if (optimize == .debug) .fast else optimize;
    const scripting = b.dependency("fluxion_scripting", .{ .target = target, .optimize = core_optimize });
    const reflect = scripting.builder.dependency("fluxion_reflect", .{ .target = target, .optimize = core_optimize });
    const deps: []const *std.Build.Step.Compile = &.{
        nativeOf(scripting, "fluxion_scripting_static"),
        nativeOf(reflect, "fluxion_reflect_static"),
        nativeOf(reflect.builder.dependency("fluxion_json", .{ .target = target, .optimize = core_optimize }), "fluxion_json_static"),
    };

    const static = coreLibrary(b, target, core_optimize, "fluxion_graph_static", .static, &.{});
    const native = b.step("native", "Build the C core as a static and a shared library, with its header");
    native.dependOn(&b.addInstallArtifact(static, .{}).step);
    b.getInstallStep().dependOn(native);
    // The shared library uses scripting's and reflection's shared libraries,
    // so a program holding them all has one host and one registry.
    const shared = if (target.result.cpu.arch.isWasm()) null else blk: {
        const lib = coreLibrary(b, target, core_optimize, "fluxion_graph", .dynamic, &.{ "-DFX_GRAPH_SHARED", "-DFX_GRAPH_BUILD", "-DFX_SCRIPTING_SHARED", "-DFX_REFLECT_SHARED" });
        for ([_]*std.Build.Step.Compile{ nativeOf(scripting, "fluxion_scripting"), nativeOf(reflect, "fluxion_reflect") }) |dep| {
            lib.root_module.linkLibrary(dep);
            native.dependOn(&b.addInstallArtifact(dep, .{}).step);
        }
        native.dependOn(&b.addInstallArtifact(lib, .{}).step);
        break :blk lib;
    };

    // zig build test: the C API from C.
    const libs = std.mem.concat(b.allocator, *std.Build.Step.Compile, &.{ &.{static}, deps }) catch @panic("out of memory");
    const test_step = b.step("test", "Run the C API tests");
    for ([_][]const u8{ "native_c", "waits", "components", "marks", "messages", "moved", "values", "nested", "refused", "texts", "each", "seen" }) |c_test| {
        const c_program = program(b, target, optimize, b.fmt("fluxion-graph-{s}-tests", .{c_test}), b.fmt("{s}{s}.c", .{ test_dir, c_test }), libs);
        // What a thread has where nobody asks for more: graphs in one another must not end it.
        c_program.stack_size = 1 << 20;
        const run_c_test = b.addRunArtifact(c_program);
        run_c_test.expectExitCode(0);
        test_step.dependOn(&run_c_test.step);
    }

    // zig build bench [-- --only NAME]
    const bench = program(b, target, core_optimize, "fluxion-graph-bench", "Tools/Bench/bench.c", libs);
    b.installArtifact(bench);
    const run_bench = b.addRunArtifact(bench);
    run_bench.addPassthruArgs();
    b.step("bench", "Time the VM").dependOn(&run_bench.step);

    // zig build test-managed: the C# runtime layer and the compiler.
    // zig build test-editor -Deditor [-- picture.png]: the editor, over Fluxion UI.
    if (shared) |lib| {
        const dotnet = b.option([]const u8, "dotnet", "Path to the .NET SDK's dotnet") orelse "dotnet";
        const managed = dotnetRun(b, dotnet, "UnitTests/ToolsTest/GraphCompiler/Fluxion.Graph.Compiler.Tests.csproj", lib, scripting, reflect);
        managed.addArg("--");
        managed.addPassthruArgs();
        b.step("test-managed", "Run the C# layer's and the compiler's tests (.NET 10)").dependOn(&managed.step);
        const with_editor = b.option(bool, "editor", "Add the editor's tests, which fetch Fluxion UI") orelse false;
        if (with_editor) if (b.lazyDependency("fluxion_ui", .{ .target = target, .optimize = core_optimize })) |ui| {
            const font = ui.builder.dependency("fluxion_font", .{ .target = target });
            const editor = dotnetRun(b, dotnet, "UnitTests/EditorTest/GraphEditor/Fluxion.Graph.Editor.Tests.csproj", lib, scripting, reflect);
            editor.addDirectoryArg2(nativeOf(ui, "fluxion_ui").getEmittedBin().dirname(), .{ .prefix = "--property:FluxionUiNativeDir=", .make_absolute = true });
            editor.addFileArg2(ui.path("Code/RendererCore/UI/Managed/Fluxion.UI.csproj"), .{ .prefix = "--property:FluxionUiProject=", .make_absolute = true });
            editor.addDirectoryArg2(nativeOf(font, "fluxion_font").getEmittedBin().dirname(), .{ .prefix = "--property:FluxionFontNativeDir=", .make_absolute = true });
            editor.addFileArg2(font.path("Code/RendererCore/Fonts/Managed/Fluxion.Font.csproj"), .{ .prefix = "--property:FluxionFontProject=", .make_absolute = true });
            editor.addArg("--");
            editor.addPassthruArgs();
            b.step("test-editor", "Run the editor's tests (.NET 10); a path after -- gets a picture of a graph").dependOn(&editor.step);
        };
    }

    // zig build test-c3: the C3 module's tests, against the static libraries.
    const c3c = b.option([]const u8, "c3c", "Path to the C3 compiler (c3c)") orelse "c3c";
    const c3 = b.addSystemCommand(&.{ c3c, "compile-test", "--test-quiet" });
    c3.addFileArg2(reflect.path("Code/Foundation/Reflection/C3/fluxion_reflect.c3"), .{ .make_absolute = true });
    c3.addFileArg2(scripting.path("Code/Core/Scripting/C3/fluxion_scripting.c3"), .{ .make_absolute = true });
    c3.addFileArg2(b.path(core_dir ++ "C3/fluxion_graph.c3"), .{ .make_absolute = true });
    c3.addFileArg2(b.path(test_dir ++ "fluxion_graph_test.c3"), .{ .make_absolute = true });
    for (libs) |lib| {
        c3.addArg("-l");
        c3.addFileArg2(lib.getEmittedBin(), .{ .make_absolute = true });
    }
    c3.addArg("--obj-out");
    _ = c3.addOutputDirectoryArg2("c3-obj", .{ .make_absolute = true });
    c3.addArg("-o");
    _ = c3.addOutputFileArg2("fluxion-graph-c3-tests", .{ .make_absolute = true });
    const c3_scratch = b.addWriteFiles();
    _ = c3_scratch.add("README", "c3c working directory");
    c3.setCwd(c3_scratch.getDirectory());
    b.step("test-c3", "Run the C3 module's tests").dependOn(&c3.step);
}

/// `dotnet run` of a test project, given the native libraries and the C#
/// projects of scripting and reflection as pinned.
fn dotnetRun(b: *std.Build, dotnet: []const u8, project: []const u8, lib: *std.Build.Step.Compile, scripting: *std.Build.Dependency, reflect: *std.Build.Dependency) *std.Build.Step.Run {
    const run = b.addSystemCommand(&.{ dotnet, "run", "--project" });
    run.addFileArg(b.path(project));
    run.addArgs(&.{ "--configuration", "Release" });
    run.addDirectoryArg2(lib.getEmittedBin().dirname(), .{ .prefix = "--property:FluxionGraphNativeDir=", .make_absolute = true });
    run.addDirectoryArg2(nativeOf(scripting, "fluxion_scripting").getEmittedBin().dirname(), .{ .prefix = "--property:FluxionScriptingNativeDir=", .make_absolute = true });
    run.addDirectoryArg2(nativeOf(reflect, "fluxion_reflect").getEmittedBin().dirname(), .{ .prefix = "--property:FluxionReflectNativeDir=", .make_absolute = true });
    run.addFileArg2(scripting.path("Code/Core/Scripting/Managed/Fluxion.Scripting.csproj"), .{ .prefix = "--property:FluxionScriptingProject=", .make_absolute = true });
    run.addFileArg2(reflect.path("Code/Foundation/Reflection/Managed/Fluxion.Reflect.csproj"), .{ .prefix = "--property:FluxionReflectProject=", .make_absolute = true });
    return run;
}

/// A C library a dependency builds for its `native` step.
fn nativeOf(dep: *std.Build.Dependency, name: []const u8) *std.Build.Step.Compile {
    const native = dep.builder.top_level_steps.get("native") orelse @panic("no native step");
    for (native.step.dependencies.items) |step| {
        const install = step.cast(std.Build.Step.InstallArtifact) orelse continue;
        if (std.mem.eql(u8, install.artifact.name, name)) return install.artifact;
    }
    std.debug.panic("no {s} in the native step", .{name});
}

fn coreLibrary(
    b: *std.Build,
    target: std.Build.ResolvedTarget,
    optimize: std.lang.Optimize,
    name: []const u8,
    linkage: std.builtin.LinkMode,
    defines: []const []const u8,
) *std.Build.Step.Compile {
    const m = b.createModule(.{ .target = target, .optimize = optimize, .link_libc = true, .pic = true });
    includes(b, m);
    m.addCSourceFile(.{ .file = b.path(core_dir ++ "Implementation/fluxion_graph.c"), .flags = std.mem.concat(b.allocator, []const u8, &.{ c_flags, vm_flags, defines }) catch @panic("out of memory") });
    const lib = b.addLibrary(.{ .name = name, .linkage = linkage, .root_module = m });
    if (linkage == .static) lib.bundle_compiler_rt = true;
    lib.installHeader(b.path(core_dir ++ "fluxion_graph.h"), "fluxion_graph.h");
    return lib;
}

/// A C program over the static libraries.
fn program(
    b: *std.Build,
    target: std.Build.ResolvedTarget,
    optimize: std.lang.Optimize,
    name: []const u8,
    file: []const u8,
    libs: []const *std.Build.Step.Compile,
) *std.Build.Step.Compile {
    const m = b.createModule(.{ .target = target, .optimize = optimize, .link_libc = true });
    includes(b, m);
    m.addCSourceFile(.{ .file = b.path(file), .flags = c_flags });
    for (libs) |lib| m.linkLibrary(lib);
    return b.addExecutable(.{ .name = name, .root_module = m });
}

/// The library's own header, the Foundation's (basics, tests), and those of
/// scripting and reflection it builds on.
fn includes(b: *std.Build, m: *std.Build.Module) void {
    m.addIncludePath(b.path(core_dir));
    const foundation = b.dependency("fluxion_foundation", .{});
    for ([_][]const u8{ "Basics", "Testing" }) |dir| m.addIncludePath(foundation.path(b.fmt("Code/Foundation/{s}", .{dir})));
    const scripting = b.dependency("fluxion_scripting", .{});
    m.addIncludePath(scripting.path("Code/Core/Scripting"));
    m.addIncludePath(scripting.builder.dependency("fluxion_reflect", .{}).path("Code/Foundation/Reflection"));
}

/// The oldest processor the library runs on, stated so that it does not depend
/// on the building computer's own: x86-64-v3 (AVX2 and FMA), as the games
/// compiled ahead of time are for. `-Dcpu` names another. A computer of another
/// kind builds for itself.
fn oldestProcessor(b: *std.Build) std.Target.Query {
    if (b.graph.host.result.cpu.arch != .x86_64) return .{};
    return .{ .cpu_model = .{ .explicit = &std.Target.x86.cpu.x86_64_v3 } };
}
