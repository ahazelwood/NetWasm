// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Metadata;

namespace NetWasm.Compiler.Analysis.Activation;

// Strategy: the members a marked type's annotations keep, listed as .NET's RuntimeType lists them for that reflected
// type, so that filtering the list by BindingFlags gives what desktop gives: methods, constructors, properties, events,
// fields and nested types, in that order (GetMembers'); within a kind the type's own members in metadata order, then each
// base type's. Desktop's member cache rules are applied here, once:
// - an inherited private member is left out, except a virtual method (an explicit interface implementation) no derived
//   method overrides;
// - a virtual method a more derived one overrides is hidden: a method declared virtual without newslot reuses the slot
//   of the nearest base method with its name and signature, and a newslot method opens a new one;
// - a property is hidden by a more derived property whose accessor overrides its accessor, or with its name and
//   signature; an event by a more derived event with its name;
// - an inherited property's or event's private accessors do not count, and one left with only private accessors is out;
// - constructors and nested types are never inherited; an interface lists its own members only.
// Each entry carries desktop's precalculated BindingFlags (RuntimeType.FilterPreCalculate), which the run-time filter
// compares with the caller's flags. A member is kept when the mask asks for its kind and visibility (all public
// constructors for PublicConstructors, the public parameterless one for PublicParameterlessConstructor) or when it is
// named one by one; one kept only by name is flagged, so a whole-kind list still refuses the type. Members outside the
// descriptors' reach are left out and documented: generic method definitions, an array's members (the runtime's), a
// delegate's and string's constructors (the runtime's).
internal sealed class MarkedMemberList(
    ITypeDefinitionResolver typeDefinitions,
    IBaseTypeResolver baseTypes,
    IMethodInstanceResolver methodInstances,
    ISymbolFormatter symbols,
    IMethodRepository methods,
    IDelegateTypeRecognizer delegates,
    IReflectableMembers members,
    ITypeIdentityResolver identities,
    IFieldRepository fields,
    AssemblyIdentity coreLibrary)
{
    // Desktop's BindingFlags bits.
    internal const int DeclaredOnly = 0x02;
    internal const int Instance = 0x04;
    internal const int Static = 0x08;
    internal const int Public = 0x10;
    internal const int NonPublic = 0x20;
    internal const int FlattenHierarchy = 0x40;

    // An entry kept only because a [DynamicDependency] names it.
    internal const int NamedOnly = 0x400;

    // MethodAttributes and FieldAttributes bits read here.
    private const int AccessMask = 0x7;
    private const int Private = 0x1;
    private const int PublicAccess = 0x6;
    private const int StaticAttribute = 0x10;
    private const int Literal = 0x40;
    private const int Virtual = 0x40;
    private const int NewSlot = 0x100;
    private const int RTSpecialName = 0x1000;
    private const int NestedVisibilityMask = 0x7;
    private const int NestedPublic = 0x2;
    private const int NestedFamily = 0x4;
    private const int NestedFamilyOrAssembly = 0x7;

    // Whether a marked type can have a member list: one the descriptors name (not an open, pointer, by-reference or
    // function pointer type, not an array).
    internal bool Listed(CliTypeIdentity type) =>
        type.Shape is CliTypeShape.Primitive or CliTypeShape.Named or CliTypeShape.GenericInstantiation &&
        !type.ContainsGenericParameters &&
        !(type.Shape == CliTypeShape.Named && typeDefinitions.ResolveTypeIdentity(type).GenericArity > 0);

    internal ImmutableArray<MarkedMemberEntry> Entries(MarkedType marked)
    {
        // The caller lists only types Listed accepts.
        var type = marked.Type;
        var definition = typeDefinitions.ResolveTypeIdentity(type);
        var levels = Levels(type, definition.IsInterface);
        var entries = ImmutableArray.CreateBuilder<MarkedMemberEntry>();
        var mask = marked.Members;
        if ((mask & (MemberMask.PublicMethods | MemberMask.NonPublicMethods)) != 0 || marked.NamedMembers.Count > 0)
        {
            Methods(marked, levels, definition.IsInterface, entries);
        }
        if ((mask & (MemberMask.PublicParameterlessConstructor | MemberMask.NonPublicConstructors)) != 0 ||
            !marked.Named.IsEmpty)
        {
            Constructors(marked, definition, entries);
        }
        if ((mask & (MemberMask.PublicProperties | MemberMask.NonPublicProperties)) != 0 || marked.NamedMembers.Count > 0)
        {
            Properties(marked, levels, entries);
        }
        if ((mask & (MemberMask.PublicEvents | MemberMask.NonPublicEvents)) != 0 || marked.NamedMembers.Count > 0)
        {
            Events(marked, levels, entries);
        }
        if ((mask & (MemberMask.PublicFields | MemberMask.NonPublicFields)) != 0 || marked.NamedMembers.Count > 0)
        {
            Fields(marked, levels, entries);
        }
        if ((mask & (MemberMask.PublicNestedTypes | MemberMask.NonPublicNestedTypes)) != 0)
        {
            // A nested type of a generic type is a generic type definition, which no Type names here.
            foreach (var nested in definition.GenericArity > 0 ? ImmutableArray<ReflectableNestedType>.Empty : levels[0].Members.NestedTypes)
            {
                var isPublic = (nested.Attributes & NestedVisibilityMask) == NestedPublic;
                var identity = identities.GetTypeIdentity(nested.Key);
                if ((mask & (isPublic ? MemberMask.PublicNestedTypes : MemberMask.NonPublicNestedTypes)) != 0 &&
                    typeDefinitions.ResolveTypeIdentity(identity).GenericArity == 0)
                {
                    entries.Add(new(MarkedMemberKind.NestedType, (isPublic ? Public : NonPublic) | Instance,
                        new MarkedMemberValue.Nested(identity)));
                }
            }
        }
        return entries.ToImmutable();
    }

    // The type, then each base type, closed: an interface has its own level only.
    private List<(CliTypeIdentity Type, TypeDefinitionModel Definition, ReflectableTypeMembers Members)> Levels(
        CliTypeIdentity type, bool isInterface)
    {
        var levels = new List<(CliTypeIdentity, TypeDefinitionModel, ReflectableTypeMembers)>();
        for (CliTypeIdentity? current = type; current is not null; current = isInterface ? null : baseTypes.Resolve(current))
        {
            var definition = typeDefinitions.ResolveTypeIdentity(current);
            var read = members.Read(definition.Key);
            levels.Add((current, definition, definition.Key.Assembly == coreLibrary ? Visible(read) : read));
        }
        return levels;
    }

    // The core library's members a program can name: its public and protected ones. Its private and internal members
    // are NetWasm's own implementation, which desktop's core library does not have, so no list shows them.
    internal static ReflectableTypeMembers Visible(ReflectableTypeMembers read)
    {
        var methods = read.Methods.Where(method => Visible(method.Attributes)).ToImmutableArray();
        var kept = methods.Select(method => method.Key).ToHashSet();
        EntityKey? Kept(EntityKey? accessor) => accessor is { } key && kept.Contains(key) ? key : null;
        return new(methods,
            [.. read.Fields.Where(field => Visible(field.Attributes))],
            [.. read.Properties.Select(property => property with { Getter = Kept(property.Getter), Setter = Kept(property.Setter) })
                .Where(property => property.Getter is not null || property.Setter is not null)],
            [.. read.Events.Where(item => Kept(item.Adder) is not null)
                .Select(item => item with { Remover = Kept(item.Remover), Raiser = Kept(item.Raiser) })],
            [.. read.NestedTypes.Where(nested => (nested.Attributes & NestedVisibilityMask) is NestedPublic or
                NestedFamily or NestedFamilyOrAssembly)]);
    }

    // Public (6), Family (4) or FamORAssem (5), for methods and fields alike.
    private static bool Visible(int attributes) => (attributes & AccessMask) is PublicAccess or 4 or 5;

    private void Methods(MarkedType marked,
        List<(CliTypeIdentity Type, TypeDefinitionModel Definition, ReflectableTypeMembers Members)> levels,
        bool isInterface, ImmutableArray<MarkedMemberEntry>.Builder entries)
    {
        // The name and signature of each slot a more derived override took.
        var overridden = new HashSet<string>(System.StringComparer.Ordinal);
        for (var level = 0; level < levels.Count; level++)
        {
            var (type, _, list) = levels[level];
            var inherited = level > 0;
            foreach (var method in list.Methods)
            {
                if ((method.Attributes & RTSpecialName) != 0 || method.GenericArity > 0)
                {
                    continue;
                }
                var isVirtual = (method.Attributes & Virtual) != 0 && !isInterface;
                if (inherited && (method.Attributes & AccessMask) == Private && !isVirtual)
                {
                    continue;
                }
                var instance = MethodOf(method.Key, type);
                if (isVirtual)
                {
                    var slot = method.Name + Signature(instance);
                    var newSlot = (method.Attributes & NewSlot) != 0;
                    if (overridden.Contains(slot))
                    {
                        if (newSlot)
                        {
                            overridden.Remove(slot);
                        }
                        continue;
                    }
                    if (!newSlot)
                    {
                        overridden.Add(slot);
                    }
                }
                Add(entries, marked, MarkedMemberKind.Method, method.Attributes, inherited, MemberMask.PublicMethods,
                    MemberMask.NonPublicMethods, method.Key, new MarkedMemberValue.Method(instance));
            }
        }
    }

    private void Constructors(MarkedType marked, TypeDefinitionModel definition,
        ImmutableArray<MarkedMemberEntry>.Builder entries)
    {
        var type = marked.Type;
        if (definition.IsInterface || type.CanonicalName == "primitive:string" || delegates.Recognize(type))
        {
            return;
        }
        foreach (var method in members.Read(definition.Key).Methods)
        {
            if ((method.Attributes & RTSpecialName) == 0 || method.Name is not (".ctor" or ".cctor"))
            {
                continue;
            }
            var isPublic = (method.Attributes & AccessMask) == PublicAccess;
            var instance = MethodOf(method.Key, type);
            var kept = isPublic
                ? (marked.Members & MemberMask.PublicConstructors) == MemberMask.PublicConstructors ||
                    (marked.Members & MemberMask.PublicParameterlessConstructor) != 0 &&
                    (method.Attributes & StaticAttribute) == 0 && instance.Signature.ParameterSignatureTypes.IsEmpty
                : (marked.Members & MemberMask.NonPublicConstructors) != 0;
            var named = !kept && marked.Named.Contains(method.Key);
            if (kept || named)
            {
                entries.Add(new(MarkedMemberKind.Constructor, Flags(method.Attributes, false) | (named ? NamedOnly : 0),
                    new MarkedMemberValue.Method(instance)));
            }
        }
    }

    private void Properties(MarkedType marked,
        List<(CliTypeIdentity Type, TypeDefinitionModel Definition, ReflectableTypeMembers Members)> levels,
        ImmutableArray<MarkedMemberEntry>.Builder entries)
    {
        var overridden = new HashSet<string>(System.StringComparer.Ordinal);
        var seen = new HashSet<string>(System.StringComparer.Ordinal);
        for (var level = 0; level < levels.Count; level++)
        {
            var (type, _, list) = levels[level];
            var inherited = level > 0;
            var byKey = ByKey(list);
            foreach (var property in list.Properties)
            {
                var getter = Accessor(property.Getter, inherited, byKey);
                var setter = Accessor(property.Setter, inherited, byKey);
                if (getter is null && setter is null)
                {
                    continue;
                }
                var first = (getter ?? setter)!;
                var getterInstance = getter is null ? null : MethodOf(getter.Key, type);
                var setterInstance = setter is null ? null : MethodOf(setter.Key, type);
                // The slot check reads the public accessor, as desktop's GetGetMethod() ?? GetSetMethod() does.
                var slotAccessor = getter is { } g && (g.Attributes & AccessMask) == PublicAccess ? (g, getterInstance!)
                    : setter is { } s && (s.Attributes & AccessMask) == PublicAccess ? (s, setterInstance!)
                    : default;
                if (slotAccessor.Item1 is { } accessor && (accessor.Attributes & Virtual) != 0)
                {
                    var slot = accessor.Name + Signature(slotAccessor.Item2);
                    var newSlot = (accessor.Attributes & NewSlot) != 0;
                    if (overridden.Contains(slot))
                    {
                        if (newSlot)
                        {
                            overridden.Remove(slot);
                        }
                        continue;
                    }
                    if (!newSlot)
                    {
                        overridden.Add(slot);
                    }
                }
                var signature = property.Name + "|" + PropertySignature(getterInstance, setterInstance);
                if (!seen.Add(signature))
                {
                    continue;
                }
                var attributes = Composed(getter, setter, null);
                Add(entries, marked, MarkedMemberKind.Property, attributes, inherited, MemberMask.PublicProperties,
                    MemberMask.NonPublicProperties, first.Key,
                    new MarkedMemberValue.Method(getterInstance ?? setterInstance!));
            }
        }
    }

    private void Events(MarkedType marked,
        List<(CliTypeIdentity Type, TypeDefinitionModel Definition, ReflectableTypeMembers Members)> levels,
        ImmutableArray<MarkedMemberEntry>.Builder entries)
    {
        var seen = new HashSet<string>(System.StringComparer.Ordinal);
        for (var level = 0; level < levels.Count; level++)
        {
            var (type, _, list) = levels[level];
            var inherited = level > 0;
            var byKey = ByKey(list);
            foreach (var @event in list.Events)
            {
                var adder = Accessor(@event.Adder, inherited, byKey);
                var remover = Accessor(@event.Remover, inherited, byKey);
                var raiser = Accessor(@event.Raiser, inherited, byKey);
                if (adder is null && remover is null && raiser is null || !seen.Add(@event.Name))
                {
                    continue;
                }
                // The event's name is its adder's without "add_", as C# and VB write it; one whose adder another
                // language names otherwise has no entry, as its name could not be read back.
                if (adder is null || adder.Name != "add_" + @event.Name)
                {
                    continue;
                }
                var attributes = Composed(adder, remover, raiser);
                var before = entries.Count;
                Add(entries, marked, MarkedMemberKind.Event, attributes, inherited, MemberMask.PublicEvents,
                    MemberMask.NonPublicEvents, adder.Key, new MarkedMemberValue.Method(MethodOf(adder.Key, type)));
                if (entries.Count == before)
                {
                    continue;
                }
                entries.Add(new(MarkedMemberKind.Accessor, 0, Load(remover, type)));
                entries.Add(new(MarkedMemberKind.Accessor, 0, Load(raiser, type)));
            }
        }
    }

    private void Fields(MarkedType marked,
        List<(CliTypeIdentity Type, TypeDefinitionModel Definition, ReflectableTypeMembers Members)> levels,
        ImmutableArray<MarkedMemberEntry>.Builder entries)
    {
        for (var level = 0; level < levels.Count; level++)
        {
            var (type, _, list) = levels[level];
            var inherited = level > 0;
            // As the runtime lays a type's fields out: instance fields, then static ones, then constants (literal
            // fields, which have no storage), each in metadata order.
            foreach (var field in list.Fields.OrderBy(field => (field.Attributes & Literal) != 0 ? 2
                : (field.Attributes & StaticAttribute) != 0 ? 1 : 0))
            {
                if (inherited && (field.Attributes & AccessMask) == Private)
                {
                    continue;
                }
                Add(entries, marked, MarkedMemberKind.Field, field.Attributes, inherited, MemberMask.PublicFields,
                    MemberMask.NonPublicFields, field.Key, new MarkedMemberValue.Field(Field(type, field.Key)));
            }
        }
    }

    // A field of the type, its signature closed over the type's generic arguments (as RuntimeTypeMethodLookupReducer
    // closes the fields it answers with).
    private FieldInstanceModel Field(CliTypeIdentity type, EntityKey key)
    {
        var definition = fields.GetField(key);
        return new FieldInstanceModel(definition, type,
            definition.SignatureType.Substitute(type.Shape == CliTypeShape.GenericInstantiation ? type.TypeArguments : []));
    }

    // Adds a member the mask or a name keeps.
    private static void Add(ImmutableArray<MarkedMemberEntry>.Builder entries, MarkedType marked, MarkedMemberKind kind,
        int attributes, bool inherited, int publicBit, int nonPublicBit, EntityKey key, MarkedMemberValue value)
    {
        var isPublic = (attributes & AccessMask) == PublicAccess;
        var kept = (marked.Members & (isPublic ? publicBit : nonPublicBit)) != 0;
        if (!kept && !marked.NamedMembers.Contains(key))
        {
            return;
        }
        entries.Add(new(kind, Flags(attributes, inherited) | (kept ? 0 : NamedOnly), value));
    }

    // RuntimeType.FilterPreCalculate.
    private static int Flags(int attributes, bool inherited)
    {
        var isStatic = (attributes & StaticAttribute) != 0;
        var flags = ((attributes & AccessMask) == PublicAccess ? Public : NonPublic) | (isStatic ? Static : Instance);
        return inherited ? flags | DeclaredOnly | (isStatic ? FlattenHierarchy : 0) : flags;
    }

    // A property's or event's accessors' composed attributes, as Associates.AssignAssociates composes them: public
    // when any is, static when any is, and otherwise the access of a non-private one, or private.
    private static int Composed(ReflectableMethod? first, ReflectableMethod? second, ReflectableMethod? third)
    {
        var accessors = new[] { first, second, third }.Where(accessor => accessor is not null).Select(accessor => accessor!)
            .ToArray();
        var access = accessors.Any(accessor => (accessor.Attributes & AccessMask) == PublicAccess) ? PublicAccess
            : accessors.Any(accessor => (accessor.Attributes & AccessMask) != Private) ? 0x3
            : Private;
        return access | (accessors.Any(accessor => (accessor.Attributes & StaticAttribute) != 0) ? StaticAttribute : 0);
    }

    // An accessor as a reflected type sees it: an inherited private one is not there.
    private static ReflectableMethod? Accessor(EntityKey? key, bool inherited,
        Dictionary<EntityKey, ReflectableMethod> byKey)
    {
        if (key is not { } found)
        {
            return null;
        }
        var method = byKey[found];
        return inherited && (method.Attributes & AccessMask) == Private ? null : method;
    }

    // A level's methods by key, so that finding each accessor is one lookup, not a walk of the type's methods.
    private static Dictionary<EntityKey, ReflectableMethod> ByKey(ReflectableTypeMembers list)
    {
        var byKey = new Dictionary<EntityKey, ReflectableMethod>(list.Methods.Length);
        foreach (var method in list.Methods)
        {
            byKey[method.Key] = method;
        }
        return byKey;
    }

    // An event's remover or raiser, or none.
    private MarkedMemberValue.Method? Load(ReflectableMethod? accessor, CliTypeIdentity type) =>
        accessor is null ? null : new(MethodOf(accessor.Key, type));

    private MethodInstanceModel MethodOf(EntityKey method, CliTypeIdentity type) =>
        methodInstances.ResolveMethodInstance(method.Assembly, method.MetadataToken,
            symbols.Format(methods.GetMethod(method)), 0,
            new CliGenericContext(type.Shape == CliTypeShape.GenericInstantiation ? type.TypeArguments : [], []));

    private static string Signature(MethodInstanceModel method) =>
        "(" + string.Join(",", method.Signature.ParameterSignatureTypes.Select(type => type.CanonicalName)) + ")" +
        method.Signature.ReturnSignatureType.CanonicalName;

    // A property's type and index parameters, from its getter or else its setter.
    private static string PropertySignature(MethodInstanceModel? getter, MethodInstanceModel? setter)
    {
        if (getter is not null)
        {
            return Signature(getter);
        }
        var parameters = setter!.Signature.ParameterSignatureTypes;
        return "(" + string.Join(",", parameters.SkipLast(1).Select(type => type.CanonicalName)) + ")" +
            parameters[^1].CanonicalName;
    }
}

