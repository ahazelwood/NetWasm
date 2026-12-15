// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Security.Cryptography;
using NetWasm.Compiler.ComponentModel;
using NetWasm.Compiler.Core;
using NetWasm.TestInfrastructure;

namespace NetWasm.Compiler.Tests;

// Sizes for pay-to-play tests: what a feature adds to the module of a program that reaches it, and that a program
// that doesn't reach it stays as it was. Every size is of the application module compiled at Oz, as a Release build
// ships it. A test compile keeps the "name" custom section, which a shipped module doesn't carry, so each size is
// given twice: the raw module, and the module without its custom sections, which is the part that ships.
internal static class PayToPlaySize
{
    internal readonly record struct ModuleSize(int Raw, int WithoutCustomSections, string Sha256);

    internal readonly record struct TypeCost(double Raw, double WithoutCustomSections);

    private static ReadOnlySpan<byte> Header => [0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00];

    internal static ModuleSize Measure(byte[] module)
    {
        ArgumentNullException.ThrowIfNull(module);
        return new ModuleSize(module.Length, WithoutCustomSections(module).Length,
            Convert.ToHexStringLower(SHA256.HashData(module)));
    }

    // Compiles a program whose entry point is a static int Run(int), as the size tests write them.
    internal static byte[] Compile(string source, string entryTypeName, string entryMethodName = "Run")
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(entryTypeName);
        using var assets = TestAssets.Create();
        var assembly = assets.CompileSource("PayToPlay" + Convert.ToHexStringLower(SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(source)))[..16], source);
        return NetWasmCompiler.Compile(new CompilerOptions(assembly, [assets.CoreLib], entryTypeName, entryMethodName,
            [], Optimization: FinalWasmOptimization.Oz)).ApplicationModule;
    }

    // What each type adds: the program written for m types against the program written for n, divided by m - n.
    internal static TypeCost CostPerType(Func<int, string> source, string entryTypeName, int n, int m)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegative(n);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(m, n);
        var fewer = Measure(Compile(source(n), entryTypeName));
        var more = Measure(Compile(source(m), entryTypeName));
        return new TypeCost((more.Raw - fewer.Raw) / (double)(m - n),
            (more.WithoutCustomSections - fewer.WithoutCustomSections) / (double)(m - n));
    }

    internal const string HelloSource = """
        namespace PayToPlayHello;

        public static class EntryPoint
        {
            public static void Main() => global::System.Console.WriteLine("hello");
        }
        """;

    // Hello as a console executable, the program every feature must leave byte-identical.
    internal static byte[] CompileHello()
    {
        using var assets = TestAssets.Create();
        var assembly = assets.CompileSource("PayToPlayHello", HelloSource);
        return NetWasmCompiler.Compile(new CompilerOptions(assembly, [assets.CoreLib], "PayToPlayHello.EntryPoint",
            "Main", [], WasmTarget.Wasm32,
            WitPath: Path.Combine(assets.Root, "wit", "netwasm-platform-1.0.0"),
            WitWorld: "netwasm:platform/platform@1.0.0",
            EntryPointKind: CompilerEntryPointKind.ManagedExecutable,
            Optimization: FinalWasmOptimization.Oz)).ApplicationModule;
    }

    internal static ModuleSize Hello() => Measure(CompileHello());

    // The module with every custom section (id 0) left out and every other section kept as it is. A module that is
    // not well formed at the section level is rejected rather than measured.
    internal static byte[] WithoutCustomSections(byte[] module)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (module.Length < Header.Length || !module.AsSpan(0, Header.Length).SequenceEqual(Header))
        {
            throw new InvalidDataException("The bytes are not a WebAssembly 1 module.");
        }
        using var kept = new MemoryStream(module.Length);
        kept.Write(Header);
        var at = Header.Length;
        while (at < module.Length)
        {
            var start = at;
            var id = module[at++];
            var size = ReadSize(module, ref at);
            if (size > module.Length - at)
            {
                throw new InvalidDataException($"Section {id} at offset {start} runs past the end of the module.");
            }
            at += (int)size;
            if (id != 0) kept.Write(module, start, at - start);
        }
        return kept.ToArray();
    }

    private static uint ReadSize(byte[] module, ref int at)
    {
        var value = 0u;
        for (var shift = 0; ; shift += 7)
        {
            if (at >= module.Length) throw new InvalidDataException("A section size runs past the end of the module.");
            var next = module[at++];
            // The fifth byte holds the top four bits and ends the number.
            if (shift == 28 && next > 0x0F) throw new InvalidDataException("A section size does not fit in 32 bits.");
            value |= (uint)(next & 0x7F) << shift;
            if (next < 0x80) return value;
        }
    }
}
