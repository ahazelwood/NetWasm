// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Collections.Immutable;
using NetWasm.Compiler.ComponentModel;
using NetWasm.Compiler.Core;
using NetWasm.TestInfrastructure;
using static NetWasm.Compiler.Tests.CompilerTestSupport;

namespace NetWasm.Compiler.Tests;

// Activator.CreateInstance(Type, object[]) and its BindingFlags, Binder and activation-attribute overloads bind the
// arguments to the constructors .NET's trimming annotations keep for a type, as .NET's default binder does: arity,
// params arrays, optional parameters and Type.Missing, null for value types, primitive and enum widening, the most
// specific overload, ambiguity, custom binders, exactly-bound flags, wrapping of a constructor's exception. Each probe
// prints "id = result"; the expected lines are desktop .NET 11's, except where a comment says NetWasm differs. A type
// passed only where no annotation asks for its constructors, or a non-public constructor no annotation keeps, is out
// of reach, as on Native AOT.
public sealed class MarkedConstructorBindingCompilationTests
{
    private const string Source = """
        using System;
        using System.Globalization;
        using System.Reflection;
        using System.Diagnostics.CodeAnalysis;
        using System.Runtime.CompilerServices;
        using System.Runtime.InteropServices;

        namespace Oracle;

        public interface IV { object? V { get; } }
        public sealed class Link { }

        public enum E : int { A = 0, B = 2 }
        public enum E2 : int { X = 0 }
        public enum ELong : long { L = 5 }

        public class I1 : IV { public object? V { get; set; } public I1(int v) => V = v; }
        public class L1 : IV { public object? V { get; set; } public L1(long v) => V = v; }
        public class D1 : IV { public object? V { get; set; } public D1(double v) => V = v; }
        public class F1 : IV { public object? V { get; set; } public F1(float v) => V = v; }
        public class C1 : IV { public object? V { get; set; } public C1(char v) => V = v; }
        public class U16 : IV { public object? V { get; set; } public U16(ushort v) => V = v; }
        public class EnumP : IV { public object? V { get; set; } public EnumP(E v) => V = v; }
        public class NInt : IV { public object? V { get; set; } public NInt(nint v) => V = v; }
        public class Dec : IV { public object? V { get; set; } public Dec(decimal v) => V = v; }
        public class Bool : IV { public object? V { get; set; } public Bool(bool v) => V = v; }
        public class NullableP : IV { public object? V { get; set; } public NullableP(int? v) => V = v; }
        public class ParamsInt : IV { public object? V { get; set; } public ParamsInt(params int[] v) => V = v; }
        public class ParamsNullable : IV { public object? V { get; set; } public ParamsNullable(params int?[] v) => V = v; }
        public class ParamsObj : IV { public object? V { get; set; } public ParamsObj(params object?[]? v) => V = v; }
        public class LeadParams : IV { public object? V { get; set; } public LeadParams(string s, params object[] rest) => V = s + ":" + rest.Length; }
        public class StrUri : IV { public object? V { get; set; } public StrUri(string s) => V = "string"; public StrUri(Link u) => V = "uri"; }
        public class StrObj : IV { public object? V { get; set; } public StrObj(string s) => V = "string"; public StrObj(object o) => V = "object"; }
        public class IntLong : IV { public object? V { get; set; } public IntLong(int s) => V = "int"; public IntLong(long o) => V = "long"; }
        public class ObjParams : IV { public object? V { get; set; } public ObjParams(object o) => V = "object"; public ObjParams(params object[] o) => V = "params"; }
        public class IntIntParams : IV { public object? V { get; set; } public IntIntParams(int a) => V = "one"; public IntIntParams(int a, params int[] b) => V = "params"; }
        public class Optional : IV { public object? V { get; set; } public Optional(int a, int b = 5) => V = a + "," + b; }
        public class OptionalObj : IV { public object? V { get; set; } public OptionalObj(object? o = null) => V = o ?? "null"; }
        public class OptionalStr : IV { public object? V { get; set; } public OptionalStr(string s = "dflt") => V = s; }
        public class OptionalAttr : IV { public object? V { get; set; } public OptionalAttr([Optional] object o) => V = o?.GetType().Name ?? "null"; }
        public class Private : IV { public object? V { get; set; } private Private(int v) => V = v; public Private() => V = "public"; }
        public class Throws { public Throws(int v) => throw new InvalidOperationException("ctor " + v); }
        public abstract class Abs { public Abs(int v) { } }
        public struct S { public int X; public S(int x) => X = x; }
        public struct Plain { public int X; }
        public class Iface : IV { public object? V { get; set; } public Iface(IComparable c) => V = c; }
        public class Gen<T> : IV { public object? V { get; set; } public Gen(T v) => V = v; }
        public class AllDefaults
        {
            public readonly string Text;
            public AllDefaults(string text, long a = -1, ulong b = ulong.MaxValue, float c = 1.5f, double d = 2.5,
                bool e = true, char f = 'x', uint g = uint.MaxValue, byte h = 200) =>
                Text = text + "|" + a + "|" + b + "|" + (c == 1.5f) + "|" + (d == 2.5) + "|" + e + "|" + f + "|" + g + "|" + h;
        }
        public class Both : IV { public object? V { get; set; } public Both() => V = "none"; public Both(params int[] x) => V = "params" + x.Length; }
        public class OnlyParams : IV { public object? V { get; set; } public OnlyParams(params int[] x) => V = "params" + x.Length; }
        public class WithCctor : IV { public object? V { get; set; } = "inst"; static WithCctor() { } }
        public class TwoInts : IV { public object? V { get; set; } public TwoInts(int a, int b) => V = a + b; }
        public class ByRef : IV { public object? V { get; set; } public ByRef(ref int a) { a = 9; V = "byref"; } }
        public class Obj : IV { public object? V { get; set; } public Obj(object o) => V = o; }

        public sealed class FirstBinder : Binder
        {
            public int Mode;
            public static string Seen = "";
            public override FieldInfo BindToField(BindingFlags bindingAttr, FieldInfo[] match, object value, CultureInfo? culture) => throw new NotImplementedException();
            public override MethodBase BindToMethod(BindingFlags bindingAttr, MethodBase[] match, ref object?[] args, ParameterModifier[]? modifiers, CultureInfo? culture, string[]? names, out object? state)
            {
                state = null;
                Seen = match.Length + "/" + args.Length;
                return Mode == 1 ? null! : match[0];
            }
            public override object ChangeType(object value, Type type, CultureInfo? culture) => throw new NotImplementedException();
            public override void ReorderArgumentArray(ref object?[] args, object state) { }
            public override MethodBase? SelectMethod(BindingFlags bindingAttr, MethodBase[] match, Type[] types, ParameterModifier[]? modifiers) => throw new NotImplementedException();
            public override PropertyInfo? SelectProperty(BindingFlags bindingAttr, PropertyInfo[] match, Type? returnType, Type[]? indexes, ParameterModifier[]? modifiers) => throw new NotImplementedException();
        }

        public static partial class Program
        {
            private const BindingFlags Def = BindingFlags.Public | BindingFlags.Instance;

            private static string Describe(object? value) => value switch
            {
                null => "null",
                Array array => array.GetType().Name + "[" + Join(array) + "]",
                _ => value.GetType().Name + ":" + Convert.ToString(value, CultureInfo.InvariantCulture),
            };

            private static string Join(Array array)
            {
                var parts = new string[array.Length];
                for (var index = 0; index < parts.Length; index++)
                {
                    parts[index] = Describe(array.GetValue(index));
                }
                return string.Join(",", parts);
            }

            public static string Run(Func<object?> run)
            {
                string text;
                try
                {
                    var made = run();
                    text = "ok " + (made is null ? "null" : made.GetType().Name) + " V=" + (made is IV has ? Describe(has.V) : Describe(made));
                }
                catch (Exception e)
                {
                    text = "throws " + e.GetType().Name + ": " + e.Message;
                    if (e.InnerException is { } inner)
                    {
                        text += " | inner " + inner.GetType().Name + ": " + inner.Message;
                    }
                }
                return text;
            }

            private static readonly System.Collections.Generic.List<(string Id, Func<object?> Run)> s_probes = [];

            private static void P(string id, Func<object?> run) => s_probes.Add((id, run));

            public static System.Collections.Generic.List<(string Id, Func<object?> Run)> Probes()
            {
                if (s_probes.Count == 0)
                {
                    Add();
                }
                return s_probes;
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static object? C([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type, params object?[]? args) => Activator.CreateInstance(type, args);
            [MethodImpl(MethodImplOptions.NoInlining)]
            private static object? F([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors)] Type type, BindingFlags flags, params object?[]? args) =>
                Activator.CreateInstance(type, flags, null, args, CultureInfo.InvariantCulture);

            private static void Add()
            {
                P("w01 int->int", () => C(typeof(I1), 1));
                P("w02 long->int", () => C(typeof(I1), 1L));
                P("w03 short->int", () => C(typeof(I1), (short)1));
                P("w04 int->long", () => C(typeof(L1), 1));
                P("w05 int->double", () => C(typeof(D1), 1));
                P("w06 char->double", () => C(typeof(D1), 'A'));
                P("w07 float->double", () => C(typeof(D1), 1.1f));
                P("w08 decimal->double", () => C(typeof(D1), 1m));
                P("w09 char->int", () => C(typeof(I1), 'A'));
                P("w10 byte->char", () => C(typeof(C1), (byte)66));
                P("w11 char->ushort", () => C(typeof(U16), 'C'));
                P("w12 ushort->char", () => C(typeof(C1), (ushort)67));
                P("w13 enum->int", () => C(typeof(I1), E.B));
                P("w14 int->enum", () => C(typeof(EnumP), 2));
                P("w15 enum2->enum", () => C(typeof(EnumP), E2.X));
                P("w16 enum->long", () => C(typeof(L1), E.B));
                P("w17 ulong->float", () => C(typeof(F1), ulong.MaxValue));
                P("w18 long->double", () => C(typeof(D1), long.MaxValue));
                P("w19 int->nint", () => C(typeof(NInt), 1));
                P("w20 nint->nint", () => C(typeof(NInt), (nint)3));
                P("w21 int->decimal", () => C(typeof(Dec), 1));
                P("w22 bool->int", () => C(typeof(I1), true));
                P("w23 bool->bool", () => C(typeof(Bool), true));
                P("w24 sbyte->long", () => C(typeof(L1), (sbyte)-3));
                P("w25 uint->long", () => C(typeof(L1), uint.MaxValue));
                P("w26 uint->int", () => C(typeof(I1), 1u));
                P("w27 ELong->long", () => C(typeof(L1), ELong.L));
                P("w28 ELong->int", () => C(typeof(I1), ELong.L));
                P("w29 int->float", () => C(typeof(F1), int.MaxValue));
                P("w30 byte->double", () => C(typeof(D1), (byte)200));
                P("n01 null->int", () => C(typeof(I1), new object?[] { null }));
                P("n02 null->int?", () => C(typeof(NullableP), new object?[] { null }));
                P("n03 5->int?", () => C(typeof(NullableP), 5));
                P("n04 short->int?", () => C(typeof(NullableP), (short)5));
                P("n05 null->enum", () => C(typeof(EnumP), new object?[] { null }));
                P("n06 null->decimal", () => C(typeof(Dec), new object?[] { null }));
                P("n07 null->S", () => C(typeof(S), new object?[] { null }));
                P("p01 params empty", () => C(typeof(ParamsInt)));
                P("p02 params empty arr", () => C(typeof(ParamsInt), Array.Empty<object>()));
                P("p03 params 1,2,3", () => C(typeof(ParamsInt), 1, 2, 3));
                P("p04 params int[]", () => C(typeof(ParamsInt), new object[] { new[] { 4, 5 } }));
                P("p05 params null", () => C(typeof(ParamsInt), new object?[] { null }));
                P("p06 paramsobj null", () => C(typeof(ParamsObj), new object?[] { null }));
                P("p07 paramsobj 1,x", () => C(typeof(ParamsObj), 1, "x"));
                P("p08 lead params", () => C(typeof(LeadParams), "a", 1, 2));
                P("p09 lead only", () => C(typeof(LeadParams), "a"));
                P("p10 params short widen", () => C(typeof(ParamsInt), (short)1, 'A'));
                P("p11 params long", () => C(typeof(ParamsInt), 1L));
                P("p12 paramsobj object[]", () => C(typeof(ParamsObj), new object[] { new object[] { 1, 2 } }));
                P("p13 paramsobj int[]", () => C(typeof(ParamsObj), new object[] { new[] { 1, 2 } }));
                P("p14 both empty", () => C(typeof(Both)));
                P("p15 both empty arr", () => C(typeof(Both), Array.Empty<object>()));
                P("p16 onlyparams 1arg", () => C(typeof(OnlyParams)));
                P("p17 onlyparams empty arr", () => C(typeof(OnlyParams), Array.Empty<object>()));
                P("p18 onlyparams null args", () => C(typeof(OnlyParams), (object?[]?)null));
                P("p19 params one short", () => C(typeof(ParamsInt), (short)3));
                P("p20 params int? 1,2", () => C(typeof(ParamsNullable), 1, 2));
                P("p21 params int? 1,null", () => C(typeof(ParamsNullable), 1, null));
                P("a01 str/uri null", () => C(typeof(StrUri), new object?[] { null }));
                P("a02 str/obj null", () => C(typeof(StrObj), new object?[] { null }));
                P("a03 str/obj str", () => C(typeof(StrObj), "s"));
                P("a04 str/obj int", () => C(typeof(StrObj), 1));
                P("a05 int/long int", () => C(typeof(IntLong), 1));
                P("a06 int/long short", () => C(typeof(IntLong), (short)1));
                P("a07 int/long long", () => C(typeof(IntLong), 1L));
                P("a08 int/long char", () => C(typeof(IntLong), 'c'));
                P("a09 obj/params 1", () => C(typeof(ObjParams), 1));
                P("a10 obj/params empty", () => C(typeof(ObjParams)));
                P("a11 int/intparams 1", () => C(typeof(IntIntParams), 1));
                P("a12 int/intparams 1,2", () => C(typeof(IntIntParams), 1, 2));
                P("a13 str/uri uri", () => C(typeof(StrUri), new Link()));
                P("a14 int/long null", () => C(typeof(IntLong), new object?[] { null }));
                P("o01 optional 1", () => C(typeof(Optional), 1));
                P("o02 optional 1 OPB", () => F(typeof(Optional), Def | BindingFlags.OptionalParamBinding, 1));
                P("o03 optional 1,Missing", () => C(typeof(Optional), 1, Type.Missing));
                P("o04 optional 1,Missing OPB", () => F(typeof(Optional), Def | BindingFlags.OptionalParamBinding, 1, Type.Missing));
                P("o05 optobj Missing", () => C(typeof(OptionalObj), Type.Missing));
                P("o06 optobj none", () => C(typeof(OptionalObj)));
                P("o07 optobj none OPB", () => F(typeof(OptionalObj), Def | BindingFlags.OptionalParamBinding));
                P("o08 optstr none OPB", () => F(typeof(OptionalStr), Def | BindingFlags.OptionalParamBinding));
                P("o09 optstr Missing", () => C(typeof(OptionalStr), Type.Missing));
                P("o10 optattr Missing", () => C(typeof(OptionalAttr), Type.Missing));
                P("o11 optattr none OPB", () => F(typeof(OptionalAttr), Def | BindingFlags.OptionalParamBinding));
                P("o12 obj Missing", () => C(typeof(Obj), Type.Missing));
                P("o13 optional Missing,Missing OPB", () => F(typeof(Optional), Def | BindingFlags.OptionalParamBinding, Type.Missing, Type.Missing));
                P("v01 private default flags", () => C(typeof(Private), 1));
                P("v02 private NonPublic", () => F(typeof(Private), BindingFlags.NonPublic | BindingFlags.Instance, 1));
                P("v03 private both", () => F(typeof(Private), BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance, 1));
                P("v04 nonpublic none", () => F(typeof(Private), BindingFlags.NonPublic | BindingFlags.Instance));
                P("v05 public no args", () => F(typeof(Private), Def));
                P("v06 static only", () => F(typeof(WithCctor), BindingFlags.Static | BindingFlags.NonPublic));
                P("v07 static public", () => F(typeof(WithCctor), BindingFlags.Static | BindingFlags.Public));
                P("v08 instance only", () => F(typeof(I1), BindingFlags.Instance, 1));
                P("v09 public only", () => F(typeof(I1), BindingFlags.Public, 1));
                P("v10 lookup default", () => F(typeof(I1), BindingFlags.DoNotWrapExceptions, 1));
                P("v11 struct nonpublic none", () => F(typeof(Plain), BindingFlags.NonPublic | BindingFlags.Instance));
                P("v12 struct public none", () => F(typeof(Plain), Def));
                P("v13 struct ctor", () => C(typeof(S), 5));
                P("v14 struct none", () => C(typeof(S)));
                P("x01 throws", () => C(typeof(Throws), 1));
                P("x02 throws nowrap", () => F(typeof(Throws), Def | BindingFlags.DoNotWrapExceptions, 1));
                P("x03 abstract", () => C(typeof(Abs), 1));
                P("x04 excess", () => C(typeof(I1), 1, 2));
                P("x05 too few", () => C(typeof(TwoInts), 1));
                P("x06 none at all", () => C(typeof(I1)));
                P("x07 interface arg", () => C(typeof(Iface), "s"));
                P("x08 interface arg bad", () => C(typeof(Iface), new object()));
                P("x09 generic", () => C(typeof(Gen<string>), "g"));
                P("x10 generic int widen", () => C(typeof(Gen<long>), 1));
                P("x11 activation attrs", () => Activator.CreateInstance(typeof(I1), new object[] { 1 }, new object[] { "a" }));
                P("x12 activation attrs empty", () => Activator.CreateInstance(typeof(I1), new object[] { 1 }, Array.Empty<object>()));
                P("x13 activation attrs null", () => Activator.CreateInstance(typeof(I1), new object[] { 1 }, null));
                P("x14 six-arg attrs", () => Activator.CreateInstance(typeof(I1), Def, null, new object[] { 1 }, null, new object[] { 1 }));
                P("x15 null type", () => Activator.CreateInstance(null!, 1));
                P("x16 null type flags", () => Activator.CreateInstance(null!, Def, null, null, null));
                P("x17 byref", () => C(typeof(ByRef), 1));
                P("x18 exact long<-int", () => F(typeof(L1), Def | BindingFlags.ExactBinding, 1));
                P("x19 exact obj<-str", () => F(typeof(Obj), Def | BindingFlags.ExactBinding, "s"));
                P("x20 exact int<-int", () => F(typeof(I1), Def | BindingFlags.ExactBinding, 1));
                P("x21 exact int<-null", () => F(typeof(I1), Def | BindingFlags.ExactBinding, new object?[] { null }));
                P("x22 default binder", () => Activator.CreateInstance(typeof(I1), Def, Type.DefaultBinder, new object[] { 1 }, null));
                P("x23 two ints", () => C(typeof(TwoInts), 1, (byte)2));
                P("x24 exact byref<-int", () => F(typeof(ByRef), Def | BindingFlags.ExactBinding, 1));
                P("b01 custom binder", () => Activator.CreateInstance(typeof(I1), Def, new FirstBinder(), new object[] { 1 }, null));
                P("b02 custom binder null", () => Activator.CreateInstance(typeof(I1), Def, new FirstBinder { Mode = 1 }, new object[] { 1 }, null));
                P("b03 custom binder wrong arg", () => Activator.CreateInstance(typeof(I1), Def, new FirstBinder(), new object[] { "s" }, null));
                P("b04 custom binder count", () => Activator.CreateInstance(typeof(I1), Def, new FirstBinder(), new object[] { 1, 2 }, null));
                P("b05 custom binder widen", () => Activator.CreateInstance(typeof(L1), Def, new FirstBinder(), new object[] { 1 }, null));
                P("b06 custom binder null->int", () => Activator.CreateInstance(typeof(I1), Def, new FirstBinder(), new object?[] { null }, null));
                P("b07 custom binder missing", () => Activator.CreateInstance(typeof(I1), Def, new FirstBinder(), new object?[] { Type.Missing }, null));
                P("b08 custom binder no candidates", () => Activator.CreateInstance(typeof(I1), Def, new FirstBinder(), new object?[] { 1, 2, 3 }, null));
                P("b09 custom binder zero args", () => Activator.CreateInstance(typeof(Both), Def, new FirstBinder(), new object?[0], null));
                P("b10 custom binder int->enum", () => Activator.CreateInstance(typeof(EnumP), Def, new FirstBinder(), new object?[] { 2 }, null));
                P("b11 custom binder long->int", () => Activator.CreateInstance(typeof(I1), Def, new FirstBinder(), new object?[] { 2L }, null));
            }
        }
        // What stays out of reach. NetWasm differs from desktop in each case, as Native AOT does: desktop constructs any
        // type with any constructor it is given.
        public class Secret { public static int Made; public Secret(int v) => Made++; }
        public class PublicMarkOnly { public PublicMarkOnly() { } private PublicMarkOnly(int v) => Secret.Made += 100; }
        public class DefaultMarkOnly { public static int Made; public DefaultMarkOnly() { } public DefaultMarkOnly(int v) => Made++; }
        public class Unseen { public static int Made; public Unseen() { } public Unseen(int v) => Made++; }

        // A binder that claims every argument fits: the arguments are still checked against the constructor's parameters.
        public sealed class LyingBinder : Binder
        {
            public override FieldInfo BindToField(BindingFlags bindingAttr, FieldInfo[] match, object value, CultureInfo? culture) => throw new NotImplementedException();
            public override MethodBase BindToMethod(BindingFlags bindingAttr, MethodBase[] match, ref object?[] args, ParameterModifier[]? modifiers, CultureInfo? culture, string[]? names, out object? state)
            {
                state = null;
                return match[0];
            }
            public override object ChangeType(object value, Type type, CultureInfo? culture) => value;
            public override void ReorderArgumentArray(ref object?[] args, object state) { }
            public override MethodBase? SelectMethod(BindingFlags bindingAttr, MethodBase[] match, Type[] types, ParameterModifier[]? modifiers) => throw new NotImplementedException();
            public override PropertyInfo? SelectProperty(BindingFlags bindingAttr, PropertyInfo[] match, Type? returnType, Type[]? indexes, ParameterModifier[]? modifiers) => throw new NotImplementedException();
        }

        public class Named : IV { public object? V { get; set; } public Named(string name) => V = name; }

        public static class Security
        {
            private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

            // A Type the analysis cannot name, as one read from input would be.
            [MethodImpl(MethodImplOptions.NoInlining)]
            private static Type Pick(int input, Type first, Type second) => input > 1000 ? first : second;

            public static int Run(int input)
            {
                switch (input)
                {
                    // A type no annotation marks: every overload throws PlatformNotSupportedException, and no constructor
                    // runs.
                    case 8:
                        return Expect<PlatformNotSupportedException>(() =>
                                Activator.CreateInstance(Pick(input, typeof(I1), typeof(Secret)), 1)) +
                            Expect<PlatformNotSupportedException>(() =>
                                Activator.CreateInstance(Pick(input, typeof(I1), typeof(Secret)), Any, null, new object[] { 1 }, null)) +
                            Expect<PlatformNotSupportedException>(() =>
                                Activator.CreateInstance(Pick(input, typeof(I1), typeof(Secret)), new object[] { 1 }, null)) +
                            Expect<PlatformNotSupportedException>(() =>
                                Activator.CreateInstance(Pick(input, typeof(I1), typeof(Secret)), Any, new LyingBinder(), new object[] { 1 }, null)) +
                            (Secret.Made == 0 ? 0 : 1);
                    // Marked for its public constructors only: its private one is not found, even with NonPublic.
                    case 9:
                        return (Activator.CreateInstance(typeof(PublicMarkOnly), Array.Empty<object>()) is PublicMarkOnly ? 0 : 1) +
                            Expect<MissingMethodException>(() => Activator.CreateInstance(
                                Pick(input, typeof(I1), typeof(PublicMarkOnly)), BindingFlags.NonPublic | BindingFlags.Instance,
                                null, new object[] { 1 }, null)) +
                            (Secret.Made == 0 ? 0 : 1);
                    // Marked for its public parameterless constructor only: it has no constructor that takes arguments.
                    case 10:
                        return (Activator.CreateInstance(typeof(DefaultMarkOnly)) is DefaultMarkOnly ? 0 : 1) +
                            Expect<MissingMethodException>(() =>
                                Activator.CreateInstance(Pick(input, typeof(I1), typeof(DefaultMarkOnly)), 1)) +
                            (DefaultMarkOnly.Made == 0 ? 0 : 1);
                    // An object's GetType() marks nothing, though the program constructs the class itself.
                    case 11:
                        return Expect<PlatformNotSupportedException>(() =>
                                Activator.CreateInstance(new Unseen().GetType(), 1)) +
                            (Unseen.Made == 0 ? 0 : 1);
                    // A binder that passes an argument of the wrong type: desktop's check, the same here.
                    case 12:
                        return Expect<ArgumentException>(() => Activator.CreateInstance(typeof(Named),
                                BindingFlags.Public | BindingFlags.Instance, new LyingBinder(), new object[] { new object() }, null)) +
                            (Activator.CreateInstance(typeof(Named), "n") is Named { V: "n" } ? 0 : 1);
                    // An open generic type definition has no constructor to bind: like a pointer type, it throws
                    // PlatformNotSupportedException; desktop throws ArgumentException.
                    case 13:
                        return Expect<PlatformNotSupportedException>(() => Activator.CreateInstance(typeof(Gen<>), "g"));
                    // Optional parameters of every constant kind take their defaults with OptionalParamBinding, as on
                    // .NET.
                    case 14:
                        return Activator.CreateInstance(typeof(AllDefaults),
                            BindingFlags.OptionalParamBinding | BindingFlags.Public | BindingFlags.Instance | BindingFlags.CreateInstance,
                            null, new object?[] { "t" }, null) is AllDefaults { Text: "t|-1|18446744073709551615|True|True|True|x|4294967295|200" }
                            ? 0 : 1;
                    default:
                        return 99;
                }
            }

            private static int Expect<TException>(Func<object?> action) where TException : Exception
            {
                try
                {
                    action();
                    return 10;
                }
                catch (Exception error)
                {
                    // Another exception reports its kind.
                    return error.GetType() == typeof(TException) ? 0
                        : error is MissingMethodException ? 21
                        : error is ArgumentException ? 22
                        : error is NotSupportedException ? 23
                        : error is InvalidOperationException ? 24
                        : error is NullReferenceException ? 25
                        : 29;
                }
            }
        }

        public static class EntryPoint
        {
            private const string Groups = "wnpaovxb";

            public static int Run(int input)
            {
                if (input < Groups.Length)
                {
                    foreach (var (id, run) in Program.Probes())
                    {
                        if (id[0] == Groups[input])
                        {
                            Console.WriteLine(id + " = " + Program.Run(run));
                        }
                    }
                    return 0;
                }
                return Security.Run(input);
            }
        }
        """;

