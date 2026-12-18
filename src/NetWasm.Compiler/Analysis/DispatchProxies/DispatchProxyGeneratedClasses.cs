// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Metadata;

namespace NetWasm.Compiler.Analysis.DispatchProxies;

// Repository: the classes of the loaded generated assembly, each found by its pair. A class is the pair's when it derives
// from the pair's proxy base and implements exactly the interfaces a proxy for the pair's interface implements (the
// interface and its base interfaces): two interfaces' sets are equal only when the interfaces are, so the match is
// unique without the assembly naming its pairs. A compile without the assembly has no classes.
internal sealed class DispatchProxyGeneratedClasses
{
    private readonly Dictionary<string, MethodInstanceModel> _constructors = new(StringComparer.Ordinal);
    private readonly DispatchProxyPlanner _planner;

    public DispatchProxyGeneratedClasses(IEnumerable<TypeDefinitionModel> classes, DispatchProxyPlanner planner,
        ITypeIdentityResolver identities, IBaseTypeResolver baseTypes, IImplementedInterfaceResolver interfaces,
        IMethodRepository methods, IMethodInstanceResolver instances)
    {
        _planner = planner;
        var pairs = ImmutableArray.CreateBuilder<(CliTypeIdentity, CliTypeIdentity)>();
        var version = new List<string>();
        foreach (var definition in classes)
        {
            var identity = identities.GetTypeIdentity(definition.Key);
            if (baseTypes.Resolve(identity) is not { } baseType)
            {
                continue;
            }
            var implemented = interfaces.GetInterfaces(identity);
            // The pair's interface is the one whose own set is the class's.
            var interfaceType = implemented.FirstOrDefault(candidate =>
                Key(baseType, planner.Interfaces(candidate)) == Key(baseType, implemented));
            var constructor = definition.Methods.Select(methods.GetMethod).FirstOrDefault(method => method.Name == ".ctor");
            if (interfaceType is null || constructor is null)
            {
                continue;
            }
            _constructors[Key(baseType, implemented)] = instances.ResolveMethodInstance(constructor.Key.Assembly,
                constructor.Key.MetadataToken, constructor.Name, 0);
            pairs.Add((interfaceType, baseType));
            version.Add(definition.Name);
        }
        Pairs = pairs.ToImmutable();
        Version = string.Join(",", version);
    }

    // The pairs the loaded classes are for.
    public ImmutableArray<(CliTypeIdentity Interface, CliTypeIdentity Proxy)> Pairs { get; }

    // Names the loaded classes, for a lowering's memo.
    public string Version { get; }

    // The constructor of the pair's class, or null when the loaded assembly has none.
    internal MethodInstanceModel? Constructor(CliTypeIdentity interfaceType, CliTypeIdentity proxyType) =>
        _constructors.GetValueOrDefault(Key(proxyType, _planner.Interfaces(interfaceType)));

    private static string Key(CliTypeIdentity baseType, IEnumerable<CliTypeIdentity> interfaces) =>
        baseType.CanonicalName + "|" + string.Join(",", interfaces.Select(type => type.CanonicalName)
            .Order(StringComparer.Ordinal));
}
