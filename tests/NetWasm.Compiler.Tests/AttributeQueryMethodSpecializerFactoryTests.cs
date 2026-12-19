// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Microsoft.Extensions.DependencyInjection;
using NetWasm.Compiler.Analysis;
using NetWasm.Compiler.Analysis.Attributes;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Metadata;

namespace NetWasm.Compiler.Tests;

public sealed class AttributeQueryMethodSpecializerFactoryTests
{
    [Fact]
    public void FeatureRegistrationProvidesTheSpecializerFactory()
    {
        using var services = new ServiceCollection()
            .AddSingleton<IMetadataCompilationMaterializationFactory, MetadataCompilationMaterializationFactory>()
            .AddAttributeAnalysis().BuildServiceProvider();
        Assert.IsType<AttributeQueryMethodSpecializerFactory>(
            services.GetRequiredService<IAttributeQueryMethodSpecializerFactory>());
    }

    [Fact]
    public void AnAssemblyWithoutAttributeContractsKeepsItsOriginalSpecializer()
    {
        using var fixture = new Fixture();
        var services = fixture.Services(includeContracts: false);
        Assert.Same(fixture, services.Specializer);
        // With no queries to lower, the lowering another specializer's bodies take leaves them as they are.
        Assert.Same(fixture.Input, services.Queries.Lower(fixture.Input));
        Assert.Equal(0, fixture.ConstructorResolutions);
    }

    [Fact]
    public void BoundFeaturePreservesBodiesWithoutQueriesAfterSpecialization()
    {
        using var fixture = new Fixture();
        var factoryResult = fixture.Create();
        Assert.IsType<AttributeQueryMethodSpecializer>(factoryResult);
        Assert.Same(fixture.Specialized, factoryResult.Rewrite(fixture.Input));
        Assert.Equal(3, fixture.ConstructorResolutions);
        Assert.Equal(1, fixture.Specializations);
    }

    // The services' lowering is the one their specializer applies, for another specializer's bodies.
    [Fact]
    public void TheServicesLoweringLeavesABodyWithoutQueries()
    {
        using var fixture = new Fixture();
        var services = fixture.Services();
        Assert.IsType<AttributeQueryLowerer>(services.Queries);
        Assert.Same(fixture.Specialized, services.Queries.Lower(fixture.Specialized));
        Assert.Equal(0, fixture.Specializations);
    }

    [Theory]
    [InlineData("System.Attribute", true)]
    [InlineData("System.Reflection.CustomAttributeExtensions", true)]
    [InlineData("System.Type", false)]
    [InlineData("System.Reflection.MemberInfo", false)]
    [InlineData("System.Reflection.ICustomAttributeProvider", false)]
    public void EveryBoundQueryOwnerKeepsUnfilteredEnumerationManaged(string owner, bool isStatic)
    {
        using var fixture = new Fixture();
        var definition = new MethodDefinitionModel(new(fixture.Assembly, 0x060000ff),
            fixture.FindType(owner).Key, "GetCustomAttributes", isStatic,
            MethodSignatureModel.Create(CliValueKind.ManagedReference), 0);
        fixture.Query = new(definition, CliTypeIdentity.FromDefinition(fixture.FindType(owner)), [], definition.Signature);
        // Unfiltered overloads keep their managed bodies and catchable platform fallbacks.
        Assert.Same(fixture.Specialized, fixture.Create().Rewrite(fixture.Input));
        Assert.Equal(1, fixture.Specializations);
    }

    // Assembly queries need RuntimeAssembly.Of and Type.Assembly beside Assembly: a core library with Assembly but
    // without either has no assembly sources, so Assembly is no query owner and its queries keep their bodies.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AssemblyQueriesNeedRuntimeAssemblyOfAndTypeAssembly(bool withAssemblyOf)
    {
        using var fixture = new Fixture(withAssembly: true, withAssemblyOf);
        var owner = fixture.FindType("System.Reflection.Assembly");
        var definition = new MethodDefinitionModel(new(fixture.Assembly, 0x060000ff), owner.Key, "GetCustomAttributes", false,
            MethodSignatureModel.Create(CliValueKind.ManagedReference), 0);
        fixture.Query = new(definition, CliTypeIdentity.FromDefinition(owner), [], definition.Signature);

        Assert.Same(fixture.Specialized, fixture.Create().Rewrite(fixture.Input));
        Assert.Equal(1, fixture.Specializations);
    }

