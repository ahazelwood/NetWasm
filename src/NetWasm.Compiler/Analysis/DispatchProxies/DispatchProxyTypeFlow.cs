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
    // A callee's IL as written, which the walk summarizes where a Type comes back from a helper.
    private readonly IOriginalBodyReader _originals;
    private readonly EntityKey _create;

    public DispatchProxyTypeFlow(ICalledMethodResolver calls, ITypeOperandResolver typeOperands, ConstantTypeNames names,
        IOriginalBodyReader originals, EntityKey create)
    {
        _calls = calls ?? throw new ArgumentNullException(nameof(calls));
        _typeOperands = typeOperands ?? throw new ArgumentNullException(nameof(typeOperands));
        _names = names ?? throw new ArgumentNullException(nameof(names));
        _originals = originals ?? throw new ArgumentNullException(nameof(originals));
        _create = create;
    }

    // Each body's pairs, while the program carries the same body.
    private readonly ConcurrentDictionary<string, (CilMethodBody Body, int Fields,
        ImmutableArray<(CliTypeIdentity Interface, CliTypeIdentity Proxy)> Pairs)> _found = new(StringComparer.Ordinal);

    private readonly StaticTypeFields _fields = new();

    // Every pair any round found: a call an optimization later removes was still written, so the set only grows.
    private readonly HashSet<(CliTypeIdentity Interface, CliTypeIdentity Proxy)> _pairs = [];

    internal ImmutableArray<(CliTypeIdentity Interface, CliTypeIdentity Proxy)> Find(IReadOnlyList<ManagedMethodBody> methods)
    {
        ArgumentNullException.ThrowIfNull(methods);
        lock (_pairs)
        {
            var flow = new TypeSetFlow(_calls, _typeOperands, _fields, _names, _originals.Read);
            int version;
            do
            {
                version = _fields.Version;
                foreach (var method in methods.Where(method => StoresTypes(method.Body)))
                {
                    foreach (var (field, value) in flow.StaticStores(method.ControlFlow))
                    {
                        _fields.Store(field, value);
                    }
                }
            }
            while (version != _fields.Version);
            foreach (var method in methods)
            {
                if (!Calls(method.Body))
                {
                    continue;
                }
                var name = method.Method.CanonicalName;
                if (!_found.TryGetValue(name, out var found) || !ReferenceEquals(found.Body, method.Body) ||
                    found.Fields != _fields.Version)
                {
                    found = (method.Body, _fields.Version, Read(flow, method.ControlFlow));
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
