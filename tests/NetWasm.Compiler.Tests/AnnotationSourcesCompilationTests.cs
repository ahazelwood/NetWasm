// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using NetWasm.Compiler.ComponentModel;
using NetWasm.Compiler.Core;
using NetWasm.TestInfrastructure;
using static NetWasm.Compiler.Tests.CompilerTestSupport;

namespace NetWasm.Compiler.Tests;

// The annotations that mark a type for its constructors other than through a Type value passed to a parameter or field:
// [DynamicallyAccessedMembers] on a type's declaration (every allocated type deriving from or implementing it, so that
// CreateInstance(obj.GetType()) works), on a return value, on a generic parameter; [DynamicDependency] on a reachable
// method, in its kind-of-member, signature and type-name forms; and Type.GetType("constant") passed to an annotated
// parameter, resolved at build time. Each case reaches its type through Pick, a Type the analysis cannot name, so only
// the annotation under test can have marked it. The expected results are desktop .NET 11's; each case returns 0 when
// the program sees what it expects.
public sealed class AnnotationSourcesCompilationTests
{
    internal const string Source = """
        using System;
        using System.Diagnostics.CodeAnalysis;
        using System.Runtime.CompilerServices;

        namespace Sources;

        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
        public abstract class Plugin { }
        public class PluginA : Plugin { }
        public class PluginB : PluginA { }

        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
        public interface IService { int Value { get; } }
        public class Service : IService
        {
            public int Value { get; }
            public Service() { }
            public Service(int value) => Value = value;
        }
        public struct ValueService : IService
        {
            public int Value { get; }
            public ValueService(int value) => Value = value;
        }

        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
        public class Generic<T> { public Generic() { } public Generic(int value) { } }
        public class FromGeneric : Generic<int> { public FromGeneric() { } }

        public class Returned { }
        public class ViaTypeArgument { public ViaTypeArgument() { } }
        public class ViaMethodArgument { public ViaMethodArgument() { } }
        public class ViaNestedArgument { }
        public class DependencyKinds { public int V; public DependencyKinds() { } public DependencyKinds(int value) => V = value; }
        public class DependencySignature
        {
            public int V;
            public DependencySignature(int value) => V = value;
            public DependencySignature(string value) => V = value.Length;
            public DependencySignature(int[] values, string text) => V = values.Length + text.Length;
        }
        public class DependencyByName { public int V; public DependencyByName(int value) => V = value; }
        public class DependencyOwn
        {
            public int V;
            public DependencyOwn(long value) => V = (int)value;

            [DynamicDependency("#ctor(System.Int64)")]
            [MethodImpl(MethodImplOptions.NoInlining)]
            public static void Keep() { }
        }
        public class ByName { public int V; public ByName() => V = 5; }
        public class DependencyIgnored { public int V; public DependencyIgnored(int value) => V = value; }
        public class ViaAnyIndex { }
        public class ViaFirst { }
        public class ViaSecond { }
        public class ViaLookup { }
        public static class Lookup
        {
            // A GetType of another class: not Type's lookup, so its result is not followed.
            [MethodImpl(MethodImplOptions.NoInlining)]
            public static Type GetType(string name) => typeof(ViaLookup);
        }

        public class Box<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T> { }

        public static class EntryPoint
        {
            // A Type the analysis cannot name: whichever the input picks.
            [MethodImpl(MethodImplOptions.NoInlining)]
            private static Type Pick(int input, Type first, Type second) => input > 1000 ? first : second;

            [MethodImpl(MethodImplOptions.NoInlining)]
            [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
            private static Type Choose() => typeof(Returned);

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static int Touch<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>() => 1;

            [DynamicDependency(DynamicallyAccessedMemberTypes.PublicConstructors, typeof(DependencyKinds))]
            [DynamicDependency("#ctor(System.Int32)", typeof(DependencySignature))]
            [DynamicDependency("#ctor(System.Int32[],System.String)", typeof(DependencySignature))]
            [DynamicDependency(".ctor", "Sources.DependencyByName", "ASSEMBLY")]
            [MethodImpl(MethodImplOptions.NoInlining)]
            private static void Keep() { }

            // Dependencies that name no constructor of a closed named type: a method, an unclosed signature, a parameter
            // list the type has no constructor for, a parameter type no assembly defines, a type no assembly defines, an
            // open generic type and an array type.
            [DynamicDependency("Method()", typeof(DependencyIgnored))]
            [DynamicDependency("#ctor(System.Int32", typeof(DependencyIgnored))]
            [DynamicDependency("#ctor()", typeof(DependencyIgnored))]
            [DynamicDependency("#ctor(No.Such.Type)", typeof(DependencyIgnored))]
            [DynamicDependency("#ctor", "No.Such.Type", "ASSEMBLY")]
            [DynamicDependency(DynamicallyAccessedMemberTypes.PublicConstructors, typeof(Box<>))]
            [DynamicDependency(DynamicallyAccessedMemberTypes.PublicConstructors, typeof(DependencyIgnored[]))]
            [MethodImpl(MethodImplOptions.NoInlining)]
            private static void KeepNothing() { }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static object? Make([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type type) =>
                Activator.CreateInstance(type);

            public static int Run(int input)
            {
                try
                {
                    return Case(input);
                }
                catch (Exception error)
                {
                    // Without the names sidecar a type's name is an ID, so the code names the exception.
                    return 1000 + error switch
                    {
                        PlatformNotSupportedException => 1,
                        MissingMethodException => 2,
                        System.Reflection.TargetInvocationException => 3,
                        ArgumentNullException => 4,
                        ArgumentException => 5,
                        InvalidCastException => 6,
                        NullReferenceException => 7,
                        MemberAccessException => 8,
                        _ => 9,
                    };
                }
            }

            private static int Case(int input)
            {
                switch (input)
                {
                    // An instance of a class deriving from an annotated one: its GetType() constructs.
                    case 0:
                    {
                        Plugin plugin = input > 1000 ? new PluginA() : new PluginB();
                        return Activator.CreateInstance(plugin.GetType()) is PluginB ? 0 : 1;
                    }
                    // An annotated interface: its implementations' public constructors bind arguments.
                    case 1:
                    {
                        IService service = new Service();
                        IService value = new ValueService(1);
                        return (Activator.CreateInstance(service.GetType(), 4) is Service { Value: 4 } ? 0 : 1) +
                            (Activator.CreateInstance(value.GetType(), 6) is ValueService { Value: 6 } ? 0 : 1) +
                            (Activator.CreateInstance(value.GetType()) is ValueService { Value: 0 } ? 0 : 1);
                    }
                    // An annotated generic class marks a class deriving from an instantiation of it.
                    case 2:
                        return Activator.CreateInstance(new FromGeneric().GetType()) is FromGeneric ? 0 : 1;
                    // A return value annotated for constructors marks what the method returns.
                    case 3:
                        return Activator.CreateInstance(Pick(input, typeof(object), Choose())) is Returned ? 0 : 1;
                    // A generic argument for an annotated generic parameter, of a type or a method, also nested in
                    // another type's arguments.
                    case 4:
                        return (new Box<ViaTypeArgument>() is not null &&
                                Activator.CreateInstance(Pick(input, typeof(object), typeof(ViaTypeArgument))) is ViaTypeArgument ? 0 : 1) +
                            (Touch<ViaMethodArgument>() == 1 &&
                                Activator.CreateInstance(Pick(input, typeof(object), typeof(ViaMethodArgument))) is ViaMethodArgument ? 0 : 1) +
                            (new System.Collections.Generic.List<Box<ViaNestedArgument>>().Count == 0 &&
                                Activator.CreateInstance(Pick(input, typeof(object), typeof(ViaNestedArgument))) is ViaNestedArgument ? 0 : 1);
                    // [DynamicDependency]: a kind of member, constructors by signature, a type by name and assembly, and
                    // the attribute's own type.
                    case 5:
                        Keep();
                        DependencyOwn.Keep();
                        return (Activator.CreateInstance(Pick(input, typeof(object), typeof(DependencyKinds)), 2) is DependencyKinds { V: 2 } ? 0 : 1) +
                            (Activator.CreateInstance(Pick(input, typeof(object), typeof(DependencySignature)), 3) is DependencySignature { V: 3 } ? 0 : 1) +
                            (Activator.CreateInstance(Pick(input, typeof(object), typeof(DependencySignature)), new int[2], "abc") is DependencySignature { V: 5 } ? 0 : 1) +
                            (Activator.CreateInstance(Pick(input, typeof(object), typeof(DependencyByName)), 4) is DependencyByName { V: 4 } ? 0 : 1) +
                            (Activator.CreateInstance(Pick(input, typeof(object), typeof(DependencyOwn)), 7L) is DependencyOwn { V: 7 } ? 0 : 1);
                    // NetWasm differs from desktop here, as Native AOT does: [DynamicDependency] keeps only the
                    // constructors it names, so the string constructor it does not name is not found.
                    case 6:
                        Keep();
                        return Expect<MissingMethodException>(() =>
                            Activator.CreateInstance(Pick(input, typeof(object), typeof(DependencySignature)), "text"));
                    // NetWasm differs from desktop here, which constructs it: none of KeepNothing's dependencies names a
                    // constructor of DependencyIgnored, so it is not marked.
                    case 8:
                        KeepNothing();
                        return Expect<PlatformNotSupportedException>(() =>
                            Activator.CreateInstance(Pick(input, typeof(object), typeof(DependencyIgnored)), 1));
                    // An array's elements: a store at an index the walk cannot name reaches every element, a load at such an
                    // index reads every element, and an element nothing stores is null.
                    case 9:
                        var any = new Type[2];
                        any[input - 9] = typeof(ViaAnyIndex);
                        var pair = new Type[2];
                        pair[0] = typeof(ViaFirst);
                        pair[1] = typeof(ViaSecond);
                        var unstored = new Type[1];
                        var half = new Type?[2];
                        half[0] = typeof(ViaFirst);
                        if (input == 1000)
                        {
                            // Never run; read all the same: a name the walk cannot name, and another class's GetType.
                            Make(Type.GetType(input.ToString(System.Globalization.CultureInfo.InvariantCulture))!);
                            Make(Lookup.GetType("Sources.ViaLookup"));
                        }
                        return Made<ViaAnyIndex>(any[0], 1) +
                            Made<ViaFirst>(pair[input - 9], 2) +
                            Made<ViaSecond>(pair[input - 8], 4) +
                            Made<ViaSecond>(pair[1], 8) +
                            Missing(half[1], 16) +
                            Expect<ArgumentNullException>(() => Make(unstored[0]!));
                    // Type.GetType of a constant name, passed to an annotated parameter; a name no assembly defines is null,
                    // as GetType returns. Type.GetType reads the type names sidecar, so AConstantTypeNameMarksItsType runs it.
                    case 7:
                        return (Make(Type.GetType("Sources.ByName")!) is ByName { V: 5 } ? 0 : 1) +
                            Expect<ArgumentNullException>(() => Make(Type.GetType("No.Such.Type")!));
                    default:
                        return 99;
                }
            }

            // 0 when the type constructs as a T; bit otherwise, and 100 times bit when it throws. The parameter is
            // annotated, so a caller's argument is a site (no lambda, which would hoist the caller's arrays into a closure).
            [MethodImpl(MethodImplOptions.NoInlining)]
            private static int Made<T>([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type type, int bit)
            {
                try
                {
                    return Activator.CreateInstance(type) is T ? 0 : bit;
                }
                catch (Exception)
                {
                    return 100 * bit;
                }
            }

            // 0 when the type is null, as an element no store reaches is: CreateInstance throws ArgumentNullException.
            [MethodImpl(MethodImplOptions.NoInlining)]
            private static int Missing([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type? type, int bit)
            {
                try
                {
                    Activator.CreateInstance(type!);
                    return bit;
                }
                catch (ArgumentNullException)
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

    private const int LastCase = 9;

    public static TheoryData<WasmTarget, FinalWasmOptimization, int> Cases()
    {
        var data = new TheoryData<WasmTarget, FinalWasmOptimization, int>();
        foreach (var (target, optimization) in new[]
        {
            (WasmTarget.Wasm32, FinalWasmOptimization.O0),
            (WasmTarget.Wasm64, FinalWasmOptimization.O0),
            (WasmTarget.Wasm32, FinalWasmOptimization.Oz),
            (WasmTarget.Wasm32, FinalWasmOptimization.O3),
        })
        {
            // Case 7 needs the type names sidecar: AConstantTypeNameMarksItsType runs it.
            foreach (var input in Enumerable.Range(0, LastCase + 1).Where(input => input != 7))
            {
                data.Add(target, optimization, input);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void AnnotationsMarkTheirTypesAsTheTrimmerDoes(WasmTarget target, FinalWasmOptimization optimization, int input)
    {
        var (module, staticDataEnd, directory) = Compiled(target, optimization);

        Assert.Equal(0, ExecuteWithStandardWasiNode(module, directory, input, target, staticDataEnd));
    }

    // Type.GetType reads the names from the type symbols sidecar, which the platform world loads; the build resolved the
    // constant name already, so the type was marked.
    [Theory]
    [InlineData(false, WasmTarget.Wasm32, 7)]
    [InlineData(true, WasmTarget.Wasm64, 7)]
    public void AConstantTypeNameMarksItsType(bool optimize, WasmTarget target, int input)
    {
        using var assets = TestAssets.Create();
        ICompilationScenarioExecutor executor = new CompilationScenarioExecutor(assets);
        Assert.Equal(0, executor.Execute(new CompilationScenario(
            $"AnnotationSources{optimize}{target}{input}", Named($"AnnotationSources{optimize}{target}{input}"),
            "Sources.EntryPoint", optimize, target, input, [])
        {
            Exports = [new("run", "Sources.EntryPoint", "Run")],
            WitPath = Path.Combine(assets.Root, "wit", "netwasm-platform-1.0.0"),
            WitWorld = "netwasm:platform/platform@1.0.0",
            EmitTypeNames = true,
        }));
    }

    // A [DynamicallyAccessedMembers] attribute whose value blob is not the attribute's shape marks nothing, and the build
    // goes on: read as something else it would mark the wrong members, and a library carrying a broken lookalike must not
    // fail the app's build. A library's own copy of the attribute is honoured by name, so a copy taking a string is such a
    // blob; the type it is given stays unmarked, and CreateInstance throws PlatformNotSupportedException for it.
    [Fact]
    public void AMalformedAnnotationMarksNothing()
    {
        using var assets = TestAssets.Create();
        var assembly = assets.CompileSource("MalformedAnnotation", """
            using System;
            namespace System.Diagnostics.CodeAnalysis
            {
                [AttributeUsage(AttributeTargets.All)]
                internal sealed class DynamicallyAccessedMembersAttribute : Attribute
                {
                    public DynamicallyAccessedMembersAttribute(string members) { }
                }
            }
            namespace Malformed
            {
                public static class EntryPoint
                {
                    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
                    private static object? Make([System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers("every member")] Type type) =>
                        Activator.CreateInstance(type);

