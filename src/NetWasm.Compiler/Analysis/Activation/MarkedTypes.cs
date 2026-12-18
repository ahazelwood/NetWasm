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

// Strategy: the types a program's trimming annotations mark, each with the DynamicallyAccessedMemberTypes they ask for, as
// the union over every source (the marked-members analysis). Every site is read in the IL that wrote it
// (IOriginalBodyReader), in the program's reached methods and the methods their bodies copied in (IAsWrittenMethodFinder),
// so the types found are the same at every optimization level: a Type parameter an O3 caller inlined, or a helper constant
// argument reduction specialized, still passes a parameter, which adds nothing. A site is an argument for a parameter, or a value stored to a
// field, that [DynamicallyAccessedMembers] marks with any member kinds; the types are every one the value can be
// (TypeSetFlow): a typeof, also after a generic method or type is specialized for its arguments, either arm of a
// conditional, a local assigned on several paths, a static field's stored values, an element of an array of typeofs. A
// value the flow cannot name (a Type parameter, an instance field or a call result) adds nothing: the annotation on its
// own source made that source's site add the type, as the trimmer checks annotations, one method at a time.
// A return value annotated the same way is a site of every value the method returns. A call to one of Type's member
// lookups (GetMethods, GetProperty, ...) is a site of its receiver, asking for the members its kind and constant
// BindingFlags can return (public and non-public both when the flags are not constant), as the trimmer's intrinsics
// read those calls. Beyond values: a generic argument for a generic parameter so annotated, every allocated type deriving
// from or implementing a type so annotated (its instances' GetType() is then answered), and the members a reachable
// method's [DynamicDependency] names, with constant type names resolved at build time (ConstantTypeNames), as the trimmer
// reads each of them. A marked type's base types are marked with what its own lists show of them (MemberMask.Inherited),
// so that walking BaseType answers as Type.BaseType's annotation promises.
// So the set holds only types the program hands to an annotated location, never every type it has, and each kind of
// member only where an annotation asks for it: non-public members only where a NonPublic* bit (or All) does.
internal sealed class MarkedTypes(
    ICalledMethodResolver calls,
    IDynamicallyAccessedMembersReader annotations,
    IOriginalBodyReader originals,
    IAsWrittenMethodFinder written,
    ITypeOperandResolver typeOperands,
    AnnotationSources sources,
    IBaseTypeResolver baseTypes)
{
    // Each method's types as written, by method, while the static fields hold what they held: its IL never changes.
    private readonly ConcurrentDictionary<string, (int Fields, ImmutableArray<MarkedType> Types)> _found =
        new(StringComparer.Ordinal);

    // What the program stores to its static fields, which a load of one reads.
    private readonly StaticTypeFields _fields = new();

    // Every type any round has found. A site an optimization later removes (a call inlined into its caller, where the
    // annotated parameter is gone) still passed its type as the program is written, so a type stays once found: the
    // set only grows, which also ends the reduction.
    private readonly Dictionary<CliTypeIdentity, MarkedType> _types = [];

    internal ImmutableArray<MarkedType> Find(ReachableProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        lock (_types)
        {
            return Grow(program);
        }
    }

    private ImmutableArray<MarkedType> Grow(ReachableProgram program)
    {
        var reached = program.Methods.Values.Concat(program.ConstructedMethods.Values).ToArray();
        var bodies = reached.SelectMany(written.Find)
            .DistinctBy(method => method.CanonicalName, StringComparer.Ordinal)
            .Select(method => (Method: method, Body: originals.Read(method)))
            .Where(method => method.Body is not null)
            .Select(method => (method.Method, Body: method.Body!))
            .ToArray();
        // A call's result is read through its callee's body as written, so the types found do not depend on whether an
        // optimization level folded or inlined the call (TypeSetFlow.Summary).
        var flow = new TypeSetFlow(calls, typeOperands, _fields, sources.Names, originals.Read);
        // The static fields first: a store can read another field, so until no store adds a type. Only a method that
        // names a type can store one; a field written only elsewhere holds what the walk cannot name there, and a type
        // passed that way was not marked, as the trimmer reports it.
        int version;
        do
        {
            version = _fields.Version;
            foreach (var (_, body) in bodies.Where(method => StoresTypes(method.Body.Graph.MethodBody)))
            {
                foreach (var (field, value) in flow.StaticStores(body))
                {
                    _fields.Store(field, value);
                }
            }
        }
        while (version != _fields.Version);
        foreach (var (method, body) in bodies)
        {
            if (!_found.TryGetValue(method.CanonicalName, out var found) || found.Fields != _fields.Version)
            {
                found = (_fields.Version, Read(flow, method, body));
                _found[method.CanonicalName] = found;
            }
            Add(found.Types);
        }
        Add(sources.Find(program, reached.Select(method => method.Method)));
        return [.. _types.Values.OrderBy(type => type.Type.CanonicalName, StringComparer.Ordinal)];
    }

    // Each type joins what it had, and passes what its lists show of its base types on to them.
    private void Add(IEnumerable<MarkedType> found)
    {
        foreach (var type in found)
        {
            var current = type;
            while (current is not null)
            {
                var before = _types.TryGetValue(current.Type, out var existing) ? existing : null;
                var joined = before is null ? current : before.With(current);
                if (before is not null && before.Members == joined.Members && before.Named.SetEquals(joined.Named) &&
                    before.NamedMembers.SetEquals(joined.NamedMembers))
                {
                    break;
                }
                _types[current.Type] = joined;
                var inherited = MemberMask.Inherited(current.Members);
                current = inherited != 0 && !current.Type.ContainsGenericParameters &&
                    current.Type.Shape is CliTypeShape.Named or CliTypeShape.GenericInstantiation or CliTypeShape.Primitive &&
                    baseTypes.Resolve(current.Type) is { } baseType
                    ? new MarkedType(baseType, inherited)
                    : null;
            }
        }
    }

    private static bool StoresTypes(CilMethodBody body) =>
        body.Instructions.Any(instruction => instruction.Operation == CilOperation.StoreStaticField) &&
        body.Instructions.Any(instruction => instruction.Operation is CilOperation.LoadTypeToken or
            CilOperation.LoadStaticField or CilOperation.LoadString);

    private ImmutableArray<MarkedType> Read(TypeSetFlow flow, MethodInstanceModel method, ValidatedControlFlowGraph body)
    {
        var sites = new List<(int Offset, int Depth, Func<ImmutableArray<TypeSetValue>, int> Members)>();
        foreach (var instruction in body.Graph.MethodBody.Instructions)
        {
            sites.AddRange(Sites(instruction, method)
                .Select(site => (instruction.Offset, site.Depth, site.Members)));
        }
        if (sites.Count == 0)
        {
            return [];
        }
        var values = flow.Analyze(body);
        var found = ImmutableArray.CreateBuilder<MarkedType>();
        foreach (var (offset, depth, members) in sites)
        {
            // An instruction no path reaches has no stack to read.
            if (values.TryGetValue(offset, out var stack) && stack[stack.Length - depth] is { Kind: TypeSetKind.Types } value &&
                members(stack) is var mask && mask != 0)
            {
                found.AddRange(value.Types.Select(type => new MarkedType(type, mask)));
            }
        }
        return found.ToImmutable();
    }

    // The annotated values an instruction consumes, each as its depth from the top of the stack it reads (1 is the top),
    // with the members its annotation asks for, read from the stack where they depend on a call's arguments.
    private IEnumerable<(int Depth, Func<ImmutableArray<TypeSetValue>, int> Members)> Sites(CilInstruction instruction,
        MethodInstanceModel owner)
    {
        switch (instruction.Operation)
        {
            case CilOperation.Call or CilOperation.CallVirtual or CilOperation.NewObject
                when calls.Resolve(instruction) is { } method:
                var count = method.Signature.ParameterSignatureTypes.Length;
                for (var parameter = 0; parameter < count; parameter++)
                {
                    var members = annotations.Read(AnnotationSite.Parameter(method.Definition.Key, parameter));
                    if (members != 0)
                    {
                        yield return (count - parameter, _ => members);
                    }
                }
                if (instruction.Operation != CilOperation.NewObject && TypeMemberLookups.Members(method) is { } lookup)
                {
                    yield return (count + 1, lookup);
                }
                break;
            case CilOperation.StoreField or CilOperation.StoreStaticField
                when annotations.Read(AnnotationSite.Field(FieldKey(instruction.Operand))) is var stored && stored != 0:
                yield return (1, _ => stored);
                break;
            case CilOperation.Return when owner.Signature.ReturnType != CliValueKind.Void &&
                annotations.Read(AnnotationSite.ReturnValue(owner.Definition.Key)) is var returned && returned != 0:
                yield return (1, _ => returned);
                break;
        }
    }

    private static EntityKey FieldKey(CilOperand operand) => operand is CilOperand.FieldInstance field
        ? field.Value.Definition.Key
        : ((CilOperand.Entity)operand).Key;
}

