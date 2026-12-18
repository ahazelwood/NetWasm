// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Linq;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Metadata;

namespace NetWasm.Compiler.Analysis;

// How .NET's Activator constructs a closed type through its parameterless constructor: a value type is constructed, or
// takes its zero value when it declares no parameterless constructor (Nullable<T> among them, which boxes to null); a
// concrete class with a public parameterless constructor is constructed; a non-public one is reported as such; string,
// arrays, pointers, open generic type definitions, interfaces, abstract classes and classes without a parameterless
// constructor are not constructed.
// The constructor comes back as the instance to call, closed over the type's arguments.
internal sealed class ActivatorConstructionClassifier(
    ITypeDefinitionResolver typeDefinitions,
    IMethodRepository methods,
    IMethodInstanceResolver methodInstances,
    ISymbolFormatter symbols)
{
    internal (ActivatorConstruction Kind, MethodInstanceModel? Constructor) Classify(CliTypeIdentity createdType)
    {
        if (createdType.Shape is not (CliTypeShape.Primitive or CliTypeShape.Named or
                CliTypeShape.GenericInstantiation) ||
            createdType.CanonicalName == "primitive:string")
        {
            return (ActivatorConstruction.None, null);
        }
        var definition = typeDefinitions.ResolveTypeIdentity(createdType);
        if (IsOpenDefinition(createdType) ||
            !createdType.IsValueType && (definition.IsInterface || definition.IsAbstract))
        {
            return (ActivatorConstruction.None, null);
        }
        var constructor = definition.Methods
            .Select(methods.GetMethod)
            .SingleOrDefault(candidate =>
                candidate.Name == ".ctor" &&
                !candidate.IsStatic &&
                candidate.Signature.ParameterTypes.IsEmpty);
        return constructor switch
        {
            null when createdType.IsValueType => (ActivatorConstruction.ZeroValue, null),
            null => (ActivatorConstruction.None, null),
            { IsPublic: true } => (ActivatorConstruction.Constructor, Instance(constructor, createdType)),
            _ => (ActivatorConstruction.NonPublicConstructor, Instance(constructor, createdType)),
        };
    }

    // A generic type definition named on its own, as typeof(Box<>) names it: open, so no constructor makes it.
    internal bool IsOpenDefinition(CliTypeIdentity type) =>
        type.Shape == CliTypeShape.Named && typeDefinitions.ResolveTypeIdentity(type).GenericArity > 0;

    private MethodInstanceModel Instance(MethodDefinitionModel constructor, CliTypeIdentity createdType) =>
        methodInstances.ResolveMethodInstance(
            constructor.Key.Assembly,
            constructor.Key.MetadataToken,
            symbols.Format(constructor),
            0,
            new CliGenericContext(createdType.Shape == CliTypeShape.GenericInstantiation ? createdType.TypeArguments : [],
                []));
}

internal enum ActivatorConstruction
{
    None,
    ZeroValue,
    Constructor,
    NonPublicConstructor,
}
