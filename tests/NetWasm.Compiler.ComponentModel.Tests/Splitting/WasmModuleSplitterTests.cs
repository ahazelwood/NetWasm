// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Diagnostics;
using NetWasm.Compiler.ComponentModel.Splitting;
using NetWasm.Compiler.Core;

namespace NetWasm.Compiler.ComponentModel.Tests.Splitting;

// The splitter cuts modules the compiler emits; these modules give it the shapes the compiler's rarely have (no export
// section, a table of its own, passive data, tags, globals, an imported memory) and the requests it refuses. Every
// module it writes is checked by wasm-tools.
public sealed class WasmModuleSplitterTests
{
    // Function 0 is the not-loaded import; the others are defined.
    private const string Common = """
        (type $v (func))
        (type $i (func (param i32) (result i32)))
        (import "env" "not_loaded" (func $not_loaded (param i32)))
        """;

    [Fact]
    public void RefusesAModuleWithoutExactlyOneMemory()
    {
        var none = Module($"(module {Common} (func $f (type $v)))");
        var two = Module($"(module {Common} (memory 1) (memory 1) (func $f (type $v)))");

        Assert.Contains("exactly one memory", Assert.Throws<CompilerException>(() => Split(none, [1])).Message);
        Assert.Contains("exactly one memory", Assert.Throws<CompilerException>(() => Split(two, [1])).Message);
    }

    [Fact]
    public void RefusesFunctionsItCannotMove()
    {
        var module = Module($"(module {Common} (memory 1) (func $f (type $v)) (func $g (type $v)))");

        Assert.Contains("not-loaded function", Assert.Throws<CompilerException>(() =>
            WasmModuleSplitter.Split(new(module, [new("piece", [1])], 3))).Message);
        Assert.Contains("not defined", Assert.Throws<CompilerException>(() => Split(module, [0])).Message);
        Assert.Contains("not defined", Assert.Throws<CompilerException>(() => Split(module, [3])).Message);
        Assert.Contains("two pieces", Assert.Throws<CompilerException>(() =>
            WasmModuleSplitter.Split(new(module, [new("a", [1]), new("b", [1])], 0))).Message);
        Assert.Throws<ArgumentNullException>(() => WasmModuleSplitter.Split(null!));
        Assert.Throws<ArgumentNullException>(() => WasmModuleSplitter.Split(new(null!, [], 0)));
    }

    // A function exported or started, or one whose body names a function's reference, a table, a passive data segment
    // or an element segment, stays in the main module, which says why.
    [Fact]
    public void KeepsWhatAPieceCannotTake()
    {
        var module = Module($$"""
            (module {{Common}}
              (memory 1)
              (table $t 1 funcref)
              (data $d "x")
              (elem $e func $plain)
              (func $exported (export "run") (type $v))
              (func $started (type $v))
              (func $reference (type $v) (drop (ref.func $plain)))
              (func $table (type $v) (drop (table.size $t)))
              (func $data (type $v) (data.drop $d))
              (func $element (type $v) (elem.drop $e))
              (func $plain (type $v))
              (start $started))
            """);

        var result = Split(module, [1, 2, 3, 4, 5, 6, 7]);

        Assert.Equal(
            [
                (1u, "exported or started"), (2u, "exported or started"), (3u, "takes a function reference (ref.func)"),
                (4u, "uses a table"), (5u, "uses a passive data segment"), (6u, "uses an element segment"),
            ],
            result.Kept);
        Assert.Equal([7u], Assert.Single(result.Pieces).Functions);
        Validate(result);
    }

