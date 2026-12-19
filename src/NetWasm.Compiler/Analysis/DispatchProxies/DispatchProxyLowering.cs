// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Collections.Immutable;
using System.Linq;
using NetWasm.Compiler.Analysis.Activation;
using NetWasm.Compiler.Analysis.Attributes;
using NetWasm.Compiler.Analysis.Constants;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Metadata;

namespace NetWasm.Compiler.Analysis.DispatchProxies;

// Factory: DispatchProxy's lowering for one compilation, or none where the program's references have no
// System.Reflection.DispatchProxy of NetWasm's (one with DispatchProxyGenerator's placeholders), so a program that does
// not reference it pays nothing to build it.
internal static class DispatchProxyLowering
{
    public static IReachableProgramReducer? Create(
        MetadataCompilationSnapshot metadata,
        ITypeFinder typeFinder,
        ITypeDefinitionResolver typeDefinitions,
        ITypeIdentityResolver typeIdentities,
        IMethodRepository methodRepository,
        IMethodInstanceResolver methodInstances,
        IImplementedInterfaceResolver implementedInterfaces,
        IBaseTypeResolver baseTypes,
        ICalledMethodResolver calls,
        ITypeOperandResolver typeOperands,
        IOriginalBodyReader originals)
    {
        // No generator: the program does not reference NetWasm's System.Reflection.DispatchProxy, so there is nothing to lower.
        if (metadata.Types.FirstOrDefault(type => type.FullName == "System.Reflection.DispatchProxyGenerator") is not { } generator)
        {
            return null;
        }
        var dispatchProxy = metadata.Types.ContractMember(type => type.Key.Assembly == generator.Key.Assembly &&
            type.FullName == "System.Reflection.DispatchProxy", "System.Reflection.DispatchProxy", "type");
        var members = generator.Methods.Select(methodRepository.GetMethod).ToArray();
        var genericPlaceholder = members.ContractMember(method => method.Name == "CreateProxy" && method.GenericArity == 2,
            "System.Reflection.DispatchProxyGenerator", "CreateProxy", "generic method");
        var typePlaceholder = members.ContractMember(method => method.Name == "CreateProxy" && method.GenericArity == 0,
            "System.Reflection.DispatchProxyGenerator", "CreateProxy", "non-generic method");
        var invalidGeneric = members.ContractMember(method => method.Name == "InvalidGeneric",
            "System.Reflection.DispatchProxyGenerator", "InvalidGeneric");
        var notCompiled = members.ContractMember(method => method.Name == "NotCompiled",
            "System.Reflection.DispatchProxyGenerator", "NotCompiled");
        var create = dispatchProxy.Methods.Select(methodRepository.GetMethod).ContractMember(method =>
            method.Name == "Create" && method.GenericArity == 0 && method.Signature.ParameterTypes.Length == 2,
            "System.Reflection.DispatchProxy", "Create", "Create(Type, Type)");

        var coreLibrary = typeFinder.FindType("System.Object").Key.Assembly;
        CliTypeIdentity CoreLib(string name) => typeIdentities.GetTypeIdentity(typeFinder.FindType(name).Key);
        var proxyIdentity = typeIdentities.GetTypeIdentity(dispatchProxy.Key);
        var runtime = new DispatchProxyRuntime(coreLibrary.Name, CoreLib("System.Object"),
            CoreLib("System.Reflection.MethodBase"), CoreLib("System.Reflection.MethodInfo"),
            CoreLib("System.RuntimeMethodHandle"), CoreLib("System.RuntimeTypeHandle"), proxyIdentity,
            typeIdentities.GetTypeIdentity(generator.Key), CoreLib("System.Exception"));
        var planner = new DispatchProxyPlanner(typeDefinitions, methodRepository, implementedInterfaces, baseTypes,
            proxyIdentity, metadata.Assemblies.ToImmutableDictionary(assembly => assembly.Identity, assembly => assembly.Reader));
        var generated = new DispatchProxyGeneratedClasses(
            metadata.Types.Where(type => type.Key.Assembly.Name == DispatchProxyAssemblyWriter.AssemblyName &&
                type.Name.StartsWith("generatedProxy_", System.StringComparison.Ordinal)),
            planner, typeIdentities, baseTypes, implementedInterfaces, methodRepository, methodInstances);
        var typeFlow = new DispatchProxyTypeFlow(calls, typeOperands,
            new ConstantTypeNames(metadata.Types, typeIdentities, coreLibrary), originals, new AsWrittenMethodFinder(),
            create.Key);
        var typeArguments = Instance(typePlaceholder).Signature.ParameterSignatureTypes;
        return new DispatchProxyReducer(calls, genericPlaceholder.Key, new(typePlaceholder.Key, typeArguments),
            Instance(invalidGeneric), Instance(notCompiled), planner, typeFlow, generated, runtime,
            new AttributeQueryBodyRewriter());

        MethodInstanceModel Instance(MethodDefinitionModel method) =>
            methodInstances.ResolveMethodInstance(method.Key.Assembly, method.Key.MetadataToken, method.Name, 0);
    }
}
