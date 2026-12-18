// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Metadata;

namespace NetWasm.Compiler.Tests;

// What the compiler reads of a member's parameters for reflection over marked members: the [DynamicallyAccessedMembers]
// value on a parameter, field or return value, a params array and default values. The inputs are written with
// MetadataBuilder, so a blob can be malformed in ways no compiler writes: such a blob fails the build with NW1003, and is
// never read as some other set of members.
public sealed class MarkedMemberMetadataReaderTests
{
    [Fact]
    public void AParameterAndAFieldGiveTheirAnnotationsValue()
    {
        using var image = new Image();
        var reader = new DynamicallyAccessedMembersReaderFactory().Create(image.Snapshot);

        Assert.Equal(3, reader.Read(AnnotationSite.Parameter(image.Method("Annotated"), 0)));
        Assert.Equal(0, reader.Read(AnnotationSite.Parameter(image.Method("Annotated"), 1)));
        // Past the signature's last parameter there is none.
        Assert.Equal(0, reader.Read(AnnotationSite.Parameter(image.Method("Annotated"), 5)));
        Assert.Equal(-1, reader.Read(AnnotationSite.Field(image.Field("Stored"))));
        Assert.Equal(0, reader.Read(AnnotationSite.Field(image.Field("Plain"))));
        // A Param row numbered past the signature is not a parameter.
        Assert.Equal(0, reader.Read(AnnotationSite.Parameter(image.Method("StrayRow"), 0)));
        // The runtime's own methods (a multidimensional array's accessors) have no definition row.
        Assert.Equal(0, reader.Read(AnnotationSite.Parameter(new(image.Identity, 0x0A000001), 0)));
    }

    // A blob that is not the prolog, one int32 and no named arguments (a library's broken lookalike) asks for nothing:
    // read as something else it would mark the wrong members, and the build goes on.
    [Theory]
    [InlineData("ShortBlob")]
    [InlineData("WrongProlog")]
    [InlineData("NamedArgument")]
    public void AMalformedAnnotationAsksForNothing(string method)
    {
        using var image = new Image();
        var reader = new DynamicallyAccessedMembersReaderFactory().Create(image.Snapshot);

        Assert.Equal(0, reader.Read(AnnotationSite.Parameter(image.Method(method), 0)));
    }

    // An attribute of the same name in another namespace, or on a type reference's other shape, is not the annotation.
    [Fact]
    public void OnlyTheAnnotationTypeCounts()
    {
        using var image = new Image();
        var reader = new DynamicallyAccessedMembersReaderFactory().Create(image.Snapshot);

        Assert.Equal(0, reader.Read(AnnotationSite.Parameter(image.Method("Lookalike"), 0)));
        Assert.Equal(7, reader.Read(AnnotationSite.Parameter(image.Method("Referenced"), 0)));
    }

    [Fact]
    public void ParametersGiveTheirDefaultsAndParamsArray()
    {
        using var image = new Image();
        var reader = new ParameterFactsReaderFactory().Create(image.Snapshot);
        var method = image.Method("Defaults");

        var defaults = reader.Read(method).Defaults;

        Assert.True(reader.Read(method).IsParamArray);
        Assert.Equal(
        [
            new ParameterDefault(ParameterDefaultKind.Constant, ConstantTypeCode.Boolean, true),
            new ParameterDefault(ParameterDefaultKind.Constant, ConstantTypeCode.Char, 'c'),
            new ParameterDefault(ParameterDefaultKind.Constant, ConstantTypeCode.SByte, (sbyte)-1),
            new ParameterDefault(ParameterDefaultKind.Constant, ConstantTypeCode.Byte, (byte)2),
            new ParameterDefault(ParameterDefaultKind.Constant, ConstantTypeCode.Int16, (short)-3),
            new ParameterDefault(ParameterDefaultKind.Constant, ConstantTypeCode.UInt16, (ushort)4),
            new ParameterDefault(ParameterDefaultKind.Constant, ConstantTypeCode.Int32, -5),
            new ParameterDefault(ParameterDefaultKind.Constant, ConstantTypeCode.UInt32, 6u),
            new ParameterDefault(ParameterDefaultKind.Constant, ConstantTypeCode.Int64, -7L),
            new ParameterDefault(ParameterDefaultKind.Constant, ConstantTypeCode.UInt64, ulong.MaxValue),
            new ParameterDefault(ParameterDefaultKind.Constant, ConstantTypeCode.Single, 1.5f),
            new ParameterDefault(ParameterDefaultKind.Constant, ConstantTypeCode.Double, 2.5),
            new ParameterDefault(ParameterDefaultKind.Constant, ConstantTypeCode.String, "text"),
            new ParameterDefault(ParameterDefaultKind.Constant, ConstantTypeCode.NullReference),
            ParameterDefault.Optional,
            ParameterDefault.None,
            ParameterDefault.None,
        ], defaults);
        // Each answer is read once.
        Assert.Same(reader.Read(method), reader.Read(method));
    }

