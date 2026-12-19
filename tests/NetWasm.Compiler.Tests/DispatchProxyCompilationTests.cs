// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using NetWasm.Compiler.ComponentModel;
using NetWasm.Compiler.Core;
using NetWasm.TestInfrastructure;
using static NetWasm.Compiler.Tests.CompilerTestSupport;

namespace NetWasm.Compiler.Tests;

// DispatchProxy.Create<T, TProxy>() and Create(Type, Type) build their proxies from the classes the compiler writes for
// the pairs the program creates, and behave as desktop .NET's emitted proxies do: a logging decorator, properties,
// indexers and events, generic interfaces and generic methods (a MethodInfo closed over the call's type arguments), ref,
// in and out parameters written back, value-type, Nullable and Task returns, default interface methods, a diamond of
// interfaces, hiding, an Invoke that throws (unwrapped), each ArgumentException .NET throws with its message and
// parameter, and Create(Type, Type) over typeof pairs, conditionals, locals and a switch. Each probe prints
// "id = result"; the expected lines are desktop .NET 11's, from the same program. Two probes differ from desktop on
// purpose (group n): desktop's generator fails a proxy base that implements the interface itself (TypeLoadException) and
// a ref return (InvalidProgramException); NetWasm answers both through Invoke, as the generator means to. A pair no call
// names, an interface no box can carry (a Span), and reflection over the generated class throw
// PlatformNotSupportedException, and each proxy implements its own pair's interfaces only (the security cases).
public sealed class DispatchProxyCompilationTests
{
    private const string Source = """
        using System;
        using System.Collections.Generic;
        using System.Diagnostics.CodeAnalysis;
        using System.Reflection;
        using System.Runtime.CompilerServices;
        using System.Threading.Tasks;

        namespace Oracle;

        public interface ICalc
        {
            int Add(int a, int b);
            string Name { get; set; }
            event EventHandler Changed;
            void Nothing();
            int this[int index] { get; }
        }

        public interface IRepo<T>
        {
            T Get(int id);
            void Put(T item);
            List<T> All();
        }

        public interface IGenericMethods
        {
            T Echo<T>(T value);
            KeyValuePair<TKey, TValue> Pair<TKey, TValue>(TKey key, TValue value);
            string Describe<T>() where T : struct;
        }

        public interface IMap<TKey>
        {
            TValue Lookup<TValue>(TKey key);
        }

        public interface IRefs
        {
            void Swap(ref int a, ref string b);
            bool TryGet(string key, out int value);
            int Read(in int x);
            void OutString(out string text);
            ref int Slot();
        }

        public interface IValues
        {
            int Number();
            int? Maybe(int x);
            double Real();
            Guid Id();
            DateTime When();
            long Big(long x);
            Task<int> LaterAsync();
            Task DoneAsync();
        }

        public interface IDefault
        {
            string Hello() => "dim " + Who();
            string Who();
            sealed string Fixed() => "sealed";
            static string Static() => "static";
        }

        public interface IA { string A(); }
        public interface IB : IA { string B(); }
        public interface IC : IA { string C(); }
        public interface ID : IB, IC { string D(); }
        public interface IHides : IA { new string A(); }

        public interface IThrows
        {
            void Fail();
            int FailValue();
        }

        public interface IEmpty { }

        internal interface IInternal { string Secret(); }

        public delegate void Notify(string text);

        public interface IEvents
        {
            event Notify Notified;
            event EventHandler<int> Counted;
        }

        public interface IOther { string Other(); }

        public interface ISpans { int Count(ReadOnlySpan<char> text); }

        public unsafe interface IPointers { int Read(int* value); }

        public interface ITypedReferences { int Read(TypedReference value); }

        public interface IPrimitives
        {
            string Kinds(bool b, char c, sbyte sb, byte by, short s, ushort us, int i, uint ui, long l, ulong ul, float f,
                double d, nint n, nuint nu, string text, object o, int[] list, int[,] grid, in int fixedValue);
            char Char(char value);
            sbyte SByte(sbyte value);
            nint Native(nint value);
            nuint UNative(nuint value);
        }

        public interface IStaticAbstract
        {
            static abstract string Make();
            string Instance();
        }

        // Records every call: the method's declaring type and name, and the arguments.
        public class Recorder : DispatchProxy
        {
            public readonly List<string> Log = new();
            public Func<MethodInfo, object?[]?, object?>? Handler;

            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            {
                Log.Add(targetMethod!.DeclaringType!.Name + "." + targetMethod.Name + "(" + Program.Args(args) + ")");
                return Handler is null ? null : Handler(targetMethod, args);
            }
        }

        // A logging decorator: forwards to a real ICalc.
        public class Calculator : ICalc
        {
            private int _count;
            public int Add(int a, int b) { _count++; return a + b; }
            public string Name { get; set; } = "calc";
            public event EventHandler? Changed;
            public void Nothing() => Changed?.Invoke(this, EventArgs.Empty);
            public int this[int index] => index * 10 + _count;
        }

        public class LoggingProxy : DispatchProxy
        {
            public ICalc? Target;
            public readonly List<string> Log = new();

            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            {
                Log.Add("before " + targetMethod!.Name);
                object? result = targetMethod.Name switch
                {
                    "Add" => Target!.Add((int)args![0]!, (int)args[1]!),
                    "get_Name" => Target!.Name,
                    "set_Name" => Set(args![0]),
                    "Nothing" => Do(),
                    "get_Item" => Target![(int)args![0]!],
                    "add_Changed" => AddChanged((EventHandler)args![0]!),
                    "remove_Changed" => RemoveChanged((EventHandler)args![0]!),
                    _ => throw new MissingMethodException(targetMethod.Name),
                };
                Log.Add("after " + targetMethod.Name + " = " + (result ?? "null"));
                return result;
            }

            private object? Set(object? value) { Target!.Name = (string)value!; return null; }
            private object? Do() { Target!.Nothing(); return null; }
            private object? AddChanged(EventHandler handler) { Target!.Changed += handler; return null; }
            private object? RemoveChanged(EventHandler handler) { Target!.Changed -= handler; return null; }
        }

        public class Thrower : DispatchProxy
        {
            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
                throw new InvalidOperationException("from Invoke " + targetMethod!.Name);
        }

        public class GenericProxy<TState> : DispatchProxy
        {
            public TState? State;
            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
                typeof(TState).Name + ":" + targetMethod!.Name;
        }

        public class BaseProxy : DispatchProxy
        {
            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => "base:" + targetMethod!.Name;
        }

        public class DerivedProxy : BaseProxy
        {
            public string Tag = "derived";
        }

        // Already implements IA itself: the proxy implements it again, so Invoke answers.
        public class SelfImplementing : DispatchProxy, IA
        {
            public string A() => "own";
            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => "proxied " + targetMethod!.Name;
        }

        public sealed class SealedProxy : DispatchProxy
        {
            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => null;
        }

        public abstract class AbstractProxy : DispatchProxy
        {
        }

        public class NoDefaultCtorProxy : DispatchProxy
        {
            public NoDefaultCtorProxy(int value) { }
            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => null;
        }

        public class PrivateCtorProxy : DispatchProxy
        {
            private PrivateCtorProxy() { }
            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => null;
        }

        public class CountingCtorProxy : DispatchProxy
        {
            public static int Constructed;
            public CountingCtorProxy() { Constructed++; }
            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Constructed;
        }

        public class NotAProxy { }

        public static class Outer
        {
            private class NestedProxy : DispatchProxy
            {
                protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => "nested " + targetMethod!.Name;
            }

            public static string Run() => DispatchProxy.Create<IInternal, NestedProxy>().Secret();
        }

        public static class Program
        {
            public static string Args(object?[]? args)
            {
                if (args is null) return "null";
                var parts = new string[args.Length];
                for (var i = 0; i < args.Length; i++)
                {
                    parts[i] = args[i] switch
                    {
                        null => "null",
                        string s => "\"" + s + "\"",
                        Delegate d => "delegate",
                        var v => v.GetType().Name + " " + v,
                    };
                }
                return string.Join(", ", parts);
            }

            public static string Run(Func<object?> run)
            {
                try
                {
                    return run() switch
                    {
                        null => "null",
                        var value => value.ToString()!,
                    };
                }
                catch (ArgumentException exception)
                {
                    return "throws " + exception.GetType().Name + ": " + exception.Message + " [" + exception.ParamName + "]";
                }
                catch (Exception exception)
                {
                    return "throws " + exception.GetType().Name + ": " + exception.Message;
                }
            }

            // The exception's type only, where its message is the runtime's own wording.
            public static string Kind(Func<object?> run)
            {
                try
                {
                    return "ok " + run();
                }
                catch (Exception exception)
                {
                    return "throws " + exception.GetType().Name;
                }
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static T Make<T>() where T : class => DispatchProxy.Create<T, Recorder>();

            private static Recorder R(object proxy) => (Recorder)proxy;

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static Type Pick(int choice) => choice switch
            {
                0 => typeof(IA),
                1 => typeof(IB),
                _ => typeof(ICalc),
            };

            private static readonly List<(string Id, Func<object?> Run)> s_probes = new();

            private static void P(string id, Func<object?> run) => s_probes.Add((id, run));

            public static List<(string Id, Func<object?> Run)> Probes()
            {
                if (s_probes.Count > 0) return s_probes;

                // d: decorators, identity, properties, events.
                P("d01 decorator add", () =>
                {
                    var calc = DispatchProxy.Create<ICalc, LoggingProxy>();
                    ((LoggingProxy)(object)calc).Target = new Calculator();
                    var sum = calc.Add(2, 3);
                    return sum + " " + string.Join("; ", ((LoggingProxy)(object)calc).Log);
                });
                P("d02 decorator property and indexer", () =>
                {
                    var calc = DispatchProxy.Create<ICalc, LoggingProxy>();
                    var logger = (LoggingProxy)(object)calc;
                    logger.Target = new Calculator();
                    calc.Name = "renamed";
                    calc.Add(1, 1);
                    return calc.Name + " " + calc[4] + " " + string.Join("; ", logger.Log);
                });
                P("d03 decorator event", () =>
                {
                    var calc = DispatchProxy.Create<ICalc, LoggingProxy>();
                    var logger = (LoggingProxy)(object)calc;
                    logger.Target = new Calculator();
                    var fired = 0;
                    EventHandler handler = (_, _) => fired++;
                    calc.Changed += handler;
                    calc.Nothing();
                    calc.Changed -= handler;
                    calc.Nothing();
                    return fired + " " + string.Join("; ", logger.Log);
                });
                P("d04 recorder void returns null", () =>
                {
                    var calc = DispatchProxy.Create<ICalc, Recorder>();
                    calc.Nothing();
                    return string.Join("; ", R(calc).Log);
                });
                P("d05 method info is the interface's", () =>
                {
                    var calc = DispatchProxy.Create<ICalc, Recorder>();
                    MethodInfo? seen = null;
                    R(calc).Handler = (m, a) => { seen = m; return 0; };
                    calc.Add(1, 2);
                    return (seen == typeof(ICalc).GetMethod("Add")) + " " + seen!.DeclaringType!.FullName + " " + seen;
                });
                P("d06 same method info each call", () =>
                {
                    var calc = DispatchProxy.Create<ICalc, Recorder>();
                    var seen = new List<MethodInfo>();
                    R(calc).Handler = (m, a) => { seen.Add(m); return 0; };
                    calc.Add(1, 2);
                    calc.Add(3, 4);
                    return ReferenceEquals(seen[0], seen[1]);
                });
                P("d07 property accessors", () =>
                {
                    var calc = DispatchProxy.Create<ICalc, Recorder>();
                    R(calc).Handler = (m, a) => m.Name == "get_Name" ? "got" : m.Name == "get_Item" ? 9 : null;
                    calc.Name = "x";
                    return calc.Name + " " + calc[3] + " " + string.Join("; ", R(calc).Log);
                });
                P("d08 events", () =>
                {
                    var events = DispatchProxy.Create<IEvents, Recorder>();
                    events.Notified += _ => { };
                    events.Counted += (_, _) => { };
                    events.Notified -= _ => { };
                    return string.Join("; ", R(events).Log);
                });
                P("d09 new instance each call", () =>
                {
                    var before = CountingCtorProxy.Constructed;
                    var a = DispatchProxy.Create<IEmpty, CountingCtorProxy>();
                    var b = DispatchProxy.Create<IEmpty, CountingCtorProxy>();
                    return ReferenceEquals(a, b) + " " + (CountingCtorProxy.Constructed - before);
                });
                P("d10 proxy is TProxy and T", () =>
                {
                    object proxy = DispatchProxy.Create<ICalc, Recorder>();
                    return (proxy is Recorder) + " " + (proxy is ICalc) + " " + (proxy is DispatchProxy) + " " + (proxy is IOther) +
                        " " + (proxy is IA);
                });
                P("d11 object members do not reach Invoke", () =>
                {
                    var calc = DispatchProxy.Create<ICalc, Recorder>();
                    _ = calc.GetHashCode();
                    _ = calc.Equals(calc);
                    _ = calc.ToString();
                    return R(calc).Log.Count;
                });
                P("d12 generic proxy base", () => DispatchProxy.Create<IA, GenericProxy<Guid>>().A());
                P("d13 derived proxy base", () =>
                {
                    var proxy = DispatchProxy.Create<IA, DerivedProxy>();
                    return proxy.A() + " " + ((DerivedProxy)(object)proxy).Tag;
                });
                P("n01 self implementing base", () =>
                {
                    var proxy = DispatchProxy.Create<IA, SelfImplementing>();
                    return proxy.A() + " " + ((SelfImplementing)(object)proxy).A();
                });
                P("d15 internal interface, private nested proxy", () => Outer.Run());
                P("d16 created inside a generic method", () =>
                {
                    var a = Make<IA>();
                    var calc = Make<ICalc>();
                    R(a).Handler = (m, _) => "made";
                    R(calc).Handler = (m, _) => 40;
                    return a.A() + " " + calc.Add(1, 1) + " " + string.Join("; ", R(a).Log) + " | " + string.Join("; ", R(calc).Log);
                });
                P("d17 empty interface", () => DispatchProxy.Create<IEmpty, Recorder>() is IEmpty);

                // g: generic interfaces and generic methods.
                P("g01 generic interface of string", () =>
                {
                    var repo = DispatchProxy.Create<IRepo<string>, Recorder>();
                    R(repo).Handler = (m, a) => m.Name == "Get" ? "item" + a![0] : m.Name == "All" ? new List<string> { "x" } : null;
                    repo.Put("p");
                    return repo.Get(7) + " " + repo.All().Count + " " + string.Join("; ", R(repo).Log);
                });
                P("g02 generic interface of int", () =>
                {
                    var repo = DispatchProxy.Create<IRepo<int>, Recorder>();
                    MethodInfo? seen = null;
                    R(repo).Handler = (m, a) => { seen = m; return m.Name == "Get" ? (int)a![0]! * 2 : null; };
                    repo.Put(5);
                    var got = repo.Get(21);
                    return got + " " + seen + " " + seen!.DeclaringType + " " + (seen == typeof(IRepo<int>).GetMethod("Get")) +
                        " " + string.Join("; ", R(repo).Log);
                });
                P("g03 generic method", () =>
                {
                    var generic = DispatchProxy.Create<IGenericMethods, Recorder>();
                    var seen = new List<string>();
                    R(generic).Handler = (m, a) =>
                    {
                        seen.Add(m + " generic=" + m.IsGenericMethod + " definition=" + m.IsGenericMethodDefinition);
                        return a![0];
                    };
                    var i = generic.Echo(5);
                    var s = generic.Echo("five");
                    return i + " " + s + " " + string.Join("; ", seen);
                });
                P("g04 generic method two arguments", () =>
                {
                    var generic = DispatchProxy.Create<IGenericMethods, Recorder>();
                    R(generic).Handler = (m, a) => new KeyValuePair<string, int>((string)a![0]!, (int)a[1]!);
                    var pair = generic.Pair("k", 3);
                    return pair + " " + string.Join("; ", R(generic).Log);
                });
                P("g05 generic method no arguments", () =>
                {
                    var generic = DispatchProxy.Create<IGenericMethods, Recorder>();
                    R(generic).Handler = (m, a) => m.ToString();
                    return generic.Describe<int>() + " | " + generic.Describe<Guid>();
                });
                P("g06 generic method of a generic interface", () =>
                {
                    var map = DispatchProxy.Create<IMap<string>, Recorder>();
                    R(map).Handler = (m, a) => m.ToString();
                    return map.Lookup<string>("k") + " | " + string.Join("; ", R(map).Log);
                });
                P("g07 generic method type arguments", () =>
                {
                    var generic = DispatchProxy.Create<IGenericMethods, Recorder>();
                    Type[]? arguments = null;
                    R(generic).Handler = (m, a) => { arguments = m.GetGenericArguments(); return a![0]; };
                    generic.Echo(2.5);
                    return arguments!.Length + " " + arguments[0];
                });

                // r: by-ref, out and in parameters, ref returns.
                P("r01 ref parameters written back", () =>
                {
                    var refs = DispatchProxy.Create<IRefs, Recorder>();
                    R(refs).Handler = (m, a) => { a![0] = (int)a[0]! + 1; a[1] = a[1] + "!"; return null; };
                    var x = 41;
                    var text = "hi";
                    refs.Swap(ref x, ref text);
                    return x + " " + text + " " + string.Join("; ", R(refs).Log);
                });
                P("r02 out parameter starts null", () =>
                {
                    var refs = DispatchProxy.Create<IRefs, Recorder>();
                    R(refs).Handler = (m, a) => { a![1] = 99; return true; };
                    var found = refs.TryGet("key", out var value);
                    return found + " " + value + " " + string.Join("; ", R(refs).Log);
                });
                P("r03 out value left null", () =>
                {
                    var refs = DispatchProxy.Create<IRefs, Recorder>();
                    R(refs).Handler = (m, a) => true;
                    return Kind(() => refs.TryGet("key", out var value) + " " + value);
                });
                P("r04 out reference left null", () =>
                {
                    var refs = DispatchProxy.Create<IRefs, Recorder>();
                    refs.OutString(out var text);
                    return (text is null) + " " + string.Join("; ", R(refs).Log);
                });
                P("r05 in parameter", () =>
                {
                    var refs = DispatchProxy.Create<IRefs, Recorder>();
                    R(refs).Handler = (m, a) => (int)a![0]! * 3;
                    var x = 14;
                    return refs.Read(in x) + " " + x + " " + string.Join("; ", R(refs).Log);
                });
                P("r06 in parameter written by Invoke", () =>
                {
                    var refs = DispatchProxy.Create<IRefs, Recorder>();
                    R(refs).Handler = (m, a) => { a![0] = 100; return 1; };
                    var x = 14;
                    refs.Read(in x);
                    return x;
                });
                P("n02 ref return", () =>
                {
                    var refs = DispatchProxy.Create<IRefs, Recorder>();
                    R(refs).Handler = (m, a) => 12;
                    ref var slot = ref refs.Slot();
                    var first = slot;
                    slot = 13;
                    return first + " " + refs.Slot();
                });
                P("r08 ref written wrong type", () =>
                {
                    var refs = DispatchProxy.Create<IRefs, Recorder>();
                    R(refs).Handler = (m, a) => { a![0] = "text"; return null; };
                    var x = 1;
                    var text = "t";
                    return Kind(() => { refs.Swap(ref x, ref text); return x; });
                });

                // v: value-type, Nullable and Task returns.
                P("v01 value returns", () =>
                {
                    var values = DispatchProxy.Create<IValues, Recorder>();
                    R(values).Handler = (m, a) => m.Name switch
                    {
                        "Number" => 7,
                        "Real" => 2.5,
                        "Id" => new Guid("00000000-0000-0000-0000-000000000042"),
                        "When" => new DateTime(2026, 12, 15),
                        "Big" => (long)a![0]! * 2,
                        _ => null,
                    };
                    return values.Number() + " " + values.Real() + " " + values.Id() + " " + values.When().Year + " " + values.Big(1L << 40);
                });
                P("v02 nullable returns", () =>
                {
                    var values = DispatchProxy.Create<IValues, Recorder>();
                    R(values).Handler = (m, a) => (int)a![0]! > 0 ? (object)(int)a[0]! : null;
                    var some = values.Maybe(5);
                    var none = values.Maybe(-1);
                    return some + " " + (none.HasValue ? "value" : "null");
                });
                P("v03 null for a value return", () =>
                {
                    var values = DispatchProxy.Create<IValues, Recorder>();
                    return Kind(() => values.Number());
                });
                P("v04 wrong type for a value return", () =>
                {
                    var values = DispatchProxy.Create<IValues, Recorder>();
                    R(values).Handler = (m, a) => "seven";
                    return Kind(() => values.Number());
                });
                P("v05 wrong type for a reference return", () =>
                {
                    var calc = DispatchProxy.Create<ICalc, Recorder>();
                    R(calc).Handler = (m, a) => 5;
                    return Kind(() => calc.Name);
                });
                P("v06 boxed long for an int return", () =>
                {
                    var values = DispatchProxy.Create<IValues, Recorder>();
                    R(values).Handler = (m, a) => 7L;
                    return Kind(() => values.Number());
                });
                P("v07 task returns", () =>
                {
                    var values = DispatchProxy.Create<IValues, Recorder>();
                    R(values).Handler = (m, a) => m.Name == "LaterAsync" ? Task.FromResult(31) : Task.CompletedTask;
                    var later = values.LaterAsync();
                    var done = values.DoneAsync();
                    return later.Result + " " + done.IsCompleted;
                });
                P("v08 nullable return from a long", () =>
                {
                    var values = DispatchProxy.Create<IValues, Recorder>();
                    R(values).Handler = (m, a) => 5L;
                    return Kind(() => values.Maybe(1));
                });
                P("v09 every primitive, arrays and an in argument", () =>
                {
                    var primitives = DispatchProxy.Create<IPrimitives, Recorder>();
                    R(primitives).Handler = (m, a) => m.Name == "Kinds"
                        ? string.Join(",", Array.ConvertAll(a!, value => value is null ? "null" : value.GetType().Name)) + " " + a![18]
                        : a![0];
                    var fixedValue = 19;
                    return primitives.Kinds(true, 'c', -1, 2, -3, 4, -5, 6, -7, 8, 1.5f, 2.5, -9, 10, "s", 11, [12],
                        new int[1, 1], in fixedValue) + " " + primitives.Char('z') + " " + primitives.SByte(-2) + " " +
                        primitives.Native(-3) + " " + primitives.UNative(4);
                });

                // i: interface inheritance, default methods, hiding.
                P("i01 diamond", () =>
                {
                    var d = DispatchProxy.Create<ID, Recorder>();
                    R(d).Handler = (m, a) => m.DeclaringType!.Name + "." + m.Name;
                    IA asA = d;
                    IB asB = d;
                    IC asC = d;
                    return d.D() + " " + asB.B() + " " + asC.C() + " " + asA.A() + " " + string.Join("; ", R(d).Log);
                });
                P("i02 base interface only", () =>
                {
                    var b = DispatchProxy.Create<IB, Recorder>();
                    R(b).Handler = (m, a) => m.Name;
                    return b.A() + b.B() + " " + ((object)b is IC);
                });
                P("i03 hiding", () =>
                {
                    var hides = DispatchProxy.Create<IHides, Recorder>();
                    R(hides).Handler = (m, a) => m.DeclaringType!.Name + "." + m.Name;
                    return hides.A() + " " + ((IA)hides).A();
                });
                P("i04 default interface method", () =>
                {
                    var dim = DispatchProxy.Create<IDefault, Recorder>();
                    R(dim).Handler = (m, a) => "proxied " + m.Name;
                    return dim.Hello() + " | " + dim.Who() + " | " + dim.Fixed() + " | " + IDefault.Static() + " | " +
                        string.Join("; ", R(dim).Log);
                });
                P("i05 interfaces the proxy implements", () =>
                {
                    var d = DispatchProxy.Create<ID, Recorder>();
                    var names = new List<string>();
                    foreach (var type in new[] { typeof(IA), typeof(IB), typeof(IC), typeof(ID), typeof(ICalc) })
                    {
                        if (type.IsInstanceOfType(d)) names.Add(type.Name);
                    }
                    return string.Join(",", names);
                });

                // t: a throwing Invoke.
                P("t01 exception propagates unwrapped", () =>
                {
                    var throws = DispatchProxy.Create<IThrows, Thrower>();
                    try
                    {
                        throws.Fail();
                        return "no";
                    }
                    catch (InvalidOperationException exception)
                    {
                        return exception.Message;
                    }
                });
                P("t02 exception from a value method", () =>
                {
                    var throws = DispatchProxy.Create<IThrows, Thrower>();
                    return Run(() => throws.FailValue());
                });

                // a: argument checks.
                P("a01 class for T", () => DispatchProxy.Create<Calculator, Recorder>());
                P("a02 struct for T", () => DispatchProxy.Create<Guid, Recorder>());
                P("a03 sealed proxy", () => DispatchProxy.Create<IA, SealedProxy>());
                P("a04 abstract proxy", () => DispatchProxy.Create<IA, AbstractProxy>());
                P("a05 proxy without parameterless constructor", () => DispatchProxy.Create<IA, NoDefaultCtorProxy>());
                P("a06 proxy with private constructor", () => DispatchProxy.Create<IA, PrivateCtorProxy>());
                P("a07 class for T and sealed proxy", () => DispatchProxy.Create<Calculator, SealedProxy>());
                P("a08 the DispatchProxy class itself", () => DispatchProxy.Create<IA, DispatchProxy>());
                P("a09 delegate for T", () => DispatchProxy.Create<Notify, Recorder>());
                P("a10 generic class for T", () =>
                {
                    // The assembly-qualified name of List's argument names NetWasm's core library on NetWasm.
                    try
                    {
                        DispatchProxy.Create<List<int>, Recorder>();
                        return "no";
                    }
                    catch (ArgumentException exception)
                    {
                        return exception.ParamName + " " +
                            exception.Message.StartsWith("The type 'System.Collections.Generic.List`1[[System.Int32, ", StringComparison.Ordinal) + " " +
                            exception.Message.EndsWith("]]' must be an interface, not a class. (Parameter 'T')", StringComparison.Ordinal);
                    }
                });
                P("a11 array for T", () => DispatchProxy.Create<int[], Recorder>());

                // c: Create(Type, Type).
                P("c01 typeof pair", () =>
                {
                    var calc = (ICalc)DispatchProxy.Create(typeof(ICalc), typeof(Recorder));
                    R(calc).Handler = (m, a) => 3;
                    return calc.Add(1, 2) + " " + string.Join("; ", R(calc).Log);
                });
                P("c02 conditional pair", () =>
                {
                    var results = new List<string>();
                    for (var choice = 0; choice < 3; choice++)
                    {
                        var type = choice == 0 ? typeof(IA) : choice == 1 ? typeof(IB) : typeof(IC);
                        var proxy = DispatchProxy.Create(type, typeof(BaseProxy));
                        results.Add(((IA)proxy).A());
                    }
                    return string.Join(" ", results);
                });
                P("c03 null interface", () => DispatchProxy.Create(null!, typeof(Recorder)));
                P("c04 null proxy", () => DispatchProxy.Create(typeof(IA), null!));
                P("c05 not a DispatchProxy", () => DispatchProxy.Create(typeof(IA), typeof(NotAProxy)));
                P("c06 class for interface", () => DispatchProxy.Create(typeof(Calculator), typeof(Recorder)));
                P("c07 sealed proxy", () => DispatchProxy.Create(typeof(IA), typeof(SealedProxy)));
                P("c08 abstract proxy", () => DispatchProxy.Create(typeof(IA), typeof(AbstractProxy)));
                P("c09 no parameterless constructor", () => DispatchProxy.Create(typeof(IA), typeof(NoDefaultCtorProxy)));
                P("c10 not a DispatchProxy and not an interface", () => DispatchProxy.Create(typeof(Calculator), typeof(NotAProxy)));
                P("c11 generic interface pair", () =>
                {
                    var repo = (IRepo<int>)DispatchProxy.Create(typeof(IRepo<int>), typeof(Recorder));
                    R(repo).Handler = (m, a) => 8;
                    return repo.Get(1);
                });
                P("c12 open generic interface", () => DispatchProxy.Create(typeof(IRepo<>), typeof(Recorder)));
                P("c13 static abstract interface", () =>
                {
                    var proxy = (IStaticAbstract)DispatchProxy.Create(typeof(IStaticAbstract), typeof(Recorder));
                    R(proxy).Handler = (m, a) => m.Name;
                    return proxy.Instance();
                });
                P("c14 the same pair as the generic call", () =>
                {
                    var viaType = DispatchProxy.Create(typeof(ICalc), typeof(Recorder));
                    var viaGeneric = DispatchProxy.Create<ICalc, Recorder>();
                    return viaType.GetType() == viaGeneric.GetType();
                });
                P("c15 interface from a switch", () =>
                {
                    var proxy = DispatchProxy.Create(Pick(1), typeof(BaseProxy));
                    return ((IB)proxy).B();
                });
                P("c16 proxy type through a local", () =>
                {
                    Type proxyType = typeof(DerivedProxy);
                    Type interfaceType = typeof(IC);
                    var proxy = DispatchProxy.Create(interfaceType, proxyType);
                    return ((IC)proxy).C() + " " + ((IA)proxy).A();
                });
                P("c17 array for the proxy type", () => DispatchProxy.Create(typeof(IA), typeof(int[])));
                return s_probes;
            }
        }

        // NetWasm only: what no compile-time follow can name stays out of reach, and each proxy is exactly its pair's.
        public static class Security
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            private static Type Hide(Type type) => type;

            private static string Reveal(string reversed)
            {
                var characters = reversed.ToCharArray();
                Array.Reverse(characters);
                return new string(characters);
            }

            private static int Expect<TException>(Func<object?> action, int code) where TException : Exception
            {
                try
                {
                    action();
                    return code;
                }
                catch (TException)
                {
                    return 0;
                }
            }

            public static int Run(int input) => input switch
            {
                // A pair no call names, through a Type no follow reaches: no class, PlatformNotSupportedException.
                100 => Expect<PlatformNotSupportedException>(() =>
                    DispatchProxy.Create(Type.GetType(Reveal("rehtOI.elcarO"))!, Hide(typeof(Recorder))), 100),
                // The message names the pair and says what the compiler follows.
                101 => Message(),
                // Each proxy implements its own pair's interfaces and no other pair's, though the program creates both.
                102 => (object)DispatchProxy.Create<IA, BaseProxy>() is not IB && (object)DispatchProxy.Create<IB, BaseProxy>() is IB &&
                    DispatchProxy.Create(typeof(IC), typeof(BaseProxy)) is not IB ? 0 : 102,
                // An interface whose arguments no object can hold: no class.
                103 => Expect<PlatformNotSupportedException>(() => DispatchProxy.Create<ISpans, Recorder>(), 103),
                // An interface with a pointer parameter, which no object holds either: no class.
                107 => Expect<PlatformNotSupportedException>(() => DispatchProxy.Create<IPointers, Recorder>(), 107),
                // Nor a TypedReference parameter.
                108 => Expect<PlatformNotSupportedException>(() => DispatchProxy.Create<ITypedReferences, Recorder>(), 108),
                // The generated class is not constructed, nor its members listed, by reflection that nothing marked it for.
                104 => Expect<PlatformNotSupportedException>(() => Activator.CreateInstance(DispatchProxy.Create<IA, BaseProxy>().GetType()), 104),
                105 => Expect<PlatformNotSupportedException>(() => DispatchProxy.Create<IA, BaseProxy>().GetType().GetMethods(), 105),
                // Invoke receives the interface's methods only: object's members and a sealed default method never reach it.
                106 => Only(),
                _ => 999,
            };

            private static int Message()
            {
                try
                {
                    DispatchProxy.Create(Hide(typeof(IOther)), Type.GetType(Reveal("redroceR.elcarO"))!);
                    return 101;
                }
                catch (PlatformNotSupportedException exception)
                {
                    return exception.Message.StartsWith("No DispatchProxy class was compiled for interface 'Oracle.IOther' and proxy type 'Oracle.Recorder'.", StringComparison.Ordinal) ? 0 : 1101;
                }
            }

            private static int Only()
            {
                var proxy = DispatchProxy.Create<IDefault, Recorder>();
                var recorder = (Recorder)(object)proxy;
                recorder.Handler = (m, a) => m.Name;
                _ = proxy.ToString();
                _ = proxy.GetHashCode();
                _ = proxy.Equals(null);
                _ = proxy.Fixed();
                _ = proxy.Who();
                return recorder.Log.Count == 1 && recorder.Log[0] == "IDefault.Who()" ? 0 : 106;
            }
        }

        public static class EntryPoint
        {
            private const string Groups = "dgrvitacn";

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
        "d01 decorator add = 5 before Add; after Add = 5",
        "d02 decorator property and indexer = renamed 41 before set_Name; after set_Name = null; before Add; after Add = 2; before get_Name; after get_Name = renamed; before get_Item; after get_Item = 41",
        "d03 decorator event = 1 before add_Changed; after add_Changed = null; before Nothing; after Nothing = null; before remove_Changed; after remove_Changed = null; before Nothing; after Nothing = null",
        "d04 recorder void returns null = ICalc.Nothing()",
        "d05 method info is the interface's = True Oracle.ICalc Int32 Add(Int32, Int32)",
        "d06 same method info each call = True",
        "d07 property accessors = got 9 ICalc.set_Name(\"x\"); ICalc.get_Name(); ICalc.get_Item(Int32 3)",
        "d08 events = IEvents.add_Notified(delegate); IEvents.add_Counted(delegate); IEvents.remove_Notified(delegate)",
        "d09 new instance each call = False 2",
        "d10 proxy is TProxy and T = True True True False False",
        "d11 object members do not reach Invoke = 0",
        "d12 generic proxy base = Guid:A",
        "d13 derived proxy base = base:A derived",
        "d15 internal interface, private nested proxy = nested Secret",
        "d16 created inside a generic method = made 40 IA.A() | ICalc.Add(Int32 1, Int32 1)",
        "d17 empty interface = True",
        "g01 generic interface of string = item7 1 IRepo`1.Put(\"p\"); IRepo`1.Get(Int32 7); IRepo`1.All()",
        "g02 generic interface of int = 42 Int32 Get(Int32) Oracle.IRepo`1[System.Int32] True IRepo`1.Put(Int32 5); IRepo`1.Get(Int32 21)",
        "g03 generic method = 5 five Int32 Echo[Int32](Int32) generic=True definition=False; System.String Echo[String](System.String) generic=True definition=False",
        "g04 generic method two arguments = [k, 3] IGenericMethods.Pair(\"k\", Int32 3)",
        "g05 generic method no arguments = System.String Describe[Int32]() | System.String Describe[Guid]()",
        "g06 generic method of a generic interface = System.String Lookup[String](System.String) | IMap`1.Lookup(\"k\")",
        "g07 generic method type arguments = 1 System.Double",
        "r01 ref parameters written back = 42 hi! IRefs.Swap(Int32 41, \"hi\")",
        "r02 out parameter starts null = True 99 IRefs.TryGet(\"key\", null)",
        "r03 out value left null = throws NullReferenceException",
        "r04 out reference left null = True IRefs.OutString(null)",
        "r05 in parameter = 42 14 IRefs.Read(Int32 14)",
        "r06 in parameter written by Invoke = 100",
        "r08 ref written wrong type = throws InvalidCastException",
        "v01 value returns = 7 2.5 00000000-0000-0000-0000-000000000042 2026 2199023255552",
        "v02 nullable returns = 5 null",
        "v03 null for a value return = throws NullReferenceException",
        "v04 wrong type for a value return = throws InvalidCastException",
        "v05 wrong type for a reference return = throws InvalidCastException",
        "v06 boxed long for an int return = throws InvalidCastException",
        "v07 task returns = 31 True",
        "v08 nullable return from a long = throws InvalidCastException",
        "v09 every primitive, arrays and an in argument = Boolean,Char,SByte,Byte,Int16,UInt16,Int32,UInt32,Int64,UInt64,Single,Double,IntPtr,UIntPtr,String,Int32,Int32[],Int32[,],Int32 19 z -2 -3 4",
        "i01 diamond = ID.D IB.B IC.C IA.A ID.D(); IB.B(); IC.C(); IA.A()",
        "i02 base interface only = AB False",
        "i03 hiding = IHides.A IA.A",
        "i04 default interface method = proxied Hello | proxied Who | sealed | static | IDefault.Hello(); IDefault.Who()",
        "i05 interfaces the proxy implements = IA,IB,IC,ID",
        "t01 exception propagates unwrapped = from Invoke Fail",
        "t02 exception from a value method = throws InvalidOperationException: from Invoke FailValue",
        "a01 class for T = throws ArgumentException: The type 'Oracle.Calculator' must be an interface, not a class. (Parameter 'T') [T]",
        "a02 struct for T = throws ArgumentException: The type 'System.Guid' must be an interface, not a class. (Parameter 'T') [T]",
        "a03 sealed proxy = throws ArgumentException: The base type 'Oracle.SealedProxy' cannot be sealed. (Parameter 'TProxy') [TProxy]",
        "a04 abstract proxy = throws ArgumentException: The base type 'Oracle.AbstractProxy' cannot be abstract. (Parameter 'TProxy') [TProxy]",
        "a05 proxy without parameterless constructor = throws ArgumentException: The base type 'Oracle.NoDefaultCtorProxy' must have a public parameterless constructor. (Parameter 'TProxy') [TProxy]",
        "a06 proxy with private constructor = throws ArgumentException: The base type 'Oracle.PrivateCtorProxy' must have a public parameterless constructor. (Parameter 'TProxy') [TProxy]",
        "a07 class for T and sealed proxy = throws ArgumentException: The type 'Oracle.Calculator' must be an interface, not a class. (Parameter 'T') [T]",
        "a08 the DispatchProxy class itself = throws ArgumentException: The base type 'System.Reflection.DispatchProxy' cannot be abstract. (Parameter 'TProxy') [TProxy]",
        "a09 delegate for T = throws ArgumentException: The type 'Oracle.Notify' must be an interface, not a class. (Parameter 'T') [T]",
        "a10 generic class for T = T True True",
        "a11 array for T = throws ArgumentException: The type 'System.Int32[]' must be an interface, not a class. (Parameter 'T') [T]",
        "c01 typeof pair = 3 ICalc.Add(Int32 1, Int32 2)",
        "c02 conditional pair = base:A base:A base:A",
        "c03 null interface = throws ArgumentNullException: Value cannot be null. (Parameter 'interfaceType') [interfaceType]",
        "c04 null proxy = throws ArgumentNullException: Value cannot be null. (Parameter 'proxyType') [proxyType]",
        "c05 not a DispatchProxy = throws ArgumentException: The provided proxy type 'NotAProxy' must be derived from 'DispatchProxy'. (Parameter 'proxyType') [proxyType]",
        "c06 class for interface = throws ArgumentException: The type 'Oracle.Calculator' must be an interface, not a class. (Parameter 'interfaceType') [interfaceType]",
        "c07 sealed proxy = throws ArgumentException: The base type 'Oracle.SealedProxy' cannot be sealed. (Parameter 'proxyType') [proxyType]",
        "c08 abstract proxy = throws ArgumentException: The base type 'Oracle.AbstractProxy' cannot be abstract. (Parameter 'proxyType') [proxyType]",
        "c09 no parameterless constructor = throws ArgumentException: The base type 'Oracle.NoDefaultCtorProxy' must have a public parameterless constructor. (Parameter 'proxyType') [proxyType]",
        "c10 not a DispatchProxy and not an interface = throws ArgumentException: The provided proxy type 'NotAProxy' must be derived from 'DispatchProxy'. (Parameter 'proxyType') [proxyType]",
        "c11 generic interface pair = 8",
        "c12 open generic interface = throws ArgumentException: Array may not be empty. (Parameter 'names') [names]",
        "c13 static abstract interface = Instance",
        "c14 the same pair as the generic call = True",
        "c15 interface from a switch = base:B",
        "c16 proxy type through a local = base:C base:A",
        "c17 array for the proxy type = throws ArgumentException: The provided proxy type 'Int32[]' must be derived from 'DispatchProxy'. (Parameter 'proxyType') [proxyType]",
        // Desktop: throws TypeLoadException: Declaration referenced in a method implementation cannot be a final method.  Type: 'generatedProxy_27'.  Assembly: 'ProxyBuilder, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null'.
        "n01 self implementing base = proxied A own",
        // Desktop: throws InvalidProgramException: Common Language Runtime detected an invalid program.
        "n02 ref return = 12 12",
    ];

    private const string Groups = "dgrvitacn";

    public static TheoryData<WasmTarget, FinalWasmOptimization, int> Cases()
    {
        var data = new TheoryData<WasmTarget, FinalWasmOptimization, int>();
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
    public void ProxiesAnswerAsOnDotNet(WasmTarget target, FinalWasmOptimization optimization, int group)
    {
        var (module, staticDataEnd, directory, names) = Compiled(target, optimization);

        var actual = ExecuteWithStandardWasiNodeCapturingOutput(module, directory, group, target, staticDataEnd, names)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).ToArray();
        var expected = Expected.Where(line => line[0] == Groups[group]).ToArray();

        // Every line that differs, so one run shows them all.
        var differences = expected.Zip(actual).Where(pair => pair.First != pair.Second)
            .Select(pair => $"expected {pair.First}\nactual   {pair.Second}").ToArray();
        Assert.True(differences.Length == 0 && expected.Length == actual.Length,
            $"{differences.Length} of {expected.Length} lines differ ({actual.Length} printed):\n" + string.Join("\n", differences) +
            (expected.Length == actual.Length ? "" : "\nprinted:\n" + string.Join("\n", actual)));
    }

    public static TheoryData<WasmTarget, FinalWasmOptimization, int> SecurityCases()
    {
        var data = new TheoryData<WasmTarget, FinalWasmOptimization, int>();
        foreach (var (target, optimization) in OptimizationLevels.Every)
        {
            for (var input = 100; input <= 108; input++)
            {
                data.Add(target, optimization, input);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(SecurityCases))]
    public void APairNoCallNamesStaysOutOfReach(WasmTarget target, FinalWasmOptimization optimization, int input)
    {
        var (module, staticDataEnd, directory, names) = Compiled(target, optimization);

        Assert.Equal(0, ExecuteWithStandardWasiNode(module, directory, input, target, staticDataEnd,
            ImmutableDictionary<string, string>.Empty, null, typeSymbols: names));
    }

    // Pay to play. A program that never reaches DispatchProxy.Create compiles to the same module whether or not it also
    // has a method that would create a proxy, and is compiled once, with no generated assembly.
    [Fact]
    public void ProxiesCostNothingUntilCreateIsReached()
    {
        // The assembly names differ, so only the module without its custom sections (the name section) is compared.
        Assert.Equal(PayToPlaySize.WithoutCustomSections(CompileSized(Sized(1, 1, create: false, unused: true))),
            PayToPlaySize.WithoutCustomSections(CompileSized(Sized(1, 1, create: false, unused: false))));
    }

    // A program built without System.Reflection.DispatchProxy has no placeholder to lower: the lowering stays out.
    [Fact]
    public void AProgramWithoutTheDispatchProxyLibraryCompilesWithoutTheLowering()
    {
        var module = PayToPlaySize.Compile(
            "namespace Plain; public static class EntryPoint { public static int Run(int input) => input + 1; }",
            "Plain.EntryPoint");

        Assert.NotEmpty(module);
    }

    // A MethodInfo from a typeof lookup, cast and read beside a DispatchProxy subclass that calls its own Invoke: the
    // program compiles and answers at every level, as on .NET. The lookup's descriptor code is first reached after a
    // reduction, which is where a typeof fold made earlier can go stale (NW1011).
    public static TheoryData<WasmTarget, FinalWasmOptimization> Levels()
    {
        var data = new TheoryData<WasmTarget, FinalWasmOptimization>();
        foreach (var (target, optimization) in OptimizationLevels.Every)
        {
            data.Add(target, optimization);
        }
        return data;
    }

    // The pair is read from the IL as written: a Type returned by a helper O3 inlines into the Create call's method, and
    // a Create call O3 copies into its caller, name the same pair at every level as at O0, where neither is inlined.
    [Theory]
    [MemberData(nameof(Levels))]
    public void APairThroughAnInlinedHelperIsFoundAtEveryLevel(WasmTarget target, FinalWasmOptimization optimization)
    {
        const string source = """
            using System;
            using System.Reflection;
            using System.Runtime.CompilerServices;
            namespace Inlined;
            public interface IAdder { int Add(int x); }
            public class AdderProxy : DispatchProxy
            {
                protected override object Invoke(MethodInfo targetMethod, object[] args) => (int)args[0] + 1;
            }
            public static class EntryPoint
            {
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                private static Type Interface() => typeof(IAdder);

                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                private static IAdder Make() => (IAdder)DispatchProxy.Create(Interface(), typeof(AdderProxy));

