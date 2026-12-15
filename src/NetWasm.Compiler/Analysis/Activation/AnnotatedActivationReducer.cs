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

// Mediator: answers Activator.CreateInstance(Type[, bool]) in the settled program. CoreLib reaches two placeholder calls.
// ConstructAnnotated(Type) becomes a comparison of the Type with each annotated type that .NET constructs through a
// public parameterless constructor or as its zero value (ActivatorConstructionClassifier), each case constructing its
// type in place, inside CoreLib's one handler for constructor exceptions; any other Type is returned as it is.
// CreateAnnotatedInstance(Type, bool) becomes a comparison with each remaining annotated type (no usable constructor, a
// non-public one, an abstract class, a delegate), each case calling CreateAnnotatedInstance<T>(bool), which throws or
// constructs as Activator.CreateInstance<T>() does; any other Type throws PlatformNotSupportedException through
// NotAnnotated(Type). The annotated types are the ones the program passes to a [DynamicallyAccessedMembers] constructor
// annotation (AnnotatedConstructorTypes). A program that never reaches a placeholder gets nothing, and one that does
// pays a comparison and a construction for each annotated type.
//
// Constructing a type reaches its constructor, which can pass more types to annotated parameters, so each round answers
// the calls again from the method's own body, as RuntimeTypeAttributeQueryReducer does; a body whose cases are unchanged
// is left as it is, which ends the reduction.
internal sealed class AnnotatedActivationReducer(
    ICalledMethodResolver calls,
    AnnotatedActivationPlaceholder direct,
    AnnotatedActivationPlaceholder remaining,
    MethodDefinitionModel construction,
    MethodInstanceModel notAnnotated,
    AnnotatedConstructorTypes annotated,
    ActivatorConstructionClassifier constructions,
    IMethodInstanceResolver methodInstances,
    IAttributeQueryBodyRewriter bodies) : IReachableProgramReducer
{
    private readonly Dictionary<string, LoweredBody> _lowered = new(StringComparer.Ordinal);

    public ImmutableDictionary<string, CilMethodBody> Reduce(ReachableProgram program, ReachabilityRoots roots)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(roots);
        var result = ImmutableDictionary.CreateBuilder<string, CilMethodBody>(StringComparer.Ordinal);
        ImmutableArray<AnnotatedType>? cases = null;
        foreach (var method in program.Methods.Values)
        {
            var name = method.Method.CanonicalName;
            var previous = _lowered.GetValueOrDefault(name) is { } lowered && !Calls(method.Body) ? lowered : null;
            var source = previous?.Source ?? method.Body;
            if (!Calls(source))
            {
                continue;
            }
            cases ??= [.. annotated.Find(program)
                .Where(type => Constructible(type.Type) && !constructions.IsOpenDefinition(type.Type)).Select(Classify)];
            var key = string.Join(",", cases.Value.Select(type => type.Type.CanonicalName + (type.NonPublic ? "+" : "")));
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

    // A type a generic method can be instantiated over: not a by-reference, pointer, function pointer or open type
    // (a generic type definition is left out by the caller), which no constructor makes. .NET's CreateInstance throws for those too, as NotAnnotated does here.
    private static bool Constructible(CliTypeIdentity type) =>
        type.Shape is CliTypeShape.Primitive or CliTypeShape.Named or CliTypeShape.GenericInstantiation or
            CliTypeShape.SzArray or CliTypeShape.Array &&
        !type.ContainsGenericParameters;

    private AnnotatedType Classify(AnnotatedConstructorType type)
    {
        var (kind, constructor) = constructions.Classify(type.Type);
        return new(type.Type, kind is ActivatorConstruction.Constructor or ActivatorConstruction.ZeroValue, constructor,
            type.NonPublic);
    }

    private CilMethodBody Lower(CilMethodBody body, ImmutableArray<AnnotatedType> cases)
    {
        var replacements = ImmutableDictionary.CreateBuilder<int, AttributeCilFragment>();
        var nextLocal = body.Locals.Length;
        foreach (var instruction in body.Instructions)
        {
            var target = Placeholder(instruction);
            if (target is null)
            {
                continue;
            }
            var fragment = target == direct
                ? Direct([.. cases.Where(type => type.Direct)], nextLocal)
                : Remaining([.. cases.Where(type => !type.Direct)], nextLocal);
            replacements.Add(instruction.Offset, fragment);
            nextLocal += fragment.LocalTypes.Length;
        }
        return bodies.Rewrite(body, replacements.ToImmutable()) with { OptimizesAgain = true };
    }

    // type -> object: each case compares the Type with its type's static Type object by reference (no allocation, no
    // call) and constructs it: its public parameterless constructor (boxed for a value type), or its boxed zero value.
    // No match leaves the Type itself.
    private AttributeCilFragment Direct(ImmutableArray<AnnotatedType> cases, int firstLocal)
    {
        var fragment = new FragmentBuilder();
        var type = firstLocal;
        fragment.Emit(CilOperation.StoreLocal, new CilOperand.Index(type));
        foreach (var candidate in cases)
        {
            var toNext = fragment.Compare(type, candidate.Type);
            if (candidate.Constructor is { } constructor)
            {
                fragment.Emit(CilOperation.NewObject, new CilOperand.MethodInstance(constructor));
            }
            else
            {
                fragment.Emit(CilOperation.DefaultValue, new CilOperand.TypeIdentity(candidate.Type));
            }
            if (candidate.Type.IsValueType)
            {
                fragment.Emit(CilOperation.Box, new CilOperand.TypeIdentity(candidate.Type));
            }
            fragment.Exit(toNext);
        }
        fragment.Emit(CilOperation.LoadLocal, new CilOperand.Index(type));
        return fragment.Build(direct.ArgumentTypes);
    }

    // type, nonPublic -> object: each case calls its type's construction; no match throws. A type no annotation marked
    // with NonPublicConstructors is constructed as if nonPublic were false, so its non-public constructor stays out of
    // reach, as a trimmed app keeps none for it.
    private AttributeCilFragment Remaining(ImmutableArray<AnnotatedType> cases, int firstLocal)
    {
        var fragment = new FragmentBuilder();
        var type = firstLocal;
        var nonPublic = firstLocal + 1;
        fragment.Emit(CilOperation.StoreLocal, new CilOperand.Index(nonPublic));
        fragment.Emit(CilOperation.StoreLocal, new CilOperand.Index(type));
        foreach (var candidate in cases)
        {
            var toNext = fragment.Compare(type, candidate.Type);
            if (candidate.NonPublic)
            {
                fragment.Emit(CilOperation.LoadLocal, new CilOperand.Index(nonPublic));
            }
            else
            {
                fragment.Emit(CilOperation.LoadInt32, new CilOperand.ConstantI4(0));
            }
            fragment.Emit(CilOperation.Call, new CilOperand.MethodInstance(Construction(candidate.Type)));
            fragment.Exit(toNext);
        }
        fragment.Emit(CilOperation.LoadLocal, new CilOperand.Index(type));
        fragment.Emit(CilOperation.Call, new CilOperand.MethodInstance(notAnnotated));
        fragment.Emit(CilOperation.Throw, new CilOperand.None());
        return fragment.Build(remaining.ArgumentTypes);
    }

    // CreateAnnotatedInstance<T>(bool) for one type.
    private MethodInstanceModel Construction(CliTypeIdentity type) => methodInstances.ResolveMethodInstance(
        construction.Key.Assembly, construction.Key.MetadataToken, construction.Name, 0, new CliGenericContext([], [type]));

    // The placeholder an instruction calls, if it calls one.
    private AnnotatedActivationPlaceholder? Placeholder(CilInstruction instruction) =>
        instruction.Operation != CilOperation.Call || calls.Resolve(instruction)?.Definition.Key is not { } key ? null
        : key == direct.Method ? direct
        : key == remaining.Method ? remaining
        : null;

    // Whether a body still calls a placeholder.
    private bool Calls(CilMethodBody body) => body.Instructions.Any(instruction => Placeholder(instruction) is not null);

    private sealed record LoweredBody(CilMethodBody Source, CilMethodBody Body, string Cases);

    // An annotated type, whether ConstructAnnotated constructs it, the constructor it calls (none for a zero value), and
    // whether an annotation lets a non-public constructor make it.
    private sealed record AnnotatedType(CliTypeIdentity Type, bool Direct, MethodInstanceModel? Constructor, bool NonPublic);

    // A fragment's instructions: each case's comparison branches past it, and each case's end branches to the end.
    private sealed class FragmentBuilder
    {
        private readonly List<CilInstruction> _instructions = [];
        private readonly List<int> _toEnd = [];

        public int Emit(CilOperation operation, CilOperand operand)
        {
            var offset = _instructions.Count;
            _instructions.Add(new(offset, offset + 1, operation, operand));
            return offset;
        }

        // Whether local `type` is the candidate's Type object: by reference, as RuntimeType objects are unique.
        public int Compare(int type, CliTypeIdentity candidate)
        {
            Emit(CilOperation.LoadLocal, new CilOperand.Index(type));
            Emit(CilOperation.LoadTypeToken, new CilOperand.TypeIdentity(candidate));
            Emit(CilOperation.MaterializeType, new CilOperand.TypeIdentity(candidate));
            Emit(CilOperation.CompareEqual, new CilOperand.None());
            return Emit(CilOperation.BranchIfFalse, new CilOperand.BranchTarget(0));
        }

        // Ends a case: to the end, and the comparison that skipped it lands here.
        public void Exit(int toNext)
        {
            _toEnd.Add(Emit(CilOperation.Branch, new CilOperand.BranchTarget(0)));
            Target(toNext);
        }

        public AttributeCilFragment Build(ImmutableArray<CliTypeIdentity> localTypes)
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
}

// A placeholder CoreLib calls, by its definition, and the types of its arguments, which the fragment keeps in locals.
internal sealed record AnnotatedActivationPlaceholder(EntityKey Method, ImmutableArray<CliTypeIdentity> ArgumentTypes);
