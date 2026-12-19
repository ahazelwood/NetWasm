// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection.Metadata;
using NetWasm.Compiler.Analysis.Attributes;
using NetWasm.Compiler.Analysis.Constants;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Core.Types;
using NetWasm.Compiler.Metadata;

namespace NetWasm.Compiler.Analysis.Activation;

// Mediator: writes the tables CoreLib's MarkedMembers reads, in the settled program. Each call to one of its
// placeholders becomes a chain of cases over the program's marked types and their constructors (MarkedConstructorTable):
// Constructor(Type, int) gives a type's constructor descriptors by index; IsParamArray and DefaultValue answer what .NET's
// binder reads of a descriptor's parameters; Value boxes an enum or struct a marked constructor takes. A program that
// never reaches a placeholder gets no table, and one that does pays a comparison per marked type and a descriptor per
// marked constructor. The descriptors are the ones RuntimeMemberExecution.InvokeMarked runs, so they are also the
// member execution plan's: the reducer records them (MarkedMethodDescriptorSet) and the plan reads them through
// IMarkedMethodDescriptors, so the plan holds nothing else for InvokeMarked.
//
// As AnnotatedActivationReducer, each round answers the calls again from the method's own body, and a body whose
// tables are unchanged is left as it is.
internal sealed class MarkedMemberTableReducer(
    ICalledMethodResolver calls,
    MarkedMemberPlaceholders placeholders,
    MarkedTypes annotated,
    MarkedConstructorTable constructors,
    INullableTypeResolver nullableTypes,
    Func<ConstantTypeCode, CliTypeIdentity> primitives,
    IAttributeQueryBodyRewriter bodies,
    MarkedMemberList lists,
    CliTypeIdentity objectType,
    MarkedMethodDescriptorSet descriptors) : IReachableProgramReducer
{
    private readonly ICalledMethodResolver _calls = calls ?? throw new ArgumentNullException(nameof(calls));
    private readonly MarkedMemberPlaceholders _placeholders = placeholders ??
        throw new ArgumentNullException(nameof(placeholders));
    private readonly MarkedTypes _annotated = annotated ?? throw new ArgumentNullException(nameof(annotated));
    private readonly MarkedConstructorTable _constructors = constructors ??
        throw new ArgumentNullException(nameof(constructors));
    private readonly INullableTypeResolver _nullableTypes = nullableTypes ??
        throw new ArgumentNullException(nameof(nullableTypes));
    private readonly Func<ConstantTypeCode, CliTypeIdentity> _primitives = primitives ??
        throw new ArgumentNullException(nameof(primitives));
    private readonly IAttributeQueryBodyRewriter _bodies = bodies ?? throw new ArgumentNullException(nameof(bodies));
    private readonly MarkedMemberList _lists = lists ?? throw new ArgumentNullException(nameof(lists));
    private readonly CliTypeIdentity _objectType = objectType ?? throw new ArgumentNullException(nameof(objectType));
    private readonly MarkedMethodDescriptorSet _descriptors = descriptors ??
        throw new ArgumentNullException(nameof(descriptors));

    private readonly Dictionary<string, LoweredBody> _lowered = new(StringComparer.Ordinal);

    public ImmutableDictionary<string, CilMethodBody> Reduce(ReachableProgram program, ReachabilityRoots roots)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(roots);
        var result = ImmutableDictionary.CreateBuilder<string, CilMethodBody>(StringComparer.Ordinal);
        Tables? tables = null;
        // A known-argument copy carries the placeholder calls of the method it copies and runs in its callers' place: it is
        // lowered as well.
        foreach (var method in program.Methods.Values.Concat(program.ConstructedMethods.Values)
            .DistinctBy(body => body.Method.CanonicalName))
        {
            var name = method.Method.CanonicalName;
            var previous = _lowered.GetValueOrDefault(name) is { } lowered && !Calls(method.Body) ? lowered : null;
            var source = previous?.Source ?? method.Body;
            if (!Calls(source))
            {
                continue;
            }
            tables ??= Build(program);
            if (previous?.Key == tables.Key)
            {
                continue;
            }
            var next = new LoweredBody(source, Lower(source, tables), tables.Key);
            _lowered[name] = next;
            result.Add(name, next.Body);
        }
        return result.ToImmutable();
    }

    // Every marked type's constructors, and the value types they take that are not primitives.
    private Tables Build(ReachableProgram program)
    {
        var marked = _annotated.Find(program);
        var types = marked
            .Where(type => type.MarksConstructors && _constructors.Tabled(type.Type))
            .Select(type => (type.Type, Constructors: _constructors.Constructors(type)))
            .ToImmutableArray();
        var members = marked
            .Where(type => _lists.Listed(type.Type))
            .Select(type => (type.Type, type.Members, Entries: _lists.Entries(type)))
            .ToImmutableArray();
        var all = types.SelectMany(type => type.Constructors).ToImmutableArray();
        // The members whose parameters IsParamArray and DefaultValue answer for: the constructors CreateInstance binds
        // and the methods and constructors the member lists hold, whose lookups bind them the same way.
        var binding = all
            .Concat(members.SelectMany(type => type.Entries)
                .Where(entry => entry.Kind is MarkedMemberKind.Method or MarkedMemberKind.Constructor)
                .Select(entry => entry.Value)
                .OfType<MarkedMemberValue.Method>()
                .Select(method => _constructors.Facts(method.Value)))
            .Where(method => method.ParamArray || method.HasDefaults)
            .DistinctBy(method => method.Method.CanonicalName)
            .ToImmutableArray();
        _descriptors.Add(all.Select(constructor => constructor.Method));
        var values = all
            .SelectMany(constructor => constructor.Method.Signature.ParameterSignatureTypes)
            .Select(type => type.StackKind == CliValueKind.ManagedAddress ? type.ElementType! : type)
            .SelectMany(type => type.Shape == CliTypeShape.SzArray ? [type, type.ElementType!] : new[] { type })
            .Where(type => type.IsValueType && type.Shape != CliTypeShape.Primitive && !type.ContainsGenericParameters &&
                !IsNullable(type))
            .DistinctBy(type => type.CanonicalName)
            .OrderBy(type => type.CanonicalName, StringComparer.Ordinal)
            .ToImmutableArray();
        var key = string.Join(";", types.Select(type => type.Type.CanonicalName + "=" +
            string.Join(",", type.Constructors.Select(constructor => constructor.Method.CanonicalName)))) + "|" +
            string.Join(";", members.Select(type => type.Type.CanonicalName + "=" + type.Members + ":" +
                string.Join(",", type.Entries.Select(entry => entry.Kind + "/" + entry.Flags + "/" + entry.Value))));
        return new(types, all, binding, values, members, key);
    }

    private bool IsNullable(CliTypeIdentity type) => _nullableTypes.Resolve(type) is not null;

    private CilMethodBody Lower(CilMethodBody body, Tables tables)
    {
        var replacements = ImmutableDictionary.CreateBuilder<int, AttributeCilFragment>();
        var nextLocal = body.Locals.Length;
        foreach (var instruction in body.Instructions)
        {
            if (Placeholder(instruction) is not { } placeholder)
            {
                continue;
            }
            var fragment = placeholder.Kind switch
            {
                MarkedMemberPlaceholderKind.Constructor => Constructor(placeholder, tables, nextLocal),
                MarkedMemberPlaceholderKind.IsParamArray => IsParamArray(placeholder, tables, nextLocal),
                MarkedMemberPlaceholderKind.DefaultValue => DefaultValue(placeholder, tables, nextLocal),
                MarkedMemberPlaceholderKind.Members => Members(placeholder, tables, nextLocal),
                _ => Value(placeholder, tables, nextLocal),
            };
            replacements.Add(instruction.Offset, fragment);
            nextLocal += fragment.LocalTypes.Length;
        }
        return _bodies.Rewrite(body, replacements.ToImmutable()) with { OptimizesAgain = true };
    }

    // type, index -> object: the marked type's index-th constructor descriptor, null past its last; the Type itself for
    // a type no annotation marks.
    private static AttributeCilFragment Constructor(MarkedMemberPlaceholder placeholder, Tables tables, int firstLocal)
    {
        var fragment = new ActivationFragmentBuilder();
        var type = firstLocal;
        var index = firstLocal + 1;
        fragment.Emit(CilOperation.StoreLocal, new CilOperand.Index(index));
        fragment.Emit(CilOperation.StoreLocal, new CilOperand.Index(type));
        foreach (var (candidate, typeConstructors) in tables.Types)
        {
            var toNextType = fragment.Compare(type, candidate);
            for (var position = 0; position < typeConstructors.Length; position++)
            {
                var toNext = fragment.CompareIndex(index, position);
                fragment.LoadMethod(typeConstructors[position].Method);
                fragment.Exit(toNext);
            }
            fragment.Emit(CilOperation.LoadNull, new CilOperand.None());
            fragment.Exit(toNextType);
        }
        fragment.Emit(CilOperation.LoadLocal, new CilOperand.Index(type));
        return fragment.Build(placeholder.ArgumentTypes);
    }

    // type -> object: the marked type's member list (MarkedMemberList) as an object[] whose first element is a string:
    // four chars holding the type's mask a byte each, low first, then one char per following element, its kind << 7 |
    // its BindingFlags (and NamedOnly). Each other element loads its member: a method's, constructor's or field's
    // descriptor, a property's first accessor's, an event's adder, remover and raiser, a nested type. The Type itself for
    // a type no annotation marks. A char never reaches the surrogate range: a byte, or at most 0x7FF.
    private AttributeCilFragment Members(MarkedMemberPlaceholder placeholder, Tables tables, int firstLocal)
    {
        var fragment = new ActivationFragmentBuilder();
        var type = firstLocal;
        fragment.Emit(CilOperation.StoreLocal, new CilOperand.Index(type));
        foreach (var (candidate, mask, entries) in tables.Members)
        {
            var toNext = fragment.Compare(type, candidate);
            fragment.Emit(CilOperation.LoadInt32, new CilOperand.ConstantI4(entries.Length + 1));
            fragment.Emit(CilOperation.NewArray, new CilOperand.TypeIdentity(_objectType));
            var header = new System.Text.StringBuilder(4 + entries.Length);
            for (var shift = 0; shift < 32; shift += 8)
            {
                header.Append((char)((mask >> shift) & 0xFF));
            }
            foreach (var entry in entries)
            {
                header.Append((char)((int)entry.Kind << 7 | entry.Flags));
            }
            Store(fragment, 0, () => fragment.Emit(CilOperation.LoadString, new CilOperand.UserString(header.ToString())));
            for (var index = 0; index < entries.Length; index++)
            {
                switch (entries[index].Value)
                {
                    case MarkedMemberValue.Method method:
                        Store(fragment, index + 1, () => fragment.LoadMethod(method.Value));
                        break;
                    case MarkedMemberValue.Field field:
                        Store(fragment, index + 1, () => fragment.LoadField(field.Value));
                        break;
                    case MarkedMemberValue.Nested nested:
                        Store(fragment, index + 1, () => fragment.LoadType(nested.Value));
                        break;
                }
            }
            fragment.Exit(toNext);
        }
        fragment.Emit(CilOperation.LoadLocal, new CilOperand.Index(type));
        return fragment.Build(placeholder.ArgumentTypes);
    }

    // array -> array: stores what load pushes at the index.
    private static void Store(ActivationFragmentBuilder fragment, int index, Action load)
    {
        fragment.Emit(CilOperation.Duplicate, new CilOperand.None());
        fragment.Emit(CilOperation.LoadInt32, new CilOperand.ConstantI4(index));
        load();
        fragment.Emit(CilOperation.StoreArrayElementReference, new CilOperand.None());
    }

    // method -> bool: whether it is a marked constructor or listed method whose last parameter is a params array.
    private static AttributeCilFragment IsParamArray(MarkedMemberPlaceholder placeholder, Tables tables, int firstLocal)
    {
        var fragment = new ActivationFragmentBuilder();
        var method = firstLocal;
        fragment.Emit(CilOperation.StoreLocal, new CilOperand.Index(method));
        foreach (var constructor in tables.Binding.Where(constructor => constructor.ParamArray))
        {
            var toNext = fragment.CompareMethod(method, constructor.Method);
            fragment.Emit(CilOperation.LoadInt32, new CilOperand.ConstantI4(1));
            fragment.Exit(toNext);
        }
        fragment.Emit(CilOperation.LoadInt32, new CilOperand.ConstantI4(0));
        return fragment.Build(placeholder.ArgumentTypes);
    }

    // method, index, optional -> object: a marked constructor's or listed method's parameter's default constant, boxed
    // as the Constant table types it; the caller's optional argument (Missing.Value) for [Optional] without one; the
    // method itself for a parameter without either. Missing.Value comes in as an argument because this body is
    // rewritten: a comparison with typeof(Missing) in it, folded before the program first made Missing, would stay
    // folded (TypeSwitchFolder).
    private AttributeCilFragment DefaultValue(MarkedMemberPlaceholder placeholder, Tables tables, int firstLocal)
    {
        var fragment = new ActivationFragmentBuilder();
        var method = firstLocal;
        var index = firstLocal + 1;
        var optional = firstLocal + 2;
        fragment.Emit(CilOperation.StoreLocal, new CilOperand.Index(optional));
        fragment.Emit(CilOperation.StoreLocal, new CilOperand.Index(index));
        fragment.Emit(CilOperation.StoreLocal, new CilOperand.Index(method));
        foreach (var constructor in tables.Binding.Where(constructor => constructor.HasDefaults))
        {
            var toNextMethod = fragment.CompareMethod(method, constructor.Method);
            for (var position = 0; position < constructor.Defaults.Length; position++)
            {
                var value = constructor.Defaults[position];
                if (value.Kind == ParameterDefaultKind.None)
                {
                    continue;
                }
                var toNext = fragment.CompareIndex(index, position);
                LoadDefault(fragment, value, optional);
                fragment.Exit(toNext);
            }
            fragment.Emit(CilOperation.LoadLocal, new CilOperand.Index(method));
            fragment.Exit(toNextMethod);
        }
        fragment.Emit(CilOperation.LoadLocal, new CilOperand.Index(method));
        return fragment.Build(placeholder.ArgumentTypes);
    }

    private void LoadDefault(ActivationFragmentBuilder fragment, ParameterDefault value, int optional)
    {
        if (value.Kind == ParameterDefaultKind.Optional)
        {
            fragment.Emit(CilOperation.LoadLocal, new CilOperand.Index(optional));
            return;
        }
        switch (value.Value)
        {
            case null:
                fragment.Emit(CilOperation.LoadNull, new CilOperand.None());
                return;
            case string text:
                fragment.Emit(CilOperation.LoadString, new CilOperand.UserString(text));
                return;
            case long signed:
                fragment.Emit(CilOperation.LoadInt64, new CilOperand.ConstantI8(signed));
                break;
            case ulong unsigned:
                fragment.Emit(CilOperation.LoadInt64, new CilOperand.ConstantI8(unchecked((long)unsigned)));
                break;
            case float single:
                fragment.Emit(CilOperation.LoadFloat32, new CilOperand.ConstantF4(single));
                break;
            case double number:
                fragment.Emit(CilOperation.LoadFloat64, new CilOperand.ConstantF8(number));
                break;
            case bool flag:
                fragment.Emit(CilOperation.LoadInt32, new CilOperand.ConstantI4(flag ? 1 : 0));
                break;
            case char character:
                fragment.Emit(CilOperation.LoadInt32, new CilOperand.ConstantI4(character));
                break;
            case uint unsignedInt:
                fragment.Emit(CilOperation.LoadInt32, new CilOperand.ConstantI4(unchecked((int)unsignedInt)));
                break;
            default:
                // sbyte, byte, short, ushort and int fit an int32.
                fragment.Emit(CilOperation.LoadInt32, new CilOperand.ConstantI4(Convert.ToInt32(value.Value, System.Globalization.CultureInfo.InvariantCulture)));
                break;
        }
        fragment.Emit(CilOperation.Box, new CilOperand.TypeIdentity(_primitives(value.TypeCode)));
    }

    // type, bits -> object: a box of a value type a marked constructor takes: an enum holding bits, any other struct's
    // zero value. Any other Type is left as it is.
    private static AttributeCilFragment Value(MarkedMemberPlaceholder placeholder, Tables tables, int firstLocal)
    {
        var fragment = new ActivationFragmentBuilder();
        var type = firstLocal;
        var bits = firstLocal + 1;
        fragment.Emit(CilOperation.StoreLocal, new CilOperand.Index(bits));
        fragment.Emit(CilOperation.StoreLocal, new CilOperand.Index(type));
        foreach (var candidate in tables.Values)
        {
            var toNext = fragment.Compare(type, candidate);
            if (candidate.StackKind is CliValueKind.I4 or CliValueKind.I8)
            {
                // An enum: its value is its underlying integer, which an int32 holds unless the enum is 64-bit.
                fragment.Emit(CilOperation.LoadLocal, new CilOperand.Index(bits));
                if (candidate.StackKind == CliValueKind.I4)
                {
                    fragment.Emit(CilOperation.ConvertInt32, new CilOperand.None());
                }
            }
            else
            {
                fragment.Emit(CilOperation.DefaultValue, new CilOperand.TypeIdentity(candidate));
            }
            fragment.Emit(CilOperation.Box, new CilOperand.TypeIdentity(candidate));
            fragment.Exit(toNext);
        }
        fragment.Emit(CilOperation.LoadLocal, new CilOperand.Index(type));
        return fragment.Build(placeholder.ArgumentTypes);
    }

    private MarkedMemberPlaceholder? Placeholder(CilInstruction instruction) =>
        AnnotatedActivationApis.Called(_calls, instruction) is { } key ? _placeholders.Find(key) : null;

    private bool Calls(CilMethodBody body) => body.Instructions.Any(instruction => Placeholder(instruction) is not null);

    private sealed record LoweredBody(CilMethodBody Source, CilMethodBody Body, string Key);

    private sealed record Tables(
        ImmutableArray<(CliTypeIdentity Type, ImmutableArray<MarkedConstructor> Constructors)> Types,
        ImmutableArray<MarkedConstructor> Constructors,
        ImmutableArray<MarkedConstructor> Binding,
        ImmutableArray<CliTypeIdentity> Values,
        ImmutableArray<(CliTypeIdentity Type, int Mask, ImmutableArray<MarkedMemberEntry> Entries)> Members,
        string Key);
}

