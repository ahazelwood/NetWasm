// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using NetWasm.Compiler.Analysis.Attributes;
using NetWasm.Compiler.Analysis.Constants;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Metadata;

namespace NetWasm.Compiler.Analysis.Activation;

// Mediator: answers Activator.CreateInstance(Type[, bool]) in the settled program. CoreLib's CreateInstance reaches one
// placeholder call, CreateAnnotatedInstance(Type, bool), whose argument types (Type, bool) are argumentTypes; this replaces it with a comparison of the Type with each type
// the program passes to a [DynamicallyAccessedMembers] constructor annotation (AnnotatedConstructorTypes), each case
// calling CreateAnnotatedInstance<T>(bool) for its type, which constructs as Activator.CreateInstance<T>() does. Any
// other Type throws PlatformNotSupportedException through NotAnnotated(Type). A program that never reaches the
// placeholder gets nothing, and one that does pays a comparison and a call for each annotated type.
//
// Constructing a type reaches its constructor, which can pass more types to annotated parameters, so each round answers
// the call again from the method's own body, as RuntimeTypeAttributeQueryReducer does; a body whose cases are unchanged
// is left as it is, which ends the reduction.
internal sealed class AnnotatedActivationReducer(
    ICalledMethodResolver calls,
    EntityKey placeholder,
    MethodDefinitionModel construction,
    MethodInstanceModel notAnnotated,
    ImmutableArray<CliTypeIdentity> argumentTypes,
    AnnotatedConstructorTypes annotated,
    IMethodInstanceResolver methodInstances,
    IAttributeQueryBodyRewriter bodies) : IReachableProgramReducer
{
    private readonly Dictionary<string, LoweredBody> _lowered = new(StringComparer.Ordinal);

    public ImmutableDictionary<string, CilMethodBody> Reduce(ReachableProgram program, ReachabilityRoots roots)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(roots);
        var result = ImmutableDictionary.CreateBuilder<string, CilMethodBody>(StringComparer.Ordinal);
        ImmutableArray<CliTypeIdentity>? cases = null;
        foreach (var method in program.Methods.Values)
        {
            var name = method.Method.CanonicalName;
            var previous = _lowered.GetValueOrDefault(name) is { } lowered && !Calls(method.Body) ? lowered : null;
            var source = previous?.Source ?? method.Body;
            if (!Calls(source))
            {
                continue;
            }
            cases ??= [.. annotated.Find(program).Where(Constructible)];
            var key = string.Join(",", cases.Value.Select(type => type.CanonicalName));
            if (previous?.Cases == key)
            {
                continue;
            }
            var next = new LoweredBody(source, Lower(source, cases.Value), key);
            _lowered[name] = next;
            result.Add(name, next.Body);
        }
        return result.ToImmutable();
    }

    // A type a generic method can be instantiated over: not a by-reference, pointer, function pointer or open type,
    // which no constructor makes. .NET's CreateInstance throws for those too, as NotAnnotated does here.
    private static bool Constructible(CliTypeIdentity type) =>
        type.Shape is CliTypeShape.Primitive or CliTypeShape.Named or CliTypeShape.GenericInstantiation or
            CliTypeShape.SzArray or CliTypeShape.Array &&
        !type.ContainsGenericParameters;

    private CilMethodBody Lower(CilMethodBody body, ImmutableArray<CliTypeIdentity> cases)
    {
        var replacements = ImmutableDictionary.CreateBuilder<int, AttributeCilFragment>();
        var nextLocal = body.Locals.Length;
        foreach (var instruction in body.Instructions.Where(Placeholder))
        {
            var fragment = Fragment(cases, nextLocal);
            replacements.Add(instruction.Offset, fragment);
            nextLocal += fragment.LocalTypes.Length;
        }
        return bodies.Rewrite(body, replacements.ToImmutable()) with { OptimizesAgain = true };
    }

    // type, nonPublic -> object: each case compares the Type with its type's static Type object by reference (no
    // allocation, no call) and calls that type's construction; no match throws.
    private AttributeCilFragment Fragment(ImmutableArray<CliTypeIdentity> cases, int firstLocal)
    {
        var instructions = new List<CilInstruction>();
        var type = firstLocal;
        var nonPublic = firstLocal + 1;
        Emit(CilOperation.StoreLocal, new CilOperand.Index(nonPublic));
        Emit(CilOperation.StoreLocal, new CilOperand.Index(type));
        var toEnd = new List<int>();
        foreach (var candidate in cases)
        {
            Emit(CilOperation.LoadLocal, new CilOperand.Index(type));
            Emit(CilOperation.LoadTypeToken, new CilOperand.TypeIdentity(candidate));
            Emit(CilOperation.MaterializeType, new CilOperand.TypeIdentity(candidate));
            Emit(CilOperation.CompareEqual, new CilOperand.None());
            var toNext = Emit(CilOperation.BranchIfFalse, new CilOperand.BranchTarget(0));
            Emit(CilOperation.LoadLocal, new CilOperand.Index(nonPublic));
            Emit(CilOperation.Call, new CilOperand.MethodInstance(Construction(candidate)));
            toEnd.Add(Emit(CilOperation.Branch, new CilOperand.BranchTarget(0)));
            Target(toNext);
        }
        Emit(CilOperation.LoadLocal, new CilOperand.Index(type));
        Emit(CilOperation.Call, new CilOperand.MethodInstance(notAnnotated));
        Emit(CilOperation.Throw, new CilOperand.None());
        foreach (var branch in toEnd)
        {
            Target(branch);
        }
        Emit(CilOperation.Nop, new CilOperand.None());
        return new([.. instructions], argumentTypes, 2);

        int Emit(CilOperation operation, CilOperand operand)
        {
            var offset = instructions.Count;
            instructions.Add(new(offset, offset + 1, operation, operand));
            return offset;
        }

        void Target(int branch) => instructions[branch] =
            instructions[branch] with { Operand = new CilOperand.BranchTarget(instructions.Count) };
    }

    // CreateAnnotatedInstance<T>(bool) for one type.
    private MethodInstanceModel Construction(CliTypeIdentity type) => methodInstances.ResolveMethodInstance(
        construction.Key.Assembly, construction.Key.MetadataToken, construction.Name, 0, new CliGenericContext([], [type]));

    private bool Placeholder(CilInstruction instruction) =>
        instruction.Operation == CilOperation.Call && calls.Resolve(instruction)?.Definition.Key == placeholder;

    // Whether a body still calls the placeholder.
    private bool Calls(CilMethodBody body) => body.Instructions.Any(Placeholder);

    private sealed record LoweredBody(CilMethodBody Source, CilMethodBody Body, string Cases);
}
