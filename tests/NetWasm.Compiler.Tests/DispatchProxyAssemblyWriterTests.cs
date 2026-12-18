// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using NetWasm.Compiler.Analysis.DispatchProxies;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Pipeline;

namespace NetWasm.Compiler.Tests;

// The generated assembly is well-formed metadata: one sealed class per pair deriving from its proxy base, its interface
// rows in coded-index order, a constructor and one private explicit implementation (with its MethodImpl row) per
// interface method, generic parameters for a generic method, nested and generic type references, arrays of any rank,
// by-reference parameters and returns. A type no box can carry is refused, as the planner never asks for one. And the
// compile repeats with each generated assembly until the program needs no other, a bounded number of times, writing
// the assembly once per content.
public sealed class DispatchProxyAssemblyWriterTests
{
    private static readonly AssemblyIdentity Core = new("System.Private.CoreLib");
    private static readonly AssemblyIdentity Lib = new("Lib");
    private static readonly CliTypeIdentity Object = CliTypeIdentity.Primitive("object", CliValueKind.ManagedReference, isValueType: false);
    private static readonly CliTypeIdentity Int = CliTypeIdentity.Primitive("i4", CliValueKind.I4);
    private static readonly CliTypeIdentity Text = CliTypeIdentity.Primitive("string", CliValueKind.ManagedReference, isValueType: false);
    private static readonly CliTypeIdentity Void = CliTypeIdentity.Primitive("void", CliValueKind.Void);

    private static readonly DispatchProxyRuntime Runtime = new(Core.Name!, Object,
        Named(Core, "System.Reflection.MethodBase"), Named(Core, "System.Reflection.MethodInfo"),
        Named(Core, "System.RuntimeMethodHandle", valueType: true), Named(Core, "System.RuntimeTypeHandle", valueType: true),
        Named(new("System.Reflection.DispatchProxy"), "System.Reflection.DispatchProxy"),
        Named(new("System.Reflection.DispatchProxy"), "System.Reflection.DispatchProxyGenerator"),
        Named(Core, "System.Exception"));

    [Fact]
    public void EachPairIsASealedClassImplementingItsInterfaces()
    {
        var baseType = Named(Lib, "Lib.Outer+Proxy");
        var first = Named(Lib, "Lib.IFirst");
        var repo = CliTypeIdentity.GenericInstantiation(Named(Lib, "Lib.IRepo`1"), [Int]);
        var pair = Named(Lib, "Lib.KeyValue`2", valueType: true);
        var matrix = CliTypeIdentity.Array(Int, 2);
        var methods = ImmutableArray.Create(
            Method(first, "Add", Signature(Int, Int, CliTypeIdentity.ManagedByReference(Text)),
                parameters: [DispatchProxyParameter.Value, DispatchProxyParameter.Reference]),
            Method(first, "Try", Signature(CliTypeIdentity.Primitive("bool", CliValueKind.I4),
                CliTypeIdentity.ManagedByReference(Int)), parameters: [DispatchProxyParameter.Out]),
            Method(first, "Echo", Signature(CliTypeIdentity.GenericParameter(method: true, 0),
                CliTypeIdentity.GenericParameter(method: true, 0)), genericArity: 1,
                parameters: [DispatchProxyParameter.Value]),
            Method(first, "Grid", Signature(Void, matrix, CliTypeIdentity.SzArray(Text),
                CliTypeIdentity.GenericInstantiation(pair, [Text, Int])),
                parameters: [DispatchProxyParameter.Value, DispatchProxyParameter.Value, DispatchProxyParameter.Value]),
            Method(first, "Slot", Signature(CliTypeIdentity.ManagedByReference(Int)), parameters: []),
            Method(first, "Make", Signature(Text), parameters: [], isStatic: true),
            new DispatchProxyMethod(repo, "Get", Signature(CliTypeIdentity.GenericParameter(method: false, 0), Int),
                Signature(Int, Int), 0, false, [DispatchProxyParameter.Value]));
        var image = DispatchProxyAssemblyWriter.Write(
            [
                new("generatedProxy_1", baseType, [first, repo], methods),
                new("generatedProxy_2", baseType, [first], [methods[0]]),
            ], Runtime);

        using var pe = new PEReader(ImmutableArray.Create(image));
        var reader = pe.GetMetadataReader();
        Assert.Equal(DispatchProxyAssemblyWriter.AssemblyName, reader.GetString(reader.GetAssemblyDefinition().Name));
        var types = reader.TypeDefinitions.Select(reader.GetTypeDefinition).Skip(1).ToArray();
        Assert.Equal(["generatedProxy_1", "generatedProxy_2"], types.Select(type => reader.GetString(type.Name)));
        Assert.All(types, type => Assert.True(type.Attributes.HasFlag(TypeAttributes.Sealed)));
        var baseReference = reader.GetTypeReference((TypeReferenceHandle)types[0].BaseType);
        Assert.Equal("Proxy", reader.GetString(baseReference.Name));
        Assert.Equal("Outer", reader.GetString(reader.GetTypeReference((TypeReferenceHandle)baseReference.ResolutionScope).Name));

        var interfaces = types[0].GetInterfaceImplementations().Select(handle => reader.GetInterfaceImplementation(handle).Interface)
            .Select(CodedIndex.TypeDefOrRefOrSpec).ToArray();
        Assert.Equal(interfaces.Order(), interfaces);
        Assert.Equal(2, interfaces.Length);

        var implementations = types[0].GetMethods().Select(reader.GetMethodDefinition).ToArray();
        Assert.Equal(1 + methods.Length, implementations.Length);
        Assert.Equal(".ctor", reader.GetString(implementations[0].Name));
        Assert.All(implementations.Skip(1), method => Assert.Equal(MethodAttributes.Private,
            method.Attributes & MethodAttributes.MemberAccessMask));
        Assert.Single(implementations, method => method.Attributes.HasFlag(MethodAttributes.Static));
        Assert.Single(implementations, method => method.GetGenericParameters().Count == 1);
        Assert.Equal(methods.Length, types[0].GetMethodImplementations().Count);
        Assert.Single(types[1].GetMethodImplementations());
        Assert.Equal(1, reader.GetTableRowCount(TableIndex.MethodSpec));
    }

