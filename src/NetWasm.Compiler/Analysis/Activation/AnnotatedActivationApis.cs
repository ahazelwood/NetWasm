// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using NetWasm.Compiler.Core;

namespace NetWasm.Compiler.Analysis.Activation;

// The placeholders Activator.CreateInstance(Type) reaches, ConstructAnnotated(Type) and CreateAnnotatedInstance(Type,
// bool), whose calls AnnotatedActivationReducer replaces with switches over the annotated types, and MarkedMembers' tables,
// which MarkedMemberTableReducer writes. Each call must reach its reducer as a call: a known-argument copy or an inlined
// body would run the placeholder's own body, which answers nothing, so the compiler treats them as calls it handles.
internal static class AnnotatedActivationApis
{
    internal static bool IsPlaceholder(MethodInstanceModel method) =>
        method.Definition is { Name: "ConstructAnnotated" or "CreateAnnotatedInstance", GenericArity: 0 } &&
            method.DeclaringType.FullName == "System.Activator" ||
        method.Definition is { Name: "Constructor" or "IsParamArray" or "Default" or "Value", GenericArity: 0 } &&
            method.DeclaringType.FullName == "System.Reflection.MarkedMembers" ||
        // DispatchProxy's, which DispatchProxyReducer replaces.
        method.Definition is { Name: "CreateProxy" } &&
            method.DeclaringType.FullName == "System.Reflection.DispatchProxyGenerator";

    // The method a call instruction calls, by definition, or none for any other instruction. A call's operand always
    // names a method, so the resolver always answers for one.
    internal static EntityKey? Called(ICalledMethodResolver calls, CilInstruction instruction) =>
        instruction.Operation == CilOperation.Call ? calls.Resolve(instruction)!.Definition.Key : null;
}
