// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using NetWasm.Compiler.Core;
using NetWasm.Compiler.Wasm.Emission;
using NetWasm.Compiler.Wasm.Emission.Instructions;
using NetWasm.Compiler.Wasm.Emission.Instructions.Memory;
using NetWasm.Compiler.Wasm.Emission.Instructions.Runtime;
using NetWasm.Compiler.Wasm.Emission.Instructions.Runtime.MemberExecution;
using NetWasm.Compiler.Wasm.Emission.Support;
using NetWasm.Compiler.Wasm.Encoding;
using static NetWasm.Compiler.Wasm.Tests.ExpressionIntrinsicEmissionFixture;

namespace NetWasm.Compiler.Wasm.Tests;

// A method's nullable struct, which the callee left in the member result scratch, is copied into the box allocated
// before the call when it has a value, and the store is recorded; without one, the result is null. Nothing allocates
// in between, so the struct's references are never only in the scratch while the collector can run.
public sealed class MemberNullableStructFillEmitterTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AValueIsCopiedIntoThePreallocatedBoxAndRecordedElseTheResultIsNull(bool memory64)
    {
        var fixture = new ExpressionIntrinsicEmissionFixture(memory64);
        var request = fixture.Request(RuntimeIntrinsic.MemberExecuteMethod);
        var underlying = Type("Inner", valueType: true);
        var barrier = new RecordingBarrier();
        var source = request.Instruction.Context.ObjectTemporary;
        var result = request.Local(0, CliValueKind.ManagedReference);

        Emitter(fixture, barrier).Fill(request, fixture.Writer, underlying);

        var code = fixture.Code;
        Assert.Equal(Local(WasmOpcodes.LocalSet, source), code[0]);
        Assert.Equal(Local(WasmOpcodes.LocalGet, source), code[1]);
        Assert.Equal(WasmOpcodes.I32Load8Unsigned, code[2].Opcode);
        Assert.Equal(WasmOpcodes.If, code[3].Opcode);
        var otherwise = code.IndexOf(WasmInstruction.NoOperand(WasmOpcodes.Else));
        var then = code[4..otherwise];
        // The box's payload, then the value after the flag at its alignment (4 for the fixture's structs).
        Assert.Contains(Local(WasmOpcodes.LocalGet, result), then);
        var sourceRead = then.IndexOf(Local(WasmOpcodes.LocalGet, source));
        Assert.True(AddressConstantEquals(then[sourceRead + 1], fixture.Target, 4));
        Assert.Equal(memory64 ? WasmOpcodes.I64Add : WasmOpcodes.I32Add, then[sourceRead + 2].Opcode);
        var record = Assert.Single(barrier.Records);
        Assert.Equal((result, underlying), record.Store);
        Assert.Equal(4 + then.Length, record.CodeIndex);
        Assert.True(AddressConstantEquals(code[otherwise + 1], fixture.Target, 0));
        Assert.Equal(Local(WasmOpcodes.LocalSet, result), code[otherwise + 2]);
        Assert.Equal(WasmInstruction.NoOperand(WasmOpcodes.End), code[otherwise + 3]);
        Assert.Equal(otherwise + 4, code.Length);
    }

    [Fact]
    public void MissingCollaboratorsAndArgumentsAreRejected()
    {
        var fixture = new ExpressionIntrinsicEmissionFixture(false);
        var addresses = new AddressInstructionEmitter(fixture.Layouts);
        var payloads = new BoxPayloadAddressEmitter(fixture.Layouts, fixture.Scalars, addresses);
        var barrier = new RecordingBarrier();
        Assert.Throws<ArgumentNullException>(() =>
            new MemberNullableStructFillEmitter(null!, fixture.Scalars, payloads, addresses, barrier));
        Assert.Throws<ArgumentNullException>(() =>
            new MemberNullableStructFillEmitter(fixture.Layouts, null!, payloads, addresses, barrier));
        Assert.Throws<ArgumentNullException>(() =>
            new MemberNullableStructFillEmitter(fixture.Layouts, fixture.Scalars, null!, addresses, barrier));
        Assert.Throws<ArgumentNullException>(() =>
            new MemberNullableStructFillEmitter(fixture.Layouts, fixture.Scalars, payloads, null!, barrier));
        Assert.Throws<ArgumentNullException>(() =>
            new MemberNullableStructFillEmitter(fixture.Layouts, fixture.Scalars, payloads, addresses, null!));
        var emitter = Emitter(fixture, barrier);
        var request = fixture.Request(RuntimeIntrinsic.MemberExecuteMethod);
        var underlying = Type("Inner", valueType: true);
        Assert.Throws<ArgumentNullException>(() => emitter.Fill(null!, fixture.Writer, underlying));
        Assert.Throws<ArgumentNullException>(() => emitter.Fill(request, null!, underlying));
        Assert.Throws<ArgumentNullException>(() => emitter.Fill(request, fixture.Writer, null!));
        Assert.Empty(fixture.Code);
    }

    private static MemberNullableStructFillEmitter Emitter(ExpressionIntrinsicEmissionFixture fixture,
        IReferenceWriteBarrierEmitter barrier)
    {
        var addresses = new AddressInstructionEmitter(fixture.Layouts);
        return new(fixture.Layouts, fixture.Scalars, new BoxPayloadAddressEmitter(fixture.Layouts, fixture.Scalars,
            addresses), addresses, barrier);
    }

    private static bool AddressConstantEquals(WasmInstruction instruction, WasmTargetLayout target, int value) =>
        target.UsesMemory64
            ? instruction.Opcode == WasmOpcodes.I64Constant && instruction.Operand?.Signed64Value == value
            : instruction.Opcode == WasmOpcodes.I32Constant && instruction.Operand?.SignedValue == value;

    private sealed class RecordingBarrier : IReferenceWriteBarrierEmitter
    {
        public List<((int Local, CliTypeIdentity Stored) Store, int CodeIndex)> Records { get; } = [];

        public void Emit(InstructionEmissionRequest request, IWasmInstructionWriter code, int addressLocal,
            CliTypeIdentity stored) =>
            Records.Add(((addressLocal, stored), ((EmitterTestSupport.RecordingInstructionWriter)code).ToInstructions().Length));

        public void Emit(InstructionEmissionRequest request, IWasmInstructionWriter code, CliTypeIdentity stored) =>
            throw new NotSupportedException();

        public void Emit(InstructionEmissionRequest request, IWasmInstructionWriter code,
            Action<IWasmInstructionWriter> address, CliTypeIdentity stored) => throw new NotSupportedException();

        public void Emit(InstructionEmissionRequest request, IWasmInstructionWriter code, int addressLocal,
            int bytesLocal) => throw new NotSupportedException();
    }
}