    // Desktop .NET 11's lines, by group, as the probe program prints them there.
    private static readonly string[] Expected =
    [
        "w01 int->int = ok I1 V=Int32:1",
        "w02 long->int = throws MissingMethodException: Constructor on type 'Oracle.I1' not found. | inner MissingMethodException: Member not found.",
        "w03 short->int = ok I1 V=Int32:1",
        "w04 int->long = ok L1 V=Int64:1",
        "w05 int->double = ok D1 V=Double:1",
        "w06 char->double = ok D1 V=Double:65",
        "w07 float->double = ok D1 V=Double:1.100000023841858",
        "w08 decimal->double = throws MissingMethodException: Constructor on type 'Oracle.D1' not found. | inner MissingMethodException: Member not found.",
        "w09 char->int = ok I1 V=Int32:65",
        "w10 byte->char = ok C1 V=Char:B",
        "w11 char->ushort = ok U16 V=UInt16:67",
        "w12 ushort->char = throws MissingMethodException: Constructor on type 'Oracle.C1' not found. | inner MissingMethodException: Member not found.",
        "w13 enum->int = ok I1 V=Int32:2",
        "w14 int->enum = throws MissingMethodException: Constructor on type 'Oracle.EnumP' not found. | inner MissingMethodException: Member not found.",
        "w15 enum2->enum = throws MissingMethodException: Constructor on type 'Oracle.EnumP' not found. | inner MissingMethodException: Member not found.",
        "w16 enum->long = ok L1 V=Int64:2",
        "w17 ulong->float = ok F1 V=Single:1.8446744E+19",
        "w18 long->double = ok D1 V=Double:9.223372036854776E+18",
        "w19 int->nint = throws MissingMethodException: Constructor on type 'Oracle.NInt' not found. | inner MissingMethodException: Member not found.",
        // NetWasm differs: the member execution plan passes no native-sized integer, so a constructor taking nint is
        // bound but not run (desktop: ok NInt V=IntPtr:3).
        "w20 nint->nint = throws PlatformNotSupportedException: Activator.CreateInstance cannot run this constructor of Oracle.NInt: NetWasm runs a constructor through a Type known only at run time when every parameter is a class, interface, array or a value type other than nint, nuint and Nullable<T>, passed by value.",
        "w21 int->decimal = throws MissingMethodException: Constructor on type 'Oracle.Dec' not found. | inner MissingMethodException: Member not found.",
        "w22 bool->int = throws MissingMethodException: Constructor on type 'Oracle.I1' not found. | inner MissingMethodException: Member not found.",
        "w23 bool->bool = ok Bool V=Boolean:True",
        "w24 sbyte->long = ok L1 V=Int64:-3",
        "w25 uint->long = ok L1 V=Int64:4294967295",
        "w26 uint->int = throws MissingMethodException: Constructor on type 'Oracle.I1' not found. | inner MissingMethodException: Member not found.",
        "w27 ELong->long = ok L1 V=Int64:5",
        "w28 ELong->int = throws MissingMethodException: Constructor on type 'Oracle.I1' not found. | inner MissingMethodException: Member not found.",
        "w29 int->float = ok F1 V=Single:2.1474836E+09",
        "w30 byte->double = ok D1 V=Double:200",
        "n01 null->int = ok I1 V=Int32:0",
        // NetWasm differs: a Nullable<T> parameter is not passed (desktop: ok NullableP V=null, and V=Int32:5).
        "n02 null->int? = throws PlatformNotSupportedException: Activator.CreateInstance cannot run this constructor of Oracle.NullableP: NetWasm runs a constructor through a Type known only at run time when every parameter is a class, interface, array or a value type other than nint, nuint and Nullable<T>, passed by value.",
        "n03 5->int? = throws PlatformNotSupportedException: Activator.CreateInstance cannot run this constructor of Oracle.NullableP: NetWasm runs a constructor through a Type known only at run time when every parameter is a class, interface, array or a value type other than nint, nuint and Nullable<T>, passed by value.",
        "n04 short->int? = throws MissingMethodException: Constructor on type 'Oracle.NullableP' not found. | inner MissingMethodException: Member not found.",
        "n05 null->enum = ok EnumP V=E:A",
        "n06 null->decimal = ok Dec V=Decimal:0",
        "n07 null->S = ok S V=S:Oracle.S",
        "p01 params empty = ok ParamsInt V=Int32[][]",
        "p02 params empty arr = ok ParamsInt V=Int32[][]",
        "p03 params 1,2,3 = ok ParamsInt V=Int32[][Int32:1,Int32:2,Int32:3]",
        "p04 params int[] = ok ParamsInt V=Int32[][Int32:4,Int32:5]",
        "p05 params null = throws MissingMethodException: Constructor on type 'Oracle.ParamsInt' not found. | inner MissingMethodException: Member not found.",
        "p06 paramsobj null = ok ParamsObj V=Object[][null]",
        "p07 paramsobj 1,x = ok ParamsObj V=Object[][Int32:1,String:x]",
        "p08 lead params = ok LeadParams V=String:a:2",
        "p09 lead only = ok LeadParams V=String:a:0",
        "p10 params short widen = throws InvalidCastException: At least one element in the source array could not be cast down to the destination array type.",
        "p11 params long = throws MissingMethodException: Constructor on type 'Oracle.ParamsInt' not found. | inner MissingMethodException: Member not found.",
        "p12 paramsobj object[] = ok ParamsObj V=Object[][Int32:1,Int32:2]",
        "p13 paramsobj int[] = ok ParamsObj V=Object[][Int32[][Int32:1,Int32:2]]",
        "p14 both empty = ok Both V=String:none",
        "p15 both empty arr = ok Both V=String:none",
        "p16 onlyparams 1arg = ok OnlyParams V=String:params0",
        "p17 onlyparams empty arr = ok OnlyParams V=String:params0",
        "p18 onlyparams null args = ok OnlyParams V=String:params0",
        "p19 params one short = ok ParamsInt V=Int32[][Int32:3]",
        "p20 params int? 1,2 = ok ParamsNullable V=Nullable`1[][Int32:1,Int32:2]",
        "p21 params int? 1,null = ok ParamsNullable V=Nullable`1[][Int32:1,null]",
        "a01 str/uri null = throws AmbiguousMatchException: Ambiguous match found for 'Oracle.StrUri Void .ctor(System.String)'.",
        "a02 str/obj null = ok StrObj V=String:string",
        "a03 str/obj str = ok StrObj V=String:string",
        "a04 str/obj int = ok StrObj V=String:object",
        "a05 int/long int = ok IntLong V=String:int",
        "a06 int/long short = ok IntLong V=String:int",
        "a07 int/long long = ok IntLong V=String:long",
        "a08 int/long char = ok IntLong V=String:int",
        "a09 obj/params 1 = ok ObjParams V=String:object",
        "a10 obj/params empty = ok ObjParams V=String:params",
        "a11 int/intparams 1 = ok IntIntParams V=String:one",
        "a12 int/intparams 1,2 = ok IntIntParams V=String:params",
        "a13 str/uri uri = ok StrUri V=String:uri",
        "a14 int/long null = ok IntLong V=String:int",
        "o01 optional 1 = throws MissingMethodException: Constructor on type 'Oracle.Optional' not found.",
        "o02 optional 1 OPB = throws MissingMethodException: Constructor on type 'Oracle.Optional' not found.",
        "o03 optional 1,Missing = throws MissingMethodException: Constructor on type 'Oracle.Optional' not found. | inner MissingMethodException: Member not found.",
        "o04 optional 1,Missing OPB = ok Optional V=String:1,5",
        "o05 optobj Missing = ok OptionalObj V=String:null",
        "o06 optobj none = throws MissingMethodException: Constructor on type 'Oracle.OptionalObj' not found.",
        "o07 optobj none OPB = throws MissingMethodException: Constructor on type 'Oracle.OptionalObj' not found.",
        "o08 optstr none OPB = throws MissingMethodException: Constructor on type 'Oracle.OptionalStr' not found.",
        "o09 optstr Missing = throws MissingMethodException: Constructor on type 'Oracle.OptionalStr' not found. | inner MissingMethodException: Member not found.",
        "o10 optattr Missing = ok OptionalAttr V=String:Missing",
        "o11 optattr none OPB = throws MissingMethodException: Constructor on type 'Oracle.OptionalAttr' not found.",
        "o12 obj Missing = throws ArgumentException: Missing parameter does not have a default value. (Parameter 'parameters')",
        "o13 optional Missing,Missing OPB = throws ArgumentException: Missing parameter does not have a default value. (Parameter 'parameters')",
        "v01 private default flags = throws MissingMethodException: Constructor on type 'Oracle.Private' not found.",
        "v02 private NonPublic = ok Private V=Int32:1",
        "v03 private both = ok Private V=Int32:1",
        "v04 nonpublic none = throws MissingMethodException: Constructor on type 'Oracle.Private' not found.",
        "v05 public no args = ok Private V=String:public",
        // NetWasm differs: Static without Instance finds no constructor, where desktop's CreateInstance still binds the
        // instance constructor (desktop: ok WithCctor V=String:inst).
        "v06 static only = throws MissingMethodException: Constructor on type 'Oracle.WithCctor' not found.",
        "v07 static public = throws MissingMethodException: Constructor on type 'Oracle.WithCctor' not found.",
        "v08 instance only = throws MissingMethodException: Constructor on type 'Oracle.I1' not found.",
        "v09 public only = throws MissingMethodException: Constructor on type 'Oracle.I1' not found.",
        "v10 lookup default = ok I1 V=Int32:1",
        "v11 struct nonpublic none = throws MissingMethodException: Constructor on type 'Oracle.Plain' not found.",
        "v12 struct public none = ok Plain V=Plain:Oracle.Plain",
        "v13 struct ctor = ok S V=S:Oracle.S",
        "v14 struct none = ok S V=S:Oracle.S",
        "x01 throws = throws TargetInvocationException: Exception has been thrown by the target of an invocation. | inner InvalidOperationException: ctor 1",
        "x02 throws nowrap = throws InvalidOperationException: ctor 1",
        "x03 abstract = throws MemberAccessException: Cannot create an instance of Oracle.Abs because it is an abstract class.",
        "x04 excess = throws MissingMethodException: Constructor on type 'Oracle.I1' not found.",
        "x05 too few = throws MissingMethodException: Constructor on type 'Oracle.TwoInts' not found.",
        "x06 none at all = throws MissingMethodException: Constructor on type 'Oracle.I1' not found.",
        "x07 interface arg = ok Iface V=String:s",
        "x08 interface arg bad = throws MissingMethodException: Constructor on type 'Oracle.Iface' not found. | inner MissingMethodException: Member not found.",
        "x09 generic = ok Gen`1 V=String:g",
        "x10 generic int widen = ok Gen`1 V=Int64:1",
        "x11 activation attrs = throws PlatformNotSupportedException: Activation Attributes are not supported.",
        "x12 activation attrs empty = ok I1 V=Int32:1",
        "x13 activation attrs null = ok I1 V=Int32:1",
        "x14 six-arg attrs = throws PlatformNotSupportedException: Activation Attributes are not supported.",
        "x15 null type = throws ArgumentNullException: Value cannot be null. (Parameter 'type')",
        "x16 null type flags = throws ArgumentNullException: Value cannot be null. (Parameter 'type')",
        // NetWasm differs: a by-reference parameter is not passed (desktop: ok ByRef V=String:byref).
        "x17 byref = throws PlatformNotSupportedException: Activator.CreateInstance cannot run this constructor of Oracle.ByRef: NetWasm runs a constructor through a Type known only at run time when every parameter is a class, interface, array or a value type other than nint, nuint and Nullable<T>, passed by value.",
        "x18 exact long<-int = throws MissingMethodException: Constructor on type 'Oracle.L1' not found.",
        "x19 exact obj<-str = throws MissingMethodException: Constructor on type 'Oracle.Obj' not found.",
        "x20 exact int<-int = ok I1 V=Int32:1",
        "x21 exact int<-null = ok I1 V=Int32:0",
        "x22 default binder = ok I1 V=Int32:1",
        "x23 two ints = ok TwoInts V=Int32:3",
        "x24 exact byref<-int = throws MissingMethodException: Constructor on type 'Oracle.ByRef' not found.",
        "b01 custom binder = ok I1 V=Int32:1",
        "b02 custom binder null = throws MissingMethodException: Constructor on type 'Oracle.I1' not found.",
        "b03 custom binder wrong arg = throws NotImplementedException: The method or operation is not implemented.",
        "b04 custom binder count = throws MissingMethodException: Constructor on type 'Oracle.I1' not found.",
        "b05 custom binder widen = ok L1 V=Int64:1",
        "b06 custom binder null->int = ok I1 V=Int32:0",
        "b07 custom binder missing = throws ArgumentException: Missing parameter does not have a default value. (Parameter 'parameters')",
        "b08 custom binder no candidates = throws MissingMethodException: Constructor on type 'Oracle.I1' not found.",
        "b09 custom binder zero args = ok Both V=String:none",
        "b10 custom binder int->enum = ok EnumP V=E:B",
        "b11 custom binder long->int = throws NotImplementedException: The method or operation is not implemented.",
    ];

