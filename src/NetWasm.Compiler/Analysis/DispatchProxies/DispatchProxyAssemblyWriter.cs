// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using NetWasm.Compiler.Core;

namespace NetWasm.Compiler.Analysis.DispatchProxies;

// Builder: the assembly of DispatchProxy classes, as ECMA-335 metadata and IL, which the compile then loads as one more
// reference, so its classes are ordinary types to everything after loading. Each class is what .NET's
// DispatchProxyGenerator emits at run time for its pair: it derives from the proxy base, implements the interface and the
// interface's base interfaces, and each interface method
// - fills an object[] with its arguments, boxed, reading each by-reference argument but leaving an out one null;
// - calls Invoke(MethodInfo, object[]) with the interface method's descriptor, MethodBase.GetMethodFromHandle of its
//   token, closed over the call's method type arguments for a generic method;
// - stores each by-reference argument back from the array (unbox.any), then returns the result unboxed.
// A static virtual member's implementation throws NotSupportedException, as .NET's does. The class is sealed (.NET's is
// not, but nothing can derive from a class it generates either), each method a private explicit implementation named by
// its interface, so no two collide and none overrides a base member.
internal static class DispatchProxyAssemblyWriter
{
    internal const string AssemblyName = "NetWasm.Generated.DispatchProxies";

    public static byte[] Write(ImmutableArray<DispatchProxyClass> classes, DispatchProxyRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        var writer = new Writer(runtime);
        return writer.Write(classes);
    }

    private sealed class Writer(DispatchProxyRuntime runtime)
    {
        private readonly MetadataBuilder _metadata = new();
        private readonly BlobBuilder _il = new();
        private readonly Dictionary<string, AssemblyReferenceHandle> _assemblies = new(StringComparer.Ordinal);
        private readonly Dictionary<(string Assembly, string FullName), TypeReferenceHandle> _references = [];
        private readonly Dictionary<CliTypeIdentity, EntityHandle> _tokens = [];
        private MethodBodyStreamEncoder _bodies;