    // Without an export section the main module gains one before the code, after its own table section, which gains
    // the split table; the passive data's data count section stays between them. What the moved body calls of the
    // main module, an import and a defined function, the main module exports and the piece imports.
    [Fact]
    public void WritesTheSplitTableAndExportsAroundTheModulesOwnSections()
    {
        var module = Module($$"""
            (module {{Common}}
              (memory 1)
              (table 2 funcref)
              (data $d "x")
              (func $kept (type $v) (data.drop $d) (drop (call $moved (i32.const 1))))
              (func $moved (type $i) (call $not_loaded (local.get 0)) (call $helper) (local.get 0))
              (func $helper (type $v)))
            """);

        var result = Split(module, [2]);

        Assert.Empty(result.Kept);
        Assert.Equal([2u], Assert.Single(result.Pieces).Functions);
        Validate(result);
        var main = Run("print", result.MainModule);
        Assert.Contains($"\"{WasmModuleSplitter.TableExport}\"", main, StringComparison.Ordinal);
        var piece = Run("print", result.Pieces[0].Module);
        foreach (var function in new uint[] { 0, 3 })
        {
            var name = WasmModuleSplitter.ExportPrefix + WasmModuleSplitter.FunctionName(function);
            Assert.Contains($"\"{name}\"", main, StringComparison.Ordinal);
            Assert.Contains($"\"{WasmModuleSplitter.ImportModule}\" \"{WasmModuleSplitter.FunctionName(function)}\"",
                piece, StringComparison.Ordinal);
        }
    }

    // A piece imports every tag and global of the main module, imported or defined, and its memory, imported here.
    [Fact]
    public void APieceImportsTheMainModulesTagsGlobalsAndImportedMemory()
    {
        var module = Module($$"""
            (module {{Common}}
              (import "env" "memory" (memory 1))
              (import "env" "fault" (tag $fault (param i32)))
              (import "env" "base" (global $base i32))
              (tag $other (param i32))
              (global $count (mut i32) (i32.const 0))
              (func $moved (type $i)
                (global.set $count (i32.add (global.get $base) (local.get 0)))
                (if (local.get 0) (then (throw $fault (local.get 0))))
                (if (i32.eqz (local.get 0)) (then (throw $other (i32.const 1))))
                (global.get $count))
              (func $caller (export "run") (type $v) (drop (call $moved (i32.const 2)))))
            """);

        var result = Split(module, [1]);

        Validate(result);
        var piece = Run("print", Assert.Single(result.Pieces).Module);
        foreach (var name in new[] { "tag0", "tag1", "global0", "global1", "memory", "table" })
            Assert.Contains($"\"{WasmModuleSplitter.ImportModule}\" \"{name}\"", piece, StringComparison.Ordinal);
    }

    // A piece calls its own functions directly, and another piece's through the main module's stand-in.
    [Fact]
    public void APieceCallsItsOwnFunctionsDirectlyAndAnotherPiecesThroughTheMainModule()
    {
        var module = Module($$"""
            (module {{Common}}
              (memory 1)
              (func $first (type $v) (call $own) (call $other))
              (func $own (type $v))
              (func $other (type $v))
              (func $run (export "run") (type $v) (call $first)))
            """);

        var result = WasmModuleSplitter.Split(new(module, [new("a", [1, 2]), new("b", [3])], 0));

        Validate(result);
        Assert.Equal([0, 2], result.Pieces.Select(piece => piece.FirstSlot));
        var first = Run("print", result.Pieces[0].Module);
        Assert.Contains($"\"{WasmModuleSplitter.FunctionName(3)}\"", first, StringComparison.Ordinal);
        Assert.DoesNotContain($"\"{WasmModuleSplitter.FunctionName(2)}\"", first, StringComparison.Ordinal);
    }

    private static WasmSplitResult Split(byte[] module, uint[] functions) =>
        WasmModuleSplitter.Split(new(module, [new("piece", [.. functions])], 0));

    // Each module the split wrote is valid on its own, the pieces importing what the main module exports.
    private static void Validate(WasmSplitResult result)
    {
        Run("validate", result.MainModule);
        foreach (var piece in result.Pieces) Run("validate", piece.Module);
    }

    private static byte[] Module(string text)
    {
        using var directory = new TemporaryDirectory();
        var source = Path.Combine(directory.Path, "module.wat");
        var output = Path.Combine(directory.Path, "module.wasm");
        File.WriteAllText(source, text);
        Tool("parse", source, "-o", output);
        return File.ReadAllBytes(output);
    }

    private static string Run(string command, byte[] module)
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "module.wasm");
        File.WriteAllBytes(path, module);
        return Tool(command, path);
    }

    private static string Tool(params string[] arguments)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("NETWASM_WASM_TOOLS_PATH") is { Length: > 0 } path
            ? path
            : "wasm-tools")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"wasm-tools {string.Join(' ', arguments)}: {error}");
        return output.Result;
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("netwasm-split-").FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