internal enum MarkedMemberKind
{
    Method = 0,
    Constructor = 1,
    Property = 2,
    Event = 3,
    Field = 4,
    NestedType = 5,
    // An event's remover and raiser, after its adder's entry.
    Accessor = 6,
}

// One slot of a marked type's member list: what it is, its precalculated BindingFlags (and NamedOnly), and what loads
// it, null for an accessor an event lacks.
internal sealed record MarkedMemberEntry(MarkedMemberKind Kind, int Flags, MarkedMemberValue? Value);

internal abstract record MarkedMemberValue
{
    public sealed record Method(MethodInstanceModel Value) : MarkedMemberValue;

    public sealed record Field(FieldInstanceModel Value) : MarkedMemberValue;

    public sealed record Nested(CliTypeIdentity Value) : MarkedMemberValue;
}

// .NET's DynamicallyAccessedMemberTypes, as the int its attribute's blob holds.
internal static class MemberMask
{
    public const int PublicParameterlessConstructor = 0x0001;
    public const int PublicConstructors = 0x0002 | PublicParameterlessConstructor;
    public const int NonPublicConstructors = 0x0004;
    public const int PublicMethods = 0x0008;
    public const int NonPublicMethods = 0x0010;
    public const int PublicFields = 0x0020;
    public const int NonPublicFields = 0x0040;
    public const int PublicNestedTypes = 0x0080;
    public const int NonPublicNestedTypes = 0x0100;
    public const int PublicProperties = 0x0200;
    public const int NonPublicProperties = 0x0400;
    public const int PublicEvents = 0x0800;
    public const int NonPublicEvents = 0x1000;
    public const int Interfaces = 0x2000;

    // What a base type of a type with this mask is marked with: the public methods, fields, properties and events
    // (which the type's own lists show as inherited) and every *WithInherited request, as the trimmer annotates
    // Type.BaseType. All stays All.
    public static int Inherited(int mask)
    {
        if (mask == -1)
        {
            return -1;
        }
        var inherited = mask & (PublicMethods | PublicFields | PublicProperties | PublicEvents | Interfaces);
        foreach (var (bit, kind) in WithInheritedKinds)
        {
            if ((mask & bit) != 0)
            {
                inherited |= bit | kind;
            }
        }
        return inherited;
    }

    // Each *WithInherited bit beyond its kind, and the kind it asks of every base type.
    private static readonly (int Bit, int Kind)[] WithInheritedKinds =
    [
        (0x4000, NonPublicConstructors), (0x8000, NonPublicMethods), (0x10000, NonPublicFields),
        (0x20000, NonPublicNestedTypes), (0x40000, NonPublicProperties), (0x80000, NonPublicEvents),
        (0x100000, PublicConstructors), (0x200000, PublicNestedTypes),
    ];
}