        internal byte[] Write(ImmutableArray<DispatchProxyClass> classes)
        {
            _bodies = new MethodBodyStreamEncoder(_il);
            _metadata.AddModule(0, _metadata.GetOrAddString(AssemblyName + ".dll"),
                _metadata.GetOrAddGuid(new Guid(0x4e57_4450, 0x7278, 0x7973, 0x44, 0x69, 0x73, 0x70, 0x61, 0x74, 0x63, 0x68)),
                default, default);
            _metadata.AddAssembly(_metadata.GetOrAddString(AssemblyName), new Version(0, 0, 0, 0), default, default, 0,
                AssemblyHashAlgorithm.None);
            var firstMethod = MetadataTokens.MethodDefinitionHandle(1);
            var firstField = MetadataTokens.FieldDefinitionHandle(1);
            _metadata.AddTypeDefinition(0, default, _metadata.GetOrAddString("<Module>"), default, firstField, firstMethod);

            var invoke = _metadata.AddMemberReference(Type(runtime.DispatchProxy), _metadata.GetOrAddString("Invoke"),
                Signature(instance: true, 0, runtime.Object,
                    [runtime.MethodInfo, CliTypeIdentity.SzArray(runtime.Object)]));
            var fromHandle = _metadata.AddMemberReference(Type(runtime.MethodBase),
                _metadata.GetOrAddString("GetMethodFromHandle"),
                Signature(instance: false, 0, runtime.MethodBase, [runtime.RuntimeMethodHandle]));
            var fromHandles = _metadata.AddMemberReference(Type(runtime.MethodBase),
                _metadata.GetOrAddString("GetMethodFromHandle"),
                Signature(instance: false, 0, runtime.MethodBase, [runtime.RuntimeMethodHandle, runtime.RuntimeTypeHandle]));
            var staticVirtual = _metadata.AddMemberReference(Type(runtime.Generator), _metadata.GetOrAddString("StaticVirtual"),
                Signature(instance: false, 0, runtime.Exception, []));
            var calls = new Calls(invoke, fromHandle, fromHandles, staticVirtual);

            var nextMethod = 1;
            foreach (var proxy in classes)
            {
                var type = _metadata.AddTypeDefinition(
                    TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
                    default, _metadata.GetOrAddString(proxy.Name), Type(proxy.Base), firstField,
                    MetadataTokens.MethodDefinitionHandle(nextMethod));
                // ECMA-335 orders a type's InterfaceImpl rows by their coded index.
                var interfaces = new List<EntityHandle>();
                foreach (var implemented in proxy.Interfaces)
                {
                    interfaces.Add(Type(implemented));
                }
                interfaces.Sort((left, right) =>
                    CodedIndex.TypeDefOrRefOrSpec(left).CompareTo(CodedIndex.TypeDefOrRefOrSpec(right)));
                foreach (var implemented in interfaces)
                {
                    _metadata.AddInterfaceImplementation(type, implemented);
                }
                Constructor(proxy.Base);
                nextMethod++;
                foreach (var method in proxy.Methods)
                {
                    var definition = Implementation(method, calls);
                    nextMethod++;
                    var declaration = Declaration(method);
                    _metadata.AddMethodImplementation(type, definition, declaration);
                }
            }

            var root = new MetadataRootBuilder(_metadata);
            var image = new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), root, _il,
                deterministicIdProvider: content => new BlobContentId(Guid.Empty, 0x4e57_4450));
            var output = new BlobBuilder();
            image.Serialize(output);
            return output.ToArray();
        }

        // public .ctor(): base(): what Activator constructs.
        private void Constructor(CliTypeIdentity baseType)
        {
            var baseConstructor = _metadata.AddMemberReference(Type(baseType), _metadata.GetOrAddString(".ctor"),
                Signature(instance: true, 0, Void, []));
            var il = new InstructionEncoder(new BlobBuilder());
            il.OpCode(ILOpCode.Ldarg_0);
            il.Call(baseConstructor);
            il.OpCode(ILOpCode.Ret);
            var body = _bodies.AddMethodBody(il, maxStack: 1, localVariablesSignature: default,
                attributes: MethodBodyAttributes.None);
            _metadata.AddMethodDefinition(
                MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName |
                MethodAttributes.RTSpecialName, MethodImplAttributes.IL, _metadata.GetOrAddString(".ctor"),
                Signature(instance: true, 0, Void, []), body, default);
        }

        private MethodDefinitionHandle Implementation(DispatchProxyMethod method, Calls calls)
        {
            var signature = method.Implemented;
            var parameters = signature.ParameterSignatureTypes;
            var il = new InstructionEncoder(new BlobBuilder());
            var locals = default(StandaloneSignatureHandle);
            if (method.IsStatic)
            {
                il.Call(calls.StaticVirtual);
                il.OpCode(ILOpCode.Throw);
            }
            else
            {
                var localTypes = new BlobBuilder();
                var encoder = new BlobEncoder(localTypes).LocalVariableSignature(2);
                Encode(encoder.AddVariable().Type(), CliTypeIdentity.SzArray(runtime.Object));
                Encode(encoder.AddVariable().Type(), runtime.Object);
                locals = _metadata.AddStandaloneSignature(_metadata.GetOrAddBlob(localTypes));

                // object[] args = new object[n]; args[i] = (object)argument, except an out argument.
                il.LoadConstantI4(parameters.Length);
                il.OpCode(ILOpCode.Newarr);
                il.Token(Type(runtime.Object));
                il.StoreLocal(0);
                for (var index = 0; index < parameters.Length; index++)
                {
                    if (method.Parameters[index] == DispatchProxyParameter.Out)
                    {
                        continue;
                    }
                    var type = parameters[index];
                    il.LoadLocal(0);
                    il.LoadConstantI4(index);
                    il.LoadArgument(index + 1);
                    if (type.Shape == CliTypeShape.ManagedByReference)
                    {
                        type = type.ElementType!;
                        il.OpCode(ILOpCode.Ldobj);
                        il.Token(Type(type));
                    }
                    if (!IsReference(type))
                    {
                        il.OpCode(ILOpCode.Box);
                        il.Token(Type(type));
                    }
                    il.OpCode(ILOpCode.Stelem_ref);
                }

                // object result = Invoke(method, args);
                il.LoadArgument(0);
                il.OpCode(ILOpCode.Ldtoken);
                il.Token(Descriptor(method));
                if (method.Interface.Shape == CliTypeShape.GenericInstantiation)
                {
                    il.OpCode(ILOpCode.Ldtoken);
                    il.Token(Type(method.Interface));
                    il.Call(calls.FromHandles);
                }
                else
                {
                    il.Call(calls.FromHandle);
                }
                il.OpCode(ILOpCode.Castclass);
                il.Token(Type(runtime.MethodInfo));
                il.LoadLocal(0);
                il.OpCode(ILOpCode.Callvirt);
                il.Token(calls.Invoke);
                il.StoreLocal(1);

                // Each by-reference argument back from the array.
                for (var index = 0; index < parameters.Length; index++)
                {
                    var type = parameters[index];
                    if (type.Shape != CliTypeShape.ManagedByReference)
                    {
                        continue;
                    }
                    var element = type.ElementType!;
                    il.LoadArgument(index + 1);
                    il.LoadLocal(0);
                    il.LoadConstantI4(index);
                    il.OpCode(ILOpCode.Ldelem_ref);
                    il.OpCode(ILOpCode.Unbox_any);
                    il.Token(Type(element));
                    il.OpCode(ILOpCode.Stobj);
                    il.Token(Type(element));
                }

                var returned = signature.ReturnSignatureType;
                if (returned.Shape == CliTypeShape.ManagedByReference)
                {
                    // A by-reference return refers to a copy of the result, as .NET means it to (its emitted IL for one
                    // does not load): a one-element array's element.
                    var element = returned.ElementType!;
                    il.LoadConstantI4(1);
                    il.OpCode(ILOpCode.Newarr);
                    il.Token(Type(element));
                    il.OpCode(ILOpCode.Dup);
                    il.LoadConstantI4(0);
                    il.LoadLocal(1);
                    il.OpCode(ILOpCode.Unbox_any);
                    il.Token(Type(element));
                    il.OpCode(ILOpCode.Stelem);
                    il.Token(Type(element));
                    il.LoadConstantI4(0);
                    il.OpCode(ILOpCode.Ldelema);
                    il.Token(Type(element));
                }
                else if (returned.StackKind != CliValueKind.Void)
                {
                    il.LoadLocal(1);
                    il.OpCode(ILOpCode.Unbox_any);
                    il.Token(Type(returned));
                }
            }
            il.OpCode(ILOpCode.Ret);
            var body = _bodies.AddMethodBody(il, maxStack: 8, locals,
                method.IsStatic ? MethodBodyAttributes.None : MethodBodyAttributes.InitLocals);
            var attributes = MethodAttributes.Private | MethodAttributes.HideBySig |
                (method.IsStatic ? MethodAttributes.Static : MethodAttributes.Final | MethodAttributes.Virtual | MethodAttributes.NewSlot);
            var handle = _metadata.AddMethodDefinition(attributes, MethodImplAttributes.IL,
                _metadata.GetOrAddString(method.QualifiedName),
                Signature(!method.IsStatic, method.GenericArity, signature.ReturnSignatureType, signature.ParameterSignatureTypes),
                body, default);
            for (var index = 0; index < method.GenericArity; index++)
            {
                _metadata.AddGenericParameter(handle, GenericParameterAttributes.None,
                    _metadata.GetOrAddString("T" + index), index);
            }
            return handle;
        }

        // The interface method, as its interface declares it (its own signature, open over the interface's parameters).
        private MemberReferenceHandle Declaration(DispatchProxyMethod method) =>
            _metadata.AddMemberReference(Type(method.Interface), _metadata.GetOrAddString(method.Name),
                Signature(!method.IsStatic, method.GenericArity, method.Declared.ReturnSignatureType,
                    method.Declared.ParameterSignatureTypes));

        // The token GetMethodFromHandle turns into the descriptor: the interface method, closed over the implementation's
        // own method type parameters for a generic one.
        private EntityHandle Descriptor(DispatchProxyMethod method)
        {
            var declaration = Declaration(method);
            if (method.GenericArity == 0)
            {
                return declaration;
            }
            var instantiation = new BlobBuilder();
            var arguments = new BlobEncoder(instantiation).MethodSpecificationSignature(method.GenericArity);
            for (var index = 0; index < method.GenericArity; index++)
            {
                arguments.AddArgument().GenericMethodTypeParameter(index);
            }
            return _metadata.AddMethodSpecification(declaration, _metadata.GetOrAddBlob(instantiation));
        }

        private BlobHandle Signature(bool instance, int genericArity, CliTypeIdentity returnType,
            ImmutableArray<CliTypeIdentity> parameters)
        {
            var blob = new BlobBuilder();
            new BlobEncoder(blob).MethodSignature(SignatureCallingConvention.Default, genericArity, instance)
                .Parameters(parameters.Length, out var returned, out var list);
            if (returnType.StackKind == CliValueKind.Void && returnType.Shape == CliTypeShape.Primitive)
            {
                returned.Void();
            }
            else if (returnType.Shape == CliTypeShape.ManagedByReference)
            {
                Encode(returned.Type(isByRef: true), returnType.ElementType!);
            }
            else
            {
                Encode(returned.Type(), returnType);
            }
            foreach (var parameter in parameters)
            {
                if (parameter.Shape == CliTypeShape.ManagedByReference)
                {
                    Encode(list.AddParameter().Type(isByRef: true), parameter.ElementType!);
                }
                else
                {
                    Encode(list.AddParameter().Type(), parameter);
                }
            }
            return _metadata.GetOrAddBlob(blob);
        }

        private void Encode(SignatureTypeEncoder encoder, CliTypeIdentity type)
        {
            switch (type.Shape)
            {
                case CliTypeShape.Primitive:
                    encoder.PrimitiveType(PrimitiveCode(type));
                    return;
                case CliTypeShape.Named:
                    encoder.Type(Reference(type), type.IsValueType);
                    return;
                case CliTypeShape.GenericInstantiation:
                    var arguments = encoder.GenericInstantiation(Reference(type.ElementType!), type.TypeArguments.Length,
                        type.ElementType!.IsValueType);
                    foreach (var argument in type.TypeArguments)
                    {
                        Encode(arguments.AddArgument(), argument);
                    }
                    return;
                case CliTypeShape.SzArray:
                    Encode(encoder.SZArray(), type.ElementType!);
                    return;
                case CliTypeShape.Array:
                    encoder.Array(out var element, out var shape);
                    Encode(element, type.ElementType!);
                    var bounds = ImmutableArray.CreateBuilder<int>(type.ArrayRank);
                    for (var index = 0; index < type.ArrayRank; index++) bounds.Add(0);
                    shape.Shape(type.ArrayRank, [], bounds.MoveToImmutable());
                    return;
                case CliTypeShape.GenericTypeParameter:
                    encoder.GenericTypeParameter(type.GenericParameterIndex);
                    return;
                case CliTypeShape.GenericMethodParameter:
                    encoder.GenericMethodTypeParameter(type.GenericParameterIndex);
                    return;
                default:
                    // The pair planner leaves out every interface with a pointer, function pointer or nested
                    // by-reference type (DispatchProxyPlanner.Writable), as .NET's generator cannot box those either.
                    throw new InvalidOperationException($"A DispatchProxy signature cannot hold {type.CanonicalName}.");
            }
        }

        // A type token: a TypeRef for a named type, a TypeSpec for every other.
        private EntityHandle Type(CliTypeIdentity type)
        {
            if (_tokens.TryGetValue(type, out var token))
            {
                return token;
            }
            if (type.Shape is CliTypeShape.Named or CliTypeShape.Primitive)
            {
                token = Reference(type);
            }
            else
            {
                var blob = new BlobBuilder();
                Encode(new BlobEncoder(blob).TypeSpecificationSignature(), type);
                token = _metadata.AddTypeSpecification(_metadata.GetOrAddBlob(blob));
            }
            _tokens.Add(type, token);
            return token;
        }

        // A named type's TypeRef, its enclosing type's TypeRef as the scope of a nested one. A primitive is the core
        // library's type of its name.
        private TypeReferenceHandle Reference(CliTypeIdentity type)
        {
            var (assembly, fullName) = type.Shape == CliTypeShape.Primitive
                ? (runtime.CoreLibrary, PrimitiveName(type))
                : (type.Assembly!.Value.Name, type.FullName!);
            return Reference(assembly, fullName);
        }

        private TypeReferenceHandle Reference(string assembly, string fullName)
        {
            if (_references.TryGetValue((assembly, fullName), out var handle))
            {
                return handle;
            }
            var nested = fullName.LastIndexOf('+');
            if (nested >= 0)
            {
                handle = _metadata.AddTypeReference(Reference(assembly, fullName[..nested]), default,
                    _metadata.GetOrAddString(fullName[(nested + 1)..]));
            }
            else
            {
                var dot = fullName.LastIndexOf('.');
                handle = _metadata.AddTypeReference(Assembly(assembly),
                    dot < 0 ? default : _metadata.GetOrAddString(fullName[..dot]),
                    _metadata.GetOrAddString(fullName[(dot + 1)..]));
            }
            _references.Add((assembly, fullName), handle);
            return handle;
        }

        private AssemblyReferenceHandle Assembly(string name)
        {
            if (!_assemblies.TryGetValue(name, out var handle))
            {
                handle = _metadata.AddAssemblyReference(_metadata.GetOrAddString(name), new Version(0, 0, 0, 0), default,
                    default, 0, default);
                _assemblies.Add(name, handle);
            }
            return handle;
        }

        private static readonly CliTypeIdentity Void = CliTypeIdentity.Primitive("void", CliValueKind.Void);

        // Whether a value of the type is already an object reference: no box.
        private static bool IsReference(CliTypeIdentity type) => type.Shape switch
        {
            CliTypeShape.Primitive => type.StackKind == CliValueKind.ManagedReference,
            CliTypeShape.Named or CliTypeShape.GenericInstantiation => !type.IsValueType,
            CliTypeShape.SzArray or CliTypeShape.Array => true,
            _ => false,
        };


        private static string PrimitiveName(CliTypeIdentity type) => type.CanonicalName switch
        {
            "primitive:bool" => "System.Boolean",
            "primitive:char" => "System.Char",
            "primitive:i1" => "System.SByte",
            "primitive:u1" => "System.Byte",
            "primitive:i2" => "System.Int16",
            "primitive:u2" => "System.UInt16",
            "primitive:i4" => "System.Int32",
            "primitive:u4" => "System.UInt32",
            "primitive:i8" => "System.Int64",
            "primitive:u8" => "System.UInt64",
            "primitive:f4" => "System.Single",
            "primitive:f8" => "System.Double",
            "primitive:nativeint" => "System.IntPtr",
            "primitive:nativeuint" => "System.UIntPtr",
            "primitive:string" => "System.String",
            "primitive:object" => "System.Object",
            _ => throw new InvalidOperationException($"A DispatchProxy signature cannot hold {type.CanonicalName}."),
        };

        private static PrimitiveTypeCode PrimitiveCode(CliTypeIdentity type) => type.CanonicalName switch
        {
            "primitive:bool" => PrimitiveTypeCode.Boolean,
            "primitive:char" => PrimitiveTypeCode.Char,
            "primitive:i1" => PrimitiveTypeCode.SByte,
            "primitive:u1" => PrimitiveTypeCode.Byte,
            "primitive:i2" => PrimitiveTypeCode.Int16,
            "primitive:u2" => PrimitiveTypeCode.UInt16,
            "primitive:i4" => PrimitiveTypeCode.Int32,
            "primitive:u4" => PrimitiveTypeCode.UInt32,
            "primitive:i8" => PrimitiveTypeCode.Int64,
            "primitive:u8" => PrimitiveTypeCode.UInt64,
            "primitive:f4" => PrimitiveTypeCode.Single,
            "primitive:f8" => PrimitiveTypeCode.Double,
            "primitive:nativeint" => PrimitiveTypeCode.IntPtr,
            "primitive:nativeuint" => PrimitiveTypeCode.UIntPtr,
            "primitive:string" => PrimitiveTypeCode.String,
            "primitive:object" => PrimitiveTypeCode.Object,
            _ => throw new InvalidOperationException($"A DispatchProxy signature cannot hold {type.CanonicalName}."),
        };

        private sealed record Calls(MemberReferenceHandle Invoke, MemberReferenceHandle FromHandle,
            MemberReferenceHandle FromHandles, MemberReferenceHandle StaticVirtual);
    }
}