    // With all three, Assembly queries have their sources even where the core library has no Type.Module or
    // Assembly.ManifestModule, which only module queries need.
    [Fact]
    public void AssemblySourcesNeedNoModuleMembers()
    {
        using var fixture = new Fixture(withAssembly: true, withAssemblyOf: true, withTypeAssembly: true, assemblyQueryMembers: 3);

        Assert.IsType<AttributeQueryMethodSpecializer>(fixture.Create());
    }

    // With assembly sources, queries on an assembly known only at run time compose their lowering, which resolves the
    // three methods by which the dispatch reaches the Assembly objects it compares with: RuntimeAssembly.Find,
    // Assembly.GetEntryAssembly() and Type.Assembly.
    [Fact]
    public void RunTimeAssemblyQueriesResolveTheMethodsTheDispatchCalls()
    {
        using var fixture = new Fixture(withAssembly: true, withAssemblyOf: true, withTypeAssembly: true, assemblyQueryMembers: 3);

        Assert.IsType<AttributeQueryMethodSpecializer>(fixture.Create());
        Assert.Equal(["Find", "GetEntryAssembly", "get_Assembly"],
            fixture.MethodResolutions.Select(method => method.Name).Order(StringComparer.Ordinal));
    }

    // A core library with assembly sources ships with the compiler, so RuntimeAssembly.Find, Assembly.GetEntryAssembly()
    // and the type table's EntryAssembly reader are contract members: one without any of them does not match the
    // compiler, and the build fails naming the member rather than leaving the queries at their run-time paths. The
    // instance Find beside the static one is not it.
    [Theory]
    [InlineData(0, "System.Reflection.RuntimeAssembly must define exactly one 'Find' static method")]
    [InlineData(1, "System.Reflection.Assembly must define exactly one 'GetEntryAssembly' static method")]
    [InlineData(2, "System.RuntimeTypeTable must define exactly one 'EntryAssembly' static method")]
    public void RunTimeAssemblyQueriesNeedTheirContractMembers(int members, string message)
    {
        using var fixture = new Fixture(withAssembly: true, withAssemblyOf: true, withTypeAssembly: true, assemblyQueryMembers: members);

        var error = Assert.Throws<CompilerException>(() => fixture.Create());

        Assert.Equal(DiagnosticCode.RuntimeContract, error.Diagnostic.Code);
        Assert.Equal(message, error.Diagnostic.Message);
    }

    // A core library without Activator answers no CreateInstance(Type): the program gets no activation reducer, no
    // tables and no descriptors.
    [Fact]
    public void ACoreLibraryWithoutActivatorHasNoAnnotatedActivations()
    {
        using var fixture = new Fixture();

        var services = fixture.Services();

        Assert.IsType<EmptyProgramReducer>(services.AnnotatedActivations);
        Assert.IsType<EmptyProgramReducer>(services.MarkedMembers);
        Assert.Same(NetWasm.Compiler.Analysis.Activation.NoMarkedMethodDescriptors.Instance, services.MarkedMethodDescriptors);
        Assert.False(services.MarkedMethodDescriptors.Contains(fixture.AnyMethodInstance()));
    }

    // With Activator, its two placeholders, the construction they call and the failure for an unannotated Type are
    // contract members.
    [Fact]
    public void AnnotatedActivationsResolveTheirContractMembers()
    {
        using var fixture = new Fixture(activatorMembers: 4, markedMembers: 5);

        Assert.IsType<NetWasm.Compiler.Analysis.Activation.AnnotatedActivationReducer>(fixture.Services().AnnotatedActivations);
        // MarkedMembers' placeholders resolve too (MarkedMembersResolveTheirContractMembers).
        Assert.Equal(["ConstructAnnotated", "CreateAnnotatedInstance", "NotAnnotated"],
            fixture.MethodResolutions.Select(method => method.Name)
                .Where(name => name is not ("Constructor" or "Default" or "IsParamArray" or "Members" or "Value"))
                .Order(StringComparer.Ordinal));
    }