    // An interface outside any namespace is referenced with an empty namespace, as metadata writes one.
    [Fact]
    public void AnInterfaceOutsideANamespaceHasAnEmptyNamespace()
    {
        var global = Named(Lib, "IGlobal");
        var image = DispatchProxyAssemblyWriter.Write(
            [new("generatedProxy_1", Named(Lib, "Lib.Proxy"), [global],
                [Method(global, "Ping", Signature(Void), parameters: [])])], Runtime);

        using var pe = new PEReader(ImmutableArray.Create(image));
        var reader = pe.GetMetadataReader();
        var reference = reader.TypeReferences.Select(reader.GetTypeReference)
            .Single(type => reader.GetString(type.Name) == "IGlobal");
        Assert.True(reference.Namespace.IsNil);
    }

    // A placeholder call names its pair once both its type arguments are closed; inside a generic method that has not
    // been instantiated yet, it names none.
    [Fact]
    public void APlaceholderCallNamesItsPairOnceItsArgumentsAreClosed()
    {
        var definition = new MethodDefinitionModel(new(Lib, 0x06000001), new(Lib, 0x02000002), "CreateProxy", true,
            Signature(Object), RelativeVirtualAddress: 1);
        var first = Named(Lib, "Lib.IFirst");
        var proxy = Named(Lib, "Lib.Proxy");
        var open = CliTypeIdentity.GenericParameter(method: true, 0);

        Assert.Equal((first, proxy), DispatchProxyReducer.Pair(new(definition, proxy, [first, proxy], Signature(Object))));
        Assert.Null(DispatchProxyReducer.Pair(new(definition, proxy, [open, proxy], Signature(Object))));
        Assert.Null(DispatchProxyReducer.Pair(new(definition, proxy, [first, open], Signature(Object))));
    }

    // A pointer and a typed reference are never boxed by a proxy, and the writer refuses them rather than write a
    // method that would.
    [Fact]
    public void ATypeNoBoxCanCarryIsRefused()
    {
        var first = Named(Lib, "Lib.IFirst");
        var pointer = CliTypeIdentity.UnmanagedPointer(Int);
        var typedReference = CliTypeIdentity.Primitive("typedref", CliValueKind.ValueType);
        foreach (var parameter in new[] { pointer, typedReference, CliTypeIdentity.SzArray(typedReference) })
        {
            var method = Method(first, "Bad", Signature(Void, parameter), parameters: [DispatchProxyParameter.Value]);
            Assert.Throws<InvalidOperationException>(() => DispatchProxyAssemblyWriter.Write(
                [new("generatedProxy_1", Named(Lib, "Lib.Proxy"), [first], [method])], Runtime));
        }
    }

    [Fact]
    public void TheCompileRepeatsWithEachAssemblyUntilItNeedsNoOther()
    {
        var directory = Path.Combine(Path.GetTempPath(), "netwasm-dispatch-proxy-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var options = new CompilerOptions("App.dll", ["Lib.dll"], "Program", "Main", []) { };
            options = options with { IntermediateOutputPath = directory };
            var outcome = new CompilationOutcome(null, null!);
            var executor = new ScriptedExecutor(new DispatchProxyAssemblyRequired([1, 2, 3]),
                new DispatchProxyAssemblyRequired([1, 2, 3, 4]), outcome);

            Assert.Same(outcome, new DispatchProxyRecompilingExecutor(executor).Execute(options, serveFromLastCompile: true));
            Assert.Equal(3, executor.Calls.Count);
            Assert.All(executor.Calls, call => Assert.True(call.ServeFromLastCompile));
            Assert.Equal(["Lib.dll"], executor.Calls[0].Options.ReferencePaths);
            // Each repeat adds only its own assembly to the original references.
            Assert.Equal(2, executor.Calls[1].Options.ReferencePaths.Length);
            Assert.Equal(2, executor.Calls[2].Options.ReferencePaths.Length);
            var second = executor.Calls[2].Options.ReferencePaths[1];
            Assert.StartsWith(Path.Combine(directory, "dispatch-proxies"), second);
            Assert.Equal([1, 2, 3, 4], File.ReadAllBytes(second));
            Assert.Equal(DispatchProxyAssemblyWriter.AssemblyName + ".dll", Path.GetFileName(second));

            // The same content is the same file, written once.
            var again = DispatchProxyRecompilingExecutor.Store([1, 2, 3, 4], options);
            Assert.Equal(second, again);
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(second)!));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void WithoutAnIntermediateDirectoryTheAssemblyGoesToTheTemporaryDirectory()
    {
        var path = DispatchProxyRecompilingExecutor.Store([9, 8, 7, (byte)Random.Shared.Next(256), (byte)Random.Shared.Next(256)],
            new CompilerOptions("App.dll", [], "Program", "Main", []));
        Assert.StartsWith(Path.Combine(Path.GetTempPath(), "netwasm-dispatch-proxies"), path);
        Assert.True(File.Exists(path));
    }