// One generated class: its name, the proxy base it derives from, the interfaces it implements (the requested one and
// its base interfaces) and the interface methods it implements.
internal sealed record DispatchProxyClass(string Name, CliTypeIdentity Base, ImmutableArray<CliTypeIdentity> Interfaces,
    ImmutableArray<DispatchProxyMethod> Methods);

// An interface method to implement: the interface (closed), the method's name, its signature as declared (open over the
// interface's type parameters) and as implemented (closed over the interface's type arguments; its own method type
// parameters stay open), its generic arity and how each parameter passes. QualifiedName names the implementation.
internal sealed record DispatchProxyMethod(CliTypeIdentity Interface, string Name, MethodSignatureModel Declared,
    MethodSignatureModel Implemented, int GenericArity, bool IsStatic, ImmutableArray<DispatchProxyParameter> Parameters)
{
    public string QualifiedName => Interface.CanonicalName + "." + Name;
}

internal enum DispatchProxyParameter
{
    // By value, by reference (ref or in), or out: an out argument is not read into the array, as on .NET.
    Value,
    Reference,
    Out,
}

// The core library and DispatchProxy members the classes call.
internal sealed record DispatchProxyRuntime(string CoreLibrary, CliTypeIdentity Object, CliTypeIdentity MethodBase,
    CliTypeIdentity MethodInfo, CliTypeIdentity RuntimeMethodHandle, CliTypeIdentity RuntimeTypeHandle,
    CliTypeIdentity DispatchProxy, CliTypeIdentity Generator, CliTypeIdentity Exception);
