// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using NetWasm.Compiler.ComponentModel;
using NetWasm.Compiler.Core;
using NetWasm.TestInfrastructure;

namespace NetWasm.Compiler.Tests;

public sealed class TypeLookupContractCompilationTests
{
    // Every level a program ships at gives the same answers (OptimizationLevels.Every).
    [Theory]
    [MemberData(nameof(Levels))]
    public void RuntimeMemberLookupHasCatchableFallbacks(WasmTarget target, FinalWasmOptimization optimization)
    {
        using var assets = TestAssets.Create();
        var assembly = assets.CompileSource("TypeLookupFixture", Source);
        var result = NetWasmCompiler.Compile(new CompilerOptions(assembly, [assets.CoreLib], "TypeLookupFixture.EntryPoint",
            "Run", [new("run", "TypeLookupFixture.EntryPoint", "Run")], Target: target,
            WitPath: Path.Combine(assets.Root, "wit", "netwasm-platform-1.0.0"),
            WitWorld: "netwasm:platform/platform@1.0.0") with
        {
            Optimization = optimization,
        });
        CompilerTestSupport.ValidateWithNode(result.ApplicationModule, assets.Directory);
        Assert.Equal(42, CompilerTestSupport.ExecuteWithStandardWasiNode(result.ApplicationModule,
            assets.Directory, 41, target, result.StaticDataEnd));
    }

    public static TheoryData<WasmTarget, FinalWasmOptimization> Levels()
    {
        var data = new TheoryData<WasmTarget, FinalWasmOptimization>();
        foreach (var (target, optimization) in OptimizationLevels.Every)
        {
            data.Add(target, optimization);
        }
        return data;
    }

