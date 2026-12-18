// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using NetWasm.Compiler.ComponentModel;
using NetWasm.Compiler.Core;
using NetWasm.TestInfrastructure;

namespace NetWasm.Compiler.Tests;

using static CompilerTestSupport;

// Pay to play for [DynamicallyAccessedMembers] on parameters: a method whose parameters ask only for members other than
// constructors inlines as any method does, whether its body reads the annotated argument or not, so a program pays no
// call for the annotation. The types such a call passed are still marked: the analysis of marked members reads every
// site in the IL that wrote it (IOriginalBodyReader), the caller's call included. Here Point is marked only through the
// two inlined calls, for properties by one and methods by the other, and lookups through GetType(), whose value no
// annotation names, find them as desktop .NET does. Both helpers ask to be inlined, so every level that inlines managed
// methods (O1, O2, O3, Oz) takes both.
// The other way round, a type a program passes only to an unannotated parameter is marked at no level, though the
// levels that reduce constant arguments (O2, O3, Os, Oz) specialize the helper for it, so that its copy passes
// typeof(Pair) to the annotated parameter: as the program is written the helper passes a parameter, which marks nothing,
// as the trimmer reads it (IL2067). Desktop .NET differs, as it does for any type no annotation marks: it finds Pair's
// fields.
public sealed partial class AnnotatedParameterInliningCompilationTests
{
    private const string Source = """
        using System;
        using System.Diagnostics.CodeAnalysis;
        using System.Runtime.CompilerServices;
        namespace AnnotatedInlining;

        public struct Point
        {
            public int X { get; set; }
            public int Area() => X * X;
        }

        public static class Helpers
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public static int Unread([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] Type type,
                int value) => value + 1;

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public static int Read([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] Type type,
                int value) => value + (type.IsValueType ? 2 : 3);
        }

        public struct Pair
        {
            public int First;
            public int Second;
        }

        public static class Unannotated
        {
            public static int Mark([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] Type type) =>
                type.IsValueType ? 1 : 2;

            public static int Through(Type type) => Mark(type);

            // 0 when Pair's fields are out of reach, as nothing marks Pair.
            public static int Specialized()
            {
                object pair = new Pair();
                try
                {
                    return Through(typeof(Pair)) - 1 + pair.GetType().GetFields().Length + 1000;
                }
                catch (PlatformNotSupportedException)
                {
                    return 0;
                }
            }
        }

        public static class EntryPoint
        {
            public static int Run(int input)
            {
                object point = new Point();
                var property = point.GetType().GetProperty("X");
                var method = point.GetType().GetMethod("Area");
                return Helpers.Unread(typeof(Point), input) + Helpers.Read(typeof(Point), 0) - 2 +
                    (property is null ? 100 : property.Name.Length - 1) + (method is null ? 200 : 0) +
                    Unannotated.Specialized();
            }
        }
        """;

    public static TheoryData<FinalWasmOptimization, WasmTarget> Levels()
    {
        var data = new TheoryData<FinalWasmOptimization, WasmTarget>();
        foreach (var (target, optimization) in OptimizationLevels.Every)
        {
            data.Add(optimization, target);
        }
        return data;
    }

    // Every level a program ships at gives the same answer (OptimizationLevels.Every).
    [Theory]
    [MemberData(nameof(Levels))]
    public void AMethodWhoseArgumentsAskForMembersInlinesAndStillMarksWhatItWasPassed(FinalWasmOptimization optimization, WasmTarget target)
    {
        using var assets = TestAssets.Create();
        var assembly = assets.CompileOptimizedSource($"AnnotatedInlining_{optimization}_{target}", Source);
        var result = NetWasmCompiler.Compile(new CompilerOptions(assembly, [assets.CoreLib],
            "AnnotatedInlining.EntryPoint", "Run", [], Target: target, Optimization: optimization));
        var module = Path.Combine(assets.Directory, "application.wasm");
        File.WriteAllBytes(module, result.ApplicationModule);
        using var services = new ServiceCollection().AddNetWasmCompiler().BuildServiceProvider();
        var printed = services.GetRequiredService<IWasmTools>().Run("print", module);
        Assert.True(printed.ExitCode == 0, printed.StandardError);
        var functions = FunctionNames().Matches(printed.StandardOutput).Select(static name => name.Value).ToArray();

        // None, O0 and Os inline no managed method (WasmOptimizationSettingsResolver); the other levels take both. The
        // helpers are then named only by the methods their callers copied in, which give marks and nothing else: neither
        // helper is reached, so neither is a function of the module.
        if (optimization is not (FinalWasmOptimization.None or FinalWasmOptimization.O0 or FinalWasmOptimization.Os))
        {
            Assert.DoesNotContain(functions, static name => name.Contains("Helpers::Unread", StringComparison.Ordinal));
            Assert.DoesNotContain(functions, static name => name.Contains("Helpers::Read", StringComparison.Ordinal));
        }
        Assert.Equal(42, ExecuteWithStandardWasiNode(result.ApplicationModule, assets.Directory, 41, target,
            result.StaticDataEnd));
    }

    [GeneratedRegex(@"\(func \$\S+")]
    private static partial Regex FunctionNames();
}
