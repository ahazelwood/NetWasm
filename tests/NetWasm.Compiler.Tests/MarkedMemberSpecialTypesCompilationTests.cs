// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using NetWasm.Compiler.ComponentModel;
using NetWasm.Compiler.Core;
using NetWasm.TestInfrastructure;
using static NetWasm.Compiler.Tests.CompilerTestSupport;

namespace NetWasm.Compiler.Tests;

// Marked members whose types are not ordinary object types: TypedReference and RuntimeArgumentHandle
// parameters, pointers, void pointers, pointers to pointers and function pointers, by-reference parameters, returns,
// properties and ref fields, and by-ref-like types (a ref struct of the program's own, Span<T> and ReadOnlySpan<T>) as
// parameter, return, field and property types. Marking such a type, or a type with such members, never breaks the
// build, and each member's types answer as desktop .NET 11 answers them (the expected lines). C# cannot declare a
// field of TypedReference or RuntimeArgumentHandle, so those appear as parameters only; NetWasm's CoreLib has no
// ArgIterator, as it has no varargs, so no program it compiles names one. A parameter's type is read through
// ParameterInfo.ParameterType and GetMethod(name, Type[]); its name and in and out are not recorded.
public sealed class MarkedMemberSpecialTypesCompilationTests
{
    private const string Source = """
        using System;
        using System.Collections.Generic;
        using System.Diagnostics.CodeAnalysis;
        using System.Reflection;
        using System.Runtime.CompilerServices;

        namespace Special;

        public ref struct RefLike
        {
            public int X;
        }

        public unsafe class Members
        {
            private int _value;
            private static int s_value;

            public int* PointerField;
            public delegate*<int, int> FunctionField;
            public static int* StaticPointer;

            public int Typed(TypedReference r) => 1;
            public int Handle(RuntimeArgumentHandle h) => 3;
            public int Pointer(int* p) => 4;
            public int Function(delegate*<int, int> f) => 5;
            public int ByRef(ref int v) => v;
            public int In(in int v) => v;
            public int Out(out int v) { v = 6; return v; }
            public int Like(RefLike r) => r.X;
            public int SpanParam(Span<int> s) => s.Length;
            public int ReadOnlySpanParam(ReadOnlySpan<char> s) => s.Length;
            public int PointerToPointer(int** p) => 7;
            public int ByRefPointer(ref int* p) => 8;
            public int VoidPointer(void* p) => 9;

            public int* PointerReturn() => null;
            public delegate*<int, int> FunctionReturn() => null;
            public ref int ByRefReturn() => ref _value;
            public ref readonly int ReadOnlyReturn() => ref _value;
            public Span<int> SpanReturn() => default;
            public RefLike LikeReturn() => default;
            public void* VoidPointerReturn() => null;

            public int* PointerProperty => null;
            public delegate*<int, int> FunctionProperty => null;
            public ref int ByRefProperty => ref _value;
            public ref readonly int ReadOnlyProperty => ref _value;
            public Span<int> SpanProperty => default;
            public RefLike LikeProperty => default;
            public static ref int StaticByRef => ref s_value;
        }

        public ref struct Holder
        {
            public Span<int> Items;
            public ReadOnlySpan<byte> Bytes;
            public ref int Ref;
            public ref readonly int ReadOnlyRef;
            public RefLike Inner;
            public unsafe int* Pointer;
            public unsafe delegate*<void> Function;

            public Span<int> ItemsProperty => Items;
            public int Count(Span<int> other) => other.Length + Items.Length;
            public Span<int> Slice(int start) => Items.Slice(start);
            public ref int First() => ref Items[0];
        }

        public static class Program
        {
            private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static Type K([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] Type type) => type;

            private static string T(Type type)
            {
                var text = type.ToString();
                if (type.IsByRef) text += " byref";
                if (type.IsPointer) text += " pointer";
                if (type.IsFunctionPointer) text += " fnptr";
                if (type.IsByRefLike) text += " byreflike";
                if (type.HasElementType) text += " of " + T(type.GetElementType()!);
                return text;
            }

            private static string Text(MemberInfo member) => member.MemberType + " " + member + " @" + member.DeclaringType!.Name;

            private static string List(IEnumerable<MemberInfo> members)
            {
                var texts = new List<string>();
                foreach (var member in members)
                {
                    texts.Add(Text(member));
                }
                texts.Sort(StringComparer.Ordinal);
                return texts.Count + " [" + string.Join("; ", texts) + "]";
            }

            private static string Parameters(MethodBase method)
            {
                var texts = new List<string>();
                foreach (var parameter in method.GetParameters())
                {
                    texts.Add(T(parameter.ParameterType));
                }
                return string.Join(", ", texts);
            }

            private static string Method(Type type, string name)
            {
                var method = type.GetMethod(name, Declared)!;
                return Parameters(method) + " -> " + T(method.ReturnType);
            }

            private static string Field(Type type, string name) => T(type.GetField(name, Declared)!.FieldType);

            private static string Property(Type type, string name) => T(type.GetProperty(name, Declared)!.PropertyType);

            public static string Run(Func<object?> run)
            {
                try
                {
                    return run() switch
                    {
                        null => "null",
                        MemberInfo member => Text(member),
                        IEnumerable<MemberInfo> members => List(members),
                        var value => value.ToString()!,
                    };
                }
                catch (Exception exception)
                {
                    return "throws " + exception.GetType().Name + ": " + exception.Message;
                }
            }

            public static unsafe List<(string Id, Func<object?> Run)> Probes()
            {
                var m = K(typeof(Members));
                var h = K(typeof(Holder));
                return
                [
                    ("t01 methods", () => List(m.GetMethods(Declared))),
                    ("t02 fields", () => List(m.GetFields(Declared))),
                    ("t03 properties", () => List(m.GetProperties(Declared))),
                    ("t04 holder members", () => List(h.GetMembers(Declared))),
                    ("t05 typed reference", () => Method(m, "Typed")),
                    ("t06 typed reference is typeof", () => m.GetMethod("Typed")!.GetParameters()[0].ParameterType == typeof(TypedReference)),
                    ("t07 by argument handle type", () => m.GetMethod("Handle", [typeof(RuntimeArgumentHandle)])),
                    ("t08 by pointer to pointer type", () => m.GetMethod("PointerToPointer", [typeof(int**)])),
                    ("t09 by void pointer type", () => m.GetMethod("VoidPointer", [typeof(void*)])),
                    ("t10 by read-only span type", () => m.GetMethod("ReadOnlySpanParam", [typeof(ReadOnlySpan<char>)])),
                    ("t11 by span type in ref struct", () => h.GetMethod("Count", [typeof(Span<int>)])),
                    ("t12 typed reference is not a pointer", () => m.GetMethod("Typed", [typeof(int*)])),
                    ("t13 by function pointer type", () => m.GetMethod("Function", [m.GetField("FunctionField")!.FieldType])),
                    ("t14 argument handle", () => Method(m, "Handle")),
                    ("t15 pointer", () => Method(m, "Pointer")),
                    ("t16 function pointer", () => Method(m, "Function")),
                    ("t17 by reference", () => Method(m, "ByRef")),
                    ("t18 in", () => Method(m, "In")),
                    ("t19 out", () => Method(m, "Out")),
                    ("t20 ref struct", () => Method(m, "Like")),
                    ("t21 span", () => Method(m, "SpanParam")),
                    ("t22 read-only span", () => Method(m, "ReadOnlySpanParam")),
                    ("t23 pointer to pointer", () => Method(m, "PointerToPointer")),
                    ("t24 by reference pointer", () => Method(m, "ByRefPointer")),
                    ("t25 void pointer", () => Method(m, "VoidPointer")),
                    ("t26 pointer return", () => Method(m, "PointerReturn")),
                    ("t27 function pointer return", () => Method(m, "FunctionReturn")),
                    ("t28 by reference return", () => Method(m, "ByRefReturn")),
                    ("t29 read-only reference return", () => Method(m, "ReadOnlyReturn")),
                    ("t30 span return", () => Method(m, "SpanReturn")),
                    ("t31 ref struct return", () => Method(m, "LikeReturn")),
                    ("t32 void pointer return", () => Method(m, "VoidPointerReturn")),
                    ("t33 pointer field", () => Field(m, "PointerField")),
                    ("t34 function pointer field", () => Field(m, "FunctionField")),
                    ("t35 static pointer field", () => Field(m, "StaticPointer")),
                    ("t36 pointer property", () => Property(m, "PointerProperty")),
                    ("t37 function pointer property", () => Property(m, "FunctionProperty")),
                    ("t38 by reference property", () => Property(m, "ByRefProperty")),
                    ("t39 read-only reference property", () => Property(m, "ReadOnlyProperty")),
                    ("t40 span property", () => Property(m, "SpanProperty")),
                    ("t41 ref struct property", () => Property(m, "LikeProperty")),
                    ("t42 static by reference property", () => Property(m, "StaticByRef")),
                    ("t43 span field", () => Field(h, "Items")),
                    ("t44 read-only span field", () => Field(h, "Bytes")),
                    ("t45 ref field", () => Field(h, "Ref")),
                    ("t46 read-only ref field", () => Field(h, "ReadOnlyRef")),
                    ("t47 ref struct field", () => Field(h, "Inner")),
                    ("t48 pointer field in ref struct", () => Field(h, "Pointer")),
                    ("t49 function pointer field in ref struct", () => Field(h, "Function")),
                    ("t50 span property in ref struct", () => Property(h, "ItemsProperty")),
                    ("t51 span parameter in ref struct", () => Method(h, "Count")),
                    ("t52 span return in ref struct", () => Method(h, "Slice")),
                    ("t53 by reference return in ref struct", () => Method(h, "First")),
                    ("t54 by typed reference type", () => m.GetMethod("Typed", [typeof(TypedReference)])),
                    ("t55 by pointer type", () => m.GetMethod("Pointer", [typeof(int*)])),
                    ("t56 by span type", () => m.GetMethod("SpanParam", [typeof(Span<int>)])),
                    ("t57 by ref struct type", () => m.GetMethod("Like", [typeof(RefLike)])),
                    ("t58 holder is by-ref-like", () => h.IsByRefLike),
                ];
            }
        }

        public static class EntryPoint
        {
            public static int Run(int input)
            {
                foreach (var (id, run) in Program.Probes())
                {
                    Console.WriteLine(id + " = " + Program.Run(run));
                }
                return 0;
            }
        }

        """;