    private const string Source = """
        using System;
        using System.Reflection;
        namespace TypeLookupFixture;
        public static class EntryPoint
        {
            public static int Run(int input)
            {
                var caught = 0;
                // A type nothing marks, reached where the analysis cannot follow it: every member lookup on it throws a
                // catchable PlatformNotSupportedException.
                var hidden = Hide(typeof(Unmarked));
                try { _ = hidden.TypeInitializer; } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetConstructor(Type.EmptyTypes); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetConstructor(BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetConstructor(BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetConstructor(BindingFlags.Public | BindingFlags.Instance, null, CallingConventions.Any, Type.EmptyTypes, null); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetConstructors(); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetConstructors(BindingFlags.Public | BindingFlags.Instance); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetEvent("Member"); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetEvent("Member", BindingFlags.Public | BindingFlags.Instance); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetEvents(); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetEvents(BindingFlags.Public | BindingFlags.Instance); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetField("Member"); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetField("Member", BindingFlags.Public | BindingFlags.Instance); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetFields(); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetFields(BindingFlags.Public | BindingFlags.Instance); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetMember("Member"); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetMember("Member", BindingFlags.Public | BindingFlags.Instance); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetMember("Member", MemberTypes.All, BindingFlags.Public | BindingFlags.Instance); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetMembers(); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetMembers(BindingFlags.Public | BindingFlags.Instance); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetMethod("Member"); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetMethod("Member", BindingFlags.Public | BindingFlags.Instance); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetMethod("Member", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetMethod("Member", Type.EmptyTypes); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetMethod("Member", Type.EmptyTypes, null); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetMethod("Member", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetMethod("Member", BindingFlags.Public | BindingFlags.Instance, null, CallingConventions.Any, Type.EmptyTypes, null); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetMethod("Member", 0, Type.EmptyTypes); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetMethod("Member", 0, Type.EmptyTypes, null); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetMethod("Member", 0, BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetMethod("Member", 0, BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetMethod("Member", 0, BindingFlags.Public | BindingFlags.Instance, null, CallingConventions.Any, Type.EmptyTypes, null); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetMethods(); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetMethods(BindingFlags.Public | BindingFlags.Instance); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetNestedType("Member"); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetNestedType("Member", BindingFlags.Public | BindingFlags.Instance); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                // Flags that select nothing (no Instance or Static) answer nothing without asking for members, as on desktop.
                if (hidden.GetMethods(BindingFlags.Public).Length != 0 || hidden.GetField("Member", BindingFlags.Public) is not null) return 6;
                // The type table lists a type's nested types; Unmarked has none.
                if (hidden.GetNestedTypes().Length != 0 || hidden.GetNestedTypes(BindingFlags.Public).Length != 0) return 4;
                try { _ = hidden.GetProperty("Member"); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetProperty("Member", BindingFlags.Public | BindingFlags.Instance); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetProperty("Member", typeof(int)); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetProperty("Member", Type.EmptyTypes); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetProperty("Member", typeof(int), Type.EmptyTypes); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetProperty("Member", typeof(int), Type.EmptyTypes, null); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetProperty("Member", BindingFlags.Public | BindingFlags.Instance, null, typeof(int), Type.EmptyTypes, null); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetProperties(); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetProperties(BindingFlags.Public | BindingFlags.Instance); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = hidden.GetDefaultMembers(); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = typeof(Target).GetConstructor((Type[])null); } catch (ArgumentNullException e) { if (e.ParamName == "types") caught++; }
                try { _ = typeof(Target).GetConstructor(new Type[] { null }); } catch (ArgumentNullException e) { if (e.ParamName == "types") caught++; }
                try { _ = Held.GetMethod(null); } catch (ArgumentNullException e) { if (e.ParamName == "name") caught++; }
                try { _ = Held.GetMethod("Member", (Type[])null); } catch (ArgumentNullException e) { if (e.ParamName == "types") caught++; }
                try { _ = Held.GetMethod("Member", new Type[] { null }); } catch (ArgumentNullException e) { if (e.ParamName == "types") caught++; }
                try { _ = Held.GetMethod(null, 0, Type.EmptyTypes); } catch (ArgumentNullException e) { if (e.ParamName == "name") caught++; }
                try { _ = Held.GetMethod("Member", 0, (Type[])null); } catch (ArgumentNullException e) { if (e.ParamName == "types") caught++; }
                try { _ = Held.GetMethod("Member", 0, new Type[] { null }); } catch (ArgumentNullException e) { if (e.ParamName == "types") caught++; }
                try { _ = Held.GetProperty(null); } catch (ArgumentNullException e) { if (e.ParamName == "name") caught++; }
                try { _ = Held.GetProperty(null, typeof(int)); } catch (ArgumentNullException e) { if (e.ParamName == "name") caught++; }
                try { _ = Held.GetProperty("Member", (Type[])null); } catch (ArgumentNullException e) { if (e.ParamName == "types") caught++; }
                try { _ = Held.GetMethod("Member", -1, Type.EmptyTypes); } catch (ArgumentOutOfRangeException e) { if (e.ParamName == "genericParameterCount") caught++; }
                object metadata = Hide(typeof(Unmarked));
                if (metadata is not IReflect reflect || reflect.UnderlyingSystemType != typeof(Unmarked)) return 2;
                if (!typeof(IReflect).IsAssignableFrom(typeof(Type))) return 3;
                try { _ = reflect.GetMethod("Member", BindingFlags.Public | BindingFlags.Instance); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = reflect.GetMethod("Member", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = reflect.GetMethods(BindingFlags.Public | BindingFlags.Instance); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = reflect.GetField("Member", BindingFlags.Public | BindingFlags.Instance); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = reflect.GetFields(BindingFlags.Public | BindingFlags.Instance); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = reflect.GetProperty("Member", BindingFlags.Public | BindingFlags.Instance); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = reflect.GetProperty("Member", BindingFlags.Public | BindingFlags.Instance, null, typeof(int), Type.EmptyTypes, null); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = reflect.GetProperties(BindingFlags.Public | BindingFlags.Instance); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = reflect.GetMember("Member", BindingFlags.Public | BindingFlags.Instance); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = reflect.GetMembers(BindingFlags.Public | BindingFlags.Instance); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = reflect.InvokeMember("Member", BindingFlags.Public, null, null, null, null, null, null); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = typeof(Target).InvokeMember("Member", BindingFlags.Public, null, null, null); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                try { _ = typeof(Target).InvokeMember("Member", BindingFlags.Public, null, null, null, null); } catch (PlatformNotSupportedException e) { if (e.Message.Length > 0) caught++; }
                // A lookup on a typeof marks the members it asks for, and answers as desktop .NET does: Target's own
                // constructor and object's four public methods.
                if (typeof(Target).GetMethods().Length != 4 || typeof(Target).GetConstructors().Length != 1 ||
                    typeof(Target).GetFields().Length != 0 || typeof(Target).GetProperties().Length != 0 ||
                    typeof(Target).GetEvents().Length != 0 || typeof(Target).GetMembers().Length != 5 ||
                    typeof(Target).GetMethod("Member") is not null || typeof(Target).GetMethod("ToString") is null ||
                    typeof(Target).GetConstructor(Type.EmptyTypes) is null || typeof(Target).TypeInitializer is not null)
                {
                    return 5;
                }
                return caught == 71 ? input + 1 : 1;
            }
            // A Type held in a field is no typeof(X) receiver, so the member lookups on it keep their run-time path: a
            // typeof(Target) lookup with constant arguments is answered when compiling (RuntimeTypeMethodLookupReducer).
            private static Type Held = typeof(Target);

            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
            private static Type Hide(Type type) => type;

            private sealed class Target { }

            private sealed class Unmarked { }
        }
        """;
}
