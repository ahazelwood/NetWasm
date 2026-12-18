// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using NetWasm.Compiler.ComponentModel;
using NetWasm.Compiler.Core;
using NetWasm.TestInfrastructure;
using static NetWasm.Compiler.Tests.CompilerTestSupport;

namespace NetWasm.Compiler.Tests;

// A type whose Type object the program first makes after the member tables are lowered. The compiler rewrites the bodies
// that call MarkedMembers' placeholders, and a rewritten body keeps the comparisons with a typeof that an earlier closure
// build folded (TypeSwitchFolder); so those bodies compare with no typeof of a type the program may make late. Here a
// lookup with flags known only at run time reaches MarkedMembers.DefaultValue in the first build, while the first read
// of a Type static (Type.EmptyTypes, whose initializer makes Missing through Type.Missing) is in a constructor two
// activations deep: the program makes Missing only in the third build. It compiles and answers as desktop .NET 11 does
// at every optimization level.
public sealed class MarkedMemberLateTypeCompilationTests
{
    private const string Source = """
        using System;
        using System.Reflection;
        namespace LateType;

        public class Shape
        {
            public static int Scale(int x = 3) => x;
        }

        // Constructed only through Activator.CreateInstance: Outer's body joins the program once the first activation
        // is lowered, and Inner's, the first read of a Type static, once Outer's is.
        public class Outer
        {
            public int Count = Activator.CreateInstance(typeof(Inner)) is Inner inner ? inner.Count : -1;
        }

        public class Inner
        {
            public int Count = Type.EmptyTypes.Length + 1;
        }

        public static class EntryPoint
        {
            public static int Run(int input)
            {
                // Flags known only at run time: the optional-parameter check reaches MarkedMembers.DefaultValue.
                var flags = BindingFlags.Public | BindingFlags.Static |
                    (input > 0 ? BindingFlags.InvokeMethod | BindingFlags.OptionalParamBinding : BindingFlags.Default);
                var found = typeof(Shape).GetMethod("Scale", flags, null, new Type[input - 41], null);
                if (Activator.CreateInstance(typeof(Outer)) is not Outer outer || outer.Count != 1) return 2;
                return found is null ? 1 : input + 1;
            }
        }
        """;

    public static TheoryData<WasmTarget, FinalWasmOptimization> Levels()
    {
        var data = new TheoryData<WasmTarget, FinalWasmOptimization>();
        foreach (var (target, optimization) in OptimizationLevels.Every)
        {
            data.Add(target, optimization);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Levels))]
    public void ATypeFirstMadeAfterTheTablesAreLoweredCompiles(WasmTarget target, FinalWasmOptimization optimization)
    {
        using var assets = TestAssets.Create();
        var assembly = assets.CompileSource($"LateType{target}{optimization}", Source);
        var result = NetWasmCompiler.Compile(CreateReactorOptions(assets, assembly, "LateType.EntryPoint", "Run", target) with
        {
            Optimization = optimization,
        });

        Assert.Equal(42, ExecuteWithStandardWasiNode(result.ApplicationModule, assets.Directory, 41, target,
            result.StaticDataEnd));
    }
}