    // Desktop .NET 11's lines, as the probe program prints them there.
    private static readonly string[] Expected =
    [
        "t01 methods = 27 [Method Int32 ByRef(Int32 ByRef) @Members; Method Int32 ByRefPointer(Int32* ByRef) @Members; Method Int32 Function(System.Int32(System.Int32)) @Members; Method Int32 Handle(System.RuntimeArgumentHandle) @Members; Method Int32 In(Int32 ByRef) @Members; Method Int32 Like(Special.RefLike) @Members; Method Int32 Out(Int32 ByRef) @Members; Method Int32 Pointer(Int32*) @Members; Method Int32 PointerToPointer(Int32**) @Members; Method Int32 ReadOnlySpanParam(System.ReadOnlySpan`1[System.Char]) @Members; Method Int32 SpanParam(System.Span`1[System.Int32]) @Members; Method Int32 Typed(TypedReference) @Members; Method Int32 VoidPointer(Void*) @Members; Method Int32& ByRefReturn() @Members; Method Int32& ReadOnlyReturn() @Members; Method Int32& get_ByRefProperty() @Members; Method Int32& get_ReadOnlyProperty() @Members; Method Int32& get_StaticByRef() @Members; Method Int32* PointerReturn() @Members; Method Int32* get_PointerProperty() @Members; Method Special.RefLike LikeReturn() @Members; Method Special.RefLike get_LikeProperty() @Members; Method System.Int32(System.Int32) FunctionReturn() @Members; Method System.Int32(System.Int32) get_FunctionProperty() @Members; Method System.Span`1[System.Int32] SpanReturn() @Members; Method System.Span`1[System.Int32] get_SpanProperty() @Members; Method Void* VoidPointerReturn() @Members]",
        "t02 fields = 5 [Field Int32 _value @Members; Field Int32 s_value @Members; Field Int32* PointerField @Members; Field Int32* StaticPointer @Members; Field System.Int32(System.Int32) FunctionField @Members]",
        "t03 properties = 7 [Property Int32& ByRefProperty @Members; Property Int32& ReadOnlyProperty @Members; Property Int32& StaticByRef @Members; Property Int32* PointerProperty @Members; Property Special.RefLike LikeProperty @Members; Property System.Int32(System.Int32) FunctionProperty @Members; Property System.Span`1[System.Int32] SpanProperty @Members]",
        "t04 holder members = 12 [Field Int32& ReadOnlyRef @Holder; Field Int32& Ref @Holder; Field Int32* Pointer @Holder; Field Special.RefLike Inner @Holder; Field System.ReadOnlySpan`1[System.Byte] Bytes @Holder; Field System.Span`1[System.Int32] Items @Holder; Field System.Void() Function @Holder; Method Int32 Count(System.Span`1[System.Int32]) @Holder; Method Int32& First() @Holder; Method System.Span`1[System.Int32] Slice(Int32) @Holder; Method System.Span`1[System.Int32] get_ItemsProperty() @Holder; Property System.Span`1[System.Int32] ItemsProperty @Holder]",
        "t05 typed reference = System.TypedReference byreflike -> System.Int32",
        "t06 typed reference is typeof = True",
        "t07 by argument handle type = Method Int32 Handle(System.RuntimeArgumentHandle) @Members",
        "t08 by pointer to pointer type = Method Int32 PointerToPointer(Int32**) @Members",
        "t09 by void pointer type = Method Int32 VoidPointer(Void*) @Members",
        "t10 by read-only span type = Method Int32 ReadOnlySpanParam(System.ReadOnlySpan`1[System.Char]) @Members",
        "t11 by span type in ref struct = Method Int32 Count(System.Span`1[System.Int32]) @Holder",
        "t12 typed reference is not a pointer = null",
        "t13 by function pointer type = Method Int32 Function(System.Int32(System.Int32)) @Members",
        "t14 argument handle = System.RuntimeArgumentHandle byreflike -> System.Int32",
        "t15 pointer = System.Int32* pointer of System.Int32 -> System.Int32",
        "t16 function pointer = System.Int32(System.Int32) fnptr -> System.Int32",
        "t17 by reference = System.Int32& byref of System.Int32 -> System.Int32",
        "t18 in = System.Int32& byref of System.Int32 -> System.Int32",
        "t19 out = System.Int32& byref of System.Int32 -> System.Int32",
        "t20 ref struct = Special.RefLike byreflike -> System.Int32",
        "t21 span = System.Span`1[System.Int32] byreflike -> System.Int32",
        "t22 read-only span = System.ReadOnlySpan`1[System.Char] byreflike -> System.Int32",
        "t23 pointer to pointer = System.Int32** pointer of System.Int32* pointer of System.Int32 -> System.Int32",
        "t24 by reference pointer = System.Int32*& byref of System.Int32* pointer of System.Int32 -> System.Int32",
        "t25 void pointer = System.Void* pointer of System.Void -> System.Int32",
        "t26 pointer return =  -> System.Int32* pointer of System.Int32",
        "t27 function pointer return =  -> System.Int32(System.Int32) fnptr",
        "t28 by reference return =  -> System.Int32& byref of System.Int32",
        "t29 read-only reference return =  -> System.Int32& byref of System.Int32",
        "t30 span return =  -> System.Span`1[System.Int32] byreflike",
        "t31 ref struct return =  -> Special.RefLike byreflike",
        "t32 void pointer return =  -> System.Void* pointer of System.Void",
        "t33 pointer field = System.Int32* pointer of System.Int32",
        "t34 function pointer field = System.Int32(System.Int32) fnptr",
        "t35 static pointer field = System.Int32* pointer of System.Int32",
        "t36 pointer property = System.Int32* pointer of System.Int32",
        "t37 function pointer property = System.Int32(System.Int32) fnptr",
        "t38 by reference property = System.Int32& byref of System.Int32",
        "t39 read-only reference property = System.Int32& byref of System.Int32",
        "t40 span property = System.Span`1[System.Int32] byreflike",
        "t41 ref struct property = Special.RefLike byreflike",
        "t42 static by reference property = System.Int32& byref of System.Int32",
        "t43 span field = System.Span`1[System.Int32] byreflike",
        "t44 read-only span field = System.ReadOnlySpan`1[System.Byte] byreflike",
        "t45 ref field = System.Int32& byref of System.Int32",
        "t46 read-only ref field = System.Int32& byref of System.Int32",
        "t47 ref struct field = Special.RefLike byreflike",
        "t48 pointer field in ref struct = System.Int32* pointer of System.Int32",
        "t49 function pointer field in ref struct = System.Void() fnptr",
        "t50 span property in ref struct = System.Span`1[System.Int32] byreflike",
        "t51 span parameter in ref struct = System.Span`1[System.Int32] byreflike -> System.Int32",
        "t52 span return in ref struct = System.Int32 -> System.Span`1[System.Int32] byreflike",
        "t53 by reference return in ref struct =  -> System.Int32& byref of System.Int32",
        "t54 by typed reference type = Method Int32 Typed(TypedReference) @Members",
        "t55 by pointer type = Method Int32 Pointer(Int32*) @Members",
        "t56 by span type = Method Int32 SpanParam(System.Span`1[System.Int32]) @Members",
        "t57 by ref struct type = Method Int32 Like(Special.RefLike) @Members",
        "t58 holder is by-ref-like = True",
    ];

