// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: MIT

using System.Runtime.CompilerServices;

namespace System.Reflection
{
    // NetWasm: the members .NET's trimming annotations mark, as tables the compiler writes. A program keeps no member it
    // does not name, so a member reached through a Type known only at run time is one the program passes to a
    // [DynamicallyAccessedMembers] parameter, field or return value that asks for that kind of member. The compiler
    // replaces each call to the placeholders below with comparisons of the argument with each marked type or member
    // (MarkedMemberTableReducer), so a program pays only for the tables it reaches, and only for the types and members
    // its annotations mark. Constructors are the one kind with a table so far.
    internal static class MarkedMembers
    {
        // Placeholder: the type's index-th constructor its marks keep (public ones for PublicConstructors, non-public
        // ones for NonPublicConstructors, the public parameterless one for PublicParameterlessConstructor), in
        // declaration order, or null past the last. A type no annotation marks for constructors gives the Type back,
        // never a constructor. Keeps a returning path, or the compiler would take the call to return nothing.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static object? Constructor(Type type, int index) => index < 0 ? null : type;

        // Placeholder: whether a marked member's last parameter is a params array ([ParamArray]).
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool IsParamArray(MethodBase method) => method is null;

        // A marked member's parameter's default value, as ParameterInfo.DefaultValue gives it: the constant,
        // Missing.Value for an [Optional] parameter without one, and DBNull.Value for any other parameter.
        internal static object? DefaultValue(MethodBase method, int index)
        {
            object? value = Default(method, index);
            return ReferenceEquals(value, method) ? DBNull.Value
                : ReferenceEquals(value, typeof(Missing)) ? Missing.Value
                : value;
        }

        // Placeholder: the parameter's constant, typeof(Missing) for [Optional] without one, or the method itself.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static object? Default(MethodBase method, int index) => index < 0 ? null : method;

        // Placeholder: a box of a value type a marked member takes, which no primitive is: an enum's holding bits as
        // its underlying integer, and any other struct's zero value. Any other Type gives the Type back.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static object? Value(Type type, long bits) => bits == long.MinValue ? null : type;
    }
}
