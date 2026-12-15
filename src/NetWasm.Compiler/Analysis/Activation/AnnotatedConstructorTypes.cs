// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using NetWasm.Compiler.Analysis.Attributes;
using NetWasm.Compiler.Analysis.Constants;
using NetWasm.Compiler.ControlFlow;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Metadata;

namespace NetWasm.Compiler.Analysis.Activation;

// Strategy: the types a program passes where .NET's trimming annotations ask for constructors. A site is an argument
// for a parameter, or a value stored to a field, that [DynamicallyAccessedMembers] marks with PublicParameterlessConstructor,
// PublicConstructors, NonPublicConstructors or All; the type is the one the value is proven to be (a typeof, also after
// a generic method or type is specialized for its arguments, or a local that holds one), as attribute queries prove
// their targets. A value the proof cannot name (a Type parameter, field or call result) adds nothing: the annotation
// on its own source made that source's site add the type, as the trimmer checks annotations, one method at a time.
// So the set holds only types the program hands to an annotated parameter or field, never every type it has. Each type
// also records the members its sites ask for together: only a type some site asks NonPublicConstructors (or All) of may
// be constructed through a non-public constructor, and only one asked PublicConstructors binds arguments to its public
// constructors, as only then does the trimmer keep them.
internal sealed class AnnotatedConstructorTypes(
    ICalledMethodResolver calls,
    IDynamicallyAccessedMembersReader annotations,
    IControlFlowGraphBuilder graphs,
    ITypedStackValidator stacks,
    IAttributeProvenanceAnalyzer provenance)
{
    private const int Constructors = AnnotatedConstructorType.PublicParameterlessConstructor |
        AnnotatedConstructorType.NonPublicConstructors;

    // Each body's types, by method, while the program carries the same body.
    private readonly ConcurrentDictionary<string, (CilMethodBody Body, ImmutableArray<AnnotatedConstructorType> Types)>
        _found = new(StringComparer.Ordinal);

    // Every type any round has found. A site an optimization later removes (a call inlined into its caller, where the
    // annotated parameter is gone) still passed its type as the program is written, so a type stays once found: the
    // set only grows, which also ends the reduction.
    private readonly Dictionary<CliTypeIdentity, AnnotatedConstructorType> _types = [];

    public ImmutableArray<AnnotatedConstructorType> Find(ReachableProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        lock (_types)
        {
            return Grow(program);
        }
    }

    private ImmutableArray<AnnotatedConstructorType> Grow(ReachableProgram program)
    {
        var types = _types;
        foreach (var method in program.Methods.Values.Concat(program.ConstructedMethods.Values))
        {
            var name = method.Method.CanonicalName;
            if (!_found.TryGetValue(name, out var found) || !ReferenceEquals(found.Body, method.Body))
            {
                found = (method.Body, Read(method.Body));
                _found[name] = found;
            }
            foreach (var type in found.Types)
            {
                types[type.Type] = types.TryGetValue(type.Type, out var existing) ? existing.With(type) : type;
            }
        }
        return [.. types.Values.OrderBy(type => type.Type.CanonicalName, StringComparer.Ordinal)];
    }

    private ImmutableArray<AnnotatedConstructorType> Read(CilMethodBody body)
    {
        var sites = new List<(int Offset, int Depth, int Members)>();
        foreach (var instruction in body.Instructions)
        {
            sites.AddRange(Sites(instruction).Select(site => (instruction.Offset, site.Depth, site.Members)));
        }
        if (sites.Count == 0)
        {
            return [];
        }
        var proofs = provenance.Analyze(stacks.Validate(graphs.Build(body)));
        var types = ImmutableArray.CreateBuilder<AnnotatedConstructorType>();
        foreach (var (offset, depth, members) in sites)
        {
            // An instruction no path reaches has no stack to read.
            if (proofs.TryGetValue(offset, out var stack) &&
                stack[stack.Length - depth] is { Kind: AttributeValueKind.Type, Type: { } type })
            {
                types.Add(new(type, members));
            }
        }
        return types.ToImmutable();
    }

    // The annotated values an instruction consumes, each as its depth from the top of the stack it reads (1 is the top),
    // with the members its annotation asks for.
    private IEnumerable<(int Depth, int Members)> Sites(CilInstruction instruction)
    {
        switch (instruction.Operation)
        {
            case CilOperation.Call or CilOperation.CallVirtual or CilOperation.NewObject
                when calls.Resolve(instruction) is { } method:
                var count = method.Signature.ParameterSignatureTypes.Length;
                for (var parameter = 0; parameter < count; parameter++)
                {
                    var members = annotations.Parameter(method.Definition.Key, parameter);
                    if ((members & Constructors) != 0)
                    {
                        yield return (count - parameter, members);
                    }
                }
                break;
            case CilOperation.StoreField or CilOperation.StoreStaticField
                when annotations.Field(FieldKey(instruction.Operand)) is var stored && (stored & Constructors) != 0:
                yield return (1, stored);
                break;
        }
    }

    private static EntityKey FieldKey(CilOperand operand) => operand is CilOperand.FieldInstance field
        ? field.Value.Definition.Key
        : ((CilOperand.Entity)operand).Key;
}

// A type the program passes to a constructor annotation, and the members its annotations ask for, together: whether any
// asks for its non-public constructors, or for all its public ones.
internal sealed record AnnotatedConstructorType(CliTypeIdentity Type, int Members)
{
    // PublicParameterlessConstructor (1), PublicConstructors (3, which includes it) and NonPublicConstructors (4); All
    // (-1) sets every bit.
    public const int PublicParameterlessConstructor = 1;
    public const int PublicConstructors = 2 | PublicParameterlessConstructor;
    public const int NonPublicConstructors = 4;

    public bool NonPublic => (Members & NonPublicConstructors) != 0;

    public bool AllPublic => (Members & PublicConstructors) == PublicConstructors;

    public AnnotatedConstructorType With(AnnotatedConstructorType other) => this with { Members = Members | other.Members };
}