                public static int Run(int input) => Make().Add(input);
            }
            """;
        using var assets = TestAssets.Create();
        var assembly = assets.CompileSource($"ProxyInlined{target}{optimization}", source);
        var options = CreateReactorOptions(assets, assembly, "Inlined.EntryPoint", "Run", target);
        var result = NetWasmCompiler.Compile(options with
        {
            ReferencePaths = [.. TestAssets.WithFrameworkReferences(assembly, options.ReferencePaths)],
            Optimization = optimization,
        });

        Assert.Equal(42, ExecuteWithStandardWasiNode(result.ApplicationModule, assets.Directory, 41, target,
            result.StaticDataEnd));
    }

    // The two Types reach Create(Type, Type) through a helper's unannotated parameters. NetWasm differs from desktop,
    // which creates the proxy, as the trimmer does: it follows no Type parameter without an annotation into the callee.
    // So every level throws: O3, which inlines the helper and then sees each caller's typeof, must not answer where O0
    // cannot. The same holds for a helper no level inlines, which O2, O3, Os and Oz specialize on the one pair every
    // call passes (constant argument reduction): the site is read as written, where it is a parameter.
    [Theory]
    [MemberData(nameof(Levels))]
    public void APairThroughAHelpersParametersIsNotFollowedAtAnyLevel(WasmTarget target, FinalWasmOptimization optimization)
    {
        const string source = """
            using System;
            using System.Reflection;
            using System.Runtime.CompilerServices;
            namespace Parameters;
            public interface IAdder { int Add(int x); }
            public interface ISubtracter { int Subtract(int x); }
            public class AdderProxy : DispatchProxy
            {
                protected override object Invoke(MethodInfo targetMethod, object[] args) => (int)args[0] + 1;
            }
            public static class EntryPoint
            {
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                private static object Inlined(Type interfaceType, Type proxyType) => DispatchProxy.Create(interfaceType, proxyType);