    [Fact]
    public void AMethodWithoutParamArrayOrRowsHasNone()
    {
        using var image = new Image();
        var reader = new ParameterFactsReaderFactory().Create(image.Snapshot);

        Assert.False(reader.Read(image.Method("Annotated")).IsParamArray);
        Assert.Equal([ParameterDefault.None, ParameterDefault.None], reader.Read(image.Method("Annotated")).Defaults);
        // A [ParamArray] on a parameter other than the last makes nothing a params array.
        Assert.False(reader.Read(image.Method("ParamArrayFirst")).IsParamArray);
        // HasDefault without a Constant row is no default; a Param row past the signature is skipped.
        Assert.Equal([ParameterDefault.None], reader.Read(image.Method("StrayRow")).Defaults);
        Assert.False(reader.Read(new(image.Identity, 0x0A000001)).IsParamArray);
        Assert.Empty(reader.Read(new(image.Identity, 0x0A000001)).Defaults);
    }

    [Fact]
    public void AMalformedConstantFailsTheBuild()
    {
        using var image = new Image();
        var reader = new ParameterFactsReaderFactory().Create(image.Snapshot);

        foreach (var method in new[] { "ShortConstant", "ClassConstant" })
        {
            var error = Assert.Throws<CompilerException>(() => reader.Read(image.Method(method)).Defaults);
            Assert.Equal(DiagnosticCode.UnsupportedMetadata, error.Diagnostic.Code);
            Assert.Contains("malformed parameter list or default value", error.Diagnostic.Message, StringComparison.Ordinal);
        }
    }

    // A generic method's signature counts its type parameters first; its parameters' defaults are read after them.
    [Fact]
    public void AGenericMethodGivesItsDefaults()
    {
        using var image = new Image();
        var reader = new ParameterFactsReaderFactory().Create(image.Snapshot);

        Assert.Equal([new ParameterDefault(ParameterDefaultKind.Constant, ConstantTypeCode.Int32, 5)],
            reader.Read(image.Method("GenericDefault")).Defaults);
    }

    // CoreLib, which defines System.Type, writes a (signature, Type) [DynamicDependency]'s type as a definition.
    [Fact]
    public void ADependencyOnTheLocalSystemTypeReadsItsName()
    {
        using var image = new Image();
        var dependencyReader = new DynamicDependencyReaderFactory().Create(image.Snapshot);

        Assert.Equal([new DynamicDependency("x", 0, "A.B", null)],
            dependencyReader.Read(image.Method("DependencyLocalType")));
    }

    // A wrong prolog, or a constructor whose second parameter is a type other than System.Type (another definition of
    // the System namespace or one of another namespace), is none of the attribute's shapes, and names nothing.
    [Theory]
    [InlineData("DependencyWrongProlog")]
    [InlineData("DependencyOnObject")]
    [InlineData("DependencyOtherNamespace")]
    public void AMalformedDependencyNamesNothing(string method)
    {
        using var image = new Image();
        var dependencyReader = new DynamicDependencyReaderFactory().Create(image.Snapshot);

        Assert.Empty(dependencyReader.Read(image.Method(method)));
    }