                    public class Widget { }

                    public static int Run(int input)
                    {
                        try
                        {
                            return Make(typeof(Widget)) is Widget ? 1 : 2;
                        }
                        catch (PlatformNotSupportedException)
                        {
                            return 0;
                        }
                    }
                }
            }
            """);

        var result = NetWasmCompiler.Compile(new CompilerOptions(assembly, [assets.CoreLib], "Malformed.EntryPoint", "Run", []));

        Assert.Equal(0, ExecuteWithStandardWasiNode(result.ApplicationModule, assets.Directory, 0, WasmTarget.Wasm32,
            result.StaticDataEnd));
    }

    // The source compiled as an assembly of this name, which a [DynamicDependency] names. Each compile has its own name,
    // as each fixture's does.
    private static string Named(string assembly) => Source.Replace("\"ASSEMBLY\"", $"\"{assembly}\"", StringComparison.Ordinal);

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
            var name = $"AnnotationSources{target}{optimization}";
            var assembly = assets.CompileSource(name, Named(name));
            var result = NetWasmCompiler.Compile(new CompilerOptions(
                assembly, [assets.CoreLib], "Sources.EntryPoint", "Run", [], Target: target, Optimization: optimization));
            cached = (result.ApplicationModule, result.StaticDataEnd, assets.Directory);
            s_compiled.Add((target, optimization), cached);
            return cached;
        }
    }
}
