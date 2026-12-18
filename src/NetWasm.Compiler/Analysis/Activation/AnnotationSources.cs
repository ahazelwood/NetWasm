// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Metadata;

namespace NetWasm.Compiler.Analysis.Activation;

// Strategy: the types .NET's trimming annotations mark for their members other than through a value, as the trimmer
// marks them:
// - a generic argument for a generic parameter annotated [DynamicallyAccessedMembers], in a method the program runs or a
//   type it has (and the types nested in those arguments);
// - every allocated type deriving from or implementing a type annotated on its declaration, so that GetType() of any of
//   its instances names a marked type (a generic annotated class is matched along the base chain; an annotated generic
//   interface is not followed, a difference noted in support-status);
// - the members a reachable method's [DynamicDependency] names: a kind of member for a type, or members by their
//   documentation signature ("#ctor", "#ctor(System.Int32,System.String)", "Name", "Name(System.Int32)"), on a type
//   named by its name and assembly,
//   by a typeof, or the method's own type. A parameter written in a form TypeName does not read (a generic argument in
//   braces) matches nothing.
// Constant type names resolve at build time (ConstantTypeNames).
internal sealed class AnnotationSources(
    IDynamicallyAccessedMembersReader annotations,
    IAnnotatedTypeFinder annotatedTypes,
    IDynamicDependencyReader dependencies,
    ConstantTypeNames names,
    ITypeDefinitionResolver typeDefinitions,
    IMethodRepository methods,
    ITypeIdentityResolver identities,
    IBaseTypeResolver baseTypes,
    ITypeRelationshipClassifier relationships,
    IReflectableMembers members)
{
    public ConstantTypeNames Names => names;

    internal IEnumerable<MarkedType> Find(ReachableProgram program, IEnumerable<MethodInstanceModel> reached)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(reached);
        var methodsReached = reached.ToArray();
        var found = new List<MarkedType>();
        var instantiations = new HashSet<CliTypeIdentity>();
        foreach (var method in methodsReached)
        {
            for (var index = 0; index < method.MethodArguments.Length; index++)
            {
                Mark(found, method.MethodArguments[index], annotations.Read(AnnotationSite.GenericParameter(method.Definition.Key, index)));
                Visit(method.MethodArguments[index], instantiations);
            }
            Visit(method.DeclaringType, instantiations);
            found.AddRange(Dependencies(method));
        }
        foreach (var type in program.AllocatedTypes.Concat(program.RuntimeTypes))
        {
            Visit(type, instantiations);
        }
        foreach (var instantiation in instantiations)
        {
            var definition = typeDefinitions.ResolveTypeIdentity(instantiation).Key;
            for (var index = 0; index < instantiation.TypeArguments.Length; index++)
            {
                Mark(found, instantiation.TypeArguments[index], annotations.Read(AnnotationSite.GenericParameter(definition, index)));
            }
        }
        found.AddRange(Derived(program));
        return found;
    }

    private static void Mark(List<MarkedType> found, CliTypeIdentity type, int members)
    {
        if (members != 0 && !type.ContainsGenericParameters)
        {
            found.Add(new(type, members));
        }
    }

    // A generic instantiation and every one among its arguments, once each.
    private static void Visit(CliTypeIdentity type, HashSet<CliTypeIdentity> instantiations)
    {
        if (type.Shape is CliTypeShape.SzArray or CliTypeShape.Array)
        {
            Visit(type.ElementType!, instantiations);
        }
        else if (type.Shape == CliTypeShape.GenericInstantiation && !type.ContainsGenericParameters &&
            instantiations.Add(type))
        {
            foreach (var argument in type.TypeArguments)
            {
                Visit(argument, instantiations);
            }
        }
    }

    // Each allocated class or struct that has an annotated type among its bases or interfaces, with that annotation: a
    // non-generic one by assignment compatibility, a generic class along the base chain.
    private IEnumerable<MarkedType> Derived(ReachableProgram program)
    {
        var marks = annotatedTypes.Find()
            .Select(key => (Type: identities.GetTypeIdentity(key), Members: annotations.Read(AnnotationSite.Type(key))))
            .Where(mark => mark.Members != 0)
            .Select(mark => (mark.Type, mark.Members, typeDefinitions.ResolveTypeIdentity(mark.Type).GenericArity == 0))
            .ToArray();
        if (marks.Length == 0)
        {
            yield break;
        }
        foreach (var type in program.AllocatedTypes.Where(type =>
            type.Shape is CliTypeShape.Named or CliTypeShape.GenericInstantiation && !type.ContainsGenericParameters))
        {
            foreach (var (mark, members, closed) in marks)
            {
                if (closed ? relationships.Classify(type, mark).IsAssignmentCompatible : Derives(type, mark))
                {
                    yield return new(type, members);
                }
            }
        }
    }

    // Whether a type is an instantiation of a generic class definition, or derives from one.
    private bool Derives(CliTypeIdentity type, CliTypeIdentity definition)
    {
        for (CliTypeIdentity? current = type; current is not null; current = baseTypes.Resolve(current))
        {
            if (current.Shape == CliTypeShape.GenericInstantiation && current.ElementType!.Equals(definition))
            {
                return true;
            }
        }
        return false;
    }

    // The constructors and kinds of member a method's [DynamicDependency] attributes name.
    private IEnumerable<MarkedType> Dependencies(MethodInstanceModel method)
    {
        foreach (var dependency in dependencies.Read(method.Definition.Key))
        {
            var caller = method.Definition.Key.Assembly;
            var type = dependency.Type is null
                ? method.DeclaringType
                : names.Resolve(dependency.Type, dependency.Assembly is null ? caller : new AssemblyIdentity(dependency.Assembly));
            if (type is null || type.ContainsGenericParameters ||
                type.Shape is not (CliTypeShape.Named or CliTypeShape.GenericInstantiation))
            {
                continue;
            }
            if (dependency.Signature is null)
            {
                if (dependency.MemberTypes != 0)
                {
                    yield return new(type, dependency.MemberTypes);
                }
                continue;
            }
            var named = Named(type, dependency.Signature, caller);
            if (!named.IsEmpty)
            {
                yield return new(type, 0) { Named = named };
            }
            var byName = NamedMembers(type, dependency.Signature, caller);
            if (!byName.IsEmpty)
            {
                yield return new(type, 0) { NamedMembers = byName };
            }
        }
    }

    // The instance constructors a documentation signature names: "#ctor" (or ".ctor") alone names every one, with a
    // parameter list only the one whose parameters it lists.
    private ImmutableHashSet<EntityKey> Named(CliTypeIdentity type, string signature, AssemblyIdentity caller)
    {
        var open = signature.IndexOf('(');
        var name = open < 0 ? signature : signature[..open];
        if (name is not ("#ctor" or ".ctor"))
        {
            return [];
        }
        var constructors = typeDefinitions.ResolveTypeIdentity(type).Methods
            .Select(methods.GetMethod)
            .Where(method => method is { Name: ".ctor", IsStatic: false });
        if (open < 0)
        {
            return [.. constructors.Select(method => method.Key)];
        }
        if (!signature.EndsWith(')'))
        {
            return [];
        }
        var list = signature[(open + 1)..^1];
        var parameters = list.Length == 0
            ? []
            : Split(list).Select(parameter => names.Resolve(parameter, caller)).ToArray();
        if (parameters.Any(parameter => parameter is null))
        {
            return [];
        }
        return [.. constructors
            .Where(method => method.Signature.ParameterSignatureTypes.SequenceEqual(parameters.Select(type => type!)))
            .Select(method => method.Key)];
    }

    // The methods, fields, properties and events of the type a documentation signature names by name: "Name" alone
    // names every member so called (every overload), "Name(System.Int32)" the methods whose parameters it lists. A
    // property or event is named by its first accessor, as its member list keys it.
    private ImmutableHashSet<EntityKey> NamedMembers(CliTypeIdentity type, string signature, AssemblyIdentity caller)
    {
        var open = signature.IndexOf('(');
        var name = open < 0 ? signature : signature[..open];
        if (name is "#ctor" or ".ctor" or "#cctor" or ".cctor" || open >= 0 && !signature.EndsWith(')'))
        {
            return [];
        }
        var definition = typeDefinitions.ResolveTypeIdentity(type);
        var listed = members.Read(definition.Key);
        if (open >= 0)
        {
            var list = signature[(open + 1)..^1];
            var parameters = list.Length == 0
                ? []
                : Split(list).Select(parameter => names.Resolve(parameter, caller)).ToArray();
            if (parameters.Any(parameter => parameter is null))
            {
                return [];
            }
            return [.. listed.Methods
                .Where(method => method.Name == name)
                .Select(method => methods.GetMethod(method.Key))
                .Where(method => method.Signature.ParameterSignatureTypes.SequenceEqual(parameters.Select(type => type!)))
                .Select(method => method.Key)];
        }
        return [.. listed.Methods.Where(method => method.Name == name && (method.Attributes & 0x1000) == 0)
                .Select(method => method.Key)
            .Concat(listed.Fields.Where(field => field.Name == name).Select(field => field.Key))
            .Concat(listed.Properties.Where(property => property.Name == name)
                .Select(property => property.Getter ?? property.Setter).OfType<EntityKey>())
            .Concat(listed.Events.Where(@event => @event.Name == name)
                .Select(@event => @event.Adder).OfType<EntityKey>())];
    }

    // A parameter list's entries, split at the commas outside brackets.
    private static IEnumerable<string> Split(string list)
    {
        var depth = 0;
        var start = 0;
        for (var index = 0; index < list.Length; index++)
        {
            switch (list[index])
            {
                case '[' or '{':
                    depth++;
                    break;
                case ']' or '}':
                    depth--;
                    break;
                case ',' when depth == 0:
                    yield return list[start..index].Trim();
                    start = index + 1;
                    break;
            }
        }
        yield return list[start..].Trim();
    }
}
