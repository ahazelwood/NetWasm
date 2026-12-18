// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// Copied in part from dotnet/runtime deae2e32bf0e018e09d64597b7c59b62b73bb3ce
// src/libraries/System.Reflection.DispatchProxy/src/System/Reflection/DispatchProxyGenerator.cs: its checks and their
// messages.
// NetWasm adaptations: .NET emits a proxy type the first time a pair is created. NetWasm's compiler writes one sealed
// class for each (interface, proxy base) pair the program creates a proxy for: it derives from the proxy base and
// implements the interface and its base interfaces, and each interface method boxes its arguments, calls Invoke with
// the interface method's MethodInfo, writes back by-reference arguments and unboxes the result, as .NET's emitted
// method does. The compiler replaces the calls to the two CreateProxy methods below: CreateProxy<T, TProxy>() with the
// pair's checks and construction, and CreateProxy(Type, Type) with a comparison against each pair the program passes to
// Create(Type, Type) as typeof constants or values the compiler follows. Their bodies here run only where the compiler
// wrote no class: a pair it cannot follow throws PlatformNotSupportedException naming both types.

using System.Runtime.CompilerServices;

namespace System.Reflection
{
    internal static class DispatchProxyGenerator
    {
        // The checks .NET's generator makes, by the code the compiler passes for a pair it does not write.
        internal const int NotInterface = 0;
        internal const int SealedBase = 1;
        internal const int AbstractBase = 2;
        internal const int NoDefaultConstructor = 3;

        // Placeholder: the compiler replaces each call with the proxy of the pair (T, TProxy), or with the check it fails.
        // Both placeholders keep a returning path, or the compiler would take a call to return nothing before it replaces
        // it, as Activator's placeholders do.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static object CreateProxy<T, TProxy>(Type interfaceType) =>
            interfaceType is null ? null! : throw NotCompiled(interfaceType, typeof(TProxy));

        // Placeholder: the compiler replaces each call with a comparison of the two types against each pair the program
        // passes to Create(Type, Type), constructing that pair's proxy; for a proxy type it follows that has no public
        // parameterless constructor, the proxy type itself; otherwise null.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static object? CreateProxy(Type interfaceType, Type proxyType) =>
            interfaceType is null ? null : throw NotCompiled(interfaceType, proxyType);

        // .NET's checks, in its order, then the class the compiler wrote.
        internal static object CreateProxyInstance(Type baseType, Type interfaceType, string interfaceParameter, string proxyParameter)
        {
            // The interface type must be an interface, not a class
            if (!interfaceType.IsInterface)
            {
                throw Invalid(NotInterface, interfaceType, interfaceParameter);
            }

            // The base type cannot be sealed because the proxy needs to subclass it.
            if (baseType.IsSealed)
            {
                throw Invalid(SealedBase, baseType, proxyParameter);
            }

            // The base type cannot be abstract
            if (baseType.IsAbstract)
            {
                throw Invalid(AbstractBase, baseType, proxyParameter);
            }

            object? proxy = CreateProxy(interfaceType, baseType);
            if (proxy is Type)
            {
                throw Invalid(NoDefaultConstructor, baseType, proxyParameter);
            }

            if (proxy is null)
            {
                // .NET's TypeBuilder refuses to implement an open generic interface, with this message.
                if (interfaceType.ContainsGenericParameters)
                {
                    throw new ArgumentException(SR.Arg_EmptyArray, "names");
                }

                throw NotCompiled(interfaceType, baseType);
            }

            return proxy;
        }

        // The check a pair fails, as .NET reports it. The compiler calls this for a CreateProxy<T, TProxy>() call whose
        // pair fails one, with T's parameter name for the interface check and TProxy's for the others.
        internal static Exception Invalid(int check, Type type, string parameter) => new ArgumentException(SR.Format(check switch
        {
            NotInterface => SR.InterfaceType_Must_Be_Interface,
            SealedBase => SR.BaseType_Cannot_Be_Sealed,
            AbstractBase => SR.BaseType_Cannot_Be_Abstract,
            _ => SR.BaseType_Must_Have_Default_Ctor,
        }, type.FullName), parameter);

        internal static Exception InvalidGeneric(int check, Type type) => Invalid(check, type, check == NotInterface ? "T" : "TProxy");

        // What a proxy's implementation of a static virtual interface member throws, as .NET's does. The classes the
        // compiler writes call it.
        internal static Exception StaticVirtual() => new NotSupportedException(SR.DispatchProxy_Method_Invocation_Cannot_Be_Static);

        // A pair the compiler wrote no class for. NetWasm's own message, like CoreLib's for an unmarked type, is the
        // same with System.Resources.UseSystemResourceKeys on (the SDK's Release default): it says what to change.
        internal static Exception NotCompiled(Type interfaceType, Type proxyType) =>
            new PlatformNotSupportedException("No DispatchProxy class was compiled for interface '" + interfaceType.FullName +
                "' and proxy type '" + proxyType.FullName + "'. NetWasm writes one for each pair the program passes to " +
                "DispatchProxy.Create<T, TProxy>(), or to DispatchProxy.Create(Type, Type) as types the compiler can follow " +
                "(typeof constants, and locals, fields and arrays holding them).");
    }
}
