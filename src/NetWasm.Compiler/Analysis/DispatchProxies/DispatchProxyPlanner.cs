// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Metadata;

namespace NetWasm.Compiler.Analysis.DispatchProxies;

// Strategy: what DispatchProxy.Create does for one (interface, proxy base) pair, decided when the program is compiled:
// .NET's checks in its order (DispatchProxyGenerator.GenerateProxyType: the interface type must be an interface, the
// base neither sealed nor abstract, with a public parameterless constructor), then the class to write: the interface and
// its base interfaces, and of each the methods .NET's generator overrides, every virtual method that is not final (an
// abstract one or a default implementation; a sealed or private default method is final or not virtual, and is kept),
// static virtual members included.
internal sealed class DispatchProxyPlanner(
    ITypeDefinitionResolver typeDefinitions,
    IMethodRepository methods,
    IImplementedInterfaceResolver interfaces,
    IBaseTypeResolver baseTypes,
    CliTypeIdentity dispatchProxy,
    ImmutableDictionary<AssemblyIdentity, MetadataReader> readers)
{
    private readonly Dictionary<(CliTypeIdentity Interface, CliTypeIdentity Base), DispatchProxyPlan> _plans = [];

    public DispatchProxyPlan Plan(CliTypeIdentity interfaceType, CliTypeIdentity baseType)
    {
        lock (_plans)
        {
            if (!_plans.TryGetValue((interfaceType, baseType), out var plan))
            {
                plan = Decide(interfaceType, baseType);
                _plans.Add((interfaceType, baseType), plan);
            }
            return plan;
        }
    }

    // Whether a type is DispatchProxy or derives from it: Create(Type, Type) checks that before anything else.
    public bool DerivesFromDispatchProxy(CliTypeIdentity type)
    {
        if (!Named(type))
        {
            return false;
        }
        for (CliTypeIdentity? current = type; current is not null; current = baseTypes.Resolve(current))
        {
            if (current.Equals(dispatchProxy))
            {
                return true;
            }
        }
        return false;
    }

    // The interfaces a proxy for the interface implements: its base interfaces, then itself.
    public ImmutableArray<CliTypeIdentity> Interfaces(CliTypeIdentity interfaceType)
    {
        var all = new List<CliTypeIdentity>();
        var seen = new HashSet<CliTypeIdentity>();
        var pending = new Stack<CliTypeIdentity>();
        pending.Push(interfaceType);
        while (pending.TryPop(out var current))
        {
            foreach (var implemented in interfaces.GetInterfaces(current))
            {
                if (seen.Add(implemented))
                {
                    all.Add(implemented);
                    pending.Push(implemented);
                }
            }
        }
        all.Remove(interfaceType);
        all.Sort((left, right) => string.CompareOrdinal(left.CanonicalName, right.CanonicalName));
        all.Add(interfaceType);
        return [.. all];
    }

    private DispatchProxyPlan Decide(CliTypeIdentity interfaceType, CliTypeIdentity baseType)
    {
        if (!Named(interfaceType) || !typeDefinitions.ResolveTypeIdentity(interfaceType).IsInterface)
        {
            return new(DispatchProxyVerdict.NotInterface, null);
        }
        var baseDefinition = typeDefinitions.ResolveTypeIdentity(baseType);
        if (baseDefinition.IsSealed)
        {
            return new(DispatchProxyVerdict.SealedBase, null);
        }
        if (baseDefinition.IsAbstract)
        {
            return new(DispatchProxyVerdict.AbstractBase, null);
        }
        if (!baseDefinition.Methods.Select(methods.GetMethod).Any(method =>
                method is { Name: ".ctor", IsStatic: false, IsPublic: true } && method.Signature.ParameterTypes.IsEmpty))
        {
            return new(DispatchProxyVerdict.NoDefaultConstructor, null);
        }
        // An open generic interface: .NET's TypeBuilder refuses it (CoreLib throws as it does).
        if (interfaceType.ContainsGenericParameters || Open(interfaceType))
        {
            return new(DispatchProxyVerdict.NotWritable, null);
        }
        var implemented = Interfaces(interfaceType);
        var proxyMethods = ImmutableArray.CreateBuilder<DispatchProxyMethod>();
        foreach (var current in implemented)
        {
            var definition = typeDefinitions.ResolveTypeIdentity(current);
            foreach (var key in definition.Methods)
            {
                var method = methods.GetMethod(key);
                if (!method.IsVirtual || method.IsFinal)
                {
                    continue;
                }
                var declared = method.Signature;
                var closed = current.Shape == CliTypeShape.GenericInstantiation
                    ? declared.Substitute(current.TypeArguments)
                    : declared;
                if (!Writable(closed.ReturnSignatureType, isReturn: true) ||
                    closed.ParameterSignatureTypes.Any(parameter => !Writable(parameter, isReturn: false)))
                {
                    return new(DispatchProxyVerdict.NotWritable, null);
                }
                proxyMethods.Add(new(current, method.Name, declared, closed, method.GenericArity, method.IsStatic,
                    Parameters(key, closed)));
            }
        }
        return new(DispatchProxyVerdict.Valid, new("", baseType, implemented, proxyMethods.ToImmutable()));
    }

    private static bool Named(CliTypeIdentity type) =>
        type.Shape is CliTypeShape.Named or CliTypeShape.GenericInstantiation;

    private bool Open(CliTypeIdentity type) =>
        type.Shape == CliTypeShape.Named && typeDefinitions.ResolveTypeIdentity(type).GenericArity > 0;

    // Whether .NET's emitted method could move a value of the type through object: not a pointer, function pointer or
    // by-reference type inside another, nor a byref-like type (a Span), which no box holds. .NET's generator emits a
    // method that fails when it runs for those; NetWasm writes no class, and Create names the pair instead.
    private bool Writable(CliTypeIdentity type, bool isReturn)
    {
        if (type.Shape == CliTypeShape.ManagedByReference)
        {
            type = type.ElementType!;
        }
        if (isReturn && type.StackKind == CliValueKind.Void && type.Shape == CliTypeShape.Primitive)
        {
            return true;
        }
        return Plain(type);
    }

    // Never void: Writable takes a void return before it asks, and no parameter, array element or type argument is void.
    private bool Plain(CliTypeIdentity type)
    {
        return type.Shape switch
        {
            CliTypeShape.Primitive => type.CanonicalName != "primitive:typedref",
            CliTypeShape.Named => !typeDefinitions.ResolveTypeIdentity(type).IsByRefLike,
            CliTypeShape.GenericInstantiation => !typeDefinitions.ResolveTypeIdentity(type).IsByRefLike &&
                type.TypeArguments.All(Plain),
            CliTypeShape.SzArray or CliTypeShape.Array => Plain(type.ElementType!),
            CliTypeShape.GenericMethodParameter => true,
            _ => false,
        };
    }


    // How each parameter passes: by value; out (by reference, [Out] and not [In]), which .NET's method leaves null in
    // the array; or by reference (ref, in).
    private ImmutableArray<DispatchProxyParameter> Parameters(EntityKey method, MethodSignatureModel signature)
    {
        var count = signature.ParameterSignatureTypes.Length;
        var result = new DispatchProxyParameter[count];
        for (var index = 0; index < count; index++)
        {
            result[index] = signature.ParameterSignatureTypes[index].Shape == CliTypeShape.ManagedByReference
                ? DispatchProxyParameter.Reference
                : DispatchProxyParameter.Value;
        }
        if (readers.TryGetValue(method.Assembly, out var reader))
        {
            var definition = reader.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.Handle(method.MetadataToken));
            foreach (var handle in definition.GetParameters())
            {
                var parameter = reader.GetParameter(handle);
                var index = parameter.SequenceNumber - 1;
                if (index >= 0 && index < count && result[index] == DispatchProxyParameter.Reference &&
                    (parameter.Attributes & (ParameterAttributes.Out | ParameterAttributes.In)) == ParameterAttributes.Out)
                {
                    result[index] = DispatchProxyParameter.Out;
                }
            }
        }
        return [.. result];
    }
}

internal enum DispatchProxyVerdict
{
    Valid,
    NotInterface,
    SealedBase,
    AbstractBase,
    NoDefaultConstructor,
    // A pair NetWasm writes no class for (see DispatchProxyPlanner.Writable): Create throws PlatformNotSupportedException
    // naming it.
    NotWritable,
}

// The verdict for a pair, and for a valid one the class to write (its name is given when the assembly is written).
internal sealed record DispatchProxyPlan(DispatchProxyVerdict Verdict, DispatchProxyClass? Class);