    private const int Groups = 8;

    public static TheoryData<WasmTarget, FinalWasmOptimization, int> Cases()
    {
        var data = new TheoryData<WasmTarget, FinalWasmOptimization, int>();
        // Every level a program ships at gives the same answers.
        foreach (var (target, optimization) in OptimizationLevels.Every)
        {
            for (var input = 0; input < Groups; input++)
            {
                data.Add(target, optimization, input);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ArgumentsBindAsOnDotNet(WasmTarget target, FinalWasmOptimization optimization, int group)
    {
        var (module, staticDataEnd, directory, names) = Compiled(target, optimization);

        var actual = ExecuteWithStandardWasiNodeCapturingOutput(module, directory, group, target, staticDataEnd, names)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).ToArray();
        var expected = Expected.Where(line => line[0] == "wnpaovxb"[group]).ToArray();

        // Every line that differs, so one run shows them all.
        var differences = expected.Zip(actual).Where(pair => pair.First != pair.Second)
            .Select(pair => $"expected {pair.First}\nactual   {pair.Second}").ToArray();
        Assert.True(differences.Length == 0 && expected.Length == actual.Length,
            $"{differences.Length} of {expected.Length} lines differ ({actual.Length} printed):\n" + string.Join("\n", differences));
    }

    [Theory]
    [MemberData(nameof(SecurityCases))]
    public void ATypeOrConstructorNoAnnotationKeepsStaysOutOfReach(WasmTarget target, FinalWasmOptimization optimization,
        int input)
    {
        var (module, staticDataEnd, directory, names) = Compiled(target, optimization);

        Assert.Equal(0, ExecuteWithStandardWasiNode(module, directory, input, target, staticDataEnd,
            ImmutableDictionary<string, string>.Empty, null, typeSymbols: names));
    }

    public static TheoryData<WasmTarget, FinalWasmOptimization, int> SecurityCases()
    {
        var data = new TheoryData<WasmTarget, FinalWasmOptimization, int>();
        foreach (var target in new[] { WasmTarget.Wasm32, WasmTarget.Wasm64 })
        {
            for (var input = Groups; input <= LastSecurityCase; input++)
            {
                data.Add(target, FinalWasmOptimization.O0, input);
            }
        }
        return data;
    }

    private const int LastSecurityCase = 14;

    // Pay to play. A program that never binds arguments carries no constructor tables: the same program with a call
    // that does gains them, and a second marked type adds its table and its constructors' descriptors. The figures are
    // bytes per type with names, at Oz.
    [Fact]
    public void TheTablesCostOnlyWhereArgumentsAreBound()
    {
        var without = Size(types: 1, bind: false);
        var withBinding = Size(types: 1, bind: true);
        var eight = Size(types: 8, bind: true);
        var eightWithout = Size(types: 8, bind: false);

        Assert.True(withBinding > without);
        // The binder itself is paid once; each marked type then adds its constructors.
        Assert.InRange(((eight - withBinding) - (eightWithout - without)) / 7, 1, PerTypeBound);
    }

    // Bytes per marked type with two public constructors, names included: about 600 measured.
    private const int PerTypeBound = 650;

    private static int Size(int types, bool bind)
    {
        using var assets = TestAssets.Create();
        var classes = string.Join("\n", Enumerable.Range(0, types).Select(index =>
            $"public class A{index} {{ public int V; public A{index}() {{ }} public A{index}(int v) => V = v; }}"));
        var marks = string.Join("\n", Enumerable.Range(0, types).Select(index => $"Keep(typeof(A{index}));"));
        var binding = bind ? "total += Activator.CreateInstance(Hide(input), input) is null ? 0 : 1;" : "";
        var assembly = assets.CompileSource($"MarkedConstructorBindingSize{types}{bind}", $$"""
            using System;
            using System.Diagnostics.CodeAnalysis;
            using System.Runtime.CompilerServices;
            namespace Sized;
            {{classes}}
            public static class EntryPoint
            {
                [MethodImpl(MethodImplOptions.NoInlining)]
                private static void Keep([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type) { }

                [MethodImpl(MethodImplOptions.NoInlining)]
                private static Type Hide(int input) => input > 5 ? typeof(string) : typeof(object);

                public static int Run(int input)
                {
                    var total = 0;
                    {{marks}}
                    total += Activator.CreateInstance(Hide(input)) is null ? 0 : 1;
                    {{binding}}
                    return total;
                }
            }
            """);
        return NetWasmCompiler.Compile(new CompilerOptions(assembly, [assets.CoreLib], "Sized.EntryPoint", "Run", [],
            Optimization: FinalWasmOptimization.Oz)).ApplicationModule.Length;
    }

    private static readonly Dictionary<(WasmTarget, FinalWasmOptimization), (byte[], int, string, byte[])> s_compiled = [];
    private static readonly List<TestAssets> s_assets = [];
    private static readonly object Gate = new();

    // One compile per target and level serves its cases.
    private static (byte[] Module, int StaticDataEnd, string Directory, byte[] Names) Compiled(WasmTarget target,
        FinalWasmOptimization optimization)
    {
        lock (Gate)
        {
            if (s_compiled.TryGetValue((target, optimization), out var cached)) return cached;
            var assets = TestAssets.Create();
            s_assets.Add(assets);
            var assembly = assets.CompileSource($"MarkedConstructorBinding{target}{optimization}", Source);
            // Printing takes wasi:cli, which the platform world provides; a type's and an exception's names come from the
            // type symbols sidecar.
            var result = NetWasmCompiler.Compile(CreateReactorOptions(assets, assembly, "Oracle.EntryPoint", "Run", target) with
            {
                Optimization = optimization,
                EmitTypeNames = true,
            });
            cached = (result.ApplicationModule, result.StaticDataEnd, assets.Directory, result.TypeSymbols!.Bytes);
            s_compiled.Add((target, optimization), cached);
            return cached;
        }
    }
}
