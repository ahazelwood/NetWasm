// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Collections.Immutable;
using System.Linq;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Metadata;

namespace NetWasm.Compiler.Analysis.Activation;

// Strategy: the constructors a marked type's annotations keep, in declaration order, as GetConstructors lists them:
// every public instance constructor for PublicConstructors, the public parameterless one alone for
// PublicParameterlessConstructor, every non-public instance constructor for NonPublicConstructors, and each one a
// [DynamicDependency] names. Each comes closed
// over the type's arguments, with what .NET's binder reads of its parameters (a params array, default values). A type
// with no constructors to bind has none: an interface, a string or an array (their constructors are the runtime's, which
// NetWasm does not run through a Type), a delegate, or a type no constructor makes (a pointer, a by-reference, an open
// generic).
internal sealed class MarkedConstructorTable(
    ITypeDefinitionResolver typeDefinitions,
    IMethodRepository methods,
    IMethodInstanceResolver methodInstances,
    ISymbolFormatter symbols,
    IDelegateTypeRecognizer delegates,
    IParameterFactsReader parameters)
{
    // Whether a marked type has a table at all: an open type (a generic type definition named on its own, as typeof(Box<>)
    // names it, or a pointer, by-reference or function pointer type) has none, so it is not annotated and throws
    // PlatformNotSupportedException, as CreateInstance(Type) does for it.
    internal bool Tabled(CliTypeIdentity type) =>
        type.Shape is CliTypeShape.Primitive or CliTypeShape.Named or CliTypeShape.GenericInstantiation or
            CliTypeShape.SzArray or CliTypeShape.Array &&
        !type.ContainsGenericParameters &&
        !(type.Shape == CliTypeShape.Named && typeDefinitions.ResolveTypeIdentity(type).GenericArity > 0);

    internal ImmutableArray<MarkedConstructor> Constructors(MarkedType marked)
    {
        var type = marked.Type;
        if (!Tabled(type) || type.Shape is CliTypeShape.SzArray or CliTypeShape.Array ||
            type.CanonicalName == "primitive:string" || delegates.Recognize(type))
        {
            return [];
        }
        var definition = typeDefinitions.ResolveTypeIdentity(type);
        if (definition.IsInterface)
        {
            return [];
        }
        return [.. definition.Methods
            .Select(methods.GetMethod)
            .Where(method => method is { Name: ".ctor", IsStatic: false } && Keeps(marked, method))
            .Select(method => (Method: method, Facts: parameters.Read(method.Key)))
            .Select(read => new MarkedConstructor(Instance(read.Method, type), read.Facts.IsParamArray,
                read.Facts.Defaults))];
    }

    // A marked method's binding facts, as a constructor's: whether its last parameter is a params array, and its
    // parameters' defaults. The member lookups' default binder reads them for methods as CreateInstance does for
    // constructors.
    internal MarkedConstructor Facts(MethodInstanceModel method)
    {
        var facts = parameters.Read(method.Definition.Key);
        return new(method, facts.IsParamArray, facts.Defaults);
    }

    private static bool Keeps(MarkedType marked, MethodDefinitionModel constructor) =>
        marked.Named.Contains(constructor.Key) || (constructor.IsPublic
        ? marked.AllPublic ||
            (marked.Members & MarkedType.PublicParameterlessConstructor) != 0 &&
            constructor.Signature.ParameterTypes.IsEmpty
        : marked.NonPublic);

    private MethodInstanceModel Instance(MethodDefinitionModel constructor, CliTypeIdentity type) =>
        methodInstances.ResolveMethodInstance(constructor.Key.Assembly, constructor.Key.MetadataToken,
            symbols.Format(constructor), 0,
            new CliGenericContext(type.Shape == CliTypeShape.GenericInstantiation ? type.TypeArguments : [], []));
}

// A constructor in a marked type's table, and its parameters' binding facts.
internal sealed record MarkedConstructor(MethodInstanceModel Method, bool ParamArray,
    ImmutableArray<ParameterDefault> Defaults)
{
    public bool HasDefaults => Defaults.Any(value => value.Kind != ParameterDefaultKind.None);
}
