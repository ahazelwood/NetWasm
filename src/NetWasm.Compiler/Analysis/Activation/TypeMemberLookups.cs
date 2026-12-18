// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using NetWasm.Compiler.Core;

namespace NetWasm.Compiler.Analysis.Activation;

// Strategy: the members a call to one of System.Type's member lookups asks of its receiver, as the trimmer's intrinsics
// read it (ILLink's GetDynamicallyAccessedMemberTypesFromBindingFlagsFor*): the lookup's kind of member, public where
// its BindingFlags include Public and non-public where they include NonPublic. Flags the call does not pass are the
// lookup's default (Public | Instance | Static, and Public | Instance for constructors); flags that are not a constant
// ask for both. GetMember and GetMembers ask for every kind; GetInterfaces for the interfaces; TypeInitializer, whose
// getter .NET annotates for public and non-public constructors, for both. A name, constant or not,
// does not narrow the members: a constant typeof(X) lookup by a constant name is answered without a table where the
// compiler answers it at the call (#358).
internal static class TypeMemberLookups
{
    private const int PublicFlag = 0x10;
    private const int NonPublicFlag = 0x20;
    private const int DefaultLookup = 0x04 | 0x08 | PublicFlag;

    // The mask for a call to the method, given the stack before the call; null when the method is not a lookup.
    public static Func<ImmutableArray<TypeSetValue>, int>? Members(MethodInstanceModel method)
    {
        if (method.Definition.IsStatic || method.DeclaringType.FullName != "System.Type" ||
            !Kinds.TryGetValue(method.Definition.Name, out var kind))
        {
            return null;
        }
        var (publicBits, nonPublicBits) = kind;
        var parameters = method.Signature.ParameterSignatureTypes;
        var flags = -1;
        for (var index = 0; index < parameters.Length; index++)
        {
            if (parameters[index].FullName == "System.Reflection.BindingFlags")
            {
                flags = index;
            }
        }
        var count = parameters.Length;
        var defaults = method.Definition.Name switch
        {
            "GetConstructors" or "GetConstructor" => PublicFlag | 0x04,
            "get_TypeInitializer" => PublicFlag | NonPublicFlag | 0x08,
            _ => DefaultLookup,
        };
        if (publicBits == MemberMask.Interfaces)
        {
            return _ => MemberMask.Interfaces;
        }
        return stack =>
        {
            var value = flags < 0 ? defaults
                : stack[stack.Length - (count - flags)] is { Kind: TypeSetKind.Int32 } constant ? constant.Value
                : PublicFlag | NonPublicFlag;
            return ((value & PublicFlag) != 0 ? publicBits : 0) | ((value & NonPublicFlag) != 0 ? nonPublicBits : 0);
        };
    }

    // Each lookup's kind of member, as its public and non-public bits. CoreLib marks every public overload of these
    // NoInlining, so a program's call stays the call it wrote at every optimization level
    // (MarkedMemberLookupOverloadCompilationTests); only those overloads call GetMethodImpl, GetConstructorImpl and
    // GetPropertyImpl, so those need no entry.
    private static readonly Dictionary<string, (int Public, int NonPublic)> Kinds = new(StringComparer.Ordinal)
    {
        ["GetMethods"] = (MemberMask.PublicMethods, MemberMask.NonPublicMethods),
        ["GetMethod"] = (MemberMask.PublicMethods, MemberMask.NonPublicMethods),
        ["GetConstructors"] = (MemberMask.PublicConstructors, MemberMask.NonPublicConstructors),
        ["GetConstructor"] = (MemberMask.PublicConstructors, MemberMask.NonPublicConstructors),
        ["get_TypeInitializer"] = (MemberMask.PublicConstructors, MemberMask.NonPublicConstructors),
        ["GetFields"] = (MemberMask.PublicFields, MemberMask.NonPublicFields),
        ["GetField"] = (MemberMask.PublicFields, MemberMask.NonPublicFields),
        ["GetProperties"] = (MemberMask.PublicProperties, MemberMask.NonPublicProperties),
        ["GetProperty"] = (MemberMask.PublicProperties, MemberMask.NonPublicProperties),
        ["GetEvents"] = (MemberMask.PublicEvents, MemberMask.NonPublicEvents),
        ["GetEvent"] = (MemberMask.PublicEvents, MemberMask.NonPublicEvents),
        ["GetNestedTypes"] = (MemberMask.PublicNestedTypes, MemberMask.NonPublicNestedTypes),
        ["GetNestedType"] = (MemberMask.PublicNestedTypes, MemberMask.NonPublicNestedTypes),
        ["GetMembers"] = (AllPublic, AllNonPublic),
        ["GetMember"] = (AllPublic, AllNonPublic),
        ["GetInterfaces"] = (MemberMask.Interfaces, 0),
        ["GetInterface"] = (MemberMask.Interfaces, 0),
    };

    private const int AllPublic = MemberMask.PublicMethods | MemberMask.PublicConstructors | MemberMask.PublicFields |
        MemberMask.PublicProperties | MemberMask.PublicEvents | MemberMask.PublicNestedTypes;

    private const int AllNonPublic = MemberMask.NonPublicMethods | MemberMask.NonPublicConstructors |
        MemberMask.NonPublicFields | MemberMask.NonPublicProperties | MemberMask.NonPublicEvents |
        MemberMask.NonPublicNestedTypes;
}
