// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using NetWasm.Compiler.Core;

namespace NetWasm.Compiler.Analysis.DispatchProxies;

// The calls the DispatchProxy lowering looks for: a call instruction's method, and whether it is a given method.
internal static class DispatchProxyCalls
{
    // The method a call names; nothing for another instruction, or for a call whose operand names no method.
    public static MethodInstanceModel? Called(this ICalledMethodResolver calls, CilInstruction instruction) =>
        instruction.Operation == CilOperation.Call ? calls.Resolve(instruction) : null;

    public static bool Calls(this ICalledMethodResolver calls, CilInstruction instruction, EntityKey method) =>
        calls.Called(instruction)?.Definition.Key == method;
}
