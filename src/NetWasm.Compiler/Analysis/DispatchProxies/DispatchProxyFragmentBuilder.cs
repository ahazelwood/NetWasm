// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Collections.Generic;
using System.Collections.Immutable;
using NetWasm.Compiler.Analysis.Attributes;
using NetWasm.Compiler.Core;

namespace NetWasm.Compiler.Analysis.DispatchProxies;

// Builder: a placeholder call's replacement, as a chain of cases. A case may compare several values; each comparison
// that fails branches to the case's end, and each case that matches branches to the fragment's end, where the value it
// left is the call's result.
internal sealed class DispatchProxyFragmentBuilder
{
    private readonly List<CilInstruction> _instructions = [];
    private readonly List<int> _toEnd = [];
    private readonly List<List<int>> _cases = [];

    internal int Emit(CilOperation operation, CilOperand operand)
    {
        var offset = _instructions.Count;
        _instructions.Add(new(offset, offset + 1, operation, operand));
        return offset;
    }

    // Opens a case: the comparisons that fail it skip to its end.
    internal int Case()
    {
        _cases.Add([]);
        return _cases.Count - 1;
    }

    // Whether local `type` is the candidate's Type object, by reference, as RuntimeType objects are unique; the case
    // ends here when it is not.
    internal void Compare(int type, CliTypeIdentity candidate, int @case)
    {
        Emit(CilOperation.LoadLocal, new CilOperand.Index(type));
        LoadType(candidate);
        Emit(CilOperation.CompareEqual, new CilOperand.None());
        _cases[@case].Add(Emit(CilOperation.BranchIfFalse, new CilOperand.BranchTarget(0)));
    }

    // typeof(type), as the Type object.
    internal void LoadType(CliTypeIdentity type)
    {
        Emit(CilOperation.LoadTypeToken, new CilOperand.TypeIdentity(type));
        Emit(CilOperation.MaterializeType, new CilOperand.TypeIdentity(type));
    }

    // Ends a case: a match goes to the end, and its failed comparisons land after it.
    internal void Exit(int @case)
    {
        _toEnd.Add(Emit(CilOperation.Branch, new CilOperand.BranchTarget(0)));
        foreach (var branch in _cases[@case])
        {
            Target(branch);
        }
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

    private void Target(int branch) => _instructions[branch] =
        _instructions[branch] with { Operand = new CilOperand.BranchTarget(_instructions.Count) };
}
