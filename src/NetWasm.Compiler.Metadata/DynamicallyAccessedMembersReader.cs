// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using NetWasm.Compiler.Core;

namespace NetWasm.Compiler.Metadata;

// The DynamicallyAccessedMemberTypes a parameter or a field declares with .NET's trimming annotation,
// [DynamicallyAccessedMembers(...)], as the value its one constructor argument holds; 0 where it declares none.
public interface IDynamicallyAccessedMembersReader
{
    // A method definition's parameter, numbered from 0 as the signature lists them (an instance method's this is not
    // one).
    int Parameter(EntityKey method, int parameter);

    int Field(EntityKey field);
}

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

// Reads each method's parameters once. The attribute is matched by its namespace and name, wherever it is defined:
// CoreLib defines it, and a library built for .NET Standard 2.0 may carry its own internal copy, which the trimmer
// honors in the same way.
internal sealed class DynamicallyAccessedMembersReader(
    ImmutableDictionary<AssemblyIdentity, MetadataAssemblySnapshot> sources) : IDynamicallyAccessedMembersReader
{
    private const string Namespace = "System.Diagnostics.CodeAnalysis";
    private const string Name = "DynamicallyAccessedMembersAttribute";

    private readonly ConcurrentDictionary<EntityKey, ImmutableArray<int>> _parameters = new();

    public int Parameter(EntityKey method, int parameter)
    {
        var flags = _parameters.GetOrAdd(method, Read);
        return parameter < flags.Length ? flags[parameter] : 0;
    }

    public int Field(EntityKey field)
    {
        var source = sources[field.Assembly];
        var definition = source.Reader.GetFieldDefinition((FieldDefinitionHandle)MetadataTokens.Handle(field.MetadataToken));
        return Flags(source.Reader, definition.GetCustomAttributes());
    }

    // Every parameter's flags, by signature position: a parameter without a Param row, or without the attribute, has 0.
    // A method the runtime provides (a multidimensional array's accessors, a runtime-async resumer) has no definition
    // row, and no annotations.
    private ImmutableArray<int> Read(EntityKey method)
    {
        if ((method.MetadataToken & unchecked((int)0xFF000000)) != 0x06000000)
        {
            return [];
        }
        var source = sources[method.Assembly];
        var reader = source.Reader;
        var definition = reader.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.Handle(method.MetadataToken));
        var signature = reader.GetBlobReader(definition.Signature);
        if (signature.ReadSignatureHeader().IsGeneric)
        {
            signature.ReadCompressedInteger();
        }
        var flags = new int[signature.ReadCompressedInteger()];
        foreach (var handle in definition.GetParameters())
        {
            var parameter = reader.GetParameter(handle);
            // Sequence 0 is the return value; a parameter's is its position from 1.
            if (parameter.SequenceNumber > 0)
            {
                flags[parameter.SequenceNumber - 1] = Flags(reader, parameter.GetCustomAttributes());
            }
        }
        return [.. flags];
    }

    private static int Flags(MetadataReader reader, CustomAttributeHandleCollection attributes)
    {
        foreach (var handle in attributes)
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (!IsAnnotation(reader, attribute.Constructor))
            {
                continue;
            }
            // The blob is the prolog (0x0001), then the one fixed argument: the enum's 32-bit value.
            var value = reader.GetBlobReader(attribute.Value);
            value.ReadUInt16();
            return value.ReadInt32();
        }
        return 0;
    }

    // Whether a constructor is DynamicallyAccessedMembersAttribute's: a definition in the assembly that defines the
    // attribute, or a reference to it from any other.
    private static bool IsAnnotation(MetadataReader reader, EntityHandle constructor)
    {
        if (constructor.Kind == HandleKind.MethodDefinition)
        {
            var type = reader.GetTypeDefinition(reader.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType());
            return reader.StringComparer.Equals(type.Namespace, Namespace) && reader.StringComparer.Equals(type.Name, Name);
        }
        var parent = reader.GetMemberReference((MemberReferenceHandle)constructor).Parent;
        if (parent.Kind != HandleKind.TypeReference)
        {
            return false;
        }
        var reference = reader.GetTypeReference((TypeReferenceHandle)parent);
        return reader.StringComparer.Equals(reference.Namespace, Namespace) && reader.StringComparer.Equals(reference.Name, Name);
    }
}
