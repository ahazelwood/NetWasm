// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using NetWasm.Compiler.ComponentModel;
using NetWasm.Compiler.ComponentModel.Optimization;
using NetWasm.Compiler.Core;
using NetWasm.TestInfrastructure;
using static NetWasm.Compiler.Tests.CompilerTestSupport;

namespace NetWasm.Compiler.Tests;

// Activator.CreateInstance(Type) and CreateInstance(Type, bool) construct the types the program passes where .NET's
// trimming annotations ask for constructors: a parameter or field marked [DynamicallyAccessedMembers] with
// PublicParameterlessConstructor, PublicConstructors, NonPublicConstructors or All, given a typeof (Activator's own
// parameter is one), also through a generic method specialized for its argument. Each such type constructs as on .NET,
// failures included; any other type throws PlatformNotSupportedException, as a Native AOT app gets no constructor for
// it. The expected results are desktop .NET 11's, except where a case says NetWasm differs. Each case returns 0 when
// the program sees what it expects.
public sealed class AnnotatedActivationCompilationTests
{
    private const string Source = """
        using System;
        using System.Diagnostics.CodeAnalysis;
        using System.Reflection;
        using System.Runtime.CompilerServices;

        namespace Activation;

        public class Plain { public static int Made; public Plain() => Made++; }
        public class Hidden { private Hidden() { } }
        public abstract class Abstract { }
        public interface IShape { }
        public class NoDefault { public NoDefault(int value) { } }
        public class Throws { public Throws() => throw new InvalidOperationException("constructor"); }
        public struct Valued { public int X; public Valued() => X = 7; }
        public struct Zero { public int X; }
        public class Box<T> { public T? Value; }
        public class ViaField { }
        public class ViaGeneric { }
        public class Unannotated { }
        public class OnlyProperties { public int A { get; set; } }
        public class OnlyTagged { }
        public delegate void Callback();
        public class ViaAsync { }
        public class PrivateOnly { private PrivateOnly() { } }
        public class Unmarked { public static int Made; public Unmarked() => Made++; }
        public class Fresh { }
        public struct Pair<T> { public T A; }
        public struct ThrowsValue { public int X; public ThrowsValue() => throw new InvalidOperationException("value"); }
        public class ThrowsMissing { public ThrowsMissing() => throw new MissingMethodException("inner"); }
        public class JoinFirst { }
        public class JoinSecond { }
        public class PathA { }
        public class PathB { }
        public class PathC { }
        public class ViaStatic { }
        public class ViaStaticOther { }
        public class ViaNested { }
        public class Element0 { }
        public class Element1 { }
        public class KeptInOuter { }

        public static class Switch { public static bool On = true; }

        public static class Holder
        {
            public static readonly Type Kept = typeof(ViaStatic);
            public static readonly Type Copied = Kept;
            public static readonly Type Either = Switch.On ? typeof(ViaStaticOther) : Kept;
        }

        public static class Nested
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            public static object? Outer<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>() =>
                Inner<T>();

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static object? Inner<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>() =>
                Activator.CreateInstance(typeof(T));
        }
        public class ThrowsWrapped
        {
            public ThrowsWrapped() => throw new TargetInvocationException(new InvalidOperationException("wrapped"));
        }

        [AttributeUsage(AttributeTargets.Parameter)]
        public sealed class TagAttribute<T> : Attribute { }

        public static class Factory
        {
            [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
            public static Type? Stored;

            [MethodImpl(MethodImplOptions.NoInlining)]
            public static object? Make([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type type) =>
                Activator.CreateInstance(type);

            [MethodImpl(MethodImplOptions.NoInlining)]
            public static object? MakeAny([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.NonPublicConstructors)] Type type) =>
                Activator.CreateInstance(type, nonPublic: true);

            [MethodImpl(MethodImplOptions.NoInlining)]
            public static object? MakeAll([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] Type type) =>
                Activator.CreateInstance(type, (object?[]?)null);

            [MethodImpl(MethodImplOptions.NoInlining)]
            public static object? Generic<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>() =>
                Make(typeof(T));

            // Neither marks its argument: one asks for properties, the other's attribute is not the annotation.
            [MethodImpl(MethodImplOptions.NoInlining)]
            public static int Properties([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] Type type) =>
                type.Name.Length;

            [MethodImpl(MethodImplOptions.NoInlining)]
            public static int Tagged([Tag<int>] Type type) => type.Name.Length;

            // The await splits the method in two; the annotation is on the method as written.
            [MethodImpl(MethodImplOptions.NoInlining)]
            public static async System.Threading.Tasks.Task<object?> MakeLaterAsync(
                [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type type)
            {
                await System.Threading.Tasks.Task.CompletedTask;
                return Activator.CreateInstance(type);
            }

            // A Type the analysis cannot name: whichever the input picks.
            [MethodImpl(MethodImplOptions.NoInlining)]
            public static Type Pick(int input, Type first, Type second) => input > 1000 ? first : second;
        }

        public static class EntryPoint
        {
            public static int Run(int input)
            {
                // A multidimensional array's accessors are runtime-provided methods with no annotations to read.
                var grid = new int[2, 2];
                grid[1, 1] = input;
                try
                {
                    return Case(input) + grid[0, 0];
                }
                catch (Exception error)
                {
                    return 1000 + error.GetType().Name.Length;
                }
            }

            private static int Case(int input)
            {
                switch (input)
                {
                    case 0:
                        return Factory.Make(typeof(Plain)) is Plain && Plain.Made == 1 ? 0 : 1;
                    case 1:
                        return Activator.CreateInstance(typeof(Plain)) is Plain ? 0 : 1;
                    case 2:
                        return Factory.MakeAny(typeof(Hidden)) is Hidden ? 0 : 1;
                    case 3:
                        return Expect<MissingMethodException>(() => Factory.Make(typeof(Hidden)));
                    case 4:
                        return Expect<MissingMethodException>(() => Factory.Make(typeof(Abstract)));
                    case 5:
                        return Expect<MissingMethodException>(() => Factory.Make(typeof(IShape)));
                    case 6:
                        return Expect<MissingMethodException>(() => Factory.Make(typeof(NoDefault)));
                    case 7:
                        try { Factory.Make(typeof(Throws)); return 1; }
                        catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException) { return 0; }
                    case 8:
                        return Factory.Make(typeof(Valued)) is Valued { X: 7 } ? 0 : 1;
                    case 9:
                        return Factory.Make(typeof(Zero)) is Zero { X: 0 } ? 0 : 1;
                    case 10:
                        return Factory.Make(typeof(int?)) is null ? 0 : 1;
                    case 11:
                        return Factory.Generic<Box<int>>() is Box<int> ? 0 : 1;
                    case 12:
                        return Factory.Generic<ViaGeneric>() is ViaGeneric ? 0 : 1;
                    case 13:
                        Factory.Stored = typeof(ViaField);
                        return Activator.CreateInstance(Factory.Stored) is ViaField ? 0 : 1;
                    case 14:
                        return Factory.MakeAll(typeof(Plain)) is Plain &&
                            Activator.CreateInstance(typeof(Plain), Array.Empty<object>()) is Plain ? 0 : 1;
                    case 15:
                        return Expect<ArgumentNullException>(() => Activator.CreateInstance((Type)null!)) +
                            Expect<ArgumentNullException>(() => Activator.CreateInstance((Type)null!, true));
                    case 16:
                        return Expect<MissingMethodException>(() => Factory.Make(typeof(string))) +
                            Expect<MissingMethodException>(() => Factory.Make(typeof(int[])));
                    case 17:
                        return Expect<ArgumentException>(() => Factory.Make(typeof(Callback)));
                    // Either arm of a conditional is passed, so both are marked.
                    case 18:
                        return (Activator.CreateInstance(input > 1000 ? typeof(JoinFirst) : typeof(JoinSecond)) is JoinSecond ? 0 : 1) +
                            (Activator.CreateInstance(input < 1000 ? typeof(JoinFirst) : typeof(JoinSecond)) is JoinFirst ? 0 : 1);
                    // NetWasm differs from desktop here: desktop constructs any type it is given. Neither an annotation
                    // for properties nor another attribute on the parameter marks a type, and a Type returned by a method
                    // no annotation covers (Pick) names none.
                    case 19:
                        return (Factory.Properties(typeof(OnlyProperties)) > 0 ? 0 : 1) +
                            (Factory.Tagged(typeof(OnlyTagged)) > 0 ? 0 : 1) +
                            Expect<PlatformNotSupportedException>(() =>
                                Activator.CreateInstance(Factory.Pick(input, typeof(OnlyProperties), typeof(OnlyTagged))));
                    // CreateInstance(Type, params object[]) marks the type's public constructors and binds to them.
                    case 20:
                        return Activator.CreateInstance(typeof(NoDefault), 1) is NoDefault ? 0 : 1;
                    case 21:
                        return Factory.MakeLaterAsync(typeof(ViaAsync)).GetAwaiter().GetResult() is ViaAsync ? 0 : 1;
                    // A value type constructs with nonPublic true or false; Nullable<T> gives null either way.
                    case 22:
                        return (Activator.CreateInstance(typeof(Valued), true) is Valued { X: 7 } ? 0 : 1) +
                            (Activator.CreateInstance(typeof(Valued), false) is Valued { X: 7 } ? 0 : 1) +
                            (Activator.CreateInstance(typeof(Zero), true) is Zero { X: 0 } ? 0 : 1) +
                            (Activator.CreateInstance(typeof(Valued?), true) is null ? 0 : 1);
                    // A constructor's exception is wrapped once, whatever it is, through every overload.
                    case 23:
                        return Wrapped<InvalidOperationException>(() => Activator.CreateInstance(typeof(Throws), true)) +
                            Wrapped<InvalidOperationException>(() => Factory.MakeAll(typeof(Throws))) +
                            Wrapped<InvalidOperationException>(() => Factory.Make(typeof(ThrowsValue)));
                    case 24:
                        return Wrapped<MissingMethodException>(() => Factory.Make(typeof(ThrowsMissing))) +
                            Wrapped<TargetInvocationException>(() => Factory.Make(typeof(ThrowsWrapped)));
                    // A generic value type without a constructor is its zero value; each call constructs a new object.
                    case 25:
                        return (Factory.Make(typeof(Pair<long>)) is Pair<long> { A: 0 } ? 0 : 1) +
                            (Factory.Make(typeof(Fresh)) is Fresh first && Factory.Make(typeof(Fresh)) is Fresh second &&
                                !ReferenceEquals(first, second) ? 0 : 1);
                    case 26:
                        return Expect<MissingMethodException>(() => Activator.CreateInstance(typeof(Abstract), true)) +
                            Expect<MissingMethodException>(() => Activator.CreateInstance(typeof(IShape), true)) +
                            Expect<MissingMethodException>(() => Activator.CreateInstance(typeof(NoDefault), true));
                    // NetWasm differs from desktop from here too.
                    // A private constructor is reached only for a type an annotation marks with NonPublicConstructors:
                    // PrivateOnly reaches only a PublicParameterlessConstructor annotation, so nonPublic: true finds no
                    // constructor, as on Native AOT; desktop constructs it.
                    case 27:
                        return Expect<MissingMethodException>(() => Factory.Make(typeof(PrivateOnly))) +
                            Expect<MissingMethodException>(() =>
                                Activator.CreateInstance(Factory.Pick(input, typeof(Plain), typeof(PrivateOnly)), true));
                    // An object's GetType() is not an annotated source: a class the program allocates and constructs
                    // directly is still not constructed by Type, and its constructor does not run.
                    case 28:
                        return Expect<PlatformNotSupportedException>(() =>
                            Activator.CreateInstance(new Unmarked().GetType())) + (Unmarked.Made == 1 ? 0 : 1);
                    // A pointer type and an open generic type have no constructor: neither is constructed, so both throw
                    // PlatformNotSupportedException; desktop throws NotSupportedException and ArgumentException.
                    case 29:
                        return Expect<PlatformNotSupportedException>(() => Factory.Make(typeof(int*))) +
                            Expect<PlatformNotSupportedException>(() => Factory.Make(typeof(Box<>)));
                    // A local assigned on several paths is each of them.
                    case 30:
                    {
                        Type type;
                        if (input > 1000) type = typeof(PathA);
                        else if (input > 500) type = typeof(PathB);
                        else type = typeof(PathC);
                        return Activator.CreateInstance(type) is PathC ? 0 : 1;
                    }
                    // A static readonly field holds what its initializer stores: a typeof, another such field, either of them.
                    case 31:
                        return (Activator.CreateInstance(Holder.Kept) is ViaStatic ? 0 : 1) +
                            (Activator.CreateInstance(Holder.Copied) is ViaStatic ? 0 : 1) +
                            (Activator.CreateInstance(Holder.Either) is ViaStaticOther ? 0 : 1);
                    // typeof(T) in a generic method another forwards its argument to.
                    case 32:
                        return Nested.Outer<ViaNested>() is ViaNested ? 0 : 1;
                    // An element of an array of typeofs read at a constant index.
                    case 33:
                    {
                        var types = new[] { typeof(Element0), typeof(Element1) };
                        return (Activator.CreateInstance(types[1]) is Element1 ? 0 : 1) +
                            (Activator.CreateInstance(types[0]) is Element0 ? 0 : 1);
                    }
                    // An array of typeofs also stored into another array keeps what it holds: its element is marked.
                    case 34:
                    {
                        var types = new[] { typeof(KeptInOuter) };
                        var outer = new object[] { types };
                        return (Activator.CreateInstance(types[0]) is KeptInOuter ? 0 : 1) + (outer.Length == 1 ? 0 : 1);
                    }
                    default:
                        return 99;
                }
            }

            // A TargetInvocationException whose inner exception is TInner.
            private static int Wrapped<TInner>(Func<object?> action) where TInner : Exception
            {
                try
                {
                    action();
                    return 10;
                }
                catch (TargetInvocationException error) when (error.InnerException?.GetType() == typeof(TInner))
                {
                    return 0;
                }
            }

            private static int Expect<TException>(Func<object?> action) where TException : Exception
            {
                try
                {
                    action();
                    return 10;
                }
                catch (TException)
                {
                    return 0;
                }
            }
        }
        """;

