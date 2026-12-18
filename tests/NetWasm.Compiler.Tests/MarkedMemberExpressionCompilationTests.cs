// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Collections.Immutable;
using NetWasm.Compiler.ComponentModel;
using NetWasm.Compiler.Core;
using NetWasm.TestInfrastructure;
using static NetWasm.Compiler.Tests.CompilerTestSupport;

namespace NetWasm.Compiler.Tests;

// Expression trees built at run time from members a lookup found (the shape of Dynamic LINQ and rule engines): the
// member lists put each marked member's descriptor in the program, and the expression interpreter runs it. A property
// read and written, a method called and a field read and assigned answer as desktop .NET 11 does, at every optimization
// level; a type nothing marks still throws PlatformNotSupportedException at its lookup, before any expression exists.
// On desktop the program returns 5: everything up to that refusal answers alike there.
public sealed class MarkedMemberExpressionCompilationTests
{
    private const string Source = """
        using System;
        using System.Linq.Expressions;
        using System.Reflection;
        using System.Runtime.CompilerServices;
        namespace Exprs;

        public class Order
        {
            public string Name { get; set; } = "none";
            public int Count;
            public int Total(int extra) => Count * 10 + extra;
        }

        public class Hidden
        {
            public int Value { get; set; }
        }

        public static class EntryPoint
        {
            // A receiver whose type the compiler cannot see: nothing marks Hidden for its lookup.
            [MethodImpl(MethodImplOptions.NoInlining)]
            private static Type Hide(Type type) => type;

            public static int Run(int input)
            {
                var order = new Order { Name = "widget", Count = 3 };
                var x = Expression.Parameter(typeof(Order), "x");
                var nameProperty = typeof(Order).GetProperty("Name")!;
                var name = Expression.Lambda<Func<Order, string>>(Expression.Property(x, nameProperty), x).Compile();
                if (name(order) != "widget") return 1;
                var text = Expression.Parameter(typeof(string), "text");
                var rename = Expression.Lambda<Action<Order, string>>(
                    Expression.Assign(Expression.Property(x, nameProperty), text), x, text).Compile();
                rename(order, "gadget");
                if (order.Name != "gadget") return 2;
                var total = Expression.Lambda<Func<Order, int>>(
                    Expression.Call(x, typeof(Order).GetMethod("Total")!, Expression.Constant(input - 34)), x).Compile();
                if (total(order) != 37) return 3;
                var count = typeof(Order).GetField("Count")!;
                var read = Expression.Lambda<Func<Order, int>>(Expression.Field(x, count), x).Compile();
                if (read(order) != 3) return 4;
                var value = Expression.Parameter(typeof(int), "value");
                var assign = Expression.Lambda<Action<Order, int>>(
                    Expression.Assign(Expression.Field(x, count), value), x, value).Compile();
                assign(order, 9);
                if (order.Count != 9 || read(order) != 9) return 6;
                try
                {
                    _ = Hide(typeof(Hidden)).GetProperty("Value");
                    return 5;
                }
                catch (PlatformNotSupportedException e) when (e.Message.Contains("Exprs.Hidden"))
                {
                }
                return input + 1;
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
    public void ExpressionsOverFoundMembersRunAsOnDotNet(WasmTarget target, FinalWasmOptimization optimization)
    {
        using var assets = TestAssets.Create();
        var assembly = assets.CompileSource($"Exprs{target}{optimization}", Source);
        // The refusal names the type: the name comes from the type symbols sidecar.
        var result = NetWasmCompiler.Compile(CreateReactorOptions(assets, assembly, "Exprs.EntryPoint", "Run", target) with
        {
            Optimization = optimization,
            EmitTypeNames = true,
        });

        Assert.Equal(42, ExecuteWithStandardWasiNode(result.ApplicationModule, assets.Directory, 41, target,
            result.StaticDataEnd, ImmutableDictionary<string, string>.Empty, null, typeSymbols: result.TypeSymbols!.Bytes));
    }
}