    [Fact]
    public void FactoriesNeedTheirMetadata()
    {
        Assert.Throws<ArgumentNullException>(() => new ParameterFactsReaderFactory().Create(null!));
    }

    private sealed class Image : IDisposable, IManagedAssemblyImageReader
    {
        private readonly byte[] _bytes;
        private readonly ManagedAssembly _assembly;
        private readonly Dictionary<string, int> _methods = [];
        private readonly Dictionary<string, int> _fields = [];

        internal Image()
        {
            var metadata = new MetadataBuilder();
            metadata.AddModule(0, metadata.GetOrAddString("Marked"), default, default, default);
            metadata.AddAssembly(metadata.GetOrAddString("Marked"), new(1, 0), default, default, 0, 0);
            var mscorlib = metadata.AddAssemblyReference(metadata.GetOrAddString("Other"), new(1, 0), default, default,
                0, default);
            var methodRow = 1;
            var parameterRow = 1;
            var fieldRow = 1;
            var annotationConstructor = default(MethodDefinitionHandle);
            var lookalikeConstructor = default(MethodDefinitionHandle);
            var paramArrayConstructor = default(MethodDefinitionHandle);
            var pending = new List<Action>();

            var objectType = AddType("System", "Object", () => { });
            AddType("System.Diagnostics.CodeAnalysis", "DynamicallyAccessedMembersAttribute",
                () => annotationConstructor = Constructor());
            var elsewhere = AddType("Elsewhere", "DynamicallyAccessedMembersAttribute",
                () => lookalikeConstructor = Constructor());
            // The assembly that defines System.Type (CoreLib) writes it as a definition, not a reference.
            var typeType = AddType("System", "Type", () => { });
            var bySignature = default(MethodDefinitionHandle);
            var byLocalType = default(MethodDefinitionHandle);
            var byObject = default(MethodDefinitionHandle);
            var byOtherNamespace = default(MethodDefinitionHandle);
            AddType("System.Diagnostics.CodeAnalysis", "DynamicDependencyAttribute", () =>
            {
                bySignature = ConstructorOf(1, list => list.AddParameter().Type().String());
                byLocalType = ConstructorOf(2, list =>
                {
                    list.AddParameter().Type().String();
                    list.AddParameter().Type().Type(typeType, isValueType: false);
                });
                byObject = ConstructorOf(2, list =>
                {
                    list.AddParameter().Type().String();
                    list.AddParameter().Type().Type(objectType, isValueType: false);
                });
                byOtherNamespace = ConstructorOf(2, list =>
                {
                    list.AddParameter().Type().String();
                    list.AddParameter().Type().Type(elsewhere, isValueType: false);
                });
            });
            AddType("System", "ParamArrayAttribute", () => paramArrayConstructor = Constructor(parameters: 0));
            // A reference to the annotation in another assembly, as a library's attribute is.
            var referencedType = metadata.AddTypeReference(mscorlib, metadata.GetOrAddString("System.Diagnostics.CodeAnalysis"),
                metadata.GetOrAddString("DynamicallyAccessedMembersAttribute"));
            var referencedSignature = new BlobBuilder();
            new BlobEncoder(referencedSignature).MethodSignature(isInstanceMethod: true)
                .Parameters(1, result => result.Void(), parameters => parameters.AddParameter().Type().Int32());
            var referencedConstructor = metadata.AddMemberReference(referencedType, metadata.GetOrAddString(".ctor"),
                metadata.GetOrAddBlob(referencedSignature));
            // An attribute whose constructor is a member of a type specification is not the annotation either.
            var typeSpecification = metadata.AddTypeSpecification(metadata.GetOrAddBlob(new byte[] { 0x1C }));
            var specificationConstructor = metadata.AddMemberReference(typeSpecification, metadata.GetOrAddString(".ctor"),
                metadata.GetOrAddBlob(referencedSignature));

            AddType("Sample", "Holder", () =>
            {
                Field("Stored", Value(-1));
                Field("Plain", null);
                Method("Annotated", 2, (1, Value(3), null, ParameterAttributes.None));
                Method("ShortBlob", 1, (1, new byte[] { 1, 0, 3, 0, 0, 0 }, null, ParameterAttributes.None));
                Method("WrongProlog", 1, (1, new byte[] { 2, 0, 3, 0, 0, 0, 0, 0 }, null, ParameterAttributes.None));
                Method("NamedArgument", 1, (1, new byte[] { 1, 0, 3, 0, 0, 0, 1, 0 }, null, ParameterAttributes.None));
                Method("Lookalike", 1, (1, null, null, ParameterAttributes.None));
                var lookalike = (EntityHandle)lookalikeConstructor;
                var parameter = MetadataTokens.ParameterHandle(parameterRow - 1);
                metadata.AddCustomAttribute(parameter, lookalike, metadata.GetOrAddBlob(Value(5)));
                metadata.AddCustomAttribute(parameter, specificationConstructor, metadata.GetOrAddBlob(Value(6)));
                Method("Referenced", 1, (1, null, null, ParameterAttributes.None));
                metadata.AddCustomAttribute(MetadataTokens.ParameterHandle(parameterRow - 1), referencedConstructor,
                    metadata.GetOrAddBlob(Value(7)));
                Method("StrayRow", 1, (1, null, null, ParameterAttributes.HasDefault), (4, Value(9), null,
                    ParameterAttributes.None));
                Method("ParamArrayFirst", 2, (1, null, null, ParameterAttributes.None));
                metadata.AddCustomAttribute(MetadataTokens.ParameterHandle(parameterRow - 1), paramArrayConstructor,
                    metadata.GetOrAddBlob(new byte[] { 1, 0, 0, 0 }));
                Method("Defaults", 17,
                    (1, null, (object)true, ParameterAttributes.Optional),
                    (2, null, 'c', ParameterAttributes.Optional),
                    (3, null, (sbyte)-1, ParameterAttributes.Optional),
                    (4, null, (byte)2, ParameterAttributes.Optional),
                    (5, null, (short)-3, ParameterAttributes.Optional),
                    (6, null, (ushort)4, ParameterAttributes.Optional),
                    (7, null, -5, ParameterAttributes.Optional),
                    (8, null, 6u, ParameterAttributes.Optional),
                    (9, null, -7L, ParameterAttributes.Optional),
                    (10, null, ulong.MaxValue, ParameterAttributes.Optional),
                    (11, null, 1.5f, ParameterAttributes.Optional),
                    (12, null, 2.5, ParameterAttributes.Optional),
                    (13, null, "text", ParameterAttributes.Optional),
                    (14, null, Null.Value, ParameterAttributes.Optional),
                    (15, null, null, ParameterAttributes.Optional),
                    (16, null, null, ParameterAttributes.None),
                    (17, null, null, ParameterAttributes.None));
                metadata.AddCustomAttribute(MetadataTokens.ParameterHandle(parameterRow - 1), paramArrayConstructor,
                    metadata.GetOrAddBlob(new byte[] { 1, 0, 0, 0 }));
                Dependency("DependencyWrongProlog", bySignature, [2, 0, 1, (byte)'x', 0, 0]);
                Dependency("DependencyLocalType", byLocalType, [1, 0, 1, (byte)'x', 3, (byte)'A', (byte)'.', (byte)'B', 0, 0]);
                Dependency("DependencyOnObject", byObject, [1, 0, 1, (byte)'x', 0, 0, 0, 0, 0, 0]);
                Dependency("DependencyOtherNamespace", byOtherNamespace, [1, 0, 1, (byte)'x', 0, 0, 0, 0, 0, 0]);
                GenericMethod("GenericDefault");
                Method("ShortConstant", 1, (1, null, new Raw(ConstantTypeCode.Int32, [1, 2]), ParameterAttributes.Optional));
                Method("ClassConstant", 1, (1, null, new Raw(ConstantTypeCode.Invalid, [0, 0, 0, 0]),
                    ParameterAttributes.Optional));
            });

            var image = new BlobBuilder();
            new ManagedPEBuilder(new(imageCharacteristics: Characteristics.Dll), new(metadata), new()).Serialize(image);
            _bytes = image.ToArray();
            _assembly = new ManagedAssemblyLoader(this, new ValueTypeDefinitionStackKindResolver(),
                new NativeImportDeclarationReader(), new NativeCallbackDeclarationReader()).Load("marked.dll");
            Snapshot = new([_assembly], _assembly.Identity, [.. _assembly.Types.Values], [.. _assembly.Methods.Values], []);

            TypeDefinitionHandle AddType(string ns, string name, Action members)
            {
                var type = metadata.AddTypeDefinition(TypeAttributes.Public, metadata.GetOrAddString(ns),
                    metadata.GetOrAddString(name), default, MetadataTokens.FieldDefinitionHandle(fieldRow),
                    MetadataTokens.MethodDefinitionHandle(methodRow));
                members();
                return type;
            }

            // A constructor whose parameters the encoder writes.
            MethodDefinitionHandle ConstructorOf(int parameters, Action<ParametersEncoder> encode)
            {
                var signature = new BlobBuilder();
                new BlobEncoder(signature).MethodSignature(isInstanceMethod: true).Parameters(parameters,
                    result => result.Void(), encode);
                methodRow++;
                return metadata.AddMethodDefinition(MethodAttributes.Public, MethodImplAttributes.IL,
                    metadata.GetOrAddString(".ctor"), metadata.GetOrAddBlob(signature), -1,
                    MetadataTokens.ParameterHandle(parameterRow));
            }

            // A method carrying one [DynamicDependency] of the constructor given, with the value blob given.
            void Dependency(string name, MethodDefinitionHandle constructor, byte[] value)
            {
                Method(name, 0);
                metadata.AddCustomAttribute(MetadataTokens.MethodDefinitionHandle(_methods[name] & 0xFFFFFF), constructor,
                    metadata.GetOrAddBlob(value));
            }

            MethodDefinitionHandle Constructor(int parameters = 1)
            {
                var signature = new BlobBuilder();
                new BlobEncoder(signature).MethodSignature(isInstanceMethod: true).Parameters(parameters,
                    result => result.Void(), list =>
                    {
                        for (var index = 0; index < parameters; index++) list.AddParameter().Type().Int32();
                    });
                methodRow++;
                return metadata.AddMethodDefinition(MethodAttributes.Public, MethodImplAttributes.IL,
                    metadata.GetOrAddString(".ctor"), metadata.GetOrAddBlob(signature), -1,
                    MetadataTokens.ParameterHandle(parameterRow));
            }

            void Field(string name, byte[]? annotation)
            {
                var signature = new BlobBuilder();
                new BlobEncoder(signature).Field().Type().Int32();
                var field = metadata.AddFieldDefinition(FieldAttributes.Public | FieldAttributes.Static,
                    metadata.GetOrAddString(name), metadata.GetOrAddBlob(signature));
                _fields[name] = MetadataTokens.GetToken(field);
                fieldRow++;
                if (annotation is not null)
                {
                    metadata.AddCustomAttribute(field, annotationConstructor, metadata.GetOrAddBlob(annotation));
                }
            }

            void Method(string name, int count,
                params (int Sequence, byte[]? Annotation, object? Default, ParameterAttributes Attributes)[] rows)
            {
                var signature = new BlobBuilder();
                new BlobEncoder(signature).MethodSignature().Parameters(count, result => result.Void(), list =>
                {
                    for (var index = 0; index < count; index++) list.AddParameter().Type().Int32();
                });
                var first = MetadataTokens.ParameterHandle(parameterRow);
                foreach (var row in rows)
                {
                    var attributes = row.Attributes | (row.Default is null ? 0 : ParameterAttributes.HasDefault);
                    var parameter = metadata.AddParameter(attributes, metadata.GetOrAddString("p" + row.Sequence),
                        row.Sequence);
                    parameterRow++;
                    if (row.Annotation is not null)
                    {
                        metadata.AddCustomAttribute(parameter, annotationConstructor, metadata.GetOrAddBlob(row.Annotation));
                    }
                    switch (row.Default)
                    {
                        case null:
                            break;
                        case Null:
                            metadata.AddConstant(parameter, null);
                            break;
                        case Raw raw:
                            // A Constant row as an untrusted writer may leave it.
                            var blob = new BlobBuilder();
                            blob.WriteBytes(raw.Bytes);
                            AddRawConstant(parameter, raw.Code, blob);
                            break;
                        default:
                            metadata.AddConstant(parameter, row.Default);
                            break;
                    }
                }
                var method = metadata.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Static,
                    MethodImplAttributes.IL, metadata.GetOrAddString(name), metadata.GetOrAddBlob(signature), -1, first);
                _methods[name] = MetadataTokens.GetToken(method);
                methodRow++;
            }

