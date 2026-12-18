// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Collections.Immutable;
using NetWasm.Compiler.ComponentModel;
using NetWasm.Compiler.Core;
using NetWasm.TestInfrastructure;
using static NetWasm.Compiler.Tests.CompilerTestSupport;

namespace NetWasm.Compiler.Tests;

// Type.GetMethods, GetConstructors, GetProperties, GetFields, GetEvents, GetNestedTypes and GetMembers, and the
// single-member lookups by name, types and BindingFlags, answer for the members .NET's trimming annotations mark, as
// desktop .NET answers: inherited members, hiding by override, newslot and name and signature, FlattenHierarchy,
// DeclaredOnly, IgnoreCase, prefix lookups, overload selection by the default binder, ambiguity, and each source of
// marks (a parameter, field, return value, generic parameter, type-level annotation, [DynamicDependency], a lookup on a
// typeof, a walk up BaseType), and every form a Type[] argument takes ([], Type.EmptyTypes, new Type[0], a static
// readonly array, one filled or changed at run time), at every optimization level. Each probe prints "id = result"; the
// expected lines are desktop .NET 11's. A type no
// annotation marks, a kind of member or visibility its marks do not keep, and a lookup beyond the members a
// [DynamicDependency] names throw PlatformNotSupportedException, naming the type (the security cases).
public sealed class MarkedMemberListCompilationTests
{
    private const string Source = """
        using System;
        using System.Collections.Generic;
        using System.Diagnostics.CodeAnalysis;
        using System.Reflection;
        using System.Runtime.CompilerServices;

        namespace Oracle;

        public delegate void Handler(int value);

        public class Plain
        {
            public int PublicField;
            private int _privateField;
            protected int ProtectedField;
            internal int InternalField;
            public static int StaticField;
            public const int Constant = 7;
            public readonly string ReadOnlyField = "r";

            public Plain() { }
            public Plain(int value) => _privateField = value;
            private Plain(string text) { }
            static Plain() { }

            public int Value { get; set; }
            public string Name { get; private set; } = "";
            private int Hidden { get; set; }
            public static int Shared { get; set; }
            public int this[int index] => index;
            public string this[string key, int index] => key;
            public int WriteOnly { set { } }

            public event Handler? Changed;
            private event EventHandler? Secret;
            public static event EventHandler? Global;

            public int Add(int a, int b) => a + b;
            public long Add(long a, long b) => a + b;
            public string Add(string a, string b) => a + b;
            public void Take(object o) { }
            public void Take(string s) { }
            private void Private() { }
            protected void Protected() { }
            internal void Internal() { }
            public static void Static() { }
            private static void PrivateStatic() { }
            public void Refs(ref int a, out int b) { b = a; }
            public void Lists(int[] values, List<string> names) { }

            public class Nested { }
            private class PrivateNested { }
            internal interface INested { }

            public void Raise() { Changed?.Invoke(1); Secret?.Invoke(this, EventArgs.Empty); Global?.Invoke(null, EventArgs.Empty); }
        }

        public class Base
        {
            public virtual string V() => "base";
            public virtual string NewSlot() => "base";
            public string Hide() => "base";
            public static string BaseStatic() => "base";
            protected static string ProtectedStatic() => "base";
            private static string PrivateStatic() => "base";
            public virtual int Prop { get; set; }
            public int Shadowed { get; set; }
            public string Typed { get; set; } = "";
            private int _secret;
            protected int Family;
            internal int Assembly;
            public int BaseField;
            public static int BaseStaticField;
            public virtual event EventHandler? Fired;
            private void Private() { }
            protected virtual void ProtectedVirtual() { }
            internal void InternalMethod() { }
            public void Use() { _secret++; Fired?.Invoke(this, EventArgs.Empty); Private(); }
        }

        public class Derived : Base
        {
            public override string V() => "derived";
            public new virtual string NewSlot() => "derived";
            public new string Hide() => "derived";
            public override int Prop { get; set; }
            public new int Shadowed { get; set; }
            public new int Typed { get; set; }
            public int DerivedField;
            public override event EventHandler? Fired;
            protected override void ProtectedVirtual() { }
            public void Fire() => Fired?.Invoke(this, EventArgs.Empty);
        }

        public sealed class MostDerived : Derived
        {
            public override string NewSlot() => "most";
            public sealed override string V() => "most";
        }

        public struct Point
        {
            public int X;
            public int Y;
            public Point(int x, int y) { X = x; Y = y; }
            public int Sum() => X + Y;
            public override string ToString() => X + "," + Y;
        }

        public enum Color { Red = 1, Green = 2, Blue = 4 }

        public interface IShape
        {
            double Area { get; }
            string Describe();
            event EventHandler? Moved;
        }

        public class Box<T>
        {
            public T? Item;
            public T? Get() => Item;
            public void Set(T value) => Item = value;
            public T? Content { get; set; }
        }

        public class Over
        {
            public string M(int x) => "int";
            public string M(long x) => "long";
            public string M(double x) => "double";
            public string M(object x) => "object";
            public string M(string x) => "string";
            public string N(int a, object b) => "int,object";
            public string N(object a, int b) => "object,int";
            public string m() => "lower";
        }

        public class OnlyPublic
        {
            public int A;
            private int _b;
            public int Get() => _b;
            private void Hidden() { }
        }

        // Marked for its public fields and methods only, and looked up only through a Type the analysis cannot follow.
        public class SecurePublic
        {
            public int A;
            private int _b;
            public int Get() => _b;
            private void Hidden() { }
            public int Property { get; set; }
        }

        // Lookups on known receivers mark these; what they mark must stay with the type each lookup names.
        public class LeakBase
        {
            public int Shown() => 1;
            protected int Kept() => 2;
            private int _secret;
            public int Value;
        }

        public class LeakDerived : LeakBase
        {
            public int Own() => 3;
        }

        public class LeakSibling
        {
            public int Shown() => 4;
            public int Value;
        }

        public class Unmarked
        {
            public int A;
            public void M() { }
        }

        public class NamedDep
        {
            public int Wanted() => 1;
            public int Other() => 2;
            public int WantedField;
            public int Over(int value) => value;
            public int Over(string value) => 0;
            public int Zero() => 0;
            public int Prop { get; set; }
            public event EventHandler? Evt;
            public int SetOnly { set { } }
        }

        public class EventShapes
        {
            public event EventHandler? Open;
            protected event EventHandler? Guarded;
            private event EventHandler? Hidden;
            public static event EventHandler? Shared;
            public int WriteOnly { set { } }
            internal int InternalOnly { get; set; }
            public void Use() => Hidden?.Invoke(null, EventArgs.Empty);
        }

        public class EventShapesDerived : EventShapes
        {
            public new event EventHandler? Open;
        }

        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)]
        public class TypeLevel
        {
            public int A { get; set; }
        }

        public class FromTypeLevel : TypeLevel
        {
            public string B { get; set; } = "";
        }

        public class FromGeneric
        {
            public int G;
        }

        public class FromField
        {
            public int F;
        }

        public class FromReturn
        {
            public int R;
        }

        public class FromTypeof
        {
            public int T1 { get; set; }
            private int T2 { get; set; }
        }

        public class FromFlags
        {
            public int Open { get; set; }
            private int Closed { get; set; }
        }

        public class FromCtors
        {
            public FromCtors() { }
            public FromCtors(int value) { }
            private FromCtors(string value) { }
        }

        public class FromEvents
        {
            public event EventHandler? Ping;
            public void Fire() => Ping?.Invoke(this, EventArgs.Empty);
        }

        public class FromNested
        {
            public class Inner { }
        }

        public class FromMember
        {
            public int X;
            public int X2 { get; set; }
        }

        public class FromNoVisibility
        {
            public int Z;
        }

        public interface IFrom { }

        public class FromIface : IFrom { }

        public class FromInherited
        {
            private int _p;
            protected int Q;
            public int Use() => _p;
        }

        public class FromInheritedChild : FromInherited
        {
            private int _c;
            public int UseC() => _c;
        }

        // Methods the member lookups' binder reads parameter facts of: defaults, a params array, [Optional].
        public class Binds
        {
            public static int Def(int x = 3) => x;
            public static int Many(params int[] values) => values.Length;
            public static int Opt([System.Runtime.InteropServices.Optional] object value) => 0;
            public static int Both(int a, string b = "s") => a;
        }

        public class ArgForms
        {
            public ArgForms() { }
            public ArgForms(int value) { }
            public int Zero() => 0;
            public int One(int value) => value;
            public int Two(int a, string b) => a;
            public int this[int index] => index;
            public int Prop { get; set; }
        }

        public static partial class Program
        {
            private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
            private const BindingFlags Declared = All | BindingFlags.DeclaredOnly;

            [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)]
            private static Type? s_field;

            [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)]
            [MethodImpl(MethodImplOptions.NoInlining)]
            private static Type Returned() => typeof(FromReturn);

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static Type K([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] Type type) => type;

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static Type KPublic([DynamicallyAccessedMembers(
                DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicMethods)] Type type) => type;

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static Type KInherited([DynamicallyAccessedMembers(
                DynamicallyAccessedMemberTypes.NonPublicFieldsWithInherited)] Type type) => type;

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static Type KCtor([DynamicallyAccessedMembers(
                DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type type) => type;

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static Type Generic<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] T>() => typeof(T);

            [MethodImpl(MethodImplOptions.NoInlining)]
            [DynamicDependency("Wanted", typeof(NamedDep))]
            [DynamicDependency("WantedField", typeof(NamedDep))]
            [DynamicDependency("Over(System.Int32)", typeof(NamedDep))]
            [DynamicDependency("Zero()", typeof(NamedDep))]
            [DynamicDependency("Prop", typeof(NamedDep))]
            [DynamicDependency("Evt", typeof(NamedDep))]
            [DynamicDependency("SetOnly", typeof(NamedDep))]
            [DynamicDependency("Missing(No.Such.Type)", typeof(NamedDep))]
            private static void Depends() { }

            // Flags the analysis cannot follow.
            [MethodImpl(MethodImplOptions.NoInlining)]
            private static BindingFlags Flags(BindingFlags flags) => flags;

            // A Type the analysis cannot follow: a parameter of an unannotated method.
            [MethodImpl(MethodImplOptions.NoInlining)]
            private static Type Hide(Type type) => type;

            // The argument forms a Type[] takes: each gives the same answer at every optimization level.
            private static readonly Type[] s_one = { typeof(int) };
            private static readonly Type[] s_none = [];
            private static Type[] s_mutable = new Type[1];
            private const BindingFlags Invoke = BindingFlags.Public | BindingFlags.Static | BindingFlags.InvokeMethod;
            private static BindingFlags s_bindFlags = Invoke | BindingFlags.OptionalParamBinding;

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

            // Object's own members differ between runtimes' internals: lists of everything leave them out by declaring type.
            private static string Own(IEnumerable<MemberInfo> members)
            {
                var kept = new List<MemberInfo>();
                foreach (var member in members)
                {
                    if (member.DeclaringType != typeof(object))
                    {
                        kept.Add(member);
                    }
                }
                return List(kept);
            }

            private static string One(MemberInfo? member) => member is null ? "null" : Text(member);

            public static string Run(Func<object?> run)
            {
                try
                {
                    return run() switch
                    {
                        null => "null",
                        MemberInfo member => One(member),
                        IEnumerable<MemberInfo> members => List(members),
                        var value => value.ToString()!,
                    };
                }
                catch (Exception exception)
                {
                    return "throws " + exception.GetType().Name + ": " + exception.Message;
                }
            }

            private static readonly List<(string Id, Func<object?> Run)> s_probes = [];

            private static void P(string id, Func<object?> run) => s_probes.Add((id, run));

            public static List<(string Id, Func<object?> Run)> Probes()
            {
                if (s_probes.Count > 0)
                {
                    return s_probes;
                }
                var plain = K(typeof(Plain));
                var derived = K(typeof(Derived));
                var most = K(typeof(MostDerived));
                var point = K(typeof(Point));
                var color = K(typeof(Color));
                var shape = K(typeof(IShape));
                var box = K(typeof(Box<int>));
                var over = K(typeof(Over));
                var onlyPublic = KPublic(typeof(OnlyPublic));

                // Lists.
                P("l01 methods public", () => Own(plain.GetMethods()));
                P("l02 methods declared", () => List(plain.GetMethods(Declared)));
                P("l03 methods instance nonpublic declared", () => List(plain.GetMethods(BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)));
                P("l04 methods static", () => List(plain.GetMethods(BindingFlags.Public | BindingFlags.Static)));
                P("l05 fields all declared", () => List(plain.GetFields(Declared)));
                P("l06 fields public", () => List(plain.GetFields()));
                P("l07 properties", () => List(plain.GetProperties(Declared)));
                P("l08 properties public", () => List(plain.GetProperties()));
                P("l09 events", () => List(plain.GetEvents(Declared)));
                P("l10 events public", () => List(plain.GetEvents()));
                P("l11 constructors", () => List(plain.GetConstructors()));
                P("l12 constructors all", () => List(plain.GetConstructors(Declared)));
                P("l13 nested", () => List(plain.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)));
                P("l14 members declared", () => List(plain.GetMembers(Declared)));
                P("l15 no visibility", () => List(plain.GetMethods(BindingFlags.Instance)));
                P("l16 no instance or static", () => List(plain.GetFields(BindingFlags.Public)));
                P("l17 struct methods", () => Own(point.GetMethods()));
                P("l18 struct fields", () => List(point.GetFields()));
                P("l19 struct constructors", () => List(point.GetConstructors()));
                P("l20 enum fields", () => List(color.GetFields(BindingFlags.Public | BindingFlags.Static)));
                P("l21 enum fields all", () => List(color.GetFields()));
                P("l22 interface methods", () => List(shape.GetMethods()));
                P("l23 interface properties", () => List(shape.GetProperties()));
                P("l24 interface events", () => List(shape.GetEvents()));
                P("l25 generic fields", () => List(box.GetFields()));
                P("l26 generic methods", () => Own(box.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)));
                P("l27 generic properties", () => List(box.GetProperties()));
                P("l28 field order", () => string.Join(",", Array.ConvertAll(plain.GetFields(Declared), field => field.Name)));
                P("l29 ignore case flag on list", () => List(plain.GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)));
                P("l30 returns new arrays", () => ReferenceEquals(plain.GetMethods(), plain.GetMethods()));

                // Hierarchy.
                P("h01 derived methods", () => Own(derived.GetMethods()));
                P("h02 derived methods declared", () => List(derived.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)));
                P("h03 most derived methods", () => Own(most.GetMethods()));
                P("h04 derived nonpublic instance", () => Own(derived.GetMethods(BindingFlags.NonPublic | BindingFlags.Instance)));
                P("h05 derived static", () => List(derived.GetMethods(BindingFlags.Public | BindingFlags.Static)));
                P("h06 derived static flatten", () => List(derived.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.FlattenHierarchy)));
                P("h07 derived properties", () => List(derived.GetProperties()));
                P("h08 derived fields", () => List(derived.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)));
                P("h09 derived fields flatten", () => List(derived.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)));
                P("h10 derived events", () => List(derived.GetEvents()));
                P("h11 most derived properties", () => List(most.GetProperties()));
                P("h12 base type", () => Own(derived.BaseType!.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)));
                P("h13 constructors not inherited", () => List(most.GetConstructors()));
                P("h14 derived members", () => Own(derived.GetMembers()));

                // Single lookups.
                P("s01 by name", () => plain.GetMethod("Static"));
                P("s02 ambiguous", () => plain.GetMethod("Add"));
                P("s03 by types", () => plain.GetMethod("Add", [typeof(long), typeof(long)]));
                P("s04 by types none", () => plain.GetMethod("Add", [typeof(bool), typeof(bool)]));
                P("s05 missing", () => plain.GetMethod("Nope"));
                P("s06 ignore case", () => plain.GetMethod("static", BindingFlags.Public | BindingFlags.Static | BindingFlags.IgnoreCase));
                P("s07 case sensitive", () => plain.GetMethod("static", BindingFlags.Public | BindingFlags.Static));
                P("s08 private needs flags", () => plain.GetMethod("Private"));
                P("s09 private", () => plain.GetMethod("Private", BindingFlags.NonPublic | BindingFlags.Instance));
                P("s10 widening", () => over.GetMethod("M", [typeof(short)]));
                P("s11 exact", () => over.GetMethod("M", [typeof(int)]));
                P("s12 object", () => over.GetMethod("M", [typeof(Plain)]));
                P("s13 ambiguous by types", () => over.GetMethod("N", [typeof(int), typeof(int)]));
                P("s14 most specific string", () => over.GetMethod("M", [typeof(string)]));
                P("s15 exact binding", () => over.GetMethod("M", BindingFlags.Public | BindingFlags.Instance | BindingFlags.ExactBinding, null, [typeof(short)], null));
                P("s16 ignore case two", () => over.GetMethod("m", BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase, null, [], null));
                P("s17 property", () => plain.GetProperty("Value"));
                P("s18 indexer ambiguous", () => plain.GetProperty("Item"));
                P("s19 indexer by types", () => plain.GetProperty("Item", [typeof(string), typeof(int)]));
                P("s20 indexer by return", () => plain.GetProperty("Item", typeof(int)));
                P("s21 property private", () => plain.GetProperty("Hidden", BindingFlags.NonPublic | BindingFlags.Instance));
                P("s22 property return mismatch", () => plain.GetProperty("Value", typeof(string)));
                P("s23 field", () => plain.GetField("PublicField"));
                P("s24 field private", () => plain.GetField("_privateField", BindingFlags.NonPublic | BindingFlags.Instance));
                P("s25 field const", () => plain.GetField("Constant"));
                P("s26 event", () => plain.GetEvent("Changed"));
                P("s27 event private", () => plain.GetEvent("Secret", BindingFlags.NonPublic | BindingFlags.Instance));
                P("s28 constructor", () => plain.GetConstructor([typeof(int)]));
                P("s29 constructor none", () => plain.GetConstructor([typeof(string)]));
                P("s30 constructor private", () => plain.GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, [typeof(string)]));
                P("s31 type initializer", () => plain.TypeInitializer);
                P("s32 member", () => List(plain.GetMember("Add")));
                P("s33 member prefix", () => List(plain.GetMember("Pu*", Declared)));
                P("s34 member kinds", () => List(plain.GetMember("Value", MemberTypes.Property, BindingFlags.Public | BindingFlags.Instance)));
                P("s35 member array type", () => plain.GetMember("Add", MemberTypes.Method, BindingFlags.Public | BindingFlags.Instance).GetType().Name);
                P("s36 derived hidden method", () => derived.GetMethod("Hide"));
                P("s37 derived override", () => derived.GetMethod("V"));
                P("s38 derived newslot", () => derived.GetMethod("NewSlot"));
                P("s39 derived shadowed property", () => derived.GetProperty("Shadowed"));
                P("s40 derived retyped property", () => derived.GetProperty("Typed"));
                P("s41 derived base field", () => derived.GetField("BaseField"));
                P("s42 derived base private field", () => derived.GetField("_secret", BindingFlags.NonPublic | BindingFlags.Instance));
                P("s43 derived inherited static", () => derived.GetMethod("BaseStatic", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy));
                P("s44 derived inherited static no flatten", () => derived.GetMethod("BaseStatic", BindingFlags.Public | BindingFlags.Static));
                P("s45 interface method", () => shape.GetMethod("Describe"));
                P("s46 struct constructor", () => point.GetConstructor([typeof(int), typeof(int)]));
                P("s47 generic method", () => box.GetMethod("Set"));
                P("s48 generic field", () => box.GetField("Item"));
                P("s49 refs", () => plain.GetMethod("Refs"));
                P("s50 by ref types", () => plain.GetMethod("Refs", [typeof(int).MakeByRefType(), typeof(int).MakeByRefType()]));
                P("s51 property accessors", () => plain.GetProperty("Name")!.GetGetMethod());
                P("s52 property private setter", () => One(plain.GetProperty("Name")!.GetSetMethod()) + " / " + One(plain.GetProperty("Name")!.GetSetMethod(true)));
                P("s53 event accessors", () => One(plain.GetEvent("Changed")!.GetAddMethod()) + " / " + One(plain.GetEvent("Changed")!.GetRemoveMethod()) + " / " + plain.GetEvent("Changed")!.EventHandlerType);
                P("s54 property index", () => plain.GetProperty("Item", [typeof(int)])!.GetIndexParameters().Length);
                P("s55 same descriptor", () => ReferenceEquals(plain.GetMethod("Static"), plain.GetMethod("Static")));
                P("s56 event equal", () => plain.GetEvent("Changed") == plain.GetEvent("Changed"));
                P("s57 null name", () => plain.GetMethod(null!));
                P("s58 null types", () => plain.GetMethod("Add", (Type[])null!));
                P("s59 generic arity", () => plain.GetMethod("Static", 0, []));
                P("s60 generic arity one", () => plain.GetMethod("Static", 1, []));
                P("s61 only public public", () => List(onlyPublic.GetFields()));
                P("s62 parameterless ctor", () => K(typeof(OnlyPublic)).GetConstructor(Type.EmptyTypes));

                // Sources of marks.
                P("k01 typeof receiver", () => List(typeof(FromTypeof).GetProperties()));
                P("k02 typeof receiver nonpublic", () => List(typeof(FromTypeof).GetProperties(BindingFlags.NonPublic | BindingFlags.Instance)));
                P("k03 generic parameter", () => List(Generic<FromGeneric>().GetFields()));
                P("k04 field annotation", () => { s_field = typeof(FromField); return List(s_field.GetFields()); });
                P("k05 return annotation", () => List(Returned().GetFields()));
                P("k06 type level", () => List(new FromTypeLevel().GetType().GetProperties()));
                P("k07 dynamic dependency", () => { Depends(); return One(Hide(typeof(NamedDep)).GetMethod("Wanted")); });
                P("k08 dynamic dependency field", () => One(Hide(typeof(NamedDep)).GetField("WantedField")));
                P("k09 inherited nonpublic fields", () => List(KInherited(typeof(FromInheritedChild)).GetFields(BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)));
                P("k10 inherited base walk", () => List(KInherited(typeof(FromInheritedChild)).BaseType!.GetFields(BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)));
                P("k11 conditional", () => List((Environment.TickCount > 0 ? typeof(FromGeneric) : typeof(FromField)).GetFields()));
                P("k12 flags not constant", () => List(typeof(FromFlags).GetProperties(Flags(BindingFlags.NonPublic | BindingFlags.Instance))));
                P("k13 typeof constructors", () => List(typeof(FromCtors).GetConstructors()));
                P("k14 typeof events", () => List(typeof(FromEvents).GetEvents()));
                P("k15 typeof nested", () => List(typeof(FromNested).GetNestedTypes()));
                P("k16 typeof member", () => List(typeof(FromMember).GetMember("X*")));
                P("k17 typeof interfaces", () => typeof(FromIface).GetInterfaces().Length);
                P("k18 no visibility unmarked", () => List(Hide(typeof(FromNoVisibility)).GetFields(BindingFlags.Instance)));
                P("k19 typeof no visibility", () => List(typeof(FromNoVisibility).GetFields(BindingFlags.Static)));
                P("k20 object nonpublic declared", () => List(K(typeof(object)).GetMethods(BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)));
                P("k21 inherited object nonpublic", () => List(K(typeof(Plain)).GetMethods(BindingFlags.NonPublic | BindingFlags.Instance)));
                P("k22 object nonpublic static", () => List(K(typeof(object)).GetMethods(BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)));
                P("k23 object nonpublic fields", () => List(K(typeof(object)).GetFields(BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)));
                P("k24 named overload", () => { Depends(); return One(Hide(typeof(NamedDep)).GetMethod("Over", new[] { typeof(int) })); });
                P("k25 named empty parameter list", () => One(Hide(typeof(NamedDep)).GetMethod("Zero", Type.EmptyTypes)));
                P("k26 named property", () => One(Hide(typeof(NamedDep)).GetProperty("Prop")));
                P("k27 named event", () => One(Hide(typeof(NamedDep)).GetEvent("Evt")));
                P("k28 event shapes derived", () => List(K(typeof(EventShapesDerived)).GetEvents(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy)));
                P("k29 event shapes", () => List(K(typeof(EventShapes)).GetEvents(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)));
                P("k30 write-only and internal properties", () => List(K(typeof(EventShapes)).GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)));
                P("k31 not a lookup", () => typeof(Base).IsAssignableFrom(typeof(Derived)));
                P("k32 named setter-only property", () => One(Hide(typeof(NamedDep)).GetProperty("SetOnly")));
                P("k33 ignore case property", () => One(K(typeof(Plain)).GetProperty("value", BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)));
                P("k34 name on two levels", () => List(K(typeof(Derived)).GetMember("Hide", MemberTypes.Method, BindingFlags.Public | BindingFlags.Instance)));
                P("k35 cold then cached", () => { var type = K(typeof(EventShapes)); var first = type.GetEvent("Open"); return ReferenceEquals(first, type.GetEvent("Open")) && ReferenceEquals(type.GetProperty("WriteOnly"), type.GetProperty("WriteOnly")); });
                P("k36 alternating types", () => { var a = K(typeof(Plain)); var b = K(typeof(Derived)); var text = ""; for (var i = 0; i < 3; i++) text += One(a.GetField("PublicField")) + "|" + One(b.GetMethod("V")) + ";"; return text; });
                P("k37 prefix ignore case", () => List(K(typeof(Plain)).GetMember("pu*", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly | BindingFlags.IgnoreCase)));
                P("k38 missing name", () => One(K(typeof(Plain)).GetProperty("Nope")));
                P("k39 name of another kind", () => One(K(typeof(Plain)).GetField("Value")));
                P("a01 collection empty", () => One(typeof(ArgForms).GetMethod("Zero", [])));
                P("a02 EmptyTypes", () => One(typeof(ArgForms).GetMethod("Zero", Type.EmptyTypes)));
                P("a03 new Type[0]", () => One(typeof(ArgForms).GetMethod("Zero", new Type[0])));
                P("a04 Array.Empty", () => One(typeof(ArgForms).GetMethod("Zero", Array.Empty<Type>())));
                P("a05 static readonly empty", () => One(typeof(ArgForms).GetMethod("Zero", s_none)));
                P("a06 new[] one", () => One(typeof(ArgForms).GetMethod("One", new[] { typeof(int) })));
                P("a07 collection one", () => One(typeof(ArgForms).GetMethod("One", [typeof(int)])));
                P("a08 new Type[] one", () => One(typeof(ArgForms).GetMethod("One", new Type[] { typeof(int) })));
                P("a09 static readonly one", () => One(typeof(ArgForms).GetMethod("One", s_one)));
                P("a10 collection two", () => One(typeof(ArgForms).GetMethod("Two", [typeof(int), typeof(string)])));
                P("a11 flags binder collection empty", () => One(typeof(ArgForms).GetMethod("Zero", BindingFlags.Public | BindingFlags.Instance, null, [], null)));
                P("a12 flags binder EmptyTypes", () => One(typeof(ArgForms).GetMethod("Zero", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null)));
                P("a13 flags binder new Type[0]", () => One(typeof(ArgForms).GetMethod("Zero", BindingFlags.Public | BindingFlags.Instance, null, new Type[0], null)));
                P("a14 calling convention collection one", () => One(typeof(ArgForms).GetMethod("One", BindingFlags.Public | BindingFlags.Instance, null, CallingConventions.Any, [typeof(int)], null)));
                P("a15 generic count collection empty", () => One(typeof(ArgForms).GetMethod("Zero", 0, [])));
                P("a16 flags types collection empty", () => One(typeof(ArgForms).GetMethod("Zero", BindingFlags.Public | BindingFlags.Instance, [])));
                P("a17 narrowing finds nothing", () => One(typeof(ArgForms).GetMethod("One", [typeof(long)])));
                P("a18 widening", () => One(typeof(ArgForms).GetMethod("One", [typeof(short)])));
                P("a19 wrong count", () => One(typeof(ArgForms).GetMethod("One", [])));
                P("a20 constructor collection empty", () => One(typeof(ArgForms).GetConstructor([])));
                P("a21 constructor EmptyTypes", () => One(typeof(ArgForms).GetConstructor(Type.EmptyTypes)));
                P("a22 constructor collection one", () => One(typeof(ArgForms).GetConstructor([typeof(int)])));
                P("a23 constructor flags binder collection empty", () => One(typeof(ArgForms).GetConstructor(BindingFlags.Public | BindingFlags.Instance, null, [], null)));
                P("a24 indexer return and collection", () => One(typeof(ArgForms).GetProperty("Item", typeof(int), [typeof(int)])));
                P("a25 property return and collection empty", () => One(typeof(ArgForms).GetProperty("Prop", typeof(int), [])));
                P("a26 property EmptyTypes", () => One(typeof(ArgForms).GetProperty("Prop", Type.EmptyTypes)));
                P("a27 indexer collection", () => One(typeof(ArgForms).GetProperty("Item", [typeof(int)])));
                P("a28 array filled at run time", () => { var types = new Type[1]; types[0] = typeof(int); return One(typeof(ArgForms).GetMethod("One", types)); });
                P("a29 array changed after creation", () => { s_mutable[0] = typeof(string); var first = One(typeof(ArgForms).GetMethod("One", s_mutable)); s_mutable[0] = typeof(int); return first + " | " + One(typeof(ArgForms).GetMethod("One", s_mutable)); });
                P("a30 type named at run time", () => One(typeof(ArgForms).GetMethod("One", [Type.GetType("System.Int32")!])));
                P("a31 hidden receiver collection empty", () => One(Hide(typeof(ArgForms)).GetMethod("Zero", [])));
                P("a32 hidden receiver flags binder collection empty", () => One(Hide(typeof(ArgForms)).GetMethod("Zero", BindingFlags.Public | BindingFlags.Instance, null, [], null)));
                P("a33 default constant fewer types", () => One(typeof(Binds).GetMethod("Def", Invoke | BindingFlags.OptionalParamBinding, null, [], null)));
                P("a34 default constant without optional binding", () => One(typeof(Binds).GetMethod("Def", Invoke, null, [], null)));
                P("a35 params array fewer types", () => One(typeof(Binds).GetMethod("Many", Invoke, null, [], null)));
                P("a36 params array more types", () => One(typeof(Binds).GetMethod("Many", Invoke, null, [typeof(int), typeof(int)], null)));
                P("a37 optional without constant", () => One(typeof(Binds).GetMethod("Opt", Invoke | BindingFlags.OptionalParamBinding, null, [], null)));
                P("a38 second parameter default", () => One(typeof(Binds).GetMethod("Both", Invoke | BindingFlags.OptionalParamBinding, null, [typeof(int)], null)));
                P("a39 lookup flags fewer types", () => One(typeof(Binds).GetMethod("Def", BindingFlags.Public | BindingFlags.Static, null, [], null)));
                P("a40 flags read at run time", () => One(typeof(Binds).GetMethod("Def", s_bindFlags, null, [], null)));
                return s_probes;
            }
        }

        // What NetWasm refuses on purpose (desktop answers): each case returns 0 when the lookup throws PlatformNotSupportedException.
        public static class Security
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            private static Type Hide(Type type) => type;

            [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicMethods)]
            private static Type s_secure = typeof(SecurePublic);

            private static object? s_kept;

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static bool Keep(object value)
            {
                s_kept = value;
                return s_kept is not null;
            }

            // A type name no constant holds: the analysis cannot tell which type Type.GetType returns.
            [MethodImpl(MethodImplOptions.NoInlining)]
            private static string Reveal(string reversed)
            {
                var characters = reversed.ToCharArray();
                Array.Reverse(characters);
                return new string(characters);
            }

            // SecurePublic, marked through s_secure, found by a name no constant holds.
            private static Type Secure() => Type.GetType(Reveal("cilbuPeruceS.elcarO"))!;

            private static int Expect(Func<object?> action, int code)
            {
                try
                {
                    action();
                    return code;
                }
                catch (PlatformNotSupportedException)
                {
                    return 0;
                }
            }

            public static int Run(int input) => input switch
            {
                // A type no annotation marks.
                100 => Expect(() => Hide(typeof(Unmarked)).GetMethods(), 100),
                101 => Expect(() => Hide(typeof(Unmarked)).GetField("A"), 101),
                102 => Expect(() => Type.GetType(Reveal("dekramnU.elcarO"))!.GetMethod("M"), 102),
                103 => Expect(() => new Unmarked().GetType().GetFields(), 103),
                // Non-public members of a type marked for public ones only.
                104 => Expect(() => Secure().GetFields(BindingFlags.NonPublic | BindingFlags.Instance), 104),
                105 => Expect(() => Secure().GetMethod("Hidden", BindingFlags.NonPublic | BindingFlags.Instance), 105),
                106 => Expect(() => Secure().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance), 106),
                // A kind the marks do not keep.
                107 => Expect(() => Secure().GetProperties(), 107),
                108 => Expect(() => Secure().GetMembers(), 108),
                // A [DynamicDependency] names one member, not the type's whole list.
                109 => Expect(() => Hide(typeof(NamedDep)).GetMethods(), 109),
                110 => Expect(() => Hide(typeof(NamedDep)).GetMethod("Other"), 110),
                // The message names the type.
                111 => Message(),
                // What the marks keep answers through the same unfollowed Type: the refusals above are the marks', not the path's.
                // Marks stay with the type a lookup names: a lookup on LeakDerived marks its methods and, for its base,
                // the public methods its own list shows, never LeakBase's non-public members or fields, nor a sibling's.
                113 => typeof(LeakDerived).GetMethods().Length > 0 ? Expect(() =>
                    Type.GetType(Reveal("esaBkaeL.elcarO"))!.GetMethods(BindingFlags.NonPublic | BindingFlags.Instance), 113) : 1,
                114 => typeof(LeakDerived).GetMethods().Length > 0 ? Expect(() => Type.GetType(Reveal("esaBkaeL.elcarO"))!.GetFields(), 114) : 1,
                // The sibling is allocated and kept, so it is in the program, but nothing marks it.
                115 => typeof(LeakDerived).GetMethods().Length > 0 && Keep(new LeakSibling()) ? Expect(() => Type.GetType(Reveal("gnilbiSkaeL.elcarO"))!.GetMethods(), 115) : 1,
                // The base's public methods were marked through the derived type's list, and answer through the same path.
                116 => Type.GetType(Reveal("esaBkaeL.elcarO"))!.GetMethod("Shown") is not null ? 0 : 116,
                112 => s_secure.Name == "SecurePublic" && Secure().GetField("A") is { Name: "A" } && Secure().GetFields().Length == 1 &&
                    Secure().GetMethod("Get") is not null ? 0 : 112,
                _ => 999,
            };

            private static int Message()
            {
                try
                {
                    Hide(typeof(Unmarked)).GetMethods();
                    return 111;
                }
                catch (PlatformNotSupportedException exception)
                {
                    return exception.Message.Contains("Oracle.Unmarked") ? 0 : 112;
                }
            }
        }

        public static class EntryPoint
        {
            private const string Groups = "lhska";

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

    // Desktop .NET 11's lines, as the probe program prints them there.
    private static readonly string[] Expected =
    [
        "l01 methods public = 21 [Method Int32 Add(Int32, Int32) @Plain; Method Int32 get_Item(Int32) @Plain; Method Int32 get_Shared() @Plain; Method Int32 get_Value() @Plain; Method Int64 Add(Int64, Int64) @Plain; Method System.String Add(System.String, System.String) @Plain; Method System.String get_Item(System.String, Int32) @Plain; Method System.String get_Name() @Plain; Method Void Lists(Int32[], System.Collections.Generic.List`1[System.String]) @Plain; Method Void Raise() @Plain; Method Void Refs(Int32 ByRef, Int32 ByRef) @Plain; Method Void Static() @Plain; Method Void Take(System.Object) @Plain; Method Void Take(System.String) @Plain; Method Void add_Changed(Oracle.Handler) @Plain; Method Void add_Global(System.EventHandler) @Plain; Method Void remove_Changed(Oracle.Handler) @Plain; Method Void remove_Global(System.EventHandler) @Plain; Method Void set_Shared(Int32) @Plain; Method Void set_Value(Int32) @Plain; Method Void set_WriteOnly(Int32) @Plain]",
        "l02 methods declared = 30 [Method Int32 Add(Int32, Int32) @Plain; Method Int32 get_Hidden() @Plain; Method Int32 get_Item(Int32) @Plain; Method Int32 get_Shared() @Plain; Method Int32 get_Value() @Plain; Method Int64 Add(Int64, Int64) @Plain; Method System.String Add(System.String, System.String) @Plain; Method System.String get_Item(System.String, Int32) @Plain; Method System.String get_Name() @Plain; Method Void Internal() @Plain; Method Void Lists(Int32[], System.Collections.Generic.List`1[System.String]) @Plain; Method Void Private() @Plain; Method Void PrivateStatic() @Plain; Method Void Protected() @Plain; Method Void Raise() @Plain; Method Void Refs(Int32 ByRef, Int32 ByRef) @Plain; Method Void Static() @Plain; Method Void Take(System.Object) @Plain; Method Void Take(System.String) @Plain; Method Void add_Changed(Oracle.Handler) @Plain; Method Void add_Global(System.EventHandler) @Plain; Method Void add_Secret(System.EventHandler) @Plain; Method Void remove_Changed(Oracle.Handler) @Plain; Method Void remove_Global(System.EventHandler) @Plain; Method Void remove_Secret(System.EventHandler) @Plain; Method Void set_Hidden(Int32) @Plain; Method Void set_Name(System.String) @Plain; Method Void set_Shared(Int32) @Plain; Method Void set_Value(Int32) @Plain; Method Void set_WriteOnly(Int32) @Plain]",
        "l03 methods instance nonpublic declared = 8 [Method Int32 get_Hidden() @Plain; Method Void Internal() @Plain; Method Void Private() @Plain; Method Void Protected() @Plain; Method Void add_Secret(System.EventHandler) @Plain; Method Void remove_Secret(System.EventHandler) @Plain; Method Void set_Hidden(Int32) @Plain; Method Void set_Name(System.String) @Plain]",
        "l04 methods static = 5 [Method Int32 get_Shared() @Plain; Method Void Static() @Plain; Method Void add_Global(System.EventHandler) @Plain; Method Void remove_Global(System.EventHandler) @Plain; Method Void set_Shared(Int32) @Plain]",
        "l05 fields all declared = 14 [Field Int32 <Hidden>k__BackingField @Plain; Field Int32 <Shared>k__BackingField @Plain; Field Int32 <Value>k__BackingField @Plain; Field Int32 Constant @Plain; Field Int32 InternalField @Plain; Field Int32 ProtectedField @Plain; Field Int32 PublicField @Plain; Field Int32 StaticField @Plain; Field Int32 _privateField @Plain; Field Oracle.Handler Changed @Plain; Field System.EventHandler Global @Plain; Field System.EventHandler Secret @Plain; Field System.String <Name>k__BackingField @Plain; Field System.String ReadOnlyField @Plain]",
        "l06 fields public = 4 [Field Int32 Constant @Plain; Field Int32 PublicField @Plain; Field Int32 StaticField @Plain; Field System.String ReadOnlyField @Plain]",
        "l07 properties = 7 [Property Int32 Hidden @Plain; Property Int32 Item [Int32] @Plain; Property Int32 Shared @Plain; Property Int32 Value @Plain; Property Int32 WriteOnly @Plain; Property System.String Item [System.String, Int32] @Plain; Property System.String Name @Plain]",
        "l08 properties public = 6 [Property Int32 Item [Int32] @Plain; Property Int32 Shared @Plain; Property Int32 Value @Plain; Property Int32 WriteOnly @Plain; Property System.String Item [System.String, Int32] @Plain; Property System.String Name @Plain]",
        "l09 events = 3 [Event Oracle.Handler Changed @Plain; Event System.EventHandler Global @Plain; Event System.EventHandler Secret @Plain]",
        "l10 events public = 2 [Event Oracle.Handler Changed @Plain; Event System.EventHandler Global @Plain]",
        "l11 constructors = 2 [Constructor Void .ctor() @Plain; Constructor Void .ctor(Int32) @Plain]",
        "l12 constructors all = 4 [Constructor Void .cctor() @Plain; Constructor Void .ctor() @Plain; Constructor Void .ctor(Int32) @Plain; Constructor Void .ctor(System.String) @Plain]",
        "l13 nested = 3 [NestedType Oracle.Plain+INested @Plain; NestedType Oracle.Plain+Nested @Plain; NestedType Oracle.Plain+PrivateNested @Plain]",
        "l14 members declared = 61 [Constructor Void .cctor() @Plain; Constructor Void .ctor() @Plain; Constructor Void .ctor(Int32) @Plain; Constructor Void .ctor(System.String) @Plain; Event Oracle.Handler Changed @Plain; Event System.EventHandler Global @Plain; Event System.EventHandler Secret @Plain; Field Int32 <Hidden>k__BackingField @Plain; Field Int32 <Shared>k__BackingField @Plain; Field Int32 <Value>k__BackingField @Plain; Field Int32 Constant @Plain; Field Int32 InternalField @Plain; Field Int32 ProtectedField @Plain; Field Int32 PublicField @Plain; Field Int32 StaticField @Plain; Field Int32 _privateField @Plain; Field Oracle.Handler Changed @Plain; Field System.EventHandler Global @Plain; Field System.EventHandler Secret @Plain; Field System.String <Name>k__BackingField @Plain; Field System.String ReadOnlyField @Plain; Method Int32 Add(Int32, Int32) @Plain; Method Int32 get_Hidden() @Plain; Method Int32 get_Item(Int32) @Plain; Method Int32 get_Shared() @Plain; Method Int32 get_Value() @Plain; Method Int64 Add(Int64, Int64) @Plain; Method System.String Add(System.String, System.String) @Plain; Method System.String get_Item(System.String, Int32) @Plain; Method System.String get_Name() @Plain; Method Void Internal() @Plain; Method Void Lists(Int32[], System.Collections.Generic.List`1[System.String]) @Plain; Method Void Private() @Plain; Method Void PrivateStatic() @Plain; Method Void Protected() @Plain; Method Void Raise() @Plain; Method Void Refs(Int32 ByRef, Int32 ByRef) @Plain; Method Void Static() @Plain; Method Void Take(System.Object) @Plain; Method Void Take(System.String) @Plain; Method Void add_Changed(Oracle.Handler) @Plain; Method Void add_Global(System.EventHandler) @Plain; Method Void add_Secret(System.EventHandler) @Plain; Method Void remove_Changed(Oracle.Handler) @Plain; Method Void remove_Global(System.EventHandler) @Plain; Method Void remove_Secret(System.EventHandler) @Plain; Method Void set_Hidden(Int32) @Plain; Method Void set_Name(System.String) @Plain; Method Void set_Shared(Int32) @Plain; Method Void set_Value(Int32) @Plain; Method Void set_WriteOnly(Int32) @Plain; NestedType Oracle.Plain+INested @Plain; NestedType Oracle.Plain+Nested @Plain; NestedType Oracle.Plain+PrivateNested @Plain; Property Int32 Hidden @Plain; Property Int32 Item [Int32] @Plain; Property Int32 Shared @Plain; Property Int32 Value @Plain; Property Int32 WriteOnly @Plain; Property System.String Item [System.String, Int32] @Plain; Property System.String Name @Plain]",
        "l15 no visibility = 0 []",
        "l16 no instance or static = 0 []",
        "l17 struct methods = 4 [Method Boolean Equals(System.Object) @ValueType; Method Int32 GetHashCode() @ValueType; Method Int32 Sum() @Point; Method System.String ToString() @Point]",
        "l18 struct fields = 2 [Field Int32 X @Point; Field Int32 Y @Point]",
        "l19 struct constructors = 1 [Constructor Void .ctor(Int32, Int32) @Point]",
        "l20 enum fields = 3 [Field Oracle.Color Blue @Color; Field Oracle.Color Green @Color; Field Oracle.Color Red @Color]",
        "l21 enum fields all = 4 [Field Int32 value__ @Color; Field Oracle.Color Blue @Color; Field Oracle.Color Green @Color; Field Oracle.Color Red @Color]",
        "l22 interface methods = 4 [Method Double get_Area() @IShape; Method System.String Describe() @IShape; Method Void add_Moved(System.EventHandler) @IShape; Method Void remove_Moved(System.EventHandler) @IShape]",
        "l23 interface properties = 1 [Property Double Area @IShape]",
        "l24 interface events = 1 [Event System.EventHandler Moved @IShape]",
        "l25 generic fields = 1 [Field Int32 Item @Box`1]",
        "l26 generic methods = 4 [Method Int32 Get() @Box`1; Method Int32 get_Content() @Box`1; Method Void Set(Int32) @Box`1; Method Void set_Content(Int32) @Box`1]",
        "l27 generic properties = 1 [Property Int32 Content @Box`1]",
        "l28 field order = PublicField,_privateField,ProtectedField,InternalField,ReadOnlyField,<Value>k__BackingField,<Name>k__BackingField,<Hidden>k__BackingField,Changed,Secret,StaticField,<Shared>k__BackingField,Global,Constant",
        "l29 ignore case flag on list = 2 [Field Int32 PublicField @Plain; Field System.String ReadOnlyField @Plain]",
        "l30 returns new arrays = False",
        "h01 derived methods = 19 [Method Int32 get_Prop() @Derived; Method Int32 get_Shadowed() @Base; Method Int32 get_Shadowed() @Derived; Method Int32 get_Typed() @Derived; Method System.String Hide() @Base; Method System.String Hide() @Derived; Method System.String NewSlot() @Base; Method System.String NewSlot() @Derived; Method System.String V() @Derived; Method System.String get_Typed() @Base; Method Void Fire() @Derived; Method Void Use() @Base; Method Void add_Fired(System.EventHandler) @Derived; Method Void remove_Fired(System.EventHandler) @Derived; Method Void set_Prop(Int32) @Derived; Method Void set_Shadowed(Int32) @Base; Method Void set_Shadowed(Int32) @Derived; Method Void set_Typed(Int32) @Derived; Method Void set_Typed(System.String) @Base]",
        "h02 derived methods declared = 12 [Method Int32 get_Prop() @Derived; Method Int32 get_Shadowed() @Derived; Method Int32 get_Typed() @Derived; Method System.String Hide() @Derived; Method System.String NewSlot() @Derived; Method System.String V() @Derived; Method Void Fire() @Derived; Method Void add_Fired(System.EventHandler) @Derived; Method Void remove_Fired(System.EventHandler) @Derived; Method Void set_Prop(Int32) @Derived; Method Void set_Shadowed(Int32) @Derived; Method Void set_Typed(Int32) @Derived]",
        "h03 most derived methods = 19 [Method Int32 get_Prop() @Derived; Method Int32 get_Shadowed() @Base; Method Int32 get_Shadowed() @Derived; Method Int32 get_Typed() @Derived; Method System.String Hide() @Base; Method System.String Hide() @Derived; Method System.String NewSlot() @Base; Method System.String NewSlot() @MostDerived; Method System.String V() @MostDerived; Method System.String get_Typed() @Base; Method Void Fire() @Derived; Method Void Use() @Base; Method Void add_Fired(System.EventHandler) @Derived; Method Void remove_Fired(System.EventHandler) @Derived; Method Void set_Prop(Int32) @Derived; Method Void set_Shadowed(Int32) @Base; Method Void set_Shadowed(Int32) @Derived; Method Void set_Typed(Int32) @Derived; Method Void set_Typed(System.String) @Base]",
        "h04 derived nonpublic instance = 2 [Method Void InternalMethod() @Base; Method Void ProtectedVirtual() @Derived]",
        "h05 derived static = 0 []",
        "h06 derived static flatten = 4 [Method Boolean Equals(System.Object, System.Object) @Object; Method Boolean ReferenceEquals(System.Object, System.Object) @Object; Method System.String BaseStatic() @Base; Method System.String ProtectedStatic() @Base]",
        "h07 derived properties = 4 [Property Int32 Prop @Derived; Property Int32 Shadowed @Derived; Property Int32 Typed @Derived; Property System.String Typed @Base]",
        "h08 derived fields = 8 [Field Int32 <Prop>k__BackingField @Derived; Field Int32 <Shadowed>k__BackingField @Derived; Field Int32 <Typed>k__BackingField @Derived; Field Int32 Assembly @Base; Field Int32 BaseField @Base; Field Int32 DerivedField @Derived; Field Int32 Family @Base; Field System.EventHandler Fired @Derived]",
        "h09 derived fields flatten = 1 [Field Int32 BaseStaticField @Base]",
        "h10 derived events = 1 [Event System.EventHandler Fired @Derived]",
        "h11 most derived properties = 4 [Property Int32 Prop @Derived; Property Int32 Shadowed @Derived; Property Int32 Typed @Derived; Property System.String Typed @Base]",
        "h12 base type = 12 [Method Int32 get_Prop() @Base; Method Int32 get_Shadowed() @Base; Method System.String Hide() @Base; Method System.String NewSlot() @Base; Method System.String V() @Base; Method System.String get_Typed() @Base; Method Void Use() @Base; Method Void add_Fired(System.EventHandler) @Base; Method Void remove_Fired(System.EventHandler) @Base; Method Void set_Prop(Int32) @Base; Method Void set_Shadowed(Int32) @Base; Method Void set_Typed(System.String) @Base]",
        "h13 constructors not inherited = 1 [Constructor Void .ctor() @MostDerived]",
        "h14 derived members = 27 [Constructor Void .ctor() @Derived; Event System.EventHandler Fired @Derived; Field Int32 BaseField @Base; Field Int32 DerivedField @Derived; Method Int32 get_Prop() @Derived; Method Int32 get_Shadowed() @Base; Method Int32 get_Shadowed() @Derived; Method Int32 get_Typed() @Derived; Method System.String Hide() @Base; Method System.String Hide() @Derived; Method System.String NewSlot() @Base; Method System.String NewSlot() @Derived; Method System.String V() @Derived; Method System.String get_Typed() @Base; Method Void Fire() @Derived; Method Void Use() @Base; Method Void add_Fired(System.EventHandler) @Derived; Method Void remove_Fired(System.EventHandler) @Derived; Method Void set_Prop(Int32) @Derived; Method Void set_Shadowed(Int32) @Base; Method Void set_Shadowed(Int32) @Derived; Method Void set_Typed(Int32) @Derived; Method Void set_Typed(System.String) @Base; Property Int32 Prop @Derived; Property Int32 Shadowed @Derived; Property Int32 Typed @Derived; Property System.String Typed @Base]",
        "s01 by name = Method Void Static() @Plain",
        "s02 ambiguous = throws AmbiguousMatchException: Ambiguous match found for 'Oracle.Plain Int32 Add(Int32, Int32)'.",
        "s03 by types = Method Int64 Add(Int64, Int64) @Plain",
        "s04 by types none = null",
        "s05 missing = null",
        "s06 ignore case = Method Void Static() @Plain",
        "s07 case sensitive = null",
        "s08 private needs flags = null",
        "s09 private = Method Void Private() @Plain",
        "s10 widening = Method System.String M(Int32) @Over",
        "s11 exact = Method System.String M(Int32) @Over",
        "s12 object = Method System.String M(System.Object) @Over",
        "s13 ambiguous by types = throws AmbiguousMatchException: Ambiguous match found for 'Oracle.Over System.String N(Int32, System.Object)'.",
        "s14 most specific string = Method System.String M(System.String) @Over",
        "s15 exact binding = null",
        "s16 ignore case two = Method System.String m() @Over",
        "s17 property = Property Int32 Value @Plain",
        "s18 indexer ambiguous = throws AmbiguousMatchException: Ambiguous match found for 'Oracle.Plain Int32 Item [Int32]'.",
        "s19 indexer by types = Property System.String Item [System.String, Int32] @Plain",
        "s20 indexer by return = Property Int32 Item [Int32] @Plain",
        "s21 property private = Property Int32 Hidden @Plain",
        "s22 property return mismatch = null",
        "s23 field = Field Int32 PublicField @Plain",
        "s24 field private = Field Int32 _privateField @Plain",
        "s25 field const = Field Int32 Constant @Plain",
        "s26 event = Event Oracle.Handler Changed @Plain",
        "s27 event private = Event System.EventHandler Secret @Plain",
        "s28 constructor = Constructor Void .ctor(Int32) @Plain",
        "s29 constructor none = null",
        "s30 constructor private = Constructor Void .ctor(System.String) @Plain",
        "s31 type initializer = Constructor Void .cctor() @Plain",
        "s32 member = 3 [Method Int32 Add(Int32, Int32) @Plain; Method Int64 Add(Int64, Int64) @Plain; Method System.String Add(System.String, System.String) @Plain]",
        "s33 member prefix = 1 [Field Int32 PublicField @Plain]",
        "s34 member kinds = 1 [Property Int32 Value @Plain]",
        "s35 member array type = MethodInfo[]",
        "s36 derived hidden method = Method System.String Hide() @Derived",
        "s37 derived override = Method System.String V() @Derived",
        "s38 derived newslot = Method System.String NewSlot() @Derived",
        "s39 derived shadowed property = Property Int32 Shadowed @Derived",
        "s40 derived retyped property = throws AmbiguousMatchException: Ambiguous match found for 'Oracle.Derived Int32 Typed'.",
        "s41 derived base field = Field Int32 BaseField @Base",
        "s42 derived base private field = null",
        "s43 derived inherited static = Method System.String BaseStatic() @Base",
        "s44 derived inherited static no flatten = null",
        "s45 interface method = Method System.String Describe() @IShape",
        "s46 struct constructor = Constructor Void .ctor(Int32, Int32) @Point",
        "s47 generic method = Method Void Set(Int32) @Box`1",
        "s48 generic field = Field Int32 Item @Box`1",
        "s49 refs = Method Void Refs(Int32 ByRef, Int32 ByRef) @Plain",
        "s50 by ref types = Method Void Refs(Int32 ByRef, Int32 ByRef) @Plain",
        "s51 property accessors = Method System.String get_Name() @Plain",
        "s52 property private setter = null / Method Void set_Name(System.String) @Plain",
        "s53 event accessors = Method Void add_Changed(Oracle.Handler) @Plain / Method Void remove_Changed(Oracle.Handler) @Plain / Oracle.Handler",
        "s54 property index = 1",
        "s55 same descriptor = True",
        "s56 event equal = True",
        "s57 null name = throws ArgumentNullException: Value cannot be null. (Parameter 'name')",
        "s58 null types = throws ArgumentNullException: Value cannot be null. (Parameter 'types')",
        "s59 generic arity = Method Void Static() @Plain",
        "s60 generic arity one = null",
        "s61 only public public = 1 [Field Int32 A @OnlyPublic]",
        "s62 parameterless ctor = Constructor Void .ctor() @OnlyPublic",
        "k01 typeof receiver = 1 [Property Int32 T1 @FromTypeof]",
        "k02 typeof receiver nonpublic = 1 [Property Int32 T2 @FromTypeof]",
        "k03 generic parameter = 1 [Field Int32 G @FromGeneric]",
        "k04 field annotation = 1 [Field Int32 F @FromField]",
        "k05 return annotation = 1 [Field Int32 R @FromReturn]",
        "k06 type level = 2 [Property Int32 A @TypeLevel; Property System.String B @FromTypeLevel]",
        "k07 dynamic dependency = Method Int32 Wanted() @NamedDep",
        "k08 dynamic dependency field = Field Int32 WantedField @NamedDep",
        "k09 inherited nonpublic fields = 1 [Field Int32 _c @FromInheritedChild]",
        "k10 inherited base walk = 2 [Field Int32 Q @FromInherited; Field Int32 _p @FromInherited]",
        "k11 conditional = 1 [Field Int32 G @FromGeneric]",
        "k12 flags not constant = 1 [Property Int32 Closed @FromFlags]",
        "k13 typeof constructors = 2 [Constructor Void .ctor() @FromCtors; Constructor Void .ctor(Int32) @FromCtors]",
        "k14 typeof events = 1 [Event System.EventHandler Ping @FromEvents]",
        "k15 typeof nested = 1 [NestedType Oracle.FromNested+Inner @FromNested]",
        "k16 typeof member = 2 [Field Int32 X @FromMember; Property Int32 X2 @FromMember]",
        "k17 typeof interfaces = 1",
        "k18 no visibility unmarked = 0 []",
        "k19 typeof no visibility = 0 []",
        "k20 object nonpublic declared = 2 [Method System.Object MemberwiseClone() @Object; Method Void Finalize() @Object]",
        "k21 inherited object nonpublic = 10 [Method Int32 get_Hidden() @Plain; Method System.Object MemberwiseClone() @Object; Method Void Finalize() @Object; Method Void Internal() @Plain; Method Void Private() @Plain; Method Void Protected() @Plain; Method Void add_Secret(System.EventHandler) @Plain; Method Void remove_Secret(System.EventHandler) @Plain; Method Void set_Hidden(Int32) @Plain; Method Void set_Name(System.String) @Plain]",
        "k22 object nonpublic static = 0 []",
        "k23 object nonpublic fields = 0 []",
        "k24 named overload = Method Int32 Over(Int32) @NamedDep",
        "k25 named empty parameter list = Method Int32 Zero() @NamedDep",
        "k26 named property = Property Int32 Prop @NamedDep",
        "k27 named event = Event System.EventHandler Evt @NamedDep",
        "k28 event shapes derived = 3 [Event System.EventHandler Guarded @EventShapes; Event System.EventHandler Open @EventShapesDerived; Event System.EventHandler Shared @EventShapes]",
        "k29 event shapes = 4 [Event System.EventHandler Guarded @EventShapes; Event System.EventHandler Hidden @EventShapes; Event System.EventHandler Open @EventShapes; Event System.EventHandler Shared @EventShapes]",
        "k30 write-only and internal properties = 2 [Property Int32 InternalOnly @EventShapes; Property Int32 WriteOnly @EventShapes]",
        "k31 not a lookup = True",
        "k32 named setter-only property = Property Int32 SetOnly @NamedDep",
        "k33 ignore case property = Property Int32 Value @Plain",
        "k34 name on two levels = 2 [Method System.String Hide() @Base; Method System.String Hide() @Derived]",
        "k35 cold then cached = True",
        "k36 alternating types = Field Int32 PublicField @Plain|Method System.String V() @Derived;Field Int32 PublicField @Plain|Method System.String V() @Derived;Field Int32 PublicField @Plain|Method System.String V() @Derived;",
        "k37 prefix ignore case = 1 [Field Int32 PublicField @Plain]",
        "k38 missing name = null",
        "k39 name of another kind = null",
        "a01 collection empty = Method Int32 Zero() @ArgForms",
        "a02 EmptyTypes = Method Int32 Zero() @ArgForms",
        "a03 new Type[0] = Method Int32 Zero() @ArgForms",
        "a04 Array.Empty = Method Int32 Zero() @ArgForms",
        "a05 static readonly empty = Method Int32 Zero() @ArgForms",
        "a06 new[] one = Method Int32 One(Int32) @ArgForms",
        "a07 collection one = Method Int32 One(Int32) @ArgForms",
        "a08 new Type[] one = Method Int32 One(Int32) @ArgForms",
        "a09 static readonly one = Method Int32 One(Int32) @ArgForms",
        "a10 collection two = Method Int32 Two(Int32, System.String) @ArgForms",
        "a11 flags binder collection empty = Method Int32 Zero() @ArgForms",
        "a12 flags binder EmptyTypes = Method Int32 Zero() @ArgForms",
        "a13 flags binder new Type[0] = Method Int32 Zero() @ArgForms",
        "a14 calling convention collection one = Method Int32 One(Int32) @ArgForms",
        "a15 generic count collection empty = Method Int32 Zero() @ArgForms",
        "a16 flags types collection empty = Method Int32 Zero() @ArgForms",
        "a17 narrowing finds nothing = null",
        "a18 widening = Method Int32 One(Int32) @ArgForms",
        "a19 wrong count = null",
        "a20 constructor collection empty = Constructor Void .ctor() @ArgForms",
        "a21 constructor EmptyTypes = Constructor Void .ctor() @ArgForms",
        "a22 constructor collection one = Constructor Void .ctor(Int32) @ArgForms",
        "a23 constructor flags binder collection empty = Constructor Void .ctor() @ArgForms",
        "a24 indexer return and collection = Property Int32 Item [Int32] @ArgForms",
        "a25 property return and collection empty = Property Int32 Prop @ArgForms",
        "a26 property EmptyTypes = Property Int32 Prop @ArgForms",
        "a27 indexer collection = Property Int32 Item [Int32] @ArgForms",
        "a28 array filled at run time = Method Int32 One(Int32) @ArgForms",
        "a29 array changed after creation = null | Method Int32 One(Int32) @ArgForms",
        "a30 type named at run time = Method Int32 One(Int32) @ArgForms",
        "a31 hidden receiver collection empty = Method Int32 Zero() @ArgForms",
        "a32 hidden receiver flags binder collection empty = Method Int32 Zero() @ArgForms",
        "a33 default constant fewer types = Method Int32 Def(Int32) @Binds",
        "a34 default constant without optional binding = null",
        "a35 params array fewer types = Method Int32 Many(Int32[]) @Binds",
        "a36 params array more types = null",
        "a37 optional without constant = Method Int32 Opt(System.Object) @Binds",
        "a38 second parameter default = null",
        "a39 lookup flags fewer types = null",
        "a40 flags read at run time = Method Int32 Def(Int32) @Binds",
    ];

    private const string Groups = "lhska";

    public static TheoryData<WasmTarget, FinalWasmOptimization, int> Cases()
    {
        var data = new TheoryData<WasmTarget, FinalWasmOptimization, int>();
        // A program answers the same at every level it ships at.
        foreach (var (target, optimization) in OptimizationLevels.Every)
        {
            for (var input = 0; input < Groups.Length; input++)
            {
                data.Add(target, optimization, input);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void MemberListsAnswerAsOnDotNet(WasmTarget target, FinalWasmOptimization optimization, int group)
    {
        var (module, staticDataEnd, directory, names) = Compiled(target, optimization);

        var actual = ExecuteWithStandardWasiNodeCapturingOutput(module, directory, group, target, staticDataEnd, names)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).ToArray();
        var expected = Expected.Where(line => line[0] == Groups[group]).ToArray();

        // Every line that differs, so one run shows them all.
        var differences = expected.Zip(actual).Where(pair => pair.First != pair.Second)
            .Select(pair => $"expected {pair.First}\nactual   {pair.Second}").ToArray();
        Assert.True(differences.Length == 0 && expected.Length == actual.Length,
            $"{differences.Length} of {expected.Length} lines differ ({actual.Length} printed):\n" + string.Join("\n", differences));
    }

    [Theory]
    [MemberData(nameof(SecurityCases))]
    public void AMemberNoAnnotationKeepsStaysOutOfReach(WasmTarget target, FinalWasmOptimization optimization, int input)
    {
        var (module, staticDataEnd, directory, names) = Compiled(target, optimization);

        Assert.Equal(0, ExecuteWithStandardWasiNode(module, directory, input, target, staticDataEnd,
            ImmutableDictionary<string, string>.Empty, null, typeSymbols: names));
    }

    public static TheoryData<WasmTarget, FinalWasmOptimization, int> SecurityCases()
    {
        var data = new TheoryData<WasmTarget, FinalWasmOptimization, int>();
        // A program answers the same at every level it ships at.
        foreach (var (target, optimization) in OptimizationLevels.Every)
        {
            for (var input = 100; input <= 116; input++)
            {
                data.Add(target, optimization, input);
            }
        }
        return data;
    }

    // Pay to play. A program that marks types but never looks a member up carries no member list: annotating for
    // properties compiles to the same module as not annotating at all. One that looks members up pays per marked type
    // and per marked member, measured on the shipped module (custom sections removed) at Oz.
    [Fact]
    public void MarksCostNothingUntilALookupReachesThem()
    {
        Assert.Equal(PayToPlaySize.Measure(PayToPlaySize.Compile(Sized(4, 2, annotated: true, lookup: false), "Sized.EntryPoint")),
            PayToPlaySize.Measure(PayToPlaySize.Compile(Sized(4, 2, annotated: false, lookup: false), "Sized.EntryPoint")));
    }

    [Fact]
    public void TheListsCostFollowsTheMarkedTypesAndMembers()
    {
        var perType = PayToPlaySize.CostPerType(types => Sized(types, 2, annotated: true, lookup: true), "Sized.EntryPoint", 1, 9);
        var perProperty = PayToPlaySize.CostPerType(properties => Sized(1, properties, annotated: true, lookup: true),
            "Sized.EntryPoint", 2, 10);
        // Measured at 871f141b plus this change: 615 bytes per marked type with two properties (its comparison, its list,
        // and its properties' accessors' descriptors; 21 of them are the program's own call per type), 227 bytes per
        // further property. The bounds leave room for code generation to move, not for a list to double.
        Assert.InRange(perType.WithoutCustomSections, 1, PerTypeBound);
        Assert.InRange(perProperty.WithoutCustomSections, 1, PerPropertyBound);
    }

    // Pay per type. The lookup's tables follow the types an annotation marks, never every type the program has:
    // unrelated classes with the same properties, each allocated and asked for its Type, add nothing to what the lookup
    // costs. The lookup's cost (with it against without it) is the same with one such class and with nine.
    [Fact]
    public void UnrelatedTypesWithMatchingMembersAddNothingToTheLookupsCost()
    {
        int Size(int unrelated, bool lookup) =>
            PayToPlaySize.Measure(PayToPlaySize.Compile(Unrelated(unrelated, lookup), "Unrelated.EntryPoint"))
                .WithoutCustomSections;

        Assert.Equal(Size(1, lookup: true) - Size(1, lookup: false), Size(9, lookup: true) - Size(9, lookup: false));
    }

    private static string Unrelated(int unrelated, bool lookup)
    {
        const string Members = "public int P0 { get; set; } public int P1 { get; set; }";
        var classes = string.Join("\n", Enumerable.Range(0, unrelated).Select(index => $"public class U{index} {{ {Members} }}"));
        var uses = string.Join("\n", Enumerable.Range(0, unrelated).Select(index =>
            $"total += new U{index} {{ P0 = input }}.P0 + (Same(new U{index}().GetType()) ? 1 : 0);"));
        var reflection = lookup ? "total += Hide(input).GetProperties().Length;" : "";
        return $$"""
            using System;
            using System.Diagnostics.CodeAnalysis;
            using System.Runtime.CompilerServices;
            namespace Unrelated;
            public class Marked { {{Members}} }
            {{classes}}
            public static class EntryPoint
            {
                [MethodImpl(MethodImplOptions.NoInlining)]
                private static void Keep([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] Type type) { }