                [MethodImpl(MethodImplOptions.NoInlining)]
                private static object Kept(Type interfaceType, Type proxyType) => DispatchProxy.Create(interfaceType, proxyType);

                private static int Throws(Func<object> create)
                {
                    try
                    {
                        create();
                        return 1;
                    }
                    catch (PlatformNotSupportedException)
                    {
                        return 0;
                    }
                }

                public static int Run(int input) =>
                    input + Throws(() => Inlined(typeof(IAdder), typeof(AdderProxy))) +
                    Throws(() => Kept(typeof(ISubtracter), typeof(AdderProxy)));
            }
            """;
        using var assets = TestAssets.Create();
        var assembly = assets.CompileSource($"ProxyParameters{target}{optimization}", source);
        var options = CreateReactorOptions(assets, assembly, "Parameters.EntryPoint", "Run", target);
        var result = NetWasmCompiler.Compile(options with
        {
            ReferencePaths = [.. TestAssets.WithFrameworkReferences(assembly, options.ReferencePaths)],
            Optimization = optimization,
        });

        Assert.Equal(41, ExecuteWithStandardWasiNode(result.ApplicationModule, assets.Directory, 41, target,
            result.StaticDataEnd));
    }

    [Theory]
    [MemberData(nameof(Levels))]
    public void AMethodInfoFromATypeofLookupCompilesBesideAProxyType(WasmTarget target, FinalWasmOptimization optimization)
    {
        const string source = """
            using System;
            using System.Reflection;
            using System.Runtime.CompilerServices;
            namespace Lookup;
            public interface IAdder { int Add(int x); }
            public class AdderProxy : DispatchProxy
            {
                protected override object Invoke(MethodInfo targetMethod, object[] args) => (int)args[0] + 1;
                [MethodImpl(MethodImplOptions.NoInlining)]
                public object CallInvoke(MethodInfo targetMethod, object[] args) => Invoke(targetMethod, args);
            }
            public static class EntryPoint
            {
                [MethodImpl(MethodImplOptions.NoInlining)]
                private static object Hide(object value) => value;
                private static readonly object s_method = Hide(typeof(IAdder).GetMethod("Add"));
                private static readonly AdderProxy s_direct = new();

