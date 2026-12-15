// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using NetWasm.Compiler.Core;

namespace NetWasm.Compiler.Metadata;

// The DynamicallyAccessedMemberTypes a declaration states with .NET's trimming annotation, [DynamicallyAccessedMembers(...)],
// as the value its one constructor argument holds (0 where it states none), and the members [DynamicDependency] names.
public interface IDynamicallyAccessedMembersReader
{
    // A method definition's parameter, numbered from 0 as the signature lists them (an instance method's this is not
    // one).
    int Parameter(EntityKey method, int parameter);

    int Field(EntityKey field);

    // A method definition's return value ([return: DynamicallyAccessedMembers]).
    int ReturnValue(EntityKey method);

    // A generic type's or method's definition's generic parameter, by position.
    int GenericParameter(EntityKey owner, int index);

    // A type definition's own annotation, which every type deriving from or implementing it has.
    int Type(EntityKey type);

    // Every type definition with an annotation of its own, in every assembly.
    ImmutableArray<EntityKey> AnnotatedTypes();

    // A method's (or constructor's) [DynamicDependency] attributes.
    ImmutableArray<DynamicDependency> DynamicDependencies(EntityKey method);
}

// One [DynamicDependency]: the member it names by signature ("#ctor(System.Int32)", "Name"), or the kinds of member, and
// the type that has them: by name (with its assembly, or a typeof's assembly-qualified name), or the attribute's own
// member's type when Type is null.
public sealed record DynamicDependency(string? Signature, int MemberTypes, string? Type, string? Assembly);

public interface IDynamicallyAccessedMembersReaderFactory
{
    IDynamicallyAccessedMembersReader Create(MetadataCompilationSnapshot metadata);
}

public sealed class DynamicallyAccessedMembersReaderFactory : IDynamicallyAccessedMembersReaderFactory
{
    public IDynamicallyAccessedMembersReader Create(MetadataCompilationSnapshot metadata) =>
        new DynamicallyAccessedMembersReader(
            metadata.Assemblies.ToImmutableDictionary(assembly => assembly.Identity, assembly => assembly.Metadata));
}