                [MethodImpl(MethodImplOptions.NoInlining)]
                private static Type Hide(int input) => input > 5 ? typeof(Marked) : typeof(object);

                [MethodImpl(MethodImplOptions.NoInlining)]
                private static bool Same(Type type) => type == typeof(object);

                public static int Run(int input)
                {
                    var total = 0;
                    Keep(typeof(Marked));
                    {{uses}}
                    {{reflection}}
                    return total;
                }
            }
            """;
    }

    private const double PerTypeBound = 700;
    private const double PerPropertyBound = 260;

    private static string Sized(int types, int properties, bool annotated, bool lookup)
    {
        var members = string.Join(" ", Enumerable.Range(0, properties).Select(index => $"public int P{index} {{ get; set; }}"));
        var classes = string.Join("\n", Enumerable.Range(0, types).Select(index => $"public class A{index} {{ {members} }}"));
        var marks = string.Join("\n", Enumerable.Range(0, types).Select(index => $"Keep(typeof(A{index}));"));
        var annotation = annotated
            ? "[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] "
            : "";
        var reflection = lookup ? "total += Hide(input).GetProperties().Length;" : "";
        return $$"""
            using System;
            using System.Diagnostics.CodeAnalysis;
            using System.Runtime.CompilerServices;
            namespace Sized;
            {{classes}}
            public static class EntryPoint
            {
                [MethodImpl(MethodImplOptions.NoInlining)]
                private static void Keep({{annotation}}Type type) { }

                [MethodImpl(MethodImplOptions.NoInlining)]
                private static Type Hide(int input) => input > 5 ? typeof(string) : typeof(object);

                public static int Run(int input)
                {
                    var total = 0;
                    {{marks}}
                    {{reflection}}
                    return total;
                }
            }
            """;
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
            var assembly = assets.CompileSource($"MarkedMemberList{target}{optimization}", Source);
            // Printing takes wasi:cli, which the platform world provides; type and member names in the output come from
            // the type symbols sidecar and the descriptors.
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
