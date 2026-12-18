// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Core.Types;

namespace NetWasm.Compiler.Analysis;

// A nullable result travels as its underlying value's box, or null. The underlying value is boxed as a scalar of a
// preserved kind, or as a named struct (or an instantiation of one) that is not by-reference-like.
internal sealed class NullableMemberResultClassifier(
    INullableTypeResolver nullableTypes,
    ITypeDefinitionResolver typeDefinitions) : INullableMemberResultClassifier
{
    private readonly INullableTypeResolver _nullableTypes = nullableTypes ??
        throw new ArgumentNullException(nameof(nullableTypes));
    private readonly ITypeDefinitionResolver _typeDefinitions = typeDefinitions ??
        throw new ArgumentNullException(nameof(typeDefinitions));

    public NullableMemberResult Classify(CliTypeIdentity type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (type.StackKind != CliValueKind.ValueType || type.ContainsGenericParameters ||
            _nullableTypes.Resolve(type) is not { } underlying)
        {
            return NullableMemberResult.Unsupported;
        }
        if (underlying.StackKind is CliValueKind.I4 or CliValueKind.I8 or CliValueKind.F4 or CliValueKind.F8)
        {
            return NullableMemberResult.Scalar;
        }
        return underlying.StackKind == CliValueKind.ValueType && NamesDefinition(underlying) &&
            !_typeDefinitions.ResolveTypeIdentity(underlying).IsByRefLike
                ? NullableMemberResult.Struct
                : NullableMemberResult.Unsupported;
    }

    // A named struct, or a closed instantiation of one; a closed nullable's argument is never open.
    private static bool NamesDefinition(CliTypeIdentity type) =>
        (type.Shape == CliTypeShape.GenericInstantiation ? type.ElementType! : type).Shape == CliTypeShape.Named;
}