    // Each repeat grows the assembly, so the repeats need no cap: a program that keeps finding pairs repeats until it has
    // them all, however many repeats that takes.
    [Fact]
    public void EveryRepeatThatGrowsTheAssemblyIsCompiled()
    {
        const int repeats = 40;
        var script = Enumerable.Range(0, repeats)
            .Select(index => (object)new DispatchProxyAssemblyRequired([5, 5, (byte)index]))
            .Append(new CompilationOutcome(null, null!)).ToArray();
        var directory = Path.Combine(Path.GetTempPath(), "netwasm-dispatch-proxy-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var executor = new ScriptedExecutor(script);
            var options = new CompilerOptions("App.dll", [], "Program", "Main", []);
            new DispatchProxyRecompilingExecutor(executor).Execute(options with { IntermediateOutputPath = directory });
            Assert.Equal(repeats + 1, executor.Calls.Count);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    // A repeat that asks for an assembly it asked for before, the last one or an earlier one, would go round for ever: a
    // compiler defect, reported as NW1011.
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void ARepeatThatAsksForAnAssemblyAgainIsACompilerDefect(int calls)
    {
        var script = calls == 2
            ? new object[] { new DispatchProxyAssemblyRequired([5, 6]), new DispatchProxyAssemblyRequired([5, 6]) }
            : [new DispatchProxyAssemblyRequired([5, 6]), new DispatchProxyAssemblyRequired([5, 7]),
                new DispatchProxyAssemblyRequired([5, 6])];
        var directory = Path.Combine(Path.GetTempPath(), "netwasm-dispatch-proxy-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var executor = new ScriptedExecutor(script);
            var options = new CompilerOptions("App.dll", [], "Program", "Main", []);
            var failure = Assert.Throws<CompilerException>(() =>
                new DispatchProxyRecompilingExecutor(executor).Execute(options with { IntermediateOutputPath = directory }));
            Assert.Equal(DiagnosticCode.CompilerInvariant, failure.Diagnostic.Code);
            Assert.Equal(calls, executor.Calls.Count);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ItRejectsMissingInputs()
    {
        Assert.Throws<ArgumentNullException>(() => new DispatchProxyRecompilingExecutor(null!));
        Assert.Throws<ArgumentNullException>(() =>
            new DispatchProxyRecompilingExecutor(new ScriptedExecutor()).Execute(null!));
        Assert.Throws<ArgumentNullException>(() => DispatchProxyAssemblyWriter.Write([], null!));
    }

    private static CliTypeIdentity Named(AssemblyIdentity assembly, string fullName, bool valueType = false)
    {
        var dot = fullName.Contains('+') ? -1 : fullName.LastIndexOf('.');
        return CliTypeIdentity.Named(assembly, dot < 0 ? "" : fullName[..dot], dot < 0 ? fullName : fullName[(dot + 1)..],
            valueType);
    }

    private static MethodSignatureModel Signature(CliTypeIdentity returned, params CliTypeIdentity[] parameters) =>
        new(returned, [.. parameters]);

    private static DispatchProxyMethod Method(CliTypeIdentity owner, string name, MethodSignatureModel signature,
        ImmutableArray<DispatchProxyParameter> parameters, int genericArity = 0, bool isStatic = false) =>
        new(owner, name, signature, signature, genericArity, isStatic, parameters);

    // Returns or throws its script's entries in turn.
    private sealed class ScriptedExecutor(params object[] script) : ICompilationPipelineExecutor
    {
        private int _next;

        public List<(CompilerOptions Options, bool ServeFromLastCompile)> Calls { get; } = [];

        public CompilationOutcome Execute(CompilerOptions options, bool serveFromLastCompile = false)
        {
            Calls.Add((options, serveFromLastCompile));
            return script[_next++] switch
            {
                CompilationOutcome outcome => outcome,
                Exception failure => throw failure,
                var entry => throw new InvalidOperationException($"Unexpected script entry {entry}."),
            };
        }
    }
}
