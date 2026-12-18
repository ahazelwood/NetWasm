// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using NetWasm.Compiler.ComponentModel;

namespace NetWasm.Compiler.Tests.Correctness;

// Expression.Compile() reads a field or getter whose type is a nullable struct (a user struct, decimal, DateTime, or a
// struct holding a reference) as desktop .NET does: on objects, structs, statics and closures, null or not, through
// coalescing and conversion. A getter's struct that holds the only reference to a new object keeps it across the
// collections that follow (inputs 20 to 22; the class runs under GC stress too). Each case returns its result, or a
// code for the exception it threw.
public sealed class ExpressionNullableStructResultCorpusTests(CorrectnessTestRunner runner)
{
    public static TheoryData<FinalWasmOptimization> Levels =>
    [
        FinalWasmOptimization.O0, FinalWasmOptimization.O1, FinalWasmOptimization.O3, FinalWasmOptimization.Os,
        FinalWasmOptimization.Oz,
    ];

    [Theory]
    [MemberData(nameof(Levels))]
    public void NullableStructMembersCompileAndRunAsDesktopDoes(FinalWasmOptimization optimization) =>
        runner.Run(new("ExpressionNullableStructResult" + optimization, "ExpressionNullableStructResult", Source,
            [.. Enumerable.Range(0, 23)])
        {
            ReportAllMismatches = true,
            Optimization = optimization,
            ExecuteWasm64 = optimization == FinalWasmOptimization.O0,
            ExecuteOptimizedWasm = optimization is not (FinalWasmOptimization.None or FinalWasmOptimization.O0),
        });

    private const string Source = """
        #nullable disable
        using System;
        using System.Linq.Expressions;
                namespace ExpressionNullableStructResult;

        public struct Inner
        {
            public int Count;
            public long Wide;
            public Inner(int count) { Count = count; Wide = (long)count << 33; }
        }

        public struct Named
        {
            public string Name;
            public int Rank;
            public Named(string name, int rank) { Name = name; Rank = rank; }
        }

        public struct Outer
        {
            public Inner? Nested;
        }

        public sealed class Holder
        {
            public static Inner? Shared;
            public Inner? Nested;
            public Named? Label;
            public decimal? Price;
            public DateTime? When;
            public Inner? NestedProperty => Nested;
            public decimal? PriceProperty => Price;
            public Named? LabelProperty => Label;
            public Named? FreshLabel => new Named(new string('q', 6), 4);
            public Named? NoLabel => null;
        }

        public static class EntryPoint
        {
            public static int Trace() => 0;

            // An exception as a code, by its exact type: a NetWasm program keeps type names only where read.
            private static int Code(Func<int> body)
            {
                try { return body(); }
                catch (Exception e)
                {
                    var type = e.GetType();
                    if (type == typeof(InvalidOperationException)) return -1001;
                    if (type == typeof(NullReferenceException)) return -1003;
                    if (type == typeof(NotSupportedException)) return -1005;
                    if (type == typeof(PlatformNotSupportedException)) return -1006;
                    if (type == typeof(InvalidCastException)) return -1007;
                    return -1099;
                }
            }

            private static int Of(Inner? value) => value is { } inner ? inner.Count * 10 + (int)(inner.Wide >> 33) : -1;
            private static int Of(Named? value) => value is { } named ? named.Name.Length * 100 + named.Rank : -1;
            private static int Of(decimal? value) => value is { } price ? (int)(price * 100m) : -1;

            private static int Read<T>(Expression<Func<Holder, T>> read, Holder holder, Func<T, int> of) =>
                Code(() => of(read.Compile()(holder)));

            private static Holder Full() => new()
            {
                Nested = new Inner(4),
                Label = new Named("seven", 2),
                Price = 12.34m,
                When = new DateTime(2026, 12, 18, 9, 30, 0),
            };

            public static int Run(int input) => input switch
            {
                // Fields of an object, set and null.
                0 => Read(h => h.Nested, Full(), Of),
                1 => Read(h => h.Nested, new Holder(), Of),
                2 => Read(h => h.Price, Full(), Of),
                3 => Read(h => h.Price, new Holder(), Of),
                4 => Read(h => h.When, Full(), w => w is { } when ? when.Day * 100 + when.Minute : -1),
                5 => Read(h => h.Label, Full(), Of),
                6 => Read(h => h.Label, new Holder(), Of),
                // Getters: a struct without references, and decimal.
                7 => Read(h => h.NestedProperty, Full(), Of),
                8 => Read(h => h.PriceProperty, Full(), Of),
                // A getter of a struct holding a reference.
                9 => Read(h => h.LabelProperty, Full(), Of),
                // A static field, a struct receiver, and a null receiver.
                10 => StaticField(),
                11 => Code(() => Of(((Expression<Func<Outer, Inner?>>)(o => o.Nested)).Compile()(
                    new Outer { Nested = new Inner(6) }))),
                12 => Read(h => h.Nested, null, Of),
                // Closures read the captured value when called, not when compiled.
                13 => Closure(),
                14 => NamedClosure(),
                // Coalescing and conversion.
                15 => Read(h => h.Nested ?? new Inner(9), new Holder(), i => Of(i)),
                16 => Read(h => h.Nested ?? new Inner(9), Full(), i => Of(i)),
                17 => Read(h => (Inner)h.Nested, Full(), i => Of(i)),
                18 => Read(h => (Inner)h.Nested, new Holder(), i => Of(i)),
                19 => Read(h => h.Label ?? new Named("none", 1), new Holder(), n => Of(n)),
                // A getter's struct holding the only reference to a new string, null, and many such reads with
                // collections between them.
                20 => Read(h => h.FreshLabel, new Holder(), Of),
                21 => Read(h => h.NoLabel, new Holder(), Of),
                22 => FreshLabelsSurviveCollections(),
                _ => -9999,
            };

            private static int StaticField()
            {
                Expression<Func<Inner?>> read = () => Holder.Shared;
                var compiled = read.Compile();
                var before = Of(compiled());
                Holder.Shared = new Inner(3);
                var after = Of(compiled());
                Holder.Shared = null;
                return before * 1000 + after;
            }

            private static int Closure()
            {
                Inner? captured = null;
                Expression<Func<Inner?>> read = () => captured;
                var compiled = read.Compile();
                var before = Of(compiled());
                captured = new Inner(8);
                return before * 1000 + Of(compiled());
            }

            private static int NamedClosure()
            {
                Named? captured = new Named("ab", 5);
                Expression<Func<Named?>> read = () => captured;
                var compiled = read.Compile();
                var before = Of(compiled());
                captured = null;
                return before * 1000 + Of(compiled());
            }

            private static int FreshLabelsSurviveCollections()
            {
                Expression<Func<Holder, Named?>> read = h => h.FreshLabel;
                var compiled = read.Compile();
                var holder = new Holder();
                var total = 0;
                for (var i = 0; i < 200; i++)
                {
                    var label = compiled(holder);
                    if (i % 50 == 0) GC.Collect();
                    total += Of(label);
                }
                return total;
            }
        }
        """;
}
