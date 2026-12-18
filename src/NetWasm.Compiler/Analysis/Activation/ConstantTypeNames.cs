// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection.Metadata;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Metadata;

namespace NetWasm.Compiler.Analysis.Activation;

// Strategy: the type a constant type name names, as the trimmer resolves Type.GetType("...") and [DynamicDependency]'s
// names at build time: an assembly-qualified name in its assembly; a name without one in the calling assembly, then in
// CoreLib. Nested types (Outer+Inner), closed generics (List`1[[System.Int32, System.Private.CoreLib]]) and arrays (T[])
// resolve; a name no assembly of the program defines, or that does not parse, names nothing, as Type.GetType then
// returns null.
internal sealed class ConstantTypeNames(
    IEnumerable<TypeDefinitionModel> types,
    ITypeIdentityResolver identities,
    AssemblyIdentity coreLibrary)
{
    private readonly ImmutableDictionary<(string Assembly, string Name), TypeDefinitionModel> _types = Index(types);

    internal CliTypeIdentity? Resolve(string name, AssemblyIdentity caller)
    {
        ArgumentNullException.ThrowIfNull(name);
        return TypeName.TryParse(name.AsSpan(), out var parsed) ? Resolve(parsed, caller) : null;
    }

    private CliTypeIdentity? Resolve(TypeName name, AssemblyIdentity caller)
    {
        if (name.IsSZArray)
        {
            return Resolve(name.GetElementType(), caller) is { } element ? CliTypeIdentity.SzArray(element) : null;
        }
        if (name.IsArray)
        {
            return Resolve(name.GetElementType(), caller) is { } element
                ? CliTypeIdentity.Array(element, name.GetArrayRank())
                : null;
        }
        if (name.IsByRef || name.IsPointer)
        {
            // No constructor makes either.
            return null;
        }
        if (name.IsConstructedGenericType)
        {
            var definition = Resolve(name.GetGenericTypeDefinition(), caller);
            var arguments = name.GetGenericArguments().Select(argument => Resolve(argument, caller)).ToArray();
            return definition is null || arguments.Any(argument => argument is null)
                ? null
                : CliTypeIdentity.GenericInstantiation(definition, [.. arguments!]);
        }
        var assemblies = name.AssemblyName is { } assembly ? [assembly.Name] : new[] { caller.Name, coreLibrary.Name };
        foreach (var candidate in assemblies)
        {
            if (_types.TryGetValue((candidate, name.FullName), out var type))
            {
                return identities.GetTypeIdentity(type.Key);
            }
        }
        return null;
    }

    // Each definition by its assembly's simple name and its reflection name, which joins a nested type to its enclosing
    // ones with '+'.
    private static ImmutableDictionary<(string, string), TypeDefinitionModel> Index(IEnumerable<TypeDefinitionModel> types)
    {
        var all = types.ToArray();
        var byKey = all.GroupBy(type => type.Key).ToDictionary(group => group.Key, group => group.First());
        return all.GroupBy(type => (type.Key.Assembly.Name, ReflectionName(type)))
            .ToImmutableDictionary(group => group.Key, group => group.First());

        string ReflectionName(TypeDefinitionModel type) =>
            type.DeclaringType is { } outer && byKey.TryGetValue(outer, out var enclosing)
                ? ReflectionName(enclosing) + "+" + type.Name
                : type.FullName;
    }
}