    // A core library with Activator ships with the compiler, so one without any of the members does not match it, and
    // the build fails naming the member.
    [Theory]
    [InlineData(0, "'ConstructAnnotated'")]
    [InlineData(1, "'CreateAnnotatedInstance' non-generic method")]
    [InlineData(2, "'CreateAnnotatedInstance' generic method")]
    [InlineData(3, "'NotAnnotated'")]
    public void AnnotatedActivationsNeedTheirContractMembers(int members, string member)
    {
        using var fixture = new Fixture(activatorMembers: members);

        var error = Assert.Throws<CompilerException>(() => fixture.Services());

        Assert.Equal(DiagnosticCode.RuntimeContract, error.Diagnostic.Code);
        Assert.Equal("System.Activator must define exactly one " + member, error.Diagnostic.Message);
    }

    // MarkedMembers ships with Activator, so a core library with Activator and without it fails the build rather than
    // quietly leaving CreateInstance(Type, args) without its tables.
    [Fact]
    public void ACoreLibraryWithActivatorNeedsMarkedMembers()
    {
        using var fixture = new Fixture(activatorMembers: 4);

        var error = Assert.Throws<CompilerException>(() => fixture.Services());

        Assert.Equal(DiagnosticCode.RuntimeContract, error.Diagnostic.Code);
        Assert.Equal("System.Activator needs exactly one System.Reflection.MarkedMembers", error.Diagnostic.Message);
    }

