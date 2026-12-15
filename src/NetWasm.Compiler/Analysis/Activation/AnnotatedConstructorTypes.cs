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
// PublicConstructors, NonPublicConstructors or All; the types are every one the value can be (TypeSetFlow): a typeof,
// also after a generic method or type is specialized for its arguments, either arm of a conditional, a local assigned
// on several paths, a static field's stored values, an element of an array of typeofs. A value the flow cannot name (a
// Type parameter, an instance field or a call result) adds nothing: the annotation on its own source made that source's
// site add the type, as the trimmer checks annotations, one method at a time.
// A return value annotated the same way is a site of every value the method returns. Beyond values: a generic argument
// for a generic parameter so annotated, every allocated type deriving from or implementing a type so annotated (its
// instances' GetType() is then answered), and the members a reachable method's [DynamicDependency] names, with
// constant type names resolved at build time (ConstantTypeNames), as the trimmer reads each of them.
// So the set holds only types the program hands to an annotated parameter or field, never every type it has. Each type
// also records whether any of its sites asks for NonPublicConstructors (or All): only such a type may be constructed
// through a non-public constructor, as only then does the trimmer keep one.
internal sealed class AnnotatedConstructorTypes(
    ICalledMethodResolver calls,
    IDynamicallyAccessedMembersReader annotations,
    IControlFlowGraphBuilder graphs,
    ITypedStackValidator stacks,
    ITypeOperandResolver typeOperands,
    AnnotationSources sources)
{
    private const int Constructors = AnnotatedConstructorType.PublicParameterlessConstructor |
        AnnotatedConstructorType.NonPublicConstructors;

    // Each body's types, by method, while the program carries the same body.
    private readonly ConcurrentDictionary<string, (CilMethodBody Body, int Fields,
        ImmutableArray<AnnotatedConstructorType> Types)> _found = new(StringComparer.Ordinal);

    // What the program stores to its static fields, which a load of one reads.
    private readonly StaticTypeFields _fields = new();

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
        var methods = program.Methods.Values.Concat(program.ConstructedMethods.Values).ToArray();
        var flow = new TypeSetFlow(calls, typeOperands, _fields, sources.Names);
        // The static fields first: a store can read another field, so until no store adds a type. Only a method that
        // names a type can store one; a field written only elsewhere holds what the walk cannot name there, and a type
        // passed that way was not marked, as the trimmer reports it.
        int version;
        do
        {
            version = _fields.Version;
            foreach (var method in methods.Where(method => StoresTypes(method.Body)))
            {
                foreach (var (field, value) in flow.StaticStores(stacks.Validate(graphs.Build(method.Body))))
                {
                    _fields.Store(field, value);
                }
            }
        }
        while (version != _fields.Version);
        foreach (var method in methods)
        {
            var name = method.Method.CanonicalName;
            if (!_found.TryGetValue(name, out var found) || !ReferenceEquals(found.Body, method.Body) ||
                found.Fields != _fields.Version)
            {
                found = (method.Body, _fields.Version, Read(flow, method.Body));
                _found[name] = found;
            }
            Add(found.Types);
        }
        Add(sources.Find(program, methods.Select(method => method.Method)));
        return [.. _types.Values.OrderBy(type => type.Type.CanonicalName, StringComparer.Ordinal)];
    }

    private void Add(IEnumerable<AnnotatedConstructorType> found)
    {
        foreach (var type in found)
        {
            _types[type.Type] = _types.TryGetValue(type.Type, out var existing) ? existing.With(type) : type;
        }
    }

    private static bool StoresTypes(CilMethodBody body) =>
        body.Instructions.Any(instruction => instruction.Operation == CilOperation.StoreStaticField) &&
        body.Instructions.Any(instruction => instruction.Operation is CilOperation.LoadTypeToken or
            CilOperation.LoadStaticField or CilOperation.LoadString);

    private ImmutableArray<AnnotatedConstructorType> Read(TypeSetFlow flow, CilMethodBody body)
    {
        var sites = new List<(int Offset, int Depth, int Members)>();
        foreach (var instruction in body.Instructions)
        {
            sites.AddRange(Sites(instruction, body.MethodInstance)
                .Select(site => (instruction.Offset, site.Depth, site.Members)));
        }
        if (sites.Count == 0)
        {
            return [];
        }
        var values = flow.Analyze(stacks.Validate(graphs.Build(body)));
        var found = ImmutableArray.CreateBuilder<AnnotatedConstructorType>();
        foreach (var (offset, depth, members) in sites)
        {
            // An instruction no path reaches has no stack to read.
            if (values.TryGetValue(offset, out var stack) && stack[stack.Length - depth] is { Kind: TypeSetKind.Types } value)
            {
                found.AddRange(value.Types.Select(type => new AnnotatedConstructorType(type, members)));
            }
        }
        return found.ToImmutable();
    }

    // The annotated values an instruction consumes, each as its depth from the top of the stack it reads (1 is the top),
    // with the members its annotation asks for.
    private IEnumerable<(int Depth, int Members)> Sites(CilInstruction instruction, MethodInstanceModel? owner)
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
            case CilOperation.Return when owner is not null && owner.Signature.ReturnType != CliValueKind.Void &&
                annotations.ReturnValue(owner.Definition.Key) is var returned && (returned & Constructors) != 0:
                yield return (1, returned);
                break;
        }
    }

    private static EntityKey FieldKey(CilOperand operand) => operand is CilOperand.FieldInstance field
        ? field.Value.Definition.Key
        : ((CilOperand.Entity)operand).Key;
}

// A type the program passes to a constructor annotation, and the members its annotations ask for, together: whether any
// asks for its non-public constructors, or for all its public ones; and the constructors a [DynamicDependency] names one
// by one.
internal sealed record AnnotatedConstructorType(CliTypeIdentity Type, int Members)
{
    // PublicParameterlessConstructor (1), PublicConstructors (3, which includes it) and NonPublicConstructors (4); All
    // (-1) sets every bit.
    public const int PublicParameterlessConstructor = 1;
    public const int PublicConstructors = 2 | PublicParameterlessConstructor;
    public const int NonPublicConstructors = 4;

    public ImmutableHashSet<EntityKey> Named { get; init; } = [];

    public bool NonPublic => (Members & NonPublicConstructors) != 0;

    public bool AllPublic => (Members & PublicConstructors) == PublicConstructors;

    public AnnotatedConstructorType With(AnnotatedConstructorType other) =>
        this with { Members = Members | other.Members, Named = Named.Union(other.Named) };
}
