// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Wasm.Emission.Instructions.Memory;
using NetWasm.Compiler.Wasm.Emission.Planning;
using NetWasm.Compiler.Wasm.Emission.Support;
using NetWasm.Compiler.Wasm.Encoding;

namespace NetWasm.Compiler.Wasm.Emission.Instructions.Runtime.MemberExecution;

// A method's nullable struct comes back through the member result scratch, which the collector does not scan, so its
// box is allocated and rooted before the call. Nothing allocates between the callee's return and the copy here, so the
// references the struct holds are never only in the scratch while the collector can run. The box may have become old
// during the call, so the copy is recorded as a store of the struct into it.
internal sealed class MemberNullableStructFillEmitter(
    ITargetLayout layouts,
    IValueLayoutProvider values,
    IBoxPayloadAddressEmitter payloads,
    IAddressInstructionEmitter addresses,
    IReferenceWriteBarrierEmitter writeBarrier) : IMemberNullableStructFillEmitter
{
    private static readonly CliTypeIdentity BooleanType = CliTypeIdentity.Primitive("bool", CliValueKind.I4);

    private readonly ITargetLayout _layouts = layouts ?? throw new ArgumentNullException(nameof(layouts));
    private readonly IValueLayoutProvider _values = values ?? throw new ArgumentNullException(nameof(values));
    private readonly IBoxPayloadAddressEmitter _payloads = payloads ??
        throw new ArgumentNullException(nameof(payloads));
    private readonly IAddressInstructionEmitter _addresses = addresses ??
        throw new ArgumentNullException(nameof(addresses));
    private readonly IReferenceWriteBarrierEmitter _writeBarrier = writeBarrier ??
        throw new ArgumentNullException(nameof(writeBarrier));

    public void Fill(RuntimeIntrinsicEmissionRequest request, IWasmInstructionWriter code, CliTypeIdentity underlying)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(code);
        ArgumentNullException.ThrowIfNull(underlying);
        var layout = _values.GetValueLayout(underlying);
        int source = request.Instruction.Context.ObjectTemporary;
        int result = request.Local(0, CliValueKind.ManagedReference);
        code.Write(WasmInstruction.WithOperand(WasmOpcodes.LocalSet, WasmInstructionOperand.Unsigned((uint)source)));
        code.Write(WasmInstruction.WithOperand(WasmOpcodes.LocalGet, WasmInstructionOperand.Unsigned((uint)source)));
        ManagedMemoryEmitter.EmitLoadByType(code, _layouts.Target, 0, BooleanType, sizeof(byte));
        code.Write(WasmInstruction.WithOperand(WasmOpcodes.If,
            WasmInstructionOperand.BlockType(WasmOpcodes.EmptyBlockType)));
        _payloads.Emit(code, result, underlying);
        code.Write(WasmInstruction.WithOperand(WasmOpcodes.LocalGet, WasmInstructionOperand.Unsigned((uint)source)));
        // Nullable<T> holds its flag first, then the value at the value's alignment.
        _addresses.Emit(code, layout.Alignment);
        _addresses.Emit(code, AddressOperation.Add);
        SmallBlockEmitter.EmitKnownSizeCopy(code, request.Instruction.Context, layout.Size,
            SmallBlockEmitter.WidestChunk(layout), writer => _addresses.Emit(writer, layout.Size));
        _writeBarrier.Emit(request.Instruction, code, result, underlying);
        code.Write(WasmInstruction.NoOperand(WasmOpcodes.Else));
        _addresses.Emit(code, 0);
        code.Write(WasmInstruction.WithOperand(WasmOpcodes.LocalSet, WasmInstructionOperand.Unsigned((uint)result)));
        code.Write(WasmInstruction.NoOperand(WasmOpcodes.End));
    }
}