// A type the program passes to a [DynamicallyAccessedMembers] location, and the members its annotations ask for,
// together: the mask's union; the constructors a [DynamicDependency] names one by one (Named), which Activator reads as
// phase A did; and the other members it names one by one (NamedMembers: methods, fields, and properties and events by
// their first accessor).
internal sealed record MarkedType(CliTypeIdentity Type, int Members)
{
    // PublicParameterlessConstructor (1), PublicConstructors (3, which includes it) and NonPublicConstructors (4); All
    // (-1) sets every bit.
    public const int PublicParameterlessConstructor = 1;
    public const int PublicConstructors = 2 | PublicParameterlessConstructor;
    public const int NonPublicConstructors = 4;

    public ImmutableHashSet<EntityKey> Named { get; init; } = [];

    public ImmutableHashSet<EntityKey> NamedMembers { get; init; } = [];

    // Whether its marks keep any constructor, which is what Activator constructs and binds from.
    public bool MarksConstructors => (Members & (PublicParameterlessConstructor | NonPublicConstructors)) != 0 ||
        !Named.IsEmpty;

    public bool NonPublic => (Members & NonPublicConstructors) != 0;

    public bool AllPublic => (Members & PublicConstructors) == PublicConstructors;

    public MarkedType With(MarkedType other) => this with
    {
        Members = Members | other.Members,
        Named = Named.Union(other.Named),
        NamedMembers = NamedMembers.Union(other.NamedMembers),
    };
}