// Reads each declaration once. The attributes are matched by their namespace and name, wherever they are defined:
// CoreLib defines them, and a library built for .NET Standard 2.0 may carry its own internal copies, which the trimmer
// honors in the same way. A blob in any other shape than the attribute's (a library's broken lookalike) marks nothing:
// read as something else, it would mark the wrong members, and failing the build would fail every app using that
// library. A type it would have marked is then unmarked, and CreateInstance throws PlatformNotSupportedException for it.
internal sealed class DynamicallyAccessedMembersReader(
    ImmutableDictionary<AssemblyIdentity, MetadataAssemblySnapshot> sources) : IDynamicallyAccessedMembersReader
{
    private const string Namespace = "System.Diagnostics.CodeAnalysis";
    private const string Name = "DynamicallyAccessedMembersAttribute";
    private const string DependencyName = "DynamicDependencyAttribute";

    // Each method's return value (at 0) and parameters (from 1).
    private readonly ConcurrentDictionary<EntityKey, ImmutableArray<int>> _parameters = new();
    private readonly ConcurrentDictionary<EntityKey, ImmutableArray<DynamicDependency>> _dependencies = new();
    private ImmutableArray<EntityKey>? _annotatedTypes;

    public int Parameter(EntityKey method, int parameter)
    {
        var flags = _parameters.GetOrAdd(method, Read);
        return parameter + 1 < flags.Length ? flags[parameter + 1] : 0;
    }

    public int ReturnValue(EntityKey method)
    {
        var flags = _parameters.GetOrAdd(method, Read);
        return flags.IsEmpty ? 0 : flags[0];
    }

    public int Field(EntityKey field)
    {
        var reader = sources[field.Assembly].Reader;
        var definition = reader.GetFieldDefinition((FieldDefinitionHandle)MetadataTokens.Handle(field.MetadataToken));
        return Flags(reader, definition.GetCustomAttributes());
    }

    public int Type(EntityKey type)
    {
        var reader = sources[type.Assembly].Reader;
        return Flags(reader, reader.GetTypeDefinition((TypeDefinitionHandle)MetadataTokens.Handle(type.MetadataToken))
            .GetCustomAttributes());
    }

    public ImmutableArray<EntityKey> AnnotatedTypes() => _annotatedTypes ??= [.. sources
        .OrderBy(source => source.Key.Name, StringComparer.Ordinal)
        .SelectMany(source => source.Value.Reader.TypeDefinitions
            .Where(handle => Flags(source.Value.Reader, source.Value.Reader.GetTypeDefinition(handle).GetCustomAttributes()) != 0)
            .Select(handle => new EntityKey(source.Key, MetadataTokens.GetToken(handle))))];

    public int GenericParameter(EntityKey owner, int index)
    {
        var reader = sources[owner.Assembly].Reader;
        var handle = MetadataTokens.EntityHandle(owner.MetadataToken);
        var parameters = handle.Kind switch
        {
            HandleKind.TypeDefinition => reader.GetTypeDefinition((TypeDefinitionHandle)handle).GetGenericParameters(),
            HandleKind.MethodDefinition => reader.GetMethodDefinition((MethodDefinitionHandle)handle).GetGenericParameters(),
            _ => default,
        };
        return index < parameters.Count
            ? Flags(reader, reader.GetGenericParameter(parameters[index]).GetCustomAttributes())
            : 0;
    }

    public ImmutableArray<DynamicDependency> DynamicDependencies(EntityKey method) =>
        _dependencies.GetOrAdd(method, ReadDependencies);

    // The return value's and every parameter's flags, by sequence: one without a Param row, or without the attribute,
    // has 0. A method the runtime provides (a multidimensional array's accessors, a runtime-async resumer) has no
    // definition row, and no annotations.
    private ImmutableArray<int> Read(EntityKey method)
    {
        if (!IsMethodDefinition(method))
        {
            return [];
        }
        var reader = sources[method.Assembly].Reader;
        var definition = reader.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.Handle(method.MetadataToken));
        var signature = reader.GetBlobReader(definition.Signature);
        if (signature.ReadSignatureHeader().IsGeneric)
        {
            signature.ReadCompressedInteger();
        }
        var flags = new int[signature.ReadCompressedInteger() + 1];
        foreach (var handle in definition.GetParameters())
        {
            var parameter = reader.GetParameter(handle);
            // Sequence 0 is the return value; a parameter's is its position from 1.
            if (parameter.SequenceNumber < flags.Length)
            {
                flags[parameter.SequenceNumber] = Flags(reader, parameter.GetCustomAttributes());
            }
        }
        return [.. flags];
    }

    private static bool IsMethodDefinition(EntityKey method) =>
        (method.MetadataToken & unchecked((int)0xFF000000)) == 0x06000000;

    private static int Flags(MetadataReader reader, CustomAttributeHandleCollection attributes)
    {
        foreach (var handle in attributes)
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (!AttributeName.Is(reader, attribute.Constructor, Namespace, Name))
            {
                continue;
            }
            // The blob is the prolog (0x0001), the one fixed argument (the enum's 32-bit value) and no named arguments.
            var value = reader.GetBlobReader(attribute.Value);
            if (value.Length != 8 || value.ReadUInt16() != 1)
            {
                return 0;
            }
            var members = value.ReadInt32();
            return value.ReadUInt16() == 0 ? members : 0;
        }
        return 0;
    }

    // Each [DynamicDependency] of one of its five constructors: (signature), (signature, Type), (signature, typeName,
    // assemblyName), (memberTypes, Type) and (memberTypes, typeName, assemblyName). A typeof is written as its
    // assembly-qualified name. An attribute of any other shape names nothing.
    private ImmutableArray<DynamicDependency> ReadDependencies(EntityKey method)
    {
        if (!IsMethodDefinition(method))
        {
            return [];
        }
        var reader = sources[method.Assembly].Reader;
        var definition = reader.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.Handle(method.MetadataToken));
        var found = ImmutableArray.CreateBuilder<DynamicDependency>();
        foreach (var handle in definition.GetCustomAttributes())
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (!AttributeName.Is(reader, attribute.Constructor, Namespace, DependencyName))
            {
                continue;
            }
            try
            {
                var kinds = ArgumentKinds(reader, attribute.Constructor);
                var value = reader.GetBlobReader(attribute.Value);
                if (value.ReadUInt16() != 1)
                {
                    continue;
                }
                var strings = new List<string?>();
                var members = 0;
                foreach (var kind in kinds)
                {
                    if (kind == ArgumentKind.Members)
                    {
                        members = value.ReadInt32();
                    }
                    else
                    {
                        strings.Add(value.ReadSerializedString());
                    }
                }
                DynamicDependency? dependency = kinds switch
                {
                    [ArgumentKind.String] => new(strings[0], 0, null, null),
                    [ArgumentKind.String, ArgumentKind.Type] => new(strings[0], 0, strings[1], null),
                    [ArgumentKind.String, ArgumentKind.String, ArgumentKind.String] =>
                        new(strings[0], 0, strings[1], strings[2]),
                    [ArgumentKind.Members, ArgumentKind.Type] => new(null, members, strings[0], null),
                    [ArgumentKind.Members, ArgumentKind.String, ArgumentKind.String] =>
                        new(null, members, strings[0], strings[1]),
                    _ => null,
                };
                if (dependency is not null)
                {
                    found.Add(dependency);
                }
            }
            catch (BadImageFormatException)
            {
                // A blob shorter than its constructor's arguments: none of the attribute's shapes either.
            }
        }
        return found.ToImmutable();
    }

    // The kinds of a constructor's parameters: a string, a System.Type (written as a string) or an enum (an int32).
    private static ImmutableArray<ArgumentKind> ArgumentKinds(MetadataReader reader, EntityHandle constructor)
    {
        var signature = reader.GetBlobReader(constructor.Kind == HandleKind.MethodDefinition
            ? reader.GetMethodDefinition((MethodDefinitionHandle)constructor).Signature
            : reader.GetMemberReference((MemberReferenceHandle)constructor).Signature);
        signature.ReadSignatureHeader();
        var count = signature.ReadCompressedInteger();
        // A constructor returns void.
        signature.ReadSignatureTypeCode();
        var kinds = ImmutableArray.CreateBuilder<ArgumentKind>(count);
        for (var index = 0; index < count; index++)
        {
            switch (signature.ReadSignatureTypeCode())
            {
                case SignatureTypeCode.String:
                    kinds.Add(ArgumentKind.String);
                    break;
                case SignatureTypeCode.TypeHandle when signature.ReadTypeHandle() is var type:
                    kinds.Add(IsSystemType(reader, type) ? ArgumentKind.Type : ArgumentKind.Members);
                    break;
                default:
                    throw new BadImageFormatException("an argument of another type");
            }
        }
        return kinds.MoveToImmutable();
    }

    // A class in a signature is a reference or, in the assembly that defines it, a definition: the loader refuses any
    // other handle there.
    private static bool IsSystemType(MetadataReader reader, EntityHandle type)
    {
        var (ns, name) = type.Kind == HandleKind.TypeReference
            ? (reader.GetTypeReference((TypeReferenceHandle)type).Namespace, reader.GetTypeReference((TypeReferenceHandle)type).Name)
            : (reader.GetTypeDefinition((TypeDefinitionHandle)type).Namespace, reader.GetTypeDefinition((TypeDefinitionHandle)type).Name);
        return reader.StringComparer.Equals(ns, "System") && reader.StringComparer.Equals(name, "Type");
    }

    private enum ArgumentKind
    {
        String,
        Type,
        Members,
    }
}