// The descriptors RuntimeMemberExecution.InvokeMarked may run: the members the program's annotations mark.
internal interface IMarkedMethodDescriptors
{
    bool Contains(MethodInstanceModel descriptor);
}

// The descriptors MarkedMemberTableReducer has written into a table: it adds them as it builds each round's tables, and
// the member planner reads them (MarkedMethodDescriptors). Rounds run in parallel, hence the lock.
internal sealed class MarkedMethodDescriptorSet
{
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);

    internal void Add(IEnumerable<MethodInstanceModel> descriptors)
    {
        lock (_names)
        {
            _names.UnionWith(descriptors.Select(descriptor => descriptor.CanonicalName));
        }
    }

    internal bool Contains(MethodInstanceModel descriptor)
    {
        lock (_names)
        {
            return _names.Contains(descriptor.CanonicalName);
        }
    }
}

internal sealed class MarkedMethodDescriptors(MarkedMethodDescriptorSet descriptors) : IMarkedMethodDescriptors
{
    private readonly MarkedMethodDescriptorSet _descriptors = descriptors ??
        throw new ArgumentNullException(nameof(descriptors));

    public bool Contains(MethodInstanceModel descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return _descriptors.Contains(descriptor);
    }
}

internal sealed class NoMarkedMethodDescriptors : IMarkedMethodDescriptors
{
    public static NoMarkedMethodDescriptors Instance { get; } = new();

    public bool Contains(MethodInstanceModel descriptor) => false;
}

internal enum MarkedMemberPlaceholderKind
{
    Constructor,
    IsParamArray,
    DefaultValue,
    Value,
    Members,
}

// A MarkedMembers placeholder, by its definition, and the types of its arguments, which its fragment keeps in locals.
internal sealed record MarkedMemberPlaceholder(MarkedMemberPlaceholderKind Kind, EntityKey Method,
    ImmutableArray<CliTypeIdentity> ArgumentTypes);

internal sealed class MarkedMemberPlaceholders(ImmutableArray<MarkedMemberPlaceholder> placeholders)
{
    internal MarkedMemberPlaceholder? Find(EntityKey method) =>
        placeholders.FirstOrDefault(placeholder => placeholder.Method == method);
}
