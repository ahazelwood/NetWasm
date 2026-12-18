// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Collections.Immutable;
using System.Linq;
using NetWasm.Compiler.ControlFlow;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Core.IntermediateRepresentation.Attributes;
using NetWasm.Compiler.Core.Types;
using NetWasm.Compiler.Metadata;

namespace NetWasm.Compiler.Analysis.Attributes;

// Abstract Factory: compose bounded attribute lowering for one compilation.
// Metadata selection, provenance, construction and rewriting stay in their actors.
internal sealed class AttributeQueryMethodSpecializerFactory(
    IMetadataCompilationMaterializationFactory materializations) : IAttributeQueryMethodSpecializerFactory
{
    public AttributeQueryServices Create(
        IMethodSpecializer specializer,
        MetadataCompilationSnapshot metadata,
        ITypeRepository typeRepository,
        IFieldRepository fieldRepository,
        IMethodRepository methodRepository,
        ITypeFinder typeFinder,
        ITypeDefinitionResolver typeDefinitions,
        ITypeIdentityResolver typeIdentities,
        IMethodInstanceResolver methodInstances,
        ITypeRelationshipClassifier relationships,
        IBaseTypeResolver baseTypes,
        ICalledMethodResolver calls,
        ITypeOperandResolver types,
        ISymbolFormatter symbols,
        IMethodBodyReader methodBodies)
    {
        if (!metadata.Types.Any(type => type.FullName == "System.Attribute"))
        {
            return new(specializer, NoAttributeQueries.Instance, EmptyProgramReducer.Instance,
                NoUnplannedAttributeQueries.Instance, EmptyProgramReducer.Instance, EmptyProgramReducer.Instance,
                Activation.NoMarkedMethodDescriptors.Instance);
        }

        var attributeType = typeFinder.FindType("System.Attribute");
        var typeType = typeFinder.FindType("System.Type");
        var memberType = typeFinder.FindType("System.Reflection.MemberInfo");
        // Assembly attribute queries need CoreLib's Assembly, the RuntimeAssembly.Of<T>() that Assembly.GetExecutingAssembly()
        // becomes, and Type.Assembly.
        var assemblyType = metadata.Types.SingleOrDefault(type => type.Key.Assembly == attributeType.Key.Assembly &&
            type.FullName == "System.Reflection.Assembly");
        var assemblyOf = metadata.Types.SingleOrDefault(type => type.Key.Assembly == attributeType.Key.Assembly &&
                type.FullName == "System.Reflection.RuntimeAssembly")?.Methods.Select(methodRepository.GetMethod)
            .SingleOrDefault(method => method.Name == "Of" && method.IsStatic);
        var typeAssembly = typeType.Methods.Select(methodRepository.GetMethod)
            .SingleOrDefault(method => method.Name == "get_Assembly" && !method.IsStatic);
        // Module queries need Type.Module and Assembly.ManifestModule, which name a known assembly's module.
        var moduleType = metadata.Types.SingleOrDefault(type => type.Key.Assembly == attributeType.Key.Assembly &&
            type.FullName == "System.Reflection.Module");
        var typeModule = typeType.Methods.Select(methodRepository.GetMethod)
            .SingleOrDefault(method => method.Name == "get_Module" && !method.IsStatic);
        var manifestModule = assemblyType?.Methods.Select(methodRepository.GetMethod)
            .SingleOrDefault(method => method.Name == "get_ManifestModule" && !method.IsStatic);
        var assemblies = assemblyType is null || assemblyOf is null || typeAssembly is null
            ? null
            : new AttributeAssemblySources(typeDefinitions, assemblyOf.Key, typeAssembly.Key, typeModule?.Key,
                manifestModule?.Key);
        var queryOwners = metadata.Types
            .Where(type => type.Key.Assembly == attributeType.Key.Assembly && AttributeQueryApis.OwnerTypes.Contains(type.FullName))
            .Where(type => type.FullName is not ("System.Reflection.Assembly" or "System.Reflection.Module") || assemblies is not null)
            .ToImmutableDictionary(type => type.Key, type => type.FullName switch
            {
                "System.Attribute" => AttributeQueryApiKind.AttributeStatic,
                "System.Reflection.CustomAttributeExtensions" => AttributeQueryApiKind.Extension,
                _ => AttributeQueryApiKind.Instance,
            });
        var nullable = typeFinder.FindType("System.Nullable");
        var nullableDefinition = typeIdentities.GetTypeIdentity(typeFinder.FindType("System.Nullable`1").Key);
        var unwrapMethods = nullable.Methods.Select(methodRepository.GetMethod)
            .Where(method => method.Name == "GetUnderlyingType" && method.IsStatic)
            .Select(method => method.Key).ToImmutableHashSet();
        var ambiguity = typeFinder.FindType("System.Reflection.AmbiguousMatchException").Methods
            .Select(methodRepository.GetMethod)
            .ContractMember(method => method.Name == ".ctor" && !method.IsStatic && method.Signature.ParameterTypes.IsEmpty,
                "System.Reflection.AmbiguousMatchException", ".ctor", "of no parameters");
        var objectIdentity = typeIdentities.GetTypeIdentity(typeFinder.FindType("System.Object").Key);
        var attributeIdentity = typeIdentities.GetTypeIdentity(attributeType.Key);
        // The attributes desktop adds to a type's own from its flags, each built by its parameterless constructor.
        AttributeConstructionPlan? Pseudo(string name)
        {
            var type = metadata.Types.SingleOrDefault(type => type.Key.Assembly == attributeType.Key.Assembly && type.FullName == name);
            var constructor = type?.Methods.Select(methodRepository.GetMethod)
                .SingleOrDefault(method => method.Name == ".ctor" && !method.IsStatic && method.Signature.ParameterTypes.IsEmpty);
            return type is null || constructor is null ? null : new(typeIdentities.GetTypeIdentity(type.Key),
                methodInstances.ResolveMethodInstance(constructor.Key.Assembly, constructor.Key.MetadataToken, constructor.Name, 0),
                [], []);
        }
        var pseudoAttributes = new PseudoAttributeSelector(typeDefinitions, objectIdentity, attributeIdentity,
            Pseudo("System.SerializableAttribute"), Pseudo("System.Runtime.InteropServices.ComImportAttribute"));
        var attributeValues = new CustomAttributeValueDecoderFactory().Create(metadata,
            typeDefinitions, typeIdentities, methodInstances, typeType.Key);
        var attributeDescriptors = new CustomAttributeDescriptorReaderFactory().Create(metadata,
            typeDefinitions, typeIdentities);
        var attributeTypes = new AttributeTypeFilter(relationships, baseTypes, typeDefinitions);
        var attributeMatches = new AttributeMatchSelector(attributeDescriptors,
            new AttributeUsageReader(attributeDescriptors, attributeValues,
                typeIdentities.GetTypeIdentity(typeFinder.FindType("System.AttributeUsageAttribute").Key)),
            attributeTypes, baseTypes);
        var setterDelegate = typeFinder.FindType("System.Action`1").Methods
            .Select(methodRepository.GetMethod).ContractMember(method => method.Name == ".ctor", "System.Action`1", ".ctor");
        var setterInvoke = typeFinder.FindType("System.Runtime.CompilerServices.RuntimeCustomAttributes").Methods
            .Select(methodRepository.GetMethod)
            .ContractMember(method => method.Name == "ApplySetter", "System.Runtime.CompilerServices.RuntimeCustomAttributes",
                "ApplySetter");
        var typeIdentity = typeIdentities.GetTypeIdentity(typeType.Key);
        var classifier = new AttributeQueryClassifier(queryOwners, typeIdentities.GetTypeIdentity(memberType.Key),
            typeIdentity, assemblies is null ? null : typeIdentities.GetTypeIdentity(assemblyType!.Key),
            objectIdentity, attributeIdentity,
            assemblies is null || moduleType is null ? null : typeIdentities.GetTypeIdentity(moduleType.Key));
        var graphs = new ControlFlowGraphBuilderFactory().Create();
        // A type definition's members as reflection lists them, for the marked members' tables.
        var reflectable = new ReflectableMembersFactory().Create(metadata);
        var stacks = new TypedStackValidatorFactory(new StackTypeCompatibilityValidator())
            .Create(typeRepository, fieldRepository, methodRepository);
        var provenance = new AttributeProvenanceAnalyzer(calls, types,
            new ReadonlyTypeFieldValueResolverFactory().Create(metadata, methodInstances,
                typeDefinitions, typeRepository, typeType.Key),
            unwrapMethods, nullableDefinition, assemblies, new AttributeTypeValueClassifier(relationships, typeIdentity),
            fieldRepository);
        var resolver = new AttributeQueryResolver(typeDefinitions, relationships, attributeIdentity, objectIdentity);
        var planner = new AttributeQueryPlanner(attributeMatches, new AttributeConstructionPlanner(methodInstances,
            attributeValues, new CustomAttributeMemberResolverFactory(materializations).Create(metadata, typeDefinitions,
                typeIdentities, typeRepository, fieldRepository, methodRepository, methodInstances),
            new AttributeArgumentDecoder(typeIdentity), baseTypes),
            new AssemblyAttributeDescriptorReaderFactory().Create(metadata, typeDefinitions, typeIdentities), attributeTypes,
            pseudoAttributes, new ModuleAttributeDescriptorReaderFactory().Create(metadata, typeDefinitions, typeIdentities));
        var fragments = new AttributeQueryCilBuilder(new AttributeConstructionCilBuilder(
            new AttributeSetterBindingResolver(methodInstances, setterDelegate.Key, setterInvoke.Key)));
        var bodies = new AttributeQueryBodyRewriter();
        var nullReference = Constructor("System.NullReferenceException", 0);
        var argumentNull = Constructor("System.ArgumentNullException", 1);
        var ambiguityConstructor = methodInstances.ResolveMethodInstance(ambiguity.Key.Assembly, ambiguity.Key.MetadataToken,
            ambiguity.Name, 0);
        var runtimeTypeQueries = new RuntimeTypeAttributeQueryAcceptor(
            new RuntimeTypeAttributeQueryResolver(resolver, objectIdentity, typeDefinitions, objectIdentity, attributeIdentity),
            new RuntimeTypeAttributeCandidateSelector(planner));
        var answers = new AttributeQueryCompileTimeAnswerer(resolver, planner, fragments, ambiguityConstructor);
        var lowerer = new AttributeQueryLowerer(calls, classifier, graphs, stacks, provenance, answers, bodies, symbols);
        // The reducer and the report share one acceptor, so they never disagree on a query on a run-time assembly.
        var (assemblyQueries, assemblyFacts) = RuntimeAssemblyQueries();
        var (activations, markedMembers, markedDescriptors) = Activations();
        return new(
            new AttributeQueryMethodSpecializer(specializer, lowerer),
            lowerer,
            new RuntimeTypeAttributeQueryReducer(calls, classifier, graphs, stacks, provenance, runtimeTypeQueries, answers,
                new RuntimeTypeAttributeDispatchBuilder(fragments), bodies, ambiguityConstructor, nullReference, argumentNull,
                Constants.ConstantBranchFoldingFactory.Create(graphs), assemblyQueries, assemblyFacts),
            new UnplannedAttributeQueryFinder(calls, classifier, provenance,
                new AttributeQueryFallbackClassifier(resolver, planner, runtimeTypeQueries, typeDefinitions, relationships,
                    attributeIdentity, objectIdentity,
                    assemblyType is null ? null : typeIdentities.GetTypeIdentity(assemblyType.Key),
                    moduleType is null ? null : typeIdentities.GetTypeIdentity(moduleType.Key),
                    metadata.Types.SingleOrDefault(type => type.Key.Assembly == attributeType.Key.Assembly &&
                        type.FullName == "System.Reflection.ParameterInfo") is { } parameterInfo
                        ? typeIdentities.GetTypeIdentity(parameterInfo.Key)
                        : null, assemblyQueries),
                new UnplannedAttributeQueryDescriber(symbols), assemblyFacts),
            activations, markedMembers, markedDescriptors);

        // Activator.CreateInstance(Type) over the types the program passes to [DynamicallyAccessedMembers] constructor
        // annotations, and the tables of their constructors CreateInstance(Type, args) binds. A core library without
        // Activator has neither; one with it ships with the compiler, so the placeholders, the construction and the
        // failure it calls are contract members. The two share the one record of marked types.
        (Constants.IReachableProgramReducer Activations, Constants.IReachableProgramReducer MarkedMembers,
            Activation.IMarkedMethodDescriptors Descriptors) Activations()
        {
            if (metadata.Types.SingleOrDefault(type => type.Key.Assembly == attributeType.Key.Assembly &&
                    type.FullName == "System.Activator") is not { } activator)
            {
                return (EmptyProgramReducer.Instance, EmptyProgramReducer.Instance,
                    Activation.NoMarkedMethodDescriptors.Instance);
            }
            var members = activator.Methods.Select(methodRepository.GetMethod).ToArray();
            var direct = members.ContractMember(method => method.Name == "ConstructAnnotated", "System.Activator",
                "ConstructAnnotated");
            var remaining = members.ContractMember(method => method.Name == "CreateAnnotatedInstance" &&
                method.GenericArity == 0, "System.Activator", "CreateAnnotatedInstance", "non-generic method");
            var construction = members.ContractMember(method => method.Name == "CreateAnnotatedInstance" &&
                method.GenericArity == 1, "System.Activator", "CreateAnnotatedInstance", "generic method");
            var notAnnotated = members.ContractMember(method => method.Name == "NotAnnotated", "System.Activator",
                "NotAnnotated");
            var annotations = new DynamicallyAccessedMembersReaderFactory().Create(metadata);
            // The activation and marked-member analyses read each site in the IL that wrote it, the same at every level.
            var originals = new Activation.OriginalBodyReader(new CalleeMethodBodyReader(methodBodies), graphs, stacks);
            var annotated = new Activation.MarkedTypes(calls, annotations, originals,
                new Activation.AsWrittenMethodFinder(), types,
                new Activation.AnnotationSources(annotations, new AnnotatedTypeFinderFactory().Create(metadata),
                    new DynamicDependencyReaderFactory().Create(metadata),
                    new Activation.ConstantTypeNames(metadata.Types, typeIdentities, attributeType.Key.Assembly),
                    typeDefinitions, methodRepository, typeIdentities, baseTypes, relationships, reflectable),
                baseTypes);
            var activations = new Activation.AnnotatedActivationReducer(calls, Placeholder(direct), Placeholder(remaining),
                construction, Instance(notAnnotated), annotated,
                new ActivatorConstructionClassifier(typeDefinitions, methodRepository, methodInstances, symbols),
                methodInstances, bodies);
            var (markedMembers, descriptors) = MarkedMembers(annotated);
            return (activations, markedMembers, descriptors);

            Activation.AnnotatedActivationPlaceholder Placeholder(MethodDefinitionModel method) =>
                new(method.Key, Instance(method).Signature.ParameterSignatureTypes);
        }

        // The tables MarkedMembers reads. It ships with Activator, whose CreateInstance(Type, args) reads them, so a core
        // library with Activator and without it does not match the compiler, and the build fails rather than leaving
        // those calls without their tables.
        (Constants.IReachableProgramReducer, Activation.IMarkedMethodDescriptors) MarkedMembers(
            Activation.MarkedTypes annotated)
        {
            if (metadata.Types.Where(type => type.Key.Assembly == attributeType.Key.Assembly &&
                    type.FullName == "System.Reflection.MarkedMembers").Take(2).ToArray() is not [var table])
            {
                throw new CompilerException(new CompilerDiagnostic(DiagnosticCode.RuntimeContract,
                    "System.Activator needs exactly one System.Reflection.MarkedMembers"));
            }
            var members = table.Methods.Select(methodRepository.GetMethod).ToArray();
            var placeholders = new Activation.MarkedMemberPlaceholders([
                Placeholder(Activation.MarkedMemberPlaceholderKind.Constructor, "Constructor"),
                Placeholder(Activation.MarkedMemberPlaceholderKind.IsParamArray, "IsParamArray"),
                Placeholder(Activation.MarkedMemberPlaceholderKind.DefaultValue, "Default"),
                Placeholder(Activation.MarkedMemberPlaceholderKind.Value, "Value"),
                Placeholder(Activation.MarkedMemberPlaceholderKind.Members, "Members")]);
            var delegates = new DelegateTypeRecognizer(typeDefinitions, baseTypes);
            var descriptors = new Activation.MarkedMethodDescriptorSet();
            return (new Activation.MarkedMemberTableReducer(calls, placeholders, annotated,
                new Activation.MarkedConstructorTable(typeDefinitions, methodRepository, methodInstances, symbols,
                    delegates,
                    new ParameterFactsReaderFactory().Create(metadata)),
                new NullableTypeResolver(), Primitive, bodies,
                new Activation.MarkedMemberList(typeDefinitions, baseTypes, methodInstances, symbols, methodRepository,
                    delegates, reflectable, typeIdentities, fieldRepository, typeFinder.FindType("System.Object").Key.Assembly),
                objectIdentity, descriptors),
                new Activation.MarkedMethodDescriptors(descriptors));

            Activation.MarkedMemberPlaceholder Placeholder(Activation.MarkedMemberPlaceholderKind kind, string name)
            {
                var method = members.ContractMember(method => method.Name == name, "System.Reflection.MarkedMembers", name);
                return new(kind, method.Key, Instance(method).Signature.ParameterSignatureTypes);
            }

            CliTypeIdentity Primitive(System.Reflection.Metadata.ConstantTypeCode code) =>
                typeIdentities.GetTypeIdentity(CoreLibType("System." + code switch
                {
                    System.Reflection.Metadata.ConstantTypeCode.Boolean => "Boolean",
                    System.Reflection.Metadata.ConstantTypeCode.Char => "Char",
                    System.Reflection.Metadata.ConstantTypeCode.SByte => "SByte",
                    System.Reflection.Metadata.ConstantTypeCode.Byte => "Byte",
                    System.Reflection.Metadata.ConstantTypeCode.Int16 => "Int16",
                    System.Reflection.Metadata.ConstantTypeCode.UInt16 => "UInt16",
                    System.Reflection.Metadata.ConstantTypeCode.Int32 => "Int32",
                    System.Reflection.Metadata.ConstantTypeCode.UInt32 => "UInt32",
                    System.Reflection.Metadata.ConstantTypeCode.Int64 => "Int64",
                    System.Reflection.Metadata.ConstantTypeCode.UInt64 => "UInt64",
                    System.Reflection.Metadata.ConstantTypeCode.Single => "Single",
                    _ => "Double",
                }).Key);

            TypeDefinitionModel CoreLibType(string name) => metadata.Types.Single(type =>
                type.Key.Assembly == attributeType.Key.Assembly && type.FullName == name);
        }

        // Queries on an assembly known only at run time compare it with the Assembly objects the program reaches, as it
        // reaches them: Type.Assembly, Assembly.GetEntryAssembly() and RuntimeAssembly.Find. A core library without
        // assembly sources has no assembly queries; one with them ships with the compiler, so the three members the
        // dispatch calls are contract members.
        (IRuntimeAssemblyAttributeQueryAcceptor?, IRuntimeAssemblyFactsReader?) RuntimeAssemblyQueries()
        {
            if (assemblies is null)
            {
                return (null, null);
            }
            var find = CoreLibStatic("System.Reflection.RuntimeAssembly", "Find");
            var entry = CoreLibStatic("System.Reflection.Assembly", "GetEntryAssembly");
            var entryReader = CoreLibStatic("System.RuntimeTypeTable", "EntryAssembly");
            var assemblyIdentity = typeIdentities.GetTypeIdentity(assemblyType!.Key);
            return (new RuntimeAssemblyAttributeQueryAcceptor(resolver, planner, assemblyIdentity, Instance(typeAssembly!),
                    Instance(entry), Instance(find)),
                new RuntimeAssemblyFactsReader(new Layout.RuntimeTypeAssemblyResolver(typeDefinitions), relationships,
                    assemblyIdentity, typeIdentities.GetTypeIdentity(find.DeclaringType), entryReader.Key));
        }

        // A static method of a CoreLib type, by name: a CoreLib without the type or the method, or with two such methods,
        // does not match the compiler, and the build fails naming them.
        MethodDefinitionModel CoreLibStatic(string typeName, string methodName) => metadata.Types
            .Where(type => type.Key.Assembly == attributeType.Key.Assembly && type.FullName == typeName)
            .SelectMany(type => type.Methods).Select(methodRepository.GetMethod)
            .ContractMember(method => method.Name == methodName && method.IsStatic, typeName, methodName, "static method");

        // The non-generic method's instance, which the dispatch's comparands call.
        MethodInstanceModel Instance(MethodDefinitionModel method) =>
            methodInstances.ResolveMethodInstance(method.Key.Assembly, method.Key.MetadataToken, method.Name, 0);

        // The exception constructor a run-time Type query throws through on a null target: NullReferenceException() and
        // ArgumentNullException(string paramName) are each their type's only constructor of that arity.
        MethodInstanceModel Constructor(string type, int parameters)
        {
            var constructor = typeFinder.FindType(type).Methods.Select(methodRepository.GetMethod)
                .ContractMember(method => method.Name == ".ctor" && !method.IsStatic &&
                    method.Signature.ParameterTypes.Length == parameters, type, ".ctor", $"of {parameters} parameter(s)");
            return methodInstances.ResolveMethodInstance(constructor.Key.Assembly, constructor.Key.MetadataToken,
                constructor.Name, 0);
        }
    }
}