                public static int Run(int input)
                {
                    var method = (MethodInfo)s_method;
                    return method.IsStatic ? 1 : (int)s_direct.CallInvoke(method, [input]);
                }
            }
            """;
        using var assets = TestAssets.Create();
        var assembly = assets.CompileSource($"ProxyLookup{target}{optimization}", source);
        var options = CreateReactorOptions(assets, assembly, "Lookup.EntryPoint", "Run", target);
        var result = NetWasmCompiler.Compile(options with
        {
            ReferencePaths = [.. TestAssets.WithFrameworkReferences(assembly, options.ReferencePaths)],
            Optimization = optimization,
        });

        Assert.Equal(42, ExecuteWithStandardWasiNode(result.ApplicationModule, assets.Directory, 41, target,
            result.StaticDataEnd));
    }

    [Fact]
    public void EachPairCostsItsClassAndEachMethodItsImplementation()
    {
        var perPair = CostPer(pairs => Sized(pairs, 1, create: true, unused: false), 1, 9);
        var perMethod = CostPer(methods => Sized(1, methods, create: true, unused: false), 1, 9);
        TestContext.Current.TestOutputHelper?.WriteLine($"per pair {perPair}, per method {perMethod}");
        Assert.InRange(perPair.WithoutCustomSections, 1, PerPairBound);
        Assert.InRange(perMethod.WithoutCustomSections, 1, PerMethodBound);
    }

    // A proxy costs what its own pair needs: unrelated interfaces with the same members, and classes implementing them,
    // add nothing to it. The cost is compared within a few bytes, since a larger module can widen an index's encoding.
    [Fact]
    public void AProxyCostsNoMoreBesideUnrelatedTypesWithTheSameMembers()
    {
        long Cost(int unrelated) =>
            PayToPlaySize.WithoutCustomSections(CompileSized(Sized(1, 4, create: true, unused: false, unrelated))).Length -
            PayToPlaySize.WithoutCustomSections(CompileSized(Sized(1, 4, create: false, unused: false, unrelated))).Length;

        var alone = Cost(0);
        var beside = Cost(8);
        TestContext.Current.TestOutputHelper?.WriteLine($"proxy cost alone {alone}, beside 8 unrelated types {beside}");
        Assert.InRange(beside, alone - 16, alone + 16);
    }

    // Measured at Oz without custom sections: 639.25 bytes per pair (its class, constructor and the
    // Create case), 475.875 per method (boxing the arguments, the descriptor load, the Invoke call and the unboxing).
    // Raw, with the name section: 881.75 and 534.875.
    private const double PerPairBound = 800;
    private const double PerMethodBound = 600;

    private static PayToPlaySize.TypeCost CostPer(Func<int, string> source, int n, int m)
    {
        var fewer = PayToPlaySize.Measure(CompileSized(source(n)));
        var more = PayToPlaySize.Measure(CompileSized(source(m)));
        return new((more.Raw - fewer.Raw) / (double)(m - n),
            (more.WithoutCustomSections - fewer.WithoutCustomSections) / (double)(m - n));
    }

    // pairs interfaces of `methods` methods each, a proxy for each (one proxy base), and a call to each method.
    // unrelated: interfaces with the same members, each implemented by a plain class the program calls directly, which
    // no Create names.
    private static string Sized(int pairs, int methods, bool create, bool unused, int unrelated = 0)
    {
        var members = string.Join(" ", Enumerable.Range(0, methods).Select(index => $"int M{index}(int value);"));
        var interfaces = string.Join("\n", Enumerable.Range(0, pairs).Select(index => $"public interface I{index} {{ {members} }}")) +
            "\n" + string.Join("\n", Enumerable.Range(0, unrelated).Select(index =>
                $"public interface U{index} {{ {members} }}\n" +
                $"public sealed class C{index} : U{index} {{ " +
                string.Join(" ", Enumerable.Range(0, methods).Select(method => $"public int M{method}(int value) => value + {index};")) +
                " }"));
        var direct = string.Join("\n", Enumerable.Range(0, unrelated).Select(index =>
            $"U{index} u{index} = new C{index}();\n" +
            string.Join("\n", Enumerable.Range(0, methods).Select(method => $"total += u{index}.M{method}(input);"))));
        var calls = string.Join("\n", Enumerable.Range(0, pairs).Select(index =>
            $"var p{index} = DispatchProxy.Create<I{index}, Proxy>();\n" +
            string.Join("\n", Enumerable.Range(0, methods).Select(method => $"total += p{index}.M{method}(input);"))));
        return $$"""
            using System;
            using System.Reflection;
            using System.Runtime.CompilerServices;
            namespace Sized;
            {{interfaces}}
            public class Proxy : DispatchProxy
            {
                protected override object Invoke(MethodInfo targetMethod, object[] args) => (int)args[0] + 1;
                public object Call(int value) => Invoke(null, [value]);
            }
            public static class EntryPoint
            {
                {{(unused ? "public static object Unused() => DispatchProxy.Create<I0, Proxy>();" : "")}}

