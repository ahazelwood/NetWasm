// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using NetWasm.Compiler.Core;

namespace NetWasm.Compiler.Metadata;

// What a method definition's parameters declare beyond their types, as .NET's binder reads them through ParameterInfo:
// whether the last is a params array ([ParamArray]), and each one's default value (ParameterInfo.DefaultValue).
public interface IParameterFactsReader
{
    ParameterFacts Read(EntityKey method);
}

// Whether a method's last parameter is a params array, and each parameter's default by signature position: none and
// empty for a method without a definition row (a runtime-provided accessor).
public sealed record ParameterFacts(bool IsParamArray, ImmutableArray<ParameterDefault> Defaults)
{
    public static ParameterFacts None { get; } = new(false, []);
}

public interface IParameterFactsReaderFactory
{
    IParameterFactsReader Create(MetadataCompilationSnapshot metadata);
}

public sealed class ParameterFactsReaderFactory : IParameterFactsReaderFactory
{
    public IParameterFactsReader Create(MetadataCompilationSnapshot metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return new ParameterFactsReader(
            metadata.Assemblies.ToImmutableDictionary(assembly => assembly.Identity, assembly => assembly.Metadata));
    }
}

// A parameter's default: none (DBNull.Value), [Optional] without a constant (Missing.Value), or its constant: the
// value as ECMA-335's Constant table holds it (a bool, char, integer, float, string, or null for a null reference),
// with that table's element type. A decimal or DateTime default, which C# writes as an attribute and not a constant,
// counts as [Optional] without one.
public sealed record ParameterDefault(ParameterDefaultKind Kind, ConstantTypeCode TypeCode = ConstantTypeCode.Invalid,
    object? Value = null)
{
    public static ParameterDefault None { get; } = new(ParameterDefaultKind.None);

    public static ParameterDefault Optional { get; } = new(ParameterDefaultKind.Optional);
}

public enum ParameterDefaultKind
{
    None,
    Optional,
    Constant,
}

internal sealed class ParameterFactsReader(ImmutableDictionary<AssemblyIdentity, MetadataAssemblySnapshot> sources)
    : IParameterFactsReader
{
    private readonly ImmutableDictionary<AssemblyIdentity, MetadataAssemblySnapshot> _sources = sources ??
        throw new ArgumentNullException(nameof(sources));

    private readonly ConcurrentDictionary<EntityKey, ParameterFacts> _facts = new();

    public ParameterFacts Read(EntityKey method) => _facts.GetOrAdd(method, Load);

    private ParameterFacts Load(EntityKey method)
    {
        if ((method.MetadataToken & unchecked((int)0xFF000000)) != 0x06000000)
        {
            return ParameterFacts.None;
        }
        var reader = _sources[method.Assembly].Reader;
        var definition = reader.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.Handle(method.MetadataToken));
        try
        {
            var signature = reader.GetBlobReader(definition.Signature);
            if (signature.ReadSignatureHeader().IsGeneric)
            {
                signature.ReadCompressedInteger();
            }
            var count = signature.ReadCompressedInteger();
            var defaults = new ParameterDefault[count];
            Array.Fill(defaults, ParameterDefault.None);
            var paramArray = false;
            foreach (var handle in definition.GetParameters())
            {
                var parameter = reader.GetParameter(handle);
                // Sequence 0 is the return value; a parameter's is its position from 1.
                if (parameter.SequenceNumber <= 0 || parameter.SequenceNumber > count)
                {
                    continue;
                }
                defaults[parameter.SequenceNumber - 1] = Default(reader, parameter);
                if (parameter.SequenceNumber == count && HasParamArray(reader, parameter.GetCustomAttributes()))
                {
                    paramArray = true;
                }
            }
            return new(paramArray, [.. defaults]);
        }
        catch (BadImageFormatException exception)
        {
            throw new CompilerException(new CompilerDiagnostic(DiagnosticCode.UnsupportedMetadata,
                $"method 0x{method.MetadataToken:X8} in {method.Assembly.Name} has a malformed parameter list or default value: {exception.Message}"));
        }
    }

    private static ParameterDefault Default(MetadataReader reader, Parameter parameter)
    {
        if ((parameter.Attributes & ParameterAttributes.HasDefault) != 0 && !parameter.GetDefaultValue().IsNil)
        {
            var constant = reader.GetConstant(parameter.GetDefaultValue());
            var value = reader.GetBlobReader(constant.Value);
            return new(ParameterDefaultKind.Constant, constant.TypeCode, constant.TypeCode switch
            {
                ConstantTypeCode.Boolean => value.ReadBoolean(),
                ConstantTypeCode.Char => value.ReadChar(),
                ConstantTypeCode.SByte => value.ReadSByte(),
                ConstantTypeCode.Byte => value.ReadByte(),
                ConstantTypeCode.Int16 => value.ReadInt16(),
                ConstantTypeCode.UInt16 => value.ReadUInt16(),
                ConstantTypeCode.Int32 => value.ReadInt32(),
                ConstantTypeCode.UInt32 => value.ReadUInt32(),
                ConstantTypeCode.Int64 => value.ReadInt64(),
                ConstantTypeCode.UInt64 => value.ReadUInt64(),
                ConstantTypeCode.Single => value.ReadSingle(),
                ConstantTypeCode.Double => value.ReadDouble(),
                ConstantTypeCode.String => value.ReadUTF16(value.Length),
                ConstantTypeCode.NullReference => null,
                _ => throw new BadImageFormatException($"constant type 0x{(int)constant.TypeCode:X2}"),
            });
        }
        return (parameter.Attributes & ParameterAttributes.Optional) != 0 ? ParameterDefault.Optional : ParameterDefault.None;
    }

    // System.ParamArrayAttribute, by its namespace and name, defined in this assembly or referenced.
    private static bool HasParamArray(MetadataReader reader, CustomAttributeHandleCollection attributes)
    {
        foreach (var handle in attributes)
        {
            if (AttributeName.Is(reader, reader.GetCustomAttribute(handle).Constructor, "System", "ParamArrayAttribute"))
            {
                return true;
            }
        }
        return false;
    }
}

// Whether a custom attribute's constructor belongs to the attribute type with that namespace and name: a definition in
// the assembly that defines it, or a reference to it from any other. ECMA-335 allows no other constructor handle.
internal static class AttributeName
{
    internal static bool Is(MetadataReader reader, EntityHandle constructor, string @namespace, string name)
    {
        if (constructor.Kind == HandleKind.MethodDefinition)
        {
            var type = reader.GetTypeDefinition(reader.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType());
            return reader.StringComparer.Equals(type.Namespace, @namespace) && reader.StringComparer.Equals(type.Name, name);
        }
        var parent = reader.GetMemberReference((MemberReferenceHandle)constructor).Parent;
        if (parent.Kind != HandleKind.TypeReference)
        {
            return false;
        }
        var reference = reader.GetTypeReference((TypeReferenceHandle)parent);
        return reader.StringComparer.Equals(reference.Namespace, @namespace) && reader.StringComparer.Equals(reference.Name, name);
    }
}