    public static TheoryData<WasmTarget, FinalWasmOptimization> Cases()
    {
        var data = new TheoryData<WasmTarget, FinalWasmOptimization>();
        foreach (var (target, optimization) in OptimizationLevels.Every)
        {
            data.Add(target, optimization);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void MembersOfSpecialTypesAnswerAsOnDotNet(WasmTarget target, FinalWasmOptimization optimization)
    {
        using var assets = TestAssets.Create();
        var assembly = assets.CompileSourceWithCompiler($"MarkedSpecial{target}{optimization}", Source,
            TestAssets.RepositorySdkVersion, "latest", allowUnsafe: true);
        // Printing takes wasi:cli, which the platform world provides; type and member names in the output come from the
        // type symbols sidecar and the descriptors.
        var result = NetWasmCompiler.Compile(CreateReactorOptions(assets, assembly, "Special.EntryPoint", "Run", target) with
        {
            Optimization = optimization,
            EmitTypeNames = true,
        });

        var actual = ExecuteWithStandardWasiNodeCapturingOutput(result.ApplicationModule, assets.Directory, 0, target,
                result.StaticDataEnd, result.TypeSymbols!.Bytes)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).ToArray();

        // Every line that differs, so one run shows them all.
        var differences = Expected.Zip(actual).Where(pair => pair.First != pair.Second)
            .Select(pair => $"expected {pair.First}\nactual   {pair.Second}").ToArray();
        Assert.True(differences.Length == 0 && Expected.Length == actual.Length,
            $"{differences.Length} of {Expected.Length} lines differ ({actual.Length} printed):\n" + string.Join("\n", differences));
    }
}
