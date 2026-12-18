// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Collections.Generic;
using System.Collections.Immutable;
using NetWasm.Compiler.Analysis.Attributes;
using NetWasm.Compiler.Core;

namespace NetWasm.Compiler.Analysis.Activation;

// Builder: a placeholder call's replacement, as a chain of cases. Each case's comparison branches past it, and each
// case's end branches to the fragment's end, where the value its case left is the call's result.
internal sealed class ActivationFragmentBuilder
{
    private readonly List<CilInstruction> _instructions = [];
    private readonly List<int> _toEnd = [];

    internal int Emit(CilOperation operation, CilOperand operand)
    {
        var offset = _instructions.Count;
        _instructions.Add(new(offset, offset + 1, operation, operand));
        return offset;
    }

    // Whether local `type` is the candidate's Type object: by reference, as RuntimeType objects are unique.
    internal int Compare(int type, CliTypeIdentity candidate)
    {
        Emit(CilOperation.LoadLocal, new CilOperand.Index(type));
        LoadType(candidate);
        return Skip();
    }

    // Whether local `method` is the candidate's descriptor: by reference, as each method has one.
    internal int CompareMethod(int method, MethodInstanceModel candidate)
    {
        Emit(CilOperation.LoadLocal, new CilOperand.Index(method));
        LoadMethod(candidate);
        return Skip();
    }

    // Whether int32 local `index` holds the value.
    internal int CompareIndex(int index, int value)
    {
        Emit(CilOperation.LoadLocal, new CilOperand.Index(index));
        Emit(CilOperation.LoadInt32, new CilOperand.ConstantI4(value));
        return Skip();
    }

    // typeof(type), as the Type object.
    internal void LoadType(CliTypeIdentity type)
    {
        Emit(CilOperation.LoadTypeToken, new CilOperand.TypeIdentity(type));
        Emit(CilOperation.MaterializeType, new CilOperand.TypeIdentity(type));
    }

    // MethodBase.GetMethodFromHandle(method's handle): its descriptor. A member of a generic instantiation takes its
    // declaring type's handle as well, as on .NET, where the handle alone throws ArgumentException.
    internal void LoadMethod(MethodInstanceModel method)
    {
        Emit(CilOperation.LoadMethodToken, new CilOperand.MethodInstance(method));
        if (method.DeclaringType.Shape != CliTypeShape.GenericInstantiation)
        {
            Emit(CilOperation.MaterializeMethod, new CilOperand.Index(1));
            return;
        }
        Emit(CilOperation.LoadTypeToken, new CilOperand.TypeIdentity(method.DeclaringType));
        Emit(CilOperation.MaterializeMethod, new CilOperand.Index(2));
    }

    // FieldInfo.GetFieldFromHandle(field's handle): its descriptor, with its declaring type's handle for a field of a
    // generic instantiation, as for a method.
    internal void LoadField(FieldInstanceModel field)
    {
        Emit(CilOperation.LoadFieldToken, new CilOperand.FieldInstance(field));
        if (field.DeclaringType.Shape != CliTypeShape.GenericInstantiation)
        {
            Emit(CilOperation.MaterializeField, new CilOperand.Index(1));
            return;
        }
        Emit(CilOperation.LoadTypeToken, new CilOperand.TypeIdentity(field.DeclaringType));
        Emit(CilOperation.MaterializeField, new CilOperand.Index(2));
    }

    // Ends a case: to the end, and the comparison that skipped it lands here.
    internal void Exit(int toNext)
    {
        _toEnd.Add(Emit(CilOperation.Branch, new CilOperand.BranchTarget(0)));
        Target(toNext);
    }

    internal AttributeCilFragment Build(ImmutableArray<CliTypeIdentity> localTypes)
    {
        foreach (var branch in _toEnd)
        {
            Target(branch);
        }
        Emit(CilOperation.Nop, new CilOperand.None());
        return new([.. _instructions], localTypes, 2);
    }

    private int Skip()
    {
        Emit(CilOperation.CompareEqual, new CilOperand.None());
        return Emit(CilOperation.BranchIfFalse, new CilOperand.BranchTarget(0));
    }

    private void Target(int branch) => _instructions[branch] =
        _instructions[branch] with { Operand = new CilOperand.BranchTarget(_instructions.Count) };
}
