// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Collections.Immutable;
using System.Diagnostics;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Metadata;
using NetWasm.Compiler.Splitting;
using NetWasm.Compiler.Wasm.Emission;
using NetWasm.Compiler.Wasm.Emission.Planning;

namespace NetWasm.Compiler.Tests.Splitting;

// The cutter takes each piece's functions by the methods they compiled from, a generic instance's by its name.
public sealed class CodeSplittingModuleCutterTests
{
    private static readonly AssemblyIdentity Assembly = new("Cut");
    private static readonly EntityKey Thrower = new(Assembly, 0x06000001);
    private static readonly EntityKey Moved = new(Assembly, 0x06000002);
    private static readonly EntityKey Run = new(Assembly, 0x06000004);
    private static readonly EntityKey NeverCompiled = new(Assembly, 0x06000009);

    // Function 0 throws while a piece is not loaded, 1 moves as a method, 2 as a generic instance, 3 runs them.
    private const string Text = """
        (module
          (memory 1)
          (func $thrower (param i32))
          (func $moved)
          (func $instance)
          (func $run (export "run") (call $moved) (call $instance)))
        """;

    private static readonly FunctionIndexMap Indices = new(
        ImmutableDictionary<EntityKey, WasmFunctionIndex>.Empty
            .Add(Thrower, new(0)).Add(Moved, new(1)).Add(Run, new(3)),
        ImmutableDictionary<string, WasmFunctionIndex>.Empty.Add("Parts.Sum<int>", new(2)),
        ImmutableDictionary<string, WasmFunctionIndex>.Empty,
        ImmutableDictionary<EntityKey, WasmFunctionIndex>.Empty);

    // A method or instance that compiled to no function (inlined everywhere) has nothing to move.
    [Fact]
    public void APieceTakesItsMethodsAndGenericInstancesFunctions()
    {
        var emitted = new WasmModuleEmissionResult(Module(), 0) { FunctionIndices = Indices };
        var partition = new CodeSplittingPartition(
            [new CodeSplittingPiecePlan("charts", [Moved], [Moved, NeverCompiled], ["Parts.Sum<int>", "Parts.Gone<int>"])],
            Thrower);

        var (main, pieces) = CodeSplittingModuleCutter.Cut(partition, emitted, key => key == Moved ? "Charts.Draw" : "?");

        var piece = Assert.Single(pieces);
        Assert.Equal(("charts", 2), (piece.Name, piece.FunctionCount));
        Assert.Equal(["Charts.Draw", "Parts.Sum<int>"], piece.Methods);
        Assert.NotEqual(emitted.Module, main);
    }

    // Without the method indices, or without LazyModuleHost.ThrowNotLoaded among them, the module cannot be cut.
    [Fact]
    public void AModuleWithoutItsIndicesOrThrowerCannotBeCut()
    {
        var module = Module();
        var partition = new CodeSplittingPartition([new CodeSplittingPiecePlan("charts", [Moved], [Moved], [])], Thrower);

        Assert.Throws<InvalidOperationException>(() =>
            CodeSplittingModuleCutter.Cut(partition, new WasmModuleEmissionResult(module, 0), _ => ""));
        foreach (var thrower in new EntityKey?[] { null, NeverCompiled })
        {
            var exception = Assert.Throws<CompilerException>(() => CodeSplittingModuleCutter.Cut(
                partition with { NotLoaded = thrower },
                new WasmModuleEmissionResult(module, 0) { FunctionIndices = Indices }, _ => ""));
            Assert.Equal(DiagnosticCode.CompilerInvariant, exception.Diagnostic.Code);
        }
    }

    // The reader stubs a piece's lambda whether it is read by its definition or as an instance, and reads every other
    // body as the reader it decorates.
    [Fact]
    public void TheStubbingReaderStubsAPiecesLambdasAndReadsTheRestAsItIs()
    {
        var lambda = Method(Moved, CliValueKind.I4);
        var other = Method(Run, CliValueKind.Void);
        var unknown = Instance(Method(Thrower, CliValueKind.ManagedReference));
        var reader = new StubbingMethodBodyReader(new Bodies(), new CodeSplittingStubs(new HashSet<EntityKey> { Moved }, unknown));

        foreach (var stubbed in new[] { reader.ReadMethodBody(lambda), reader.ReadMethodBody(Instance(lambda)) })
        {
            Assert.Equal([CilOperation.Call, CilOperation.UnboxAny, CilOperation.Return],
                stubbed.Instructions.Select(instruction => instruction.Operation));
        }
        Assert.Equal([CilOperation.Nop], reader.ReadMethodBody(other).Instructions.Select(instruction => instruction.Operation));
        Assert.Equal([CilOperation.Nop],
            reader.ReadMethodBody(Instance(other)).Instructions.Select(instruction => instruction.Operation));
        Assert.Throws<ArgumentNullException>(() => new StubbingMethodBodyReader(null!, new CodeSplittingStubs(new HashSet<EntityKey>(), unknown)));
        Assert.Throws<ArgumentNullException>(() => new StubbingMethodBodyReader(new Bodies(), null!));
    }

    private static MethodDefinitionModel Method(EntityKey key, CliValueKind result) =>
        new(key, new(Assembly, 0x02000001), "M", true, MethodSignatureModel.Create(CliTypeIdentity.FromStackKind(result)), 1);

    private static MethodInstanceModel Instance(MethodDefinitionModel method) =>
        new(method, CliTypeIdentity.Named(Assembly, "", "Parts", isValueType: false), [], method.Signature);

    private sealed class Bodies : IMethodBodyReader
    {
        public CilMethodBody ReadMethodBody(MethodDefinitionModel method) =>
            new(method, 1, [], [new CilInstruction(0, 1, CilOperation.Nop, new CilOperand.None())]);

        public CilMethodBody ReadMethodBody(MethodInstanceModel method) => ReadMethodBody(method.Definition);
    }

    private static byte[] Module()
    {
        var directory = Directory.CreateTempSubdirectory("netwasm-cut-").FullName;
        try
        {
            var source = Path.Combine(directory, "module.wat");
            var output = Path.Combine(directory, "module.wasm");
            File.WriteAllText(source, Text);
            var start = new ProcessStartInfo(
                Environment.GetEnvironmentVariable("NETWASM_WASM_TOOLS_PATH") is { Length: > 0 } tools ? tools : "wasm-tools")
            {
                RedirectStandardError = true,
            };
            foreach (var argument in new[] { "parse", source, "-o", output }) start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, error);
            return File.ReadAllBytes(output);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