            // M<T>(int p1 = 5): a generic method's signature counts its type parameters before its parameters.
            void GenericMethod(string name)
            {
                var signature = new BlobBuilder();
                new BlobEncoder(signature).MethodSignature(genericParameterCount: 1).Parameters(1, result => result.Void(),
                    list => list.AddParameter().Type().Int32());
                var first = MetadataTokens.ParameterHandle(parameterRow);
                var parameter = metadata.AddParameter(ParameterAttributes.Optional | ParameterAttributes.HasDefault,
                    metadata.GetOrAddString("p1"), 1);
                metadata.AddConstant(parameter, 5);
                parameterRow++;
                var method = metadata.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Static,
                    MethodImplAttributes.IL, metadata.GetOrAddString(name), metadata.GetOrAddBlob(signature), -1, first);
                metadata.AddGenericParameter(method, GenericParameterAttributes.None, metadata.GetOrAddString("T"), 0);
                _methods[name] = MetadataTokens.GetToken(method);
                methodRow++;
            }

            void AddRawConstant(ParameterHandle parameter, ConstantTypeCode code, BlobBuilder value)
            {
                // MetadataBuilder writes a Constant row only from a value; this one is written from its parts.
                var row = typeof(MetadataBuilder).GetField("_constantTable",
                    BindingFlags.NonPublic | BindingFlags.Instance)!;
                var table = row.GetValue(metadata)!;
                var add = table.GetType().GetMethod("Add")!;
                var rowType = table.GetType().GetGenericArguments()[0];
                var instance = Activator.CreateInstance(rowType)!;
                rowType.GetField("Type")!.SetValue(instance, (byte)code);
                rowType.GetField("Parent")!.SetValue(instance, CodedIndex.HasConstant(parameter));
                rowType.GetField("Value")!.SetValue(instance, metadata.GetOrAddBlob(value));
                add.Invoke(table, [instance]);
            }
        }

        internal MetadataCompilationSnapshot Snapshot { get; }

        internal AssemblyIdentity Identity => _assembly.Identity;

        internal EntityKey Method(string name) => new(Identity, _methods[name]);

        internal EntityKey Field(string name) => new(Identity, _fields[name]);

        public byte[] Read(string path) => _bytes;

        public void Dispose() => _assembly.Dispose();

        // The attribute's value blob: the prolog, the members and no named arguments.
        private static byte[] Value(int members) => [1, 0, .. BitConverter.GetBytes(members), 0, 0];
    }

    private sealed class Null
    {
        public static Null Value { get; } = new();
    }

    private sealed record Raw(ConstantTypeCode Code, byte[] Bytes);
}