                public static int Run(int input)
                {
                    var total = (int)new Proxy().Call(input);
                    {{direct}}
                    {{(create ? calls : "")}}
                    return total;
                }
            }
            """;
    }

    private static byte[] CompileSized(string source)
    {
        using var assets = TestAssets.Create();
        var assembly = assets.CompileSource("ProxySized" + Convert.ToHexStringLower(SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(source)))[..16], source);
        return NetWasmCompiler.Compile(new CompilerOptions(assembly,
            [.. TestAssets.WithFrameworkReferences(assembly, [assets.CoreLib])], "Sized.EntryPoint", "Run", [],
            Optimization: FinalWasmOptimization.Oz)).ApplicationModule;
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
            var assembly = assets.CompileSourceWithCompiler($"DispatchProxies{target}{optimization}", Source,
                TestAssets.RepositorySdkVersion, "latest", allowUnsafe: true);
            // Printing takes wasi:cli, which the platform world provides; type and member names in the output come from
            // the type symbols sidecar and the descriptors.
            var options = CreateReactorOptions(assets, assembly, "Oracle.EntryPoint", "Run", target);
            var result = NetWasmCompiler.Compile(options with
            {
                ReferencePaths = [.. TestAssets.WithFrameworkReferences(assembly, options.ReferencePaths)],
                Optimization = optimization,
                EmitTypeNames = true,
            });
            cached = (result.ApplicationModule, result.StaticDataEnd, assets.Directory, result.TypeSymbols!.Bytes);
            s_compiled.Add((target, optimization), cached);
            return cached;
        }
    }
}
