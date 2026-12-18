// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using NetWasm.Compiler.Core;

namespace NetWasm.Compiler.Metadata;

// A type definition's members as its metadata lists them, in table order, each with the attributes reflection filters
// by: what a reflected type's member list is made from (RuntimeType's member cache reads the same rows).
public interface IReflectableMembers
{
    ReflectableTypeMembers Read(EntityKey type);
}

public sealed record ReflectableTypeMembers(
    ImmutableArray<ReflectableMethod> Methods,
    ImmutableArray<ReflectableField> Fields,
    ImmutableArray<ReflectableProperty> Properties,
    ImmutableArray<ReflectableEvent> Events,
    ImmutableArray<ReflectableNestedType> NestedTypes);

// A method or constructor: its attributes (MethodAttributes) and its own generic parameters' count.
public sealed record ReflectableMethod(EntityKey Key, string Name, int Attributes, int GenericArity);

// A field and its FieldAttributes.
public sealed record ReflectableField(EntityKey Key, string Name, int Attributes);

// A property and the accessors its row names; null where it has none.
public sealed record ReflectableProperty(string Name, EntityKey? Getter, EntityKey? Setter);

// An event and the accessors its row names.
public sealed record ReflectableEvent(string Name, EntityKey? Adder, EntityKey? Remover, EntityKey? Raiser);

// A nested type definition and its TypeAttributes.
public sealed record ReflectableNestedType(EntityKey Key, int Attributes);

public interface IReflectableMembersFactory
{
    IReflectableMembers Create(MetadataCompilationSnapshot metadata);
}

public sealed class ReflectableMembersFactory : IReflectableMembersFactory
{
    public IReflectableMembers Create(MetadataCompilationSnapshot metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return new ReflectableMembers(metadata.Assemblies.ToImmutableDictionary(assembly => assembly.Identity,
            assembly => assembly.Metadata));
    }
}

internal sealed class ReflectableMembers(
    ImmutableDictionary<AssemblyIdentity, MetadataAssemblySnapshot> sources) : IReflectableMembers
{
    private readonly ImmutableDictionary<AssemblyIdentity, MetadataAssemblySnapshot> _sources = sources ??
        throw new ArgumentNullException(nameof(sources));

    private readonly ConcurrentDictionary<EntityKey, ReflectableTypeMembers> _read = new();

    public ReflectableTypeMembers Read(EntityKey type) => _read.GetOrAdd(type, ReadType);

    private ReflectableTypeMembers ReadType(EntityKey type)
    {
        var reader = _sources[type.Assembly].Reader;
        var definition = reader.GetTypeDefinition((TypeDefinitionHandle)MetadataTokens.Handle(type.MetadataToken));
        EntityKey Key(EntityHandle handle) => new(type.Assembly, MetadataTokens.GetToken(handle));
        EntityKey? Optional(MethodDefinitionHandle handle) => handle.IsNil ? null : Key(handle);
        var methods = definition.GetMethods().Select(handle =>
        {
            var method = reader.GetMethodDefinition(handle);
            var header = reader.GetBlobReader(method.Signature).ReadSignatureHeader();
            var arity = header.IsGeneric ? method.GetGenericParameters().Count : 0;
            return new ReflectableMethod(Key(handle), reader.GetString(method.Name), (int)method.Attributes, arity);
        });
        var fields = definition.GetFields().Select(handle =>
        {
            var field = reader.GetFieldDefinition(handle);
            return new ReflectableField(Key(handle), reader.GetString(field.Name), (int)field.Attributes);
        });
        var properties = definition.GetProperties().Select(handle =>
        {
            var property = reader.GetPropertyDefinition(handle);
            var accessors = property.GetAccessors();
            return new ReflectableProperty(reader.GetString(property.Name), Optional(accessors.Getter),
                Optional(accessors.Setter));
        });
        var events = definition.GetEvents().Select(handle =>
        {
            var @event = reader.GetEventDefinition(handle);
            var accessors = @event.GetAccessors();
            return new ReflectableEvent(reader.GetString(@event.Name), Optional(accessors.Adder),
                Optional(accessors.Remover), Optional(accessors.Raiser));
        });
        var nested = definition.GetNestedTypes().Select(handle =>
            new ReflectableNestedType(Key(handle), (int)reader.GetTypeDefinition(handle).Attributes));
        return new([.. methods], [.. fields], [.. properties], [.. events], [.. nested]);
    }
}