    private const int LastCase = 34;

    public static TheoryData<WasmTarget, FinalWasmOptimization, int> Cases()
    {
        var data = new TheoryData<WasmTarget, FinalWasmOptimization, int>();
        // Every level a program ships at gives the same answers.
        foreach (var (target, optimization) in OptimizationLevels.Every)
        {
            for (var input = 0; input <= LastCase; input++)
            {
                data.Add(target, optimization, input);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void AnAnnotatedTypeConstructsAsOnDotNetAndAnyOtherThrows(WasmTarget target, FinalWasmOptimization optimization,
        int input)
    {
        var (module, staticDataEnd, directory) = Compiled(target, optimization);

        Assert.Equal(0, ExecuteWithStandardWasiNode(module, directory, input, target, staticDataEnd));
    }

    // Pay to play: what CreateInstance(Type) costs follows the types the program passes to constructor annotations,
    // not the classes it has. Eight more allocated classes with public parameterless constructors, never passed to one,
    // add nothing to the program that calls it; each annotated type adds a comparison and its construction in place
    // (its constructor, which an allocated class has anyway). The program has one CreateInstance(Type) call, so the
    // figure is the cost per type, not per call site. Measured at 166 bytes: about 98 for its case in the switch, 24 for
    // its constructor, 9 of static data, and 18 for the names in the name section the test modules carry.
    // At Oz, known-argument specialization copies CreateAnnotated for the wrapExceptions its callers pass; the copy calls
    // the placeholder as the method does, and runs in their place, so it is lowered too. Lowering only the program's own
    // methods left the copy's placeholder call, and every Type threw PlatformNotSupportedException.
    [Fact]
    public void AKnownArgumentCopyOfTheActivationIsLoweredToo()
    {
        using var assets = TestAssets.Create();
        var assembly = assets.CompileSource("AnnotatedActivationCopy", Source);
        var result = NetWasmCompiler.Compile(new CompilerOptions(assembly, [assets.CoreLib], "Activation.EntryPoint", "Run", [],
            Optimization: FinalWasmOptimization.Oz,
            OptimizationOverrides: new(KnownArgumentSpecialization: ManagedKnownArgumentSpecialization.Enabled)));

        Assert.Contains(result.Program.ConstructedMethods.Values, method => method.Method.Definition.Name == "CreateAnnotated");
        Assert.Equal(0, ExecuteWithStandardWasiNode(result.ApplicationModule, assets.Directory, 0, WasmTarget.Wasm32,
            result.StaticDataEnd));
    }

    [Fact]
    public void TheCostFollowsTheAnnotatedTypesOnly()
    {
        var one = Size(annotated: 1, others: 1);
        var unrelated = Size(annotated: 1, others: 8);
        var eight = Size(annotated: 8, others: 1);
        var none = Size(annotated: 1, others: 8, activate: false);
        var noneFewer = Size(annotated: 1, others: 1, activate: false);

        // The eight unrelated classes cost what they cost without CreateInstance(Type); a few bytes may move with wider
        // indices elsewhere in the module.
        Assert.InRange(Math.Abs((unrelated - none) - (one - noneFewer)), 0, 64);
        Assert.InRange((eight - one) / 7, 1, PerTypeBound);
    }

    // Bytes per annotated type, names included.
    private const int PerTypeBound = 200;

    private static int Size(int annotated, int others, bool activate = true)
    {
        using var assets = TestAssets.Create();
        var classes = string.Join("\n", Enumerable.Range(0, annotated).Select(index => $"public class A{index} {{ }}")
            .Concat(Enumerable.Range(0, others).Select(index => $"public class O{index} {{ public int V = {index}; }}")));
        var uses = string.Join("\n", Enumerable.Range(0, others).Select(index => $"total += new O{index}().V;"));
        var activation = activate ? "total += Activator.CreateInstance(Hide(input)) is null ? 0 : 1;" : "";
        var marks = string.Join("\n", Enumerable.Range(0, annotated).Select(index => $"Keep(typeof(A{index}));"));
        var assembly = assets.CompileSource($"AnnotatedActivationSize{annotated}{others}{activate}", $$"""
            using System;
            using System.Diagnostics.CodeAnalysis;
            using System.Runtime.CompilerServices;
            namespace Sized;
            {{classes}}
            public static class EntryPoint
            {
                [MethodImpl(MethodImplOptions.NoInlining)]
                private static void Keep([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type type) { }

                // A Type the analysis cannot name, so the call marks nothing itself.
                [MethodImpl(MethodImplOptions.NoInlining)]
                private static Type Hide(int input) => input > 5 ? typeof(string) : typeof(object);

                public static int Run(int input)
                {
                    var total = 0;
                    {{marks}}
                    {{uses}}
                    {{activation}}
                    return total;
                }
            }
            """);
        return NetWasmCompiler.Compile(new CompilerOptions(assembly, [assets.CoreLib], "Sized.EntryPoint", "Run", [],
            Optimization: FinalWasmOptimization.Oz)).ApplicationModule.Length;
    }

    private static readonly Dictionary<(WasmTarget, FinalWasmOptimization), (byte[], int, string)> s_compiled = [];
    private static readonly List<TestAssets> s_assets = [];
    private static readonly object Gate = new();

    // One compile per target and level serves its cases.
    private static (byte[] Module, int StaticDataEnd, string Directory) Compiled(WasmTarget target,
        FinalWasmOptimization optimization)
    {
        lock (Gate)
        {
            if (s_compiled.TryGetValue((target, optimization), out var cached)) return cached;
            var assets = TestAssets.Create();
            s_assets.Add(assets);
            var assembly = assets.CompileUnsafeSource($"AnnotatedActivation{target}{optimization}", Source);
            var result = NetWasmCompiler.Compile(new CompilerOptions(
                assembly, [assets.CoreLib], "Activation.EntryPoint", "Run", [], Target: target, Optimization: optimization));
            cached = (result.ApplicationModule, result.StaticDataEnd, assets.Directory);
            s_compiled.Add((target, optimization), cached);
            return cached;
        }
    }
}