    // With MarkedMembers, its five placeholders are contract members, one reducer writes the tables, and the planner
    // reads the descriptors they hold.
    [Fact]
    public void MarkedMembersResolveTheirContractMembers()
    {
        using var fixture = new Fixture(activatorMembers: 4, markedMembers: 5);

        var services = fixture.Services();

        var reducer = Assert.IsType<NetWasm.Compiler.Analysis.Activation.MarkedMemberTableReducer>(services.MarkedMembers);
        Assert.IsType<NetWasm.Compiler.Analysis.Activation.MarkedMethodDescriptors>(services.MarkedMethodDescriptors);
        Assert.False(services.MarkedMethodDescriptors.Contains(fixture.AnyMethodInstance()));
        Assert.Equal(["Constructor", "Default", "IsParamArray", "Members", "Value"],
            fixture.MethodResolutions.Select(method => method.Name)
                .Where(name => name is "Constructor" or "Default" or "IsParamArray" or "Members" or "Value")
                .Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(0, "'Constructor'")]
    [InlineData(1, "'IsParamArray'")]
    [InlineData(2, "'Default'")]
    [InlineData(3, "'Value'")]
    [InlineData(4, "'Members'")]
    public void MarkedMembersNeedTheirContractMembers(int members, string member)
    {
        using var fixture = new Fixture(activatorMembers: 4, markedMembers: members);

        var error = Assert.Throws<CompilerException>(() => fixture.Services());

        Assert.Equal(DiagnosticCode.RuntimeContract, error.Diagnostic.Code);
        Assert.Equal("System.Reflection.MarkedMembers must define exactly one " + member, error.Diagnostic.Message);
    }

    private sealed class Fixture : IDisposable, IMethodSpecializer, ITypeRepository, IFieldRepository,
        IMethodRepository, ITypeFinder, ITypeDefinitionResolver, ITypeIdentityResolver,
        IMethodInstanceResolver, ITypeRelationshipClassifier, IBaseTypeResolver, ICalledMethodResolver,
        ITypeOperandResolver, ISymbolFormatter, IManagedAssemblyImageReader, IMethodBodyReader,
        NetWasm.Compiler.Analysis.Activation.IOriginalBodyReader
    {
        private readonly ManagedAssembly _assembly;
        private readonly MetadataCompilationSnapshot _metadata;
        private readonly byte[] _image;
        internal AssemblyIdentity Assembly => _assembly.Identity;
        internal CilMethodBody Input { get; }
        internal CilMethodBody Specialized { get; }
        internal MethodInstanceModel? Query { get; set; }
        internal int ConstructorResolutions { get; private set; }
        internal int Specializations { get; private set; }
        internal List<MethodDefinitionModel> MethodResolutions { get; } = [];

        // assemblyQueryMembers: 1 adds RuntimeAssembly.Find, 2 also Assembly.GetEntryAssembly(), 3 also the type table's
        // EntryAssembly reader; Find beside a same-named instance method, which is not the one.
        // activatorMembers: -1 has no System.Activator; 0 an empty one; 1 adds ConstructAnnotated(Type), 2 also
        // CreateAnnotatedInstance(Type, bool), 3 also CreateAnnotatedInstance<T>(bool), 4 also NotAnnotated(Type).
        internal Fixture(bool withAssembly = false, bool withAssemblyOf = false, bool withTypeAssembly = false,
            int assemblyQueryMembers = 0, int activatorMembers = -1, int markedMembers = -1)
        {
            // A metadata-only in-memory assembly exercises factory composition;
            // behavioral inputs are supplied through the interfaces below.
            var metadata = new MetadataBuilder();
            metadata.AddModule(0, metadata.GetOrAddString("AttributeComposition"), default, default, default);
            metadata.AddAssembly(metadata.GetOrAddString("AttributeComposition"), new(1, 0), default, default, 0, 0);
            var methodRow = 1;
            AddType("System", "Object");
            AddType("System", "Attribute");
            if (withTypeAssembly) AddType("System", "Type", ("get_Assembly", false, 0));
            else AddType("System", "Type");
            AddType("System.Reflection", "MemberInfo");
            AddType("System.Reflection", "ICustomAttributeProvider");
            AddType("System.Reflection", "CustomAttributeExtensions");
            AddType("System", "Nullable", ("Other", true, 0), ("GetUnderlyingType", false, 0), ("GetUnderlyingType", true, 1));
            AddType("System", "Nullable`1");
            AddType("System.Reflection", "AmbiguousMatchException", ("Other", false, 0),
                (".ctor", true, 0), (".ctor", false, 1), (".ctor", false, 0));
            AddType("System", "NullReferenceException", ("Other", false, 0), (".ctor", false, 1), (".ctor", false, 0));
            AddType("System", "ArgumentNullException", ("Other", false, 1), (".ctor", false, 0), (".ctor", false, 1));
            AddType("System", "SerializableAttribute");
            AddType("System.Runtime.InteropServices", "ComImportAttribute");
            AddType("System.Runtime.InteropServices", "StructLayoutAttribute");
            AddType("System", "AttributeUsageAttribute");
            AddType("System", "Action`1", ("Other", false, 0), (".ctor", false, 0));
            AddType("System.Runtime.CompilerServices", "RuntimeCustomAttributes", ("Other", true, 0), ("ApplySetter", true, 0));
            if (withAssembly && assemblyQueryMembers >= 2)
                AddType("System.Reflection", "Assembly", ("GetCustomAttributes", false, 0), ("GetEntryAssembly", true, 0));
            else if (withAssembly) AddType("System.Reflection", "Assembly", ("GetCustomAttributes", false, 0));
            if (withAssemblyOf && assemblyQueryMembers >= 1)
                AddType("System.Reflection", "RuntimeAssembly", ("Of", true, 0), ("Find", false, 0), ("Find", true, 1));
            else if (withAssemblyOf) AddType("System.Reflection", "RuntimeAssembly", ("Of", true, 0));
            if (assemblyQueryMembers >= 3) AddType("System", "RuntimeTypeTable", ("EntryAssembly", true, 0));
            if (activatorMembers >= 0)
            {
                AddActivator(
                [
                    .. activatorMembers >= 1 ? [("ConstructAnnotated", 1, 0)] : Array.Empty<(string, int, int)>(),
                    .. activatorMembers >= 2 ? [("CreateAnnotatedInstance", 2, 0)] : Array.Empty<(string, int, int)>(),
                    .. activatorMembers >= 3 ? [("CreateAnnotatedInstance", 1, 1)] : Array.Empty<(string, int, int)>(),
                    .. activatorMembers >= 4 ? [("NotAnnotated", 1, 0)] : Array.Empty<(string, int, int)>(),
                ]);
            }
            if (markedMembers >= 0)
            {
                // MarkedMembers' placeholders (int32 stands in for their parameters' types).
                AddType("System.Reflection", "MarkedMembers",
                [
                    .. markedMembers >= 1 ? [("Constructor", true, 2)] : Array.Empty<(string, bool, int)>(),
                    .. markedMembers >= 2 ? [("IsParamArray", true, 1)] : Array.Empty<(string, bool, int)>(),
                    .. markedMembers >= 3 ? [("Default", true, 3)] : Array.Empty<(string, bool, int)>(),
                    .. markedMembers >= 4 ? [("Value", true, 2)] : Array.Empty<(string, bool, int)>(),
                    .. markedMembers >= 5 ? [("Members", true, 1)] : Array.Empty<(string, bool, int)>(),
                ]);
            }
            var image = new BlobBuilder();
            new ManagedPEBuilder(new(imageCharacteristics: Characteristics.Dll), new(metadata), new()).Serialize(image);
            _image = image.ToArray();
            _assembly = new ManagedAssemblyLoader(this, new ValueTypeDefinitionStackKindResolver(),
                new NativeImportDeclarationReader(), new NativeCallbackDeclarationReader()).Load("memory.dll");
            var unrelated = new TypeDefinitionModel(new(new("Application"), 0x02000001),
                "System", "Attribute", false, [], []);
            _metadata = new([_assembly], Assembly, [.. _assembly.Types.Values, unrelated],
                [.. _assembly.Methods.Values], []);
            Input = new(new(new(Assembly, 0x060000fe), FindType("System.Object").Key, "Run", true,
                MethodSignatureModel.Create(CliValueKind.Void), 0), 0, [], []);
            Specialized = Input with { Instructions = [new(0, 1, CilOperation.Nop, new CilOperand.None())], MaxStack = 1 };

            // System.Activator's static methods, each with its parameters (int32 stands in for their types) and generic
            // parameters.
            void AddActivator((string Name, int Parameters, int GenericParameters)[] methods)
            {
                metadata.AddTypeDefinition(TypeAttributes.Public, metadata.GetOrAddString("System"),
                    metadata.GetOrAddString("Activator"), default, MetadataTokens.FieldDefinitionHandle(1),
                    MetadataTokens.MethodDefinitionHandle(methodRow));
                foreach (var method in methods)
                {
                    var signature = new BlobBuilder();
                    new BlobEncoder(signature).MethodSignature(genericParameterCount: method.GenericParameters)
                        .Parameters(method.Parameters, result => result.Type().Object(), parameters =>
                        {
                            for (var index = 0; index < method.Parameters; index++) parameters.AddParameter().Type().Int32();
                        });
                    var handle = metadata.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Static,
                        MethodImplAttributes.IL, metadata.GetOrAddString(method.Name), metadata.GetOrAddBlob(signature),
                        -1, MetadataTokens.ParameterHandle(1));
                    for (var index = 0; index < method.GenericParameters; index++)
                    {
                        metadata.AddGenericParameter(handle, GenericParameterAttributes.None,
                            metadata.GetOrAddString("T"), index);
                    }
                    methodRow++;
                }
            }

            void AddType(string ns, string name, params (string Name, bool Static, int Parameters)[] methods)
            {
                metadata.AddTypeDefinition(TypeAttributes.Public, metadata.GetOrAddString(ns),
                    metadata.GetOrAddString(name), default, MetadataTokens.FieldDefinitionHandle(1),
                    MetadataTokens.MethodDefinitionHandle(methodRow));
                foreach (var method in methods)
                {
                    var signature = new BlobBuilder();
                    new BlobEncoder(signature).MethodSignature(isInstanceMethod: !method.Static)
                        .Parameters(method.Parameters, result => result.Void(), parameters =>
                        {
                            for (var index = 0; index < method.Parameters; index++) parameters.AddParameter().Type().Int32();
                        });
                    metadata.AddMethodDefinition(MethodAttributes.Public | (method.Static ? MethodAttributes.Static : 0),
                        MethodImplAttributes.IL, metadata.GetOrAddString(method.Name), metadata.GetOrAddBlob(signature),
                        -1, MetadataTokens.ParameterHandle(1));
                    methodRow++;
                }
            }
        }

        internal IMethodSpecializer Create(bool includeContracts = true) => Services(includeContracts).Specializer;

        internal AttributeQueryServices Services(bool includeContracts = true) =>
            ((IAttributeQueryMethodSpecializerFactory)new AttributeQueryMethodSpecializerFactory(new MetadataCompilationMaterializationFactory())).Create(this,
                includeContracts ? _metadata : _metadata with { Types = [FindType("System.Object")] },
                this, this, this, this, this, this, this, this, this, this, this, this, this, this);

        // No test here reads a body as written: the activation analysis reads them only while it reduces a program.
        public CilMethodBody ReadMethodBody(MethodDefinitionModel method) => throw new NotSupportedException();

        public NetWasm.Compiler.ControlFlow.ValidatedControlFlowGraph? Read(MethodInstanceModel method) =>
            throw new NotSupportedException();

        public CilMethodBody ReadMethodBody(MethodInstanceModel method) => throw new NotSupportedException();

        public CilMethodBody Rewrite(CilMethodBody body)
        {
            Assert.Same(Input, body);
            Specializations++;
            return Specialized;
        }

        public MethodInstanceModel ResolveMethodInstance(AssemblyIdentity source, int metadataToken,
            string methodDisplayName, int ilOffset, CliGenericContext? genericContext = null)
        {
            var method = GetMethod(new(source, metadataToken));
            if (methodDisplayName is "get_Assembly" or "GetEntryAssembly" or "Find" or "ConstructAnnotated" or
                "CreateAnnotatedInstance" or "NotAnnotated" or "Constructor" or "IsParamArray" or "Default" or "Value" or
                "Members")
            {
                // The methods a query on an assembly known only at run time calls to reach the Assembly it compares with,
                // and Activator's placeholders and failure, whose instances the activation reducer keeps.
                Assert.Equal(methodDisplayName, method.Name);
                MethodResolutions.Add(method);
                return new(method, GetTypeIdentity(method.DeclaringType), [], method.Signature);
            }
            // The exceptions the lowered queries throw: an ambiguous singular query, and a run-time Type query's null
            // target (ArgumentNullException(paramName) for Attribute's statics and the extensions).
            var declaring = _assembly.Types.Values.Single(type => type.Key == method.DeclaringType).FullName;
            Assert.True(declaring is "System.Reflection.AmbiguousMatchException" or "System.NullReferenceException" or
                "System.ArgumentNullException", declaring);
            Assert.Equal(".ctor", methodDisplayName);
            Assert.False(method.IsStatic);
            Assert.Equal(declaring == "System.ArgumentNullException" ? 1 : 0, method.Signature.ParameterTypes.Length);
            Assert.Equal(0, ilOffset);
            Assert.Null(genericContext);
            ConstructorResolutions++;
            return new(method, GetTypeIdentity(method.DeclaringType), [], method.Signature);
        }

        public TypeDefinitionModel FindType(string fullName) => _assembly.Types.Values.Single(type => type.FullName == fullName);
        public TypeDefinitionModel GetTypeDefinition(EntityKey key) => _assembly.Types[key.MetadataToken];
        public MethodDefinitionModel GetMethod(EntityKey key) => _assembly.Methods[key.MetadataToken];
        public CliTypeIdentity GetTypeIdentity(EntityKey type) => CliTypeIdentity.FromDefinition(GetTypeDefinition(type));
        public MethodInstanceModel? Resolve(CilInstruction instruction) => Query;
        public string Format(MethodDefinitionModel method) => method.Name;
        public FieldDefinitionModel GetField(EntityKey key) => throw new NotSupportedException();
        public TypeDefinitionModel ResolveTypeIdentity(CliTypeIdentity identity) => throw new NotSupportedException();
        public TypeRelationship Classify(CliTypeIdentity candidate, CliTypeIdentity target) => throw new NotSupportedException();
        public CliTypeIdentity? Resolve(CliTypeIdentity type) => throw new NotSupportedException();
        public CliTypeIdentity Resolve(CilInstruction instruction, MethodInstanceModel? methodInstance) => throw new NotSupportedException();
        public string Format(EntityKey key) => throw new NotSupportedException();
        public byte[] Read(string path)
        {
            Assert.Equal("memory.dll", path);
            return _image;
        }
        public void Dispose() => _assembly.Dispose();

        internal MethodInstanceModel AnyMethodInstance()
        {
            var method = _assembly.Methods.Values.First();
            return new(method, GetTypeIdentity(method.DeclaringType), [], method.Signature);
        }
    }
}
