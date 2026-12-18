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
    int Read(AnnotationSite site);
}

// A declaration that can carry [DynamicallyAccessedMembers].
public readonly record struct AnnotationSite(AnnotationSiteKind Kind, EntityKey Owner, int Index)
{
    // A method definition's parameter, numbered from 0 as the signature lists them (an instance method's this is not
    // one).
    public static AnnotationSite Parameter(EntityKey method, int parameter) =>
        new(AnnotationSiteKind.Parameter, method, parameter);

    // A method definition's return value ([return: DynamicallyAccessedMembers]).
    public static AnnotationSite ReturnValue(EntityKey method) => new(AnnotationSiteKind.ReturnValue, method, 0);

    public static AnnotationSite Field(EntityKey field) => new(AnnotationSiteKind.Field, field, 0);

    // A generic type's or method's definition's generic parameter, by position.
    public static AnnotationSite GenericParameter(EntityKey owner, int index) =>
        new(AnnotationSiteKind.GenericParameter, owner, index);

    // A type definition's own annotation, which every type deriving from or implementing it has.
    public static AnnotationSite Type(EntityKey type) => new(AnnotationSiteKind.Type, type, 0);
}

public enum AnnotationSiteKind
{
    Parameter,
    ReturnValue,
    Field,
    GenericParameter,
    Type,
}

// Every type definition with an annotation of its own, in every assembly.
public interface IAnnotatedTypeFinder
{
    ImmutableArray<EntityKey> Find();
}

// A method's (or constructor's) [DynamicDependency] attributes.
public interface IDynamicDependencyReader
{
    ImmutableArray<DynamicDependency> Read(EntityKey method);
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
        new DynamicallyAccessedMembersReader(AccessedMembersAttributes.Sources(metadata));
}

public interface IAnnotatedTypeFinderFactory
{
    IAnnotatedTypeFinder Create(MetadataCompilationSnapshot metadata);
}

public sealed class AnnotatedTypeFinderFactory : IAnnotatedTypeFinderFactory
{
    public IAnnotatedTypeFinder Create(MetadataCompilationSnapshot metadata) =>
        new AnnotatedTypeFinder(AccessedMembersAttributes.Sources(metadata));
}

public interface IDynamicDependencyReaderFactory
{
    IDynamicDependencyReader Create(MetadataCompilationSnapshot metadata);
}

public sealed class DynamicDependencyReaderFactory : IDynamicDependencyReaderFactory
{
    public IDynamicDependencyReader Create(MetadataCompilationSnapshot metadata) =>
        new DynamicDependencyReader(AccessedMembersAttributes.Sources(metadata));
}

// Reads each declaration once. The attributes are matched by their namespace and name, wherever they are defined:
// CoreLib defines them, and a library built for .NET Standard 2.0 may carry its own internal copies, which the trimmer
// honors in the same way. A blob in any other shape than the attribute's (a library's broken lookalike) marks nothing:
// read as something else, it would mark the wrong members, and failing the build would fail every app using that
// library. A type it would have marked is then unmarked, and CreateInstance throws PlatformNotSupportedException for it.
internal sealed class DynamicallyAccessedMembersReader(
    ImmutableDictionary<AssemblyIdentity, MetadataAssemblySnapshot> sources) : IDynamicallyAccessedMembersReader
{
    private readonly ImmutableDictionary<AssemblyIdentity, MetadataAssemblySnapshot> _sources = sources ??
        throw new ArgumentNullException(nameof(sources));

    // Each method's return value (at 0) and parameters (from 1).
    private readonly ConcurrentDictionary<EntityKey, ImmutableArray<int>> _parameters = new();

    public int Read(AnnotationSite site) => site.Kind switch
    {
        AnnotationSiteKind.Parameter => Parameter(site.Owner, site.Index),
        AnnotationSiteKind.ReturnValue => ReturnValue(site.Owner),
        AnnotationSiteKind.Field => Field(site.Owner),
        AnnotationSiteKind.GenericParameter => GenericParameter(site.Owner, site.Index),
        _ => Type(site.Owner),
    };

    private int Parameter(EntityKey method, int parameter)
    {
        var flags = _parameters.GetOrAdd(method, ReadParameters);
        return parameter + 1 < flags.Length ? flags[parameter + 1] : 0;
    }

    private int ReturnValue(EntityKey method)
    {
        var flags = _parameters.GetOrAdd(method, ReadParameters);
        return flags.IsEmpty ? 0 : flags[0];
    }

    private int Field(EntityKey field)
    {
        var reader = _sources[field.Assembly].Reader;
        var definition = reader.GetFieldDefinition((FieldDefinitionHandle)MetadataTokens.Handle(field.MetadataToken));
        return AccessedMembersAttributes.Flags(reader, definition.GetCustomAttributes());
    }

    private int Type(EntityKey type)
    {
        var reader = _sources[type.Assembly].Reader;
        return AccessedMembersAttributes.Flags(reader,
            reader.GetTypeDefinition((TypeDefinitionHandle)MetadataTokens.Handle(type.MetadataToken)).GetCustomAttributes());
    }

    private int GenericParameter(EntityKey owner, int index)
    {
        var reader = _sources[owner.Assembly].Reader;
        var handle = MetadataTokens.EntityHandle(owner.MetadataToken);
        var parameters = handle.Kind switch
        {
            HandleKind.TypeDefinition => reader.GetTypeDefinition((TypeDefinitionHandle)handle).GetGenericParameters(),
            HandleKind.MethodDefinition => reader.GetMethodDefinition((MethodDefinitionHandle)handle).GetGenericParameters(),
            _ => default,
        };
        return index < parameters.Count
            ? AccessedMembersAttributes.Flags(reader, reader.GetGenericParameter(parameters[index]).GetCustomAttributes())
            : 0;
    }

    // The return value's and every parameter's flags, by sequence: one without a Param row, or without the attribute,
    // has 0. A method the runtime provides (a multidimensional array's accessors, a runtime-async resumer) has no
    // definition row, and no annotations.
    private ImmutableArray<int> ReadParameters(EntityKey method)
    {
        if (!AccessedMembersAttributes.IsMethodDefinition(method))
        {
            return [];
        }
        var reader = _sources[method.Assembly].Reader;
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
                flags[parameter.SequenceNumber] = AccessedMembersAttributes.Flags(reader, parameter.GetCustomAttributes());
            }
        }
        return [.. flags];
    }
}

