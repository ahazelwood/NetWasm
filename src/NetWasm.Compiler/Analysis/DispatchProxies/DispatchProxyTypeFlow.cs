// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using NetWasm.Compiler.Analysis.Activation;
using NetWasm.Compiler.ControlFlow;
using NetWasm.Compiler.Core;

namespace NetWasm.Compiler.Analysis.DispatchProxies;

// The (interface, proxy type) pairs a program passes to DispatchProxy.Create(Type, Type), read with the
// type sets of TypeSetFlow: each call's two arguments as the sets of Types that reach them (typeof constants, both arms
// of a conditional, locals, static Type fields, arrays of typeofs, Type.GetType of a constant name), and every pairing
// of the two. An argument the walk cannot follow adds nothing: Create throws PlatformNotSupportedException for a pair no
// call names.
internal sealed class DispatchProxyTypeFlow
{
    private readonly ICalledMethodResolver _calls;
    private readonly ITypeOperandResolver _typeOperands;
    private readonly ConstantTypeNames _names;
    // The IL as written of each method a reached body holds, which the walk reads, and of each callee it summarizes.
    private readonly IOriginalBodyReader _originals;
    private readonly IAsWrittenMethodFinder _written;
    private readonly EntityKey _create;

    public DispatchProxyTypeFlow(ICalledMethodResolver calls, ITypeOperandResolver typeOperands, ConstantTypeNames names,
        IOriginalBodyReader originals, IAsWrittenMethodFinder written, EntityKey create)
    {
        _calls = calls ?? throw new ArgumentNullException(nameof(calls));
        _typeOperands = typeOperands ?? throw new ArgumentNullException(nameof(typeOperands));
        _names = names ?? throw new ArgumentNullException(nameof(names));
        _originals = originals ?? throw new ArgumentNullException(nameof(originals));
        _written = written ?? throw new ArgumentNullException(nameof(written));
        _create = create;
    }

    // Each body's pairs, while the program carries the same body.
    // Each method's pairs as written, while the static fields hold what they held: its IL never changes.
    private readonly ConcurrentDictionary<string, (int Fields,
        ImmutableArray<(CliTypeIdentity Interface, CliTypeIdentity Proxy)> Pairs)> _found = new(StringComparer.Ordinal);

    private readonly StaticTypeFields _fields = new();

    // Every pair any round found: a call an optimization later removes was still written, so the set only grows.
    private readonly HashSet<(CliTypeIdentity Interface, CliTypeIdentity Proxy)> _pairs = [];

    // The pairs read from the IL as written of the reached methods and the methods their bodies copied in, as the
    // activation analyses read it (IOriginalBodyReader): a Create call an inliner copied into a caller, or a Type a
    // constant argument reduction specialized, is read where it was written, so every optimization level finds the
    // same pairs.
    internal ImmutableArray<(CliTypeIdentity Interface, CliTypeIdentity Proxy)> Find(IReadOnlyList<ManagedMethodBody> methods)
    {
        ArgumentNullException.ThrowIfNull(methods);
        lock (_pairs)
        {
            var bodies = methods.SelectMany(_written.Find)
                .DistinctBy(method => method.CanonicalName, StringComparer.Ordinal)
                .Select(method => (Method: method, Body: _originals.Read(method)))
                .Where(method => method.Body is not null)
                .Select(method => (method.Method, Body: method.Body!))
                .ToArray();
            var flow = new TypeSetFlow(_calls, _typeOperands, _fields, _names, _originals.Read);
            int version;
            do
            {
                version = _fields.Version;
                foreach (var (_, body) in bodies.Where(method => StoresTypes(method.Body.Graph.MethodBody)))
                {
                    foreach (var (field, value) in flow.StaticStores(body))
                    {
                        _fields.Store(field, value);
                    }
                }
            }
            while (version != _fields.Version);
            foreach (var (method, body) in bodies)
            {
                if (!Calls(body.Graph.MethodBody))
                {
                    continue;
                }
                var name = method.CanonicalName;
                if (!_found.TryGetValue(name, out var found) || found.Fields != _fields.Version)
                {
                    found = (_fields.Version, Read(flow, body));
                    _found[name] = found;
                }
                _pairs.UnionWith(found.Pairs);
            }
            return Sorted();
        }
    }

    private ImmutableArray<(CliTypeIdentity Interface, CliTypeIdentity Proxy)> Sorted() =>
        [.. _pairs.OrderBy(pair => pair.Interface.CanonicalName, StringComparer.Ordinal)
            .ThenBy(pair => pair.Proxy.CanonicalName, StringComparer.Ordinal)];

    private bool Calls(CilMethodBody body) => body.Instructions.Any(instruction =>
        _calls.Calls(instruction, _create));

    private static bool StoresTypes(CilMethodBody body) =>
        body.Instructions.Any(instruction => instruction.Operation == CilOperation.StoreStaticField) &&
        body.Instructions.Any(instruction => instruction.Operation is CilOperation.LoadTypeToken or
            CilOperation.LoadStaticField or CilOperation.LoadString);

    private ImmutableArray<(CliTypeIdentity, CliTypeIdentity)> Read(TypeSetFlow flow, ValidatedControlFlowGraph controlFlow)
    {
        var body = controlFlow.Graph.MethodBody;
        var values = flow.Analyze(controlFlow);
        var found = ImmutableArray.CreateBuilder<(CliTypeIdentity, CliTypeIdentity)>();
        foreach (var instruction in body.Instructions)
        {
            if (!_calls.Calls(instruction, _create) ||
                !values.TryGetValue(instruction.Offset, out var stack) ||
                stack[^2] is not { Kind: TypeSetKind.Types } interfaces || stack[^1] is not { Kind: TypeSetKind.Types } proxies)
            {
                continue;
            }
            foreach (var interfaceType in interfaces.Types)
            {
                foreach (var proxyType in proxies.Types)
                {
                    found.Add((interfaceType, proxyType));
                }
            }
        }
        return found.ToImmutable();
    }
}
