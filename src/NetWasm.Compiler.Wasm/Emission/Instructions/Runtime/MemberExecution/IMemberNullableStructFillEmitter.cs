// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using NetWasm.Compiler.Core;
using NetWasm.Compiler.Wasm.Encoding;

namespace NetWasm.Compiler.Wasm.Emission.Instructions.Runtime.MemberExecution;

internal interface IMemberNullableStructFillEmitter
{
    // The nullable whose address is on the stack becomes the call's result: its struct is copied into the box the
    // result local already holds, or, without a value, the result is null.
    void Fill(RuntimeIntrinsicEmissionRequest request, IWasmInstructionWriter code, CliTypeIdentity underlying);
}