// Each assembly's type definitions with an annotation of their own, read once, ordered by assembly name.
internal sealed class AnnotatedTypeFinder(ImmutableDictionary<AssemblyIdentity, MetadataAssemblySnapshot> sources)
    : IAnnotatedTypeFinder
{
    private readonly ImmutableDictionary<AssemblyIdentity, MetadataAssemblySnapshot> _sources = sources ??
        throw new ArgumentNullException(nameof(sources));

    private ImmutableArray<EntityKey>? _annotatedTypes;

    public ImmutableArray<EntityKey> Find() => _annotatedTypes ??= [.. _sources
        .OrderBy(source => source.Key.Name, StringComparer.Ordinal)
        .SelectMany(source => source.Value.Reader.TypeDefinitions
            .Where(handle => AccessedMembersAttributes.Flags(source.Value.Reader,
                source.Value.Reader.GetTypeDefinition(handle).GetCustomAttributes()) != 0)
            .Select(handle => new EntityKey(source.Key, MetadataTokens.GetToken(handle))))];
}

internal sealed class DynamicDependencyReader(ImmutableDictionary<AssemblyIdentity, MetadataAssemblySnapshot> sources)
    : IDynamicDependencyReader
{
    private readonly ImmutableDictionary<AssemblyIdentity, MetadataAssemblySnapshot> _sources = sources ??
        throw new ArgumentNullException(nameof(sources));

    private readonly ConcurrentDictionary<EntityKey, ImmutableArray<DynamicDependency>> _dependencies = new();

    public ImmutableArray<DynamicDependency> Read(EntityKey method) => _dependencies.GetOrAdd(method, ReadDependencies);

    // Each [DynamicDependency] of one of its five constructors: (signature), (signature, Type), (signature, typeName,
    // assemblyName), (memberTypes, Type) and (memberTypes, typeName, assemblyName). A typeof is written as its
    // assembly-qualified name. An attribute of any other shape names nothing.
    private ImmutableArray<DynamicDependency> ReadDependencies(EntityKey method)
    {
        if (!AccessedMembersAttributes.IsMethodDefinition(method))
        {
            return [];
        }
        var reader = _sources[method.Assembly].Reader;
        var definition = reader.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.Handle(method.MetadataToken));
        var found = ImmutableArray.CreateBuilder<DynamicDependency>();
        foreach (var handle in definition.GetCustomAttributes())
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (!AttributeName.Is(reader, attribute.Constructor, AccessedMembersAttributes.Namespace, AccessedMembersAttributes.DependencyName))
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

// What the three readers share: the attributes' names, the assemblies they read, and the one way an annotation's blob is
// read.
internal static class AccessedMembersAttributes
{
    internal const string Namespace = "System.Diagnostics.CodeAnalysis";
    internal const string Name = "DynamicallyAccessedMembersAttribute";
    internal const string DependencyName = "DynamicDependencyAttribute";

    internal static ImmutableDictionary<AssemblyIdentity, MetadataAssemblySnapshot> Sources(MetadataCompilationSnapshot metadata) =>
        metadata.Assemblies.ToImmutableDictionary(assembly => assembly.Identity, assembly => assembly.Metadata);

    internal static bool IsMethodDefinition(EntityKey method) =>
        (method.MetadataToken & unchecked((int)0xFF000000)) == 0x06000000;

    internal static int Flags(MetadataReader reader, CustomAttributeHandleCollection attributes)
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
}
