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
// So the set holds only types the program hands to an annotated parameter or field, never every type it has.
internal sealed class AnnotatedConstructorTypes(
    ICalledMethodResolver calls,
    IDynamicallyAccessedMembersReader annotations,
    IControlFlowGraphBuilder graphs,
    ITypedStackValidator stacks,
    IAttributeProvenanceAnalyzer provenance)
{
    // PublicParameterlessConstructor (1), PublicConstructors (3, which includes it) and NonPublicConstructors (4); All
    // (-1) sets both bits.
    private const int Constructors = 1 | 4;

    // Each body's types, by method, while the program carries the same body.
    private readonly ConcurrentDictionary<string, (CilMethodBody Body, ImmutableArray<CliTypeIdentity> Types)> _found =
        new(StringComparer.Ordinal);

    public ImmutableArray<CliTypeIdentity> Find(ReachableProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        var types = new HashSet<CliTypeIdentity>();
        foreach (var method in program.Methods.Values.Concat(program.ConstructedMethods.Values))
        {
            var name = method.Method.CanonicalName;
            if (!_found.TryGetValue(name, out var found) || !ReferenceEquals(found.Body, method.Body))
            {
                found = (method.Body, Read(method.Body));
                _found[name] = found;
            }
            types.UnionWith(found.Types);
        }
        return [.. types.OrderBy(type => type.CanonicalName, StringComparer.Ordinal)];
    }

    private ImmutableArray<CliTypeIdentity> Read(CilMethodBody body)
    {
        var sites = new List<(int Offset, int Depth)>();
        foreach (var instruction in body.Instructions)
        {
            sites.AddRange(Sites(instruction).Select(depth => (instruction.Offset, depth)));
        }
        if (sites.Count == 0)
        {
            return [];
        }
        var proofs = provenance.Analyze(stacks.Validate(graphs.Build(body)));
        var types = ImmutableArray.CreateBuilder<CliTypeIdentity>();
        foreach (var (offset, depth) in sites)
        {
            // An instruction no path reaches has no stack to read.
            if (proofs.TryGetValue(offset, out var stack) &&
                stack[stack.Length - depth] is { Kind: AttributeValueKind.Type, Type: { } type })
            {
                types.Add(type);
            }
        }
        return types.ToImmutable();
    }

    // The annotated values an instruction consumes, each as its depth from the top of the stack it reads (1 is the top).
    private IEnumerable<int> Sites(CilInstruction instruction)
    {
        switch (instruction.Operation)
        {
            case CilOperation.Call or CilOperation.CallVirtual or CilOperation.NewObject
                when calls.Resolve(instruction) is { } method:
                var count = method.Signature.ParameterSignatureTypes.Length;
                for (var parameter = 0; parameter < count; parameter++)
                {
                    if ((annotations.Parameter(method.Definition.Key, parameter) & Constructors) != 0)
                    {
                        yield return count - parameter;
                    }
                }
                break;
            case CilOperation.StoreField or CilOperation.StoreStaticField
                when (annotations.Field(FieldKey(instruction.Operand)) & Constructors) != 0:
                yield return 1;
                break;
        }
    }

    private static EntityKey FieldKey(CilOperand operand) => operand is CilOperand.FieldInstance field
        ? field.Value.Definition.Key
        : ((CilOperand.Entity)operand).Key;
}
