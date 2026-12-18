// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Collections.Immutable;
using NetWasm.Compiler.ComponentModel;
using NetWasm.Compiler.Core;
using NetWasm.TestInfrastructure;
using static NetWasm.Compiler.Tests.CompilerTestSupport;

namespace NetWasm.Compiler.Tests;

// Every public overload of every member lookup TypeMemberLookups recognises, each on a type of its own so that no
// other lookup's marks answer it, at every optimization level: an inliner that expanded a lookup into a call the
// analysis does not know (O3 and Os inline the most) would leave its type unmarked, and the lookup would throw. Each
// probe answers as desktop .NET 11 does. A failure returns 100 plus the probe's index:
//   100: GetMethods()
//   101: GetMethods(flags)
//   102: GetMethod(name)
//   103: GetMethod(name, flags)
//   104: GetMethod(name, flags, types)
//   105: GetMethod(name, types)
//   106: GetMethod(name, types, modifiers)
//   107: GetMethod(name, flags, binder, types, modifiers)
//   108: GetMethod(name, flags, binder, convention, types, modifiers)
//   109: GetMethod(name, generics, types)
//   110: GetMethod(name, generics, types, modifiers)
//   111: GetMethod(name, generics, flags, types)
//   112: GetMethod(name, generics, flags, binder, types, modifiers)
//   113: GetMethod(name, generics, flags, binder, convention, types, modifiers)
//   114: GetConstructors()
//   115: GetConstructors(flags)
//   116: GetConstructor(types)
//   117: GetConstructor(flags, types)
//   118: GetConstructor(flags, binder, types, modifiers)
//   119: GetConstructor(flags, binder, convention, types, modifiers)
//   120: TypeInitializer
//   121: GetFields()
//   122: GetFields(flags)
//   123: GetField(name)
//   124: GetField(name, flags)
//   125: GetProperties()
//   126: GetProperties(flags)
//   127: GetProperty(name)
//   128: GetProperty(name, flags)
//   129: GetProperty(name, returnType)
//   130: GetProperty(name, types)
//   131: GetProperty(name, returnType, types)
//   132: GetProperty(name, returnType, types, modifiers)
//   133: GetProperty(name, flags, binder, returnType, types, modifiers)
//   134: GetEvents()
//   135: GetEvents(flags)
//   136: GetEvent(name)
//   137: GetEvent(name, flags)
//   138: GetNestedTypes()
//   139: GetNestedTypes(flags)
//   140: GetNestedType(name)
//   141: GetNestedType(name, flags)
//   142: GetMembers()
//   143: GetMembers(flags)
//   144: GetMember(name)
//   145: GetMember(name, flags)
//   146: GetMember(name, kinds, flags)
//   147: GetInterfaces()
//   148: GetInterface(name)
//   149: GetInterface(name, ignoreCase)
public sealed class MarkedMemberLookupOverloadCompilationTests
{
    private const string Source = """
        using System;
        using System.Reflection;
        namespace Names;

        public interface IShape { void Z(); }

        public class T00 : IShape { public T00() { } public T00(int x) { } static T00() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T01 : IShape { public T01() { } public T01(int x) { } static T01() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T02 : IShape { public T02() { } public T02(int x) { } static T02() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T03 : IShape { public T03() { } public T03(int x) { } static T03() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T04 : IShape { public T04() { } public T04(int x) { } static T04() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T05 : IShape { public T05() { } public T05(int x) { } static T05() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T06 : IShape { public T06() { } public T06(int x) { } static T06() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T07 : IShape { public T07() { } public T07(int x) { } static T07() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T08 : IShape { public T08() { } public T08(int x) { } static T08() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T09 : IShape { public T09() { } public T09(int x) { } static T09() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T10 : IShape { public T10() { } public T10(int x) { } static T10() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T11 : IShape { public T11() { } public T11(int x) { } static T11() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T12 : IShape { public T12() { } public T12(int x) { } static T12() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T13 : IShape { public T13() { } public T13(int x) { } static T13() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T14 : IShape { public T14() { } public T14(int x) { } static T14() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T15 : IShape { public T15() { } public T15(int x) { } static T15() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T16 : IShape { public T16() { } public T16(int x) { } static T16() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T17 : IShape { public T17() { } public T17(int x) { } static T17() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T18 : IShape { public T18() { } public T18(int x) { } static T18() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T19 : IShape { public T19() { } public T19(int x) { } static T19() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T20 : IShape { public T20() { } public T20(int x) { } static T20() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T21 : IShape { public T21() { } public T21(int x) { } static T21() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T22 : IShape { public T22() { } public T22(int x) { } static T22() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T23 : IShape { public T23() { } public T23(int x) { } static T23() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T24 : IShape { public T24() { } public T24(int x) { } static T24() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T25 : IShape { public T25() { } public T25(int x) { } static T25() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T26 : IShape { public T26() { } public T26(int x) { } static T26() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T27 : IShape { public T27() { } public T27(int x) { } static T27() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T28 : IShape { public T28() { } public T28(int x) { } static T28() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T29 : IShape { public T29() { } public T29(int x) { } static T29() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T30 : IShape { public T30() { } public T30(int x) { } static T30() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T31 : IShape { public T31() { } public T31(int x) { } static T31() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T32 : IShape { public T32() { } public T32(int x) { } static T32() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T33 : IShape { public T33() { } public T33(int x) { } static T33() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T34 : IShape { public T34() { } public T34(int x) { } static T34() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T35 : IShape { public T35() { } public T35(int x) { } static T35() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T36 : IShape { public T36() { } public T36(int x) { } static T36() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T37 : IShape { public T37() { } public T37(int x) { } static T37() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T38 : IShape { public T38() { } public T38(int x) { } static T38() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T39 : IShape { public T39() { } public T39(int x) { } static T39() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T40 : IShape { public T40() { } public T40(int x) { } static T40() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T41 : IShape { public T41() { } public T41(int x) { } static T41() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T42 : IShape { public T42() { } public T42(int x) { } static T42() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T43 : IShape { public T43() { } public T43(int x) { } static T43() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T44 : IShape { public T44() { } public T44(int x) { } static T44() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T45 : IShape { public T45() { } public T45(int x) { } static T45() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T46 : IShape { public T46() { } public T46(int x) { } static T46() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T47 : IShape { public T47() { } public T47(int x) { } static T47() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T48 : IShape { public T48() { } public T48(int x) { } static T48() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }
        public class T49 : IShape { public T49() { } public T49(int x) { } static T49() { } public int M(int x) => x; public int F; public int P { get; set; } public event Action? E; public class N { } void IShape.Z() { } }

        public static class Probes
        {
            // A member as kind and name; an array as its members so, sorted ordinally.
            public static string S(object? o)
            {
                if (o is null) return "null";
                if (o is MemberInfo m) return m.MemberType + " " + m.Name;
                var a = (MemberInfo[])o;
                var s = new string[a.Length];
                for (var i = 0; i < a.Length; i++) s[i] = a[i].MemberType + " " + a[i].Name;
                Array.Sort(s, StringComparer.Ordinal);
                return string.Join(",", s);
            }

            public static string Run(int index)
            {
                try
                {
                    return index switch
                    {
                        0 => S(typeof(T00).GetMethods()),
                        1 => S(typeof(T01).GetMethods(BindingFlags.Public | BindingFlags.Instance)),
                        2 => S(typeof(T02).GetMethod("M")),
                        3 => S(typeof(T03).GetMethod("M", BindingFlags.Public | BindingFlags.Instance)),
                        4 => S(typeof(T04).GetMethod("M", BindingFlags.Public | BindingFlags.Instance, [typeof(int)])),
                        5 => S(typeof(T05).GetMethod("M", [typeof(int)])),
                        6 => S(typeof(T06).GetMethod("M", [typeof(int)], null)),
                        7 => S(typeof(T07).GetMethod("M", BindingFlags.Public | BindingFlags.Instance, null, [typeof(int)], null)),
                        8 => S(typeof(T08).GetMethod("M", BindingFlags.Public | BindingFlags.Instance, null, CallingConventions.Any, [typeof(int)], null)),
                        9 => S(typeof(T09).GetMethod("M", 0, [typeof(int)])),
                        10 => S(typeof(T10).GetMethod("M", 0, [typeof(int)], null)),
                        11 => S(typeof(T11).GetMethod("M", 0, BindingFlags.Public | BindingFlags.Instance, [typeof(int)])),
                        12 => S(typeof(T12).GetMethod("M", 0, BindingFlags.Public | BindingFlags.Instance, null, [typeof(int)], null)),
                        13 => S(typeof(T13).GetMethod("M", 0, BindingFlags.Public | BindingFlags.Instance, null, CallingConventions.Any, [typeof(int)], null)),
                        14 => S(typeof(T14).GetConstructors()),
                        15 => S(typeof(T15).GetConstructors(BindingFlags.Public | BindingFlags.Instance)),
                        16 => S(typeof(T16).GetConstructor([typeof(int)])),
                        17 => S(typeof(T17).GetConstructor(BindingFlags.Public | BindingFlags.Instance, [typeof(int)])),
                        18 => S(typeof(T18).GetConstructor(BindingFlags.Public | BindingFlags.Instance, null, [typeof(int)], null)),
                        19 => S(typeof(T19).GetConstructor(BindingFlags.Public | BindingFlags.Instance, null, CallingConventions.Any, [typeof(int)], null)),
                        20 => S(typeof(T20).TypeInitializer),
                        21 => S(typeof(T21).GetFields()),
                        22 => S(typeof(T22).GetFields(BindingFlags.Public | BindingFlags.Instance)),
                        23 => S(typeof(T23).GetField("F")),
                        24 => S(typeof(T24).GetField("F", BindingFlags.Public | BindingFlags.Instance)),
                        25 => S(typeof(T25).GetProperties()),
                        26 => S(typeof(T26).GetProperties(BindingFlags.Public | BindingFlags.Instance)),
                        27 => S(typeof(T27).GetProperty("P")),
                        28 => S(typeof(T28).GetProperty("P", BindingFlags.Public | BindingFlags.Instance)),
                        29 => S(typeof(T29).GetProperty("P", typeof(int))),
                        30 => S(typeof(T30).GetProperty("P", Type.EmptyTypes)),
                        31 => S(typeof(T31).GetProperty("P", typeof(int), Type.EmptyTypes)),
                        32 => S(typeof(T32).GetProperty("P", typeof(int), Type.EmptyTypes, null)),
                        33 => S(typeof(T33).GetProperty("P", BindingFlags.Public | BindingFlags.Instance, null, typeof(int), Type.EmptyTypes, null)),
                        34 => S(typeof(T34).GetEvents()),
                        35 => S(typeof(T35).GetEvents(BindingFlags.Public | BindingFlags.Instance)),
                        36 => S(typeof(T36).GetEvent("E")),
                        37 => S(typeof(T37).GetEvent("E", BindingFlags.Public | BindingFlags.Instance)),
                        38 => S(typeof(T38).GetNestedTypes()),
                        39 => S(typeof(T39).GetNestedTypes(BindingFlags.Public | BindingFlags.Static | BindingFlags.NonPublic)),
                        40 => S(typeof(T40).GetNestedType("N")),
                        41 => S(typeof(T41).GetNestedType("N", BindingFlags.Public | BindingFlags.Static | BindingFlags.NonPublic)),
                        42 => S(typeof(T42).GetMembers()),
                        43 => S(typeof(T43).GetMembers(BindingFlags.Public | BindingFlags.Instance)),
                        44 => S(typeof(T44).GetMember("M")),
                        45 => S(typeof(T45).GetMember("M", BindingFlags.Public | BindingFlags.Instance)),
                        46 => S(typeof(T46).GetMember("M", MemberTypes.Method, BindingFlags.Public | BindingFlags.Instance)),
                        47 => S(typeof(T47).GetInterfaces()),
                        48 => S(typeof(T48).GetInterface("IShape")),
                        49 => S(typeof(T49).GetInterface("ishape", true)),
                        _ => "end",
                    };
                }
                catch (Exception e)
                {
                    return "throws " + e.GetType().Name;
                }
            }
        }

        public static class EntryPoint
        {
            // Desktop .NET 11's answers, one per probe.
            private static readonly string[] s_expected =
            [
                "Method Equals,Method GetHashCode,Method GetType,Method M,Method ToString,Method add_E,Method get_P,Method remove_E,Method set_P",
                "Method Equals,Method GetHashCode,Method GetType,Method M,Method ToString,Method add_E,Method get_P,Method remove_E,Method set_P",
                "Method M",
                "Method M",
                "Method M",
                "Method M",
                "Method M",
                "Method M",
                "Method M",
                "Method M",
                "Method M",
                "Method M",
                "Method M",
                "Method M",
                "Constructor .ctor,Constructor .ctor",
                "Constructor .ctor,Constructor .ctor",
                "Constructor .ctor",
                "Constructor .ctor",
                "Constructor .ctor",
                "Constructor .ctor",
                "Constructor .cctor",
                "Field F",
                "Field F",
                "Field F",
                "Field F",
                "Property P",
                "Property P",
                "Property P",
                "Property P",
                "Property P",
                "Property P",
                "Property P",
                "Property P",
                "Property P",
                "Event E",
                "Event E",
                "Event E",
                "Event E",
                "NestedType N",
                "NestedType N",
                "NestedType N",
                "NestedType N",
                "Constructor .ctor,Constructor .ctor,Event E,Field F,Method Equals,Method GetHashCode,Method GetType,Method M,Method ToString,Method add_E,Method get_P,Method remove_E,Method set_P,NestedType N,Property P",
                "Constructor .ctor,Constructor .ctor,Event E,Field F,Method Equals,Method GetHashCode,Method GetType,Method M,Method ToString,Method add_E,Method get_P,Method remove_E,Method set_P,NestedType N,Property P",
                "Method M",
                "Method M",
                "Method M",
                "TypeInfo IShape",
                "TypeInfo IShape",
                "TypeInfo IShape",
            ];

            // 42 when every probe answers as desktop; otherwise 100 plus the first probe that does not.
            public static int Run(int input)
            {
                for (var i = 0; i < s_expected.Length; i++)
                {
                    if (Probes.Run(i) != s_expected[i]) return 100 + i;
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
    public void EveryLookupOverloadMarksWhatItAsksFor(WasmTarget target, FinalWasmOptimization optimization)
    {
        using var assets = TestAssets.Create();
        var assembly = assets.CompileSource($"Names{target}{optimization}", Source);
        // A nested type's name comes from the type symbols sidecar.
        var result = NetWasmCompiler.Compile(CreateReactorOptions(assets, assembly, "Names.EntryPoint", "Run", target) with
        {
            Optimization = optimization,
            EmitTypeNames = true,
        });

        Assert.Equal(42, ExecuteWithStandardWasiNode(result.ApplicationModule, assets.Directory, 41, target,
            result.StaticDataEnd, ImmutableDictionary<string, string>.Empty, null, typeSymbols: result.TypeSymbols!.Bytes));
    }
}
