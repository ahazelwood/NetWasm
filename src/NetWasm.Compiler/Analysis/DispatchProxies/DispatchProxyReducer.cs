// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using NetWasm.Compiler.Analysis.Attributes;
using NetWasm.Compiler.Analysis.Constants;
using NetWasm.Compiler.ControlFlow;
using NetWasm.Compiler.Core;

namespace NetWasm.Compiler.Analysis.DispatchProxies;

// Answers DispatchProxy.Create in the settled program. DispatchProxy reaches two placeholder calls.
// - CreateProxy<T, TProxy>() becomes, for its pair, the construction of the class the compiler wrote, or the check the
//   pair fails, thrown as .NET throws it (DispatchProxyGenerator.InvalidGeneric), or, for a pair whose interface no
//   class can implement (DispatchProxyPlanner.Writable), NotCompiled.
// - CreateProxy(Type, Type) becomes a comparison of the two Types with each pair the program passes to
//   Create(Type, Type) (DispatchProxyTypeFlow), constructing that pair's class; then with each proxy type it passes that
//   lacks a public parameterless constructor, answering that type, which DispatchProxyGenerator reports; else null.
// The classes live in one generated assembly. A pair without a class in the loaded one (the first build of a program
// that creates proxies has none) ends the compile with DispatchProxyAssemblyRequired, carrying an assembly with a class
// for every pair found so far and every one the loaded assembly had, and the pipeline compiles again with it
// (DispatchProxyRecompilingExecutor). Pairs only grow, so that ends. A program that never reaches a placeholder gets
// nothing and loads no assembly.
internal sealed class DispatchProxyReducer(
    ICalledMethodResolver calls,
    EntityKey genericPlaceholder,
    DispatchProxyTypePlaceholder typePlaceholder,
    MethodInstanceModel invalidGeneric,
    MethodInstanceModel notCompiled,
    DispatchProxyPlanner planner,
    DispatchProxyTypeFlow typeFlow,
    DispatchProxyGeneratedClasses generated,
    DispatchProxyRuntime runtime,
    IAttributeQueryBodyRewriter bodies) : IReachableProgramReducer
{
    private readonly ICalledMethodResolver _calls = calls ?? throw new ArgumentNullException(nameof(calls));
    private readonly EntityKey _genericPlaceholder = genericPlaceholder;
    private readonly DispatchProxyTypePlaceholder _typePlaceholder = typePlaceholder ?? throw new ArgumentNullException(nameof(typePlaceholder));
    private readonly MethodInstanceModel _invalidGeneric = invalidGeneric ?? throw new ArgumentNullException(nameof(invalidGeneric));
    private readonly MethodInstanceModel _notCompiled = notCompiled ?? throw new ArgumentNullException(nameof(notCompiled));
    private readonly DispatchProxyPlanner _planner = planner ?? throw new ArgumentNullException(nameof(planner));
    private readonly DispatchProxyTypeFlow _typeFlow = typeFlow ?? throw new ArgumentNullException(nameof(typeFlow));
    private readonly DispatchProxyGeneratedClasses _generated = generated ?? throw new ArgumentNullException(nameof(generated));
    private readonly DispatchProxyRuntime _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    private readonly IAttributeQueryBodyRewriter _bodies = bodies ?? throw new ArgumentNullException(nameof(bodies));
    private readonly Dictionary<string, LoweredBody> _lowered = new(StringComparer.Ordinal);

    public ImmutableDictionary<string, CilMethodBody> Reduce(ReachableProgram program, ReachabilityRoots roots)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(roots);
        var methods = program.Methods.Values.Concat(program.ConstructedMethods.Values)
            .DistinctBy(body => body.Method.CanonicalName).ToArray();
        var sources = new List<(ManagedMethodBody Method, CilMethodBody Source)>();
        foreach (var method in methods)
        {
            var previous = _lowered.GetValueOrDefault(method.Method.CanonicalName) is { } lowered && !Calls(method.Body)
                ? lowered
                : null;
            var source = previous?.Source ?? method.Body;
            if (Calls(source))
            {
                sources.Add((method, source));
            }
        }
        if (sources.Count == 0)
        {
            return ImmutableDictionary<string, CilMethodBody>.Empty;
        }

        // Every pair the program reaches, from both placeholders.
        var genericPairs = sources.SelectMany(source => GenericPairs(source.Source)).Distinct().ToArray();
        var typePairs = sources.Any(source => CallsTypePlaceholder(source.Source)) ? _typeFlow.Find(methods) : [];
        var typeCases = typePairs
            .Where(pair => _planner.DerivesFromDispatchProxy(pair.Proxy))
            .Select(pair => (pair.Interface, pair.Proxy, Plan: _planner.Plan(pair.Interface, pair.Proxy)))
            .ToArray();
        var needed = genericPairs.Where(pair => _planner.Plan(pair.Interface, pair.Proxy).Verdict == DispatchProxyVerdict.Valid)
            .Concat(typeCases.Where(pair => pair.Plan.Verdict == DispatchProxyVerdict.Valid)
                .Select(pair => (pair.Interface, pair.Proxy)))
            .Distinct().ToArray();
        if (needed.Any(pair => _generated.Constructor(pair.Interface, pair.Proxy) is null))
        {
            throw new DispatchProxyAssemblyRequired(Assembly(needed.Union(_generated.Pairs)));
        }

        // The cases a Type placeholder compares with: each pair's class, then each proxy type without a constructor.
        var constructed = typeCases.Where(pair => pair.Plan.Verdict == DispatchProxyVerdict.Valid)
            .Select(pair => (pair.Interface, pair.Proxy, Constructor: _generated.Constructor(pair.Interface, pair.Proxy)!))
            .ToImmutableArray();
        var withoutConstructor = typeCases.Where(pair => pair.Plan.Verdict == DispatchProxyVerdict.NoDefaultConstructor)
            .Select(pair => pair.Proxy).Distinct().OrderBy(type => type.CanonicalName, StringComparer.Ordinal)
            .ToImmutableArray();
        var key = string.Join(",", constructed.Select(pair => pair.Interface.CanonicalName + "|" + pair.Proxy.CanonicalName)) +
            ";" + string.Join(",", withoutConstructor.Select(type => type.CanonicalName)) + ";" + _generated.Version;

        var result = ImmutableDictionary.CreateBuilder<string, CilMethodBody>(StringComparer.Ordinal);
        foreach (var (method, source) in sources)
        {
            var name = method.Method.CanonicalName;
            if (_lowered.TryGetValue(name, out var previous) && ReferenceEquals(previous.Source, source) &&
                previous.Cases == key)
            {
                continue;
            }
            var next = new LoweredBody(source, Lower(source, constructed, withoutConstructor), key);
            _lowered[name] = next;
            result.Add(name, next.Body);
        }
        return result.ToImmutable();
    }

    // The assembly with a class for each pair, named in the order of their names.
    private byte[] Assembly(IEnumerable<(CliTypeIdentity Interface, CliTypeIdentity Proxy)> pairs)
    {
        var ordered = pairs.Distinct()
            .OrderBy(pair => pair.Interface.CanonicalName, StringComparer.Ordinal)
            .ThenBy(pair => pair.Proxy.CanonicalName, StringComparer.Ordinal)
            .ToArray();
        var classes = ordered.Select((pair, index) =>
            _planner.Plan(pair.Interface, pair.Proxy).Class! with { Name = "generatedProxy_" + (index + 1) });
        return DispatchProxyAssemblyWriter.Write([.. classes], _runtime);
    }

    private CilMethodBody Lower(CilMethodBody body,
        ImmutableArray<(CliTypeIdentity Interface, CliTypeIdentity Proxy, MethodInstanceModel Constructor)> constructed,
        ImmutableArray<CliTypeIdentity> withoutConstructor)
    {
        var replacements = ImmutableDictionary.CreateBuilder<int, AttributeCilFragment>();
        var nextLocal = body.Locals.Length;
        foreach (var instruction in body.Instructions)
        {
            if (_calls.Called(instruction) is not { } called)
            {
                continue;
            }
            AttributeCilFragment fragment;
            if (called.Definition.Key == _genericPlaceholder && Pair(called) is { } pair)
            {
                fragment = Generic(pair.Interface, pair.Proxy);
            }
            else if (called.Definition.Key == _typePlaceholder.Method)
            {
                fragment = ByType(constructed, withoutConstructor, nextLocal);
            }
            else
            {
                continue;
            }
            replacements.Add(instruction.Offset, fragment);
            nextLocal += fragment.LocalTypes.Length;
        }
        return _bodies.Rewrite(body, replacements.ToImmutable()) with { OptimizesAgain = true };
    }

    // interfaceType -> object: the pair's construction, or its failure. The argument is typeof(T), which the pair names.
    private AttributeCilFragment Generic(CliTypeIdentity interfaceType, CliTypeIdentity proxyType)
    {
        var fragment = new DispatchProxyFragmentBuilder();
        fragment.Emit(CilOperation.Pop, new CilOperand.None());
        var plan = _planner.Plan(interfaceType, proxyType);
        switch (plan.Verdict)
        {
            case DispatchProxyVerdict.Valid:
                fragment.Emit(CilOperation.NewObject, new CilOperand.MethodInstance(_generated.Constructor(interfaceType, proxyType)!));
                break;
            case DispatchProxyVerdict.NotWritable:
                fragment.LoadType(interfaceType);
                fragment.LoadType(proxyType);
                fragment.Emit(CilOperation.Call, new CilOperand.MethodInstance(_notCompiled));
                fragment.Emit(CilOperation.Throw, new CilOperand.None());
                break;
            default:
                fragment.Emit(CilOperation.LoadInt32, new CilOperand.ConstantI4(plan.Verdict switch
                {
                    DispatchProxyVerdict.NotInterface => 0,
                    DispatchProxyVerdict.SealedBase => 1,
                    DispatchProxyVerdict.AbstractBase => 2,
                    _ => 3,
                }));
                fragment.LoadType(plan.Verdict == DispatchProxyVerdict.NotInterface ? interfaceType : proxyType);
                fragment.Emit(CilOperation.Call, new CilOperand.MethodInstance(_invalidGeneric));
                fragment.Emit(CilOperation.Throw, new CilOperand.None());
                break;
        }
        return fragment.Build([]);
    }

    // interfaceType, proxyType -> object: each pair's class (both Types compared by reference, as RuntimeType objects
    // are unique), then each proxy type without a constructor (itself), else null.
    private AttributeCilFragment ByType(
        ImmutableArray<(CliTypeIdentity Interface, CliTypeIdentity Proxy, MethodInstanceModel Constructor)> constructed,
        ImmutableArray<CliTypeIdentity> withoutConstructor, int firstLocal)
    {
        var fragment = new DispatchProxyFragmentBuilder();
        var interfaceLocal = firstLocal;
        var proxyLocal = firstLocal + 1;
        fragment.Emit(CilOperation.StoreLocal, new CilOperand.Index(proxyLocal));
        fragment.Emit(CilOperation.StoreLocal, new CilOperand.Index(interfaceLocal));
        foreach (var (interfaceType, proxyType, constructor) in constructed)
        {
            var next = fragment.Case();
            fragment.Compare(interfaceLocal, interfaceType, next);
            fragment.Compare(proxyLocal, proxyType, next);
            fragment.Emit(CilOperation.NewObject, new CilOperand.MethodInstance(constructor));
            fragment.Exit(next);
        }
        foreach (var proxyType in withoutConstructor)
        {
            var next = fragment.Case();
            fragment.Compare(proxyLocal, proxyType, next);
            fragment.Emit(CilOperation.LoadLocal, new CilOperand.Index(proxyLocal));
            fragment.Exit(next);
        }
        fragment.Emit(CilOperation.LoadNull, new CilOperand.None());
        return fragment.Build(_typePlaceholder.ArgumentTypes);
    }

    private IEnumerable<(CliTypeIdentity Interface, CliTypeIdentity Proxy)> GenericPairs(CilMethodBody body)
    {
        foreach (var instruction in body.Instructions)
        {
            if (_calls.Called(instruction) is { } called && called.Definition.Key == _genericPlaceholder &&
                Pair(called) is { } pair)
            {
                yield return pair;
            }
        }
    }

    // A placeholder call's closed pair: none while its arguments are still a generic method's parameters. The
    // placeholder is CreateProxy<T, TProxy>, so its instantiation names two arguments.
    internal static (CliTypeIdentity Interface, CliTypeIdentity Proxy)? Pair(MethodInstanceModel called) =>
        called.MethodArguments.Any(argument => argument.ContainsGenericParameters)
            ? null
            : (called.MethodArguments[0], called.MethodArguments[1]);

    private bool Calls(CilMethodBody body) => body.Instructions.Any(instruction =>
        _calls.Called(instruction) is { } called &&
        (called.Definition.Key == _genericPlaceholder && Pair(called) is not null ||
            called.Definition.Key == _typePlaceholder.Method));

    private bool CallsTypePlaceholder(CilMethodBody body) => body.Instructions.Any(instruction =>
        _calls.Calls(instruction, _typePlaceholder.Method));

    private sealed record LoweredBody(CilMethodBody Source, CilMethodBody Body, string Cases);
}

// The Type placeholder, by its definition, and its arguments' types, which the fragment keeps in locals.
internal sealed record DispatchProxyTypePlaceholder(EntityKey Method, ImmutableArray<CliTypeIdentity> ArgumentTypes);

// The end of a compile whose program creates a proxy for a pair the loaded classes lack: the assembly to compile with.
internal sealed class DispatchProxyAssemblyRequired(byte[] image)
    : Exception("The program creates DispatchProxy instances: compiling again with their classes.")
{
    public byte[] Image { get; } = image;
}
