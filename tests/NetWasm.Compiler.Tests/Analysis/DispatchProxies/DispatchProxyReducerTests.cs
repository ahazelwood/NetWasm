// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using NetWasm.Compiler.Analysis;
using NetWasm.Compiler.Analysis.Activation;
using NetWasm.Compiler.Analysis.Attributes;
using NetWasm.Compiler.Analysis.DispatchProxies;
using NetWasm.Compiler.ControlFlow;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Metadata;

namespace NetWasm.Compiler.Tests.Analysis.DispatchProxies;

// DispatchProxyReducer in memory: a program built directly, with fakes for the type system and a rewriter that records
// each replacement, so each case names the fragment a placeholder call becomes.
public sealed class DispatchProxyReducerTests
{
    private static readonly AssemblyIdentity App = new("Fixture");
    private static readonly AssemblyIdentity Library = new("System.Reflection.DispatchProxy");
    private static readonly AssemblyIdentity Core = new("System.Private.CoreLib");
    private static readonly AssemblyIdentity Generated = new(DispatchProxyAssemblyWriter.AssemblyName);

    private static readonly CliTypeIdentity Object = CliTypeIdentity.Primitive("object", CliValueKind.ManagedReference, isValueType: false);
    private static readonly CliTypeIdentity Int = CliTypeIdentity.Primitive("i4", CliValueKind.I4);
    private static readonly CliTypeIdentity Type = CliTypeIdentity.Named(Core, "System", "Type", false);
    private static readonly CliTypeIdentity DispatchProxy = CliTypeIdentity.Named(Library, "System.Reflection", "DispatchProxy", false);

    private static readonly DispatchProxyRuntime Runtime = new(Core.Name!, Object,
        CliTypeIdentity.Named(Core, "System.Reflection", "MethodBase", false),
        CliTypeIdentity.Named(Core, "System.Reflection", "MethodInfo", false),
        CliTypeIdentity.Named(Core, "System", "RuntimeMethodHandle", true),
        CliTypeIdentity.Named(Core, "System", "RuntimeTypeHandle", true), DispatchProxy,
        CliTypeIdentity.Named(Library, "System.Reflection", "DispatchProxyGenerator", false),
        CliTypeIdentity.Named(Core, "System", "Exception", false));

    [Fact]
    public void AProgramThatReachesNoPlaceholderIsLeftAsItIs()
    {
        var world = new World();
        var caller = world.Body("Caller", [Call(0, world.Other), Pop(1), Zero(2), Return(3)]);

        Assert.Empty(world.Reducer().Reduce(Program(caller), ReachabilityRoots.Empty));
        Assert.Empty(world.Rewrites);
    }

    // A placeholder in a generic method's body names T and TProxy, not a pair: it waits for the instantiation.
    [Fact]
    public void APlaceholderWhoseArgumentsAreStillGenericParametersIsLeftForItsInstantiation()
    {
        var world = new World();
        var open = world.Generic(CliTypeIdentity.GenericParameter(method: true, 0), world.Proxy);
        var caller = world.Body("Caller", [.. TypeOf(0, world.Foo), Call(2, open), Pop(3), Zero(4), Return(5)]);

        Assert.Empty(world.Reducer().Reduce(Program(caller), ReachabilityRoots.Empty));
    }

    // The first build of a program that creates a proxy has no class for its pair: it asks for an assembly with one.
    [Fact]
    public void APairWithoutItsClassAsksForAnAssemblyThatHasIt()
    {
        var world = new World();
        var caller = world.Body("Caller", [.. TypeOf(0, world.Foo), Call(2, world.Generic(world.Foo, world.Proxy)), Pop(3),
            Zero(4), Return(5)]);

        var required = Assert.Throws<DispatchProxyAssemblyRequired>(() =>
            world.Reducer().Reduce(Program(caller), ReachabilityRoots.Empty));

        Assert.Equal(["generatedProxy_1"], ClassNames(required.Image));
    }

    // The assembly asked for keeps every class the loaded one had, so a repeat never loses a pair it found before.
    [Fact]
    public void TheAssemblyAskedForKeepsTheLoadedAssemblysClasses()
    {
        var world = new World();
        world.Generate(world.Foo, world.Proxy);
        var caller = world.Body("Caller", [.. TypeOf(0, world.Bar), Call(2, world.Generic(world.Bar, world.Proxy)), Pop(3),
            Zero(4), Return(5)]);

        var required = Assert.Throws<DispatchProxyAssemblyRequired>(() =>
            world.Reducer().Reduce(Program(caller), ReachabilityRoots.Empty));

        Assert.Equal(["generatedProxy_1", "generatedProxy_2"], ClassNames(required.Image));
    }

    // With its class loaded, Create<T, TProxy>() drops typeof(T) and constructs the class; other calls stay.
    [Fact]
    public void APairWithItsClassConstructsIt()
    {
        var world = new World();
        var constructor = world.Generate(world.Foo, world.Proxy);
        var caller = world.Body("Caller", [.. TypeOf(0, world.Foo), Call(2, world.Generic(world.Foo, world.Proxy)), Pop(3),
            Call(4, world.Other), Pop(5), Zero(6), Return(7)]);

        var result = world.Reducer().Reduce(Program(caller), ReachabilityRoots.Empty);

        Assert.Single(result);
        var (offset, fragment) = Assert.Single(Assert.Single(world.Rewrites));
        Assert.Equal(2, offset);
        Assert.Equal([CilOperation.Pop, CilOperation.NewObject, CilOperation.Nop],
            fragment.Instructions.Select(instruction => instruction.Operation));
        Assert.Equal(constructor.CanonicalName, Constructed(fragment.Instructions[1]));
    }

    // A pair .NET's generator rejects throws its check, by code, naming the type it checks.
    [Theory]
    [InlineData("class", 0)]
    [InlineData("sealed", 1)]
    [InlineData("abstract", 2)]
    [InlineData("no-constructor", 3)]
    public void APairTheGeneratorRejectsThrowsItsCheck(string pair, int code)
    {
        var world = new World();
        var (interfaceType, proxyType, named) = pair switch
        {
            "class" => (world.Proxy, world.Proxy, world.Proxy),
            "sealed" => (world.Foo, world.Sealed, world.Sealed),
            "abstract" => (world.Foo, world.Abstract, world.Abstract),
            _ => (world.Foo, world.NoConstructor, world.NoConstructor),
        };
        var caller = world.Body("Caller", [.. TypeOf(0, interfaceType), Call(2, world.Generic(interfaceType, proxyType)),
            Pop(3), Zero(4), Return(5)]);

        world.Reducer().Reduce(Program(caller), ReachabilityRoots.Empty);

        var fragment = Assert.Single(Assert.Single(world.Rewrites)).Value;
        Assert.Equal(
            [CilOperation.Pop, CilOperation.LoadInt32, CilOperation.LoadTypeToken, CilOperation.MaterializeType,
                CilOperation.Call, CilOperation.Throw, CilOperation.Nop],
            fragment.Instructions.Select(instruction => instruction.Operation));
        Assert.Equal(new CilOperand.ConstantI4(code), fragment.Instructions[1].Operand);
        Assert.Equal(new CilOperand.TypeIdentity(named), fragment.Instructions[2].Operand);
        Assert.Equal(new CilOperand.MethodInstance(world.InvalidGeneric), fragment.Instructions[4].Operand);
    }

    // An interface whose method takes a by-ref-like value gets no class: Create names the pair instead.
    [Fact]
    public void AnInterfaceNoClassCanImplementNamesThePair()
    {
        var world = new World();
        var caller = world.Body("Caller", [.. TypeOf(0, world.Spans), Call(2, world.Generic(world.Spans, world.Proxy)),
            Pop(3), Zero(4), Return(5)]);

        world.Reducer().Reduce(Program(caller), ReachabilityRoots.Empty);

        var fragment = Assert.Single(Assert.Single(world.Rewrites)).Value;
        Assert.Equal(
            [(CilOperation.Pop, (CilOperand)new CilOperand.None()),
                (CilOperation.LoadTypeToken, new CilOperand.TypeIdentity(world.Spans)),
                (CilOperation.MaterializeType, new CilOperand.TypeIdentity(world.Spans)),
                (CilOperation.LoadTypeToken, new CilOperand.TypeIdentity(world.Proxy)),
                (CilOperation.MaterializeType, new CilOperand.TypeIdentity(world.Proxy)),
                (CilOperation.Call, new CilOperand.MethodInstance(world.NotCompiled)),
                (CilOperation.Throw, new CilOperand.None()),
                (CilOperation.Nop, new CilOperand.None())],
            fragment.Instructions.Select(instruction => (instruction.Operation, instruction.Operand)));
    }

    // A body lowered for the same cases is not lowered again: a later round that changes nothing gets nothing.
    [Fact]
    public void ABodyLoweredForTheSameCasesIsNotLoweredAgain()
    {
        var world = new World();
        world.Generate(world.Foo, world.Proxy);
        var caller = world.Body("Caller", [.. TypeOf(0, world.Foo), Call(2, world.Generic(world.Foo, world.Proxy)), Pop(3),
            Zero(4), Return(5)]);
        var reducer = world.Reducer();

        Assert.Single(reducer.Reduce(Program(caller), ReachabilityRoots.Empty));
        Assert.Empty(reducer.Reduce(Program(caller), ReachabilityRoots.Empty));
        Assert.Single(world.Rewrites);
    }

    // Create(Type, Type) compares the two Types with each pair the program passes it: a pair with a class constructs
    // it, and a proxy type without a public parameterless constructor answers itself, which the generator reports. A
    // proxy type that does not derive from DispatchProxy is no case: the generator's own check throws for it.
    [Fact]
    public void ATypePlaceholderComparesWithEachPairTheProgramPasses()
    {
        var world = new World();
        var constructor = world.Generate(world.Foo, world.Proxy);
        var user = world.Body("User",
        [
            .. TypeOf(0, world.Foo), .. TypeOf(2, world.Proxy), Call(4, world.CreateByType), Pop(5),
            .. TypeOf(6, world.Bar), .. TypeOf(8, world.NoConstructor), Call(10, world.CreateByType), Pop(11),
            .. TypeOf(12, world.Foo), .. TypeOf(14, world.Plain), Call(16, world.CreateByType), Pop(17),
            Zero(18), Return(19),
        ]);
        var create = world.Body("Create",
            [Argument(0, 0), Argument(1, 1), Call(2, world.TypePlaceholder), Pop(3), Zero(4), Return(5)], locals: 2);

        var result = world.Reducer().Reduce(Program(user, create), ReachabilityRoots.Empty);

        Assert.Single(result);
        var (offset, fragment) = Assert.Single(Assert.Single(world.Rewrites));
        Assert.Equal(2, offset);
        Assert.Equal([Type, Type], fragment.LocalTypes);
        Assert.Equal(
        [
            CilOperation.StoreLocal, CilOperation.StoreLocal,
            // The pair with a class: both Types, then the construction.
            CilOperation.LoadLocal, CilOperation.LoadTypeToken, CilOperation.MaterializeType, CilOperation.CompareEqual,
            CilOperation.BranchIfFalse,
            CilOperation.LoadLocal, CilOperation.LoadTypeToken, CilOperation.MaterializeType, CilOperation.CompareEqual,
            CilOperation.BranchIfFalse,
            CilOperation.NewObject, CilOperation.Branch,
            // The proxy type without a constructor answers itself.
            CilOperation.LoadLocal, CilOperation.LoadTypeToken, CilOperation.MaterializeType, CilOperation.CompareEqual,
            CilOperation.BranchIfFalse, CilOperation.LoadLocal, CilOperation.Branch,
            CilOperation.LoadNull, CilOperation.Nop,
        ], fragment.Instructions.Select(instruction => instruction.Operation));
        Assert.Equal(new CilOperand.Index(3), fragment.Instructions[0].Operand);
        Assert.Equal(new CilOperand.Index(2), fragment.Instructions[1].Operand);
        Assert.Equal(new CilOperand.TypeIdentity(world.Foo), fragment.Instructions[3].Operand);
        Assert.Equal(new CilOperand.TypeIdentity(world.Proxy), fragment.Instructions[8].Operand);
        Assert.Equal(constructor.CanonicalName, Constructed(fragment.Instructions[12]));
        Assert.Equal(new CilOperand.TypeIdentity(world.NoConstructor), fragment.Instructions[15].Operand);
    }

    // Two models of one method are distinct objects, so a constructor is compared by its name.
    private static string Constructed(CilInstruction instruction) =>
        ((CilOperand.MethodInstance)instruction.Operand).Value.CanonicalName;

    private static CilInstruction Instruction(int offset, CilOperation operation, CilOperand? operand = null) =>
        new(offset, offset + 1, operation, operand ?? new CilOperand.None());

    // Type.GetTypeFromHandle(RuntimeTypeHandle), which a typeof calls in the IL as written.
    private static readonly MethodInstanceModel GetTypeFromHandle = new(
        new(new(Core, 0x06000F01), new(Core, 0x02000F01), "GetTypeFromHandle", true,
            new MethodSignatureModel(Type, [CliTypeIdentity.Named(Core, "System", "RuntimeTypeHandle", true)]), 1)
        { IsPublic = true },
        Type, [], new MethodSignatureModel(Type, [CliTypeIdentity.Named(Core, "System", "RuntimeTypeHandle", true)]));

    // A typeof as the IL is written: the type's handle, then Type.GetTypeFromHandle. The type flow reads that form.
    private static CilInstruction[] TypeOf(int offset, CliTypeIdentity type) =>
    [
        Instruction(offset, CilOperation.LoadTypeToken, new CilOperand.TypeIdentity(type)),
        Instruction(offset + 1, CilOperation.Call, new CilOperand.MethodInstance(GetTypeFromHandle)),
    ];

    private static CilInstruction Call(int offset, MethodInstanceModel method) =>
        Instruction(offset, CilOperation.Call, new CilOperand.MethodInstance(method));

    private static CilInstruction Argument(int offset, int index) =>
        Instruction(offset, CilOperation.LoadArgument, new CilOperand.Index(index));

    private static CilInstruction Pop(int offset) => Instruction(offset, CilOperation.Pop);

    private static CilInstruction Zero(int offset) => Instruction(offset, CilOperation.LoadInt32, new CilOperand.ConstantI4(0));

    private static CilInstruction Return(int offset) => Instruction(offset, CilOperation.Return);

    private static ReachableProgram Program(params ManagedMethodBody[] bodies) => new(null,
        bodies.ToImmutableDictionary(body => body.Method.Definition.Key), [], [], [], [], [], [],
        ImmutableDictionary<EntityKey, MethodRootMap>.Empty, ImmutableDictionary<CliTypeIdentity, MethodInstanceModel>.Empty, []);

    private static string[] ClassNames(byte[] image)
    {
        using var pe = new PEReader(ImmutableArray.Create(image));
        var reader = pe.GetMetadataReader();
        return [.. reader.TypeDefinitions.Select(handle => reader.GetString(reader.GetTypeDefinition(handle).Name))
            .Where(name => name.StartsWith("generatedProxy_", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];
    }

    // The program's types and methods, answering every question the reducer and its planner, type flow and loaded
    // classes ask; and the rewriter, recording each body's replacements.
    private sealed class World : ITypeDefinitionResolver, IMethodRepository, IImplementedInterfaceResolver, IBaseTypeResolver,
        ITypeIdentityResolver, IMethodInstanceResolver, ITypeOperandResolver, ICalledMethodResolver, IAttributeQueryBodyRewriter,
        IOriginalBodyReader
    {
        private readonly Dictionary<CliTypeIdentity, TypeDefinitionModel> _types = [];
        private readonly Dictionary<EntityKey, CliTypeIdentity> _identities = [];
        private readonly Dictionary<EntityKey, MethodDefinitionModel> _methods = [];
        private readonly Dictionary<CliTypeIdentity, CliTypeIdentity> _bases = [];
        private readonly Dictionary<CliTypeIdentity, ImmutableArray<CliTypeIdentity>> _interfaces = [];
        private readonly List<TypeDefinitionModel> _generated = [];
        private readonly Dictionary<string, ValidatedControlFlowGraph> _written = new(StringComparer.Ordinal);
        private int _nextType = 1;
        private int _nextMethod = 1;

        public World()
        {
            var span = Definition("Span", valueType: true) with { IsByRefLike = true };
            _types[_identities[span.Key]] = span;
            Foo = Interface("IFoo", Method("M", Int, Int));
            Bar = Interface("IBar", Method("N", Int, Int));
            Spans = Interface("ISpans", Method("Take", Int, _identities[span.Key]));
            Proxy = Class("Proxy", DispatchProxy, constructor: true);
            Sealed = Class("SealedProxy", DispatchProxy, constructor: true, isSealed: true);
            Abstract = Class("AbstractProxy", DispatchProxy, constructor: true, isAbstract: true);
            NoConstructor = Class("NoConstructorProxy", DispatchProxy, constructor: false);
            Plain = Class("Plain", Object, constructor: true);
            _types[DispatchProxy] = new(new(Library, 0x02000001), "System.Reflection", "DispatchProxy", false, [], []);

            var generic = Static(Library, "CreateProxy", Object, Type) with { GenericArity = 2 };
            GenericPlaceholder = generic.Key;
            TypePlaceholder = Instance(Static(Library, "CreateProxy", Object, Type, Type));
            InvalidGeneric = Instance(Static(Library, "InvalidGeneric", Object, Int, Type));
            NotCompiled = Instance(Static(Library, "NotCompiled", Object, Type, Type));
            CreateByType = Instance(Static(Library, "Create", Object, Type, Type));
            Other = Instance(Static(App, "Other", Object));
        }

        public CliTypeIdentity Foo { get; }
        public CliTypeIdentity Bar { get; }
        public CliTypeIdentity Spans { get; }
        public CliTypeIdentity Proxy { get; }
        public CliTypeIdentity Sealed { get; }
        public CliTypeIdentity Abstract { get; }
        public CliTypeIdentity NoConstructor { get; }
        public CliTypeIdentity Plain { get; }
        public EntityKey GenericPlaceholder { get; }
        public MethodInstanceModel TypePlaceholder { get; }
        public MethodInstanceModel InvalidGeneric { get; }
        public MethodInstanceModel NotCompiled { get; }
        public MethodInstanceModel CreateByType { get; }
        public MethodInstanceModel Other { get; }
        public List<ImmutableDictionary<int, AttributeCilFragment>> Rewrites { get; } = [];

        public MethodInstanceModel Generic(CliTypeIdentity interfaceType, CliTypeIdentity proxyType) =>
            new(_methods[GenericPlaceholder], Runtime.Generator, [interfaceType, proxyType], _methods[GenericPlaceholder].Signature);

        // A class in the loaded generated assembly for the pair; its constructor.
        public MethodInstanceModel Generate(CliTypeIdentity interfaceType, CliTypeIdentity proxyType)
        {
            var name = "generatedProxy_" + (_generated.Count + 1);
            var constructor = new MethodDefinitionModel(new(Generated, 0x06000000 + _nextMethod++), default, ".ctor", false,
                new MethodSignatureModel(CliValueKind.Void, []), 1)
            { IsPublic = true };
            var definition = new TypeDefinitionModel(new(Generated, 0x02000000 + _nextType++), "", name, false, [],
                [constructor.Key]);
            constructor = constructor with { DeclaringType = definition.Key };
            var identity = CliTypeIdentity.Named(Generated, "", name, false);
            _methods[constructor.Key] = constructor;
            _identities[definition.Key] = identity;
            _types[identity] = definition;
            _bases[identity] = proxyType;
            _interfaces[identity] = [interfaceType];
            _generated.Add(definition);
            return new(constructor, identity, [], constructor.Signature);
        }

        public ManagedMethodBody Body(string name, CilInstruction[] instructions, int locals = 0)
        {
            var method = Instance(Static(App, name, Int, Type, Type));
            var body = new CilMethodBody(method.Definition, 4, [.. Enumerable.Repeat(CliValueKind.ManagedReference, locals)],
                [.. instructions])
            { MethodInstance = method };
            var graph = new ControlFlowGraphBuilderFactory().Create().Build(body);
            var (blocks, instructionStacks) = Stacks(graph);
            var controlFlow = new ValidatedControlFlowGraph(graph, blocks, instructionStacks);
            _written[method.CanonicalName] = controlFlow;
            return new(method, controlFlow);
        }

        // The stack before each instruction and at each block's entry, for the straight-line bodies these cases build:
        // the type flow reads their depths.
        private (ImmutableDictionary<int, ImmutableArray<CliValueKind>>, ImmutableDictionary<int, ImmutableArray<CliValueKind>>)
            Stacks(ControlFlowGraph graph)
        {
            var depth = 0;
            var instructions = ImmutableDictionary.CreateBuilder<int, ImmutableArray<CliValueKind>>();
            var blocks = ImmutableDictionary.CreateBuilder<int, ImmutableArray<CliValueKind>>();
            foreach (var block in graph.Blocks)
            {
                blocks[block.Index] = [.. Enumerable.Repeat(CliValueKind.ManagedReference, depth)];
                foreach (var instruction in block.Instructions)
                {
                    instructions[instruction.Offset] = [.. Enumerable.Repeat(CliValueKind.ManagedReference, depth)];
                    depth += instruction.Operation switch
                    {
                        CilOperation.LoadTypeToken or CilOperation.LoadArgument or CilOperation.LoadInt32 => 1,
                        CilOperation.Pop or CilOperation.Return => -1,
                        CilOperation.Call => Called(instruction),
                        _ => 0,
                    };
                }
            }
            return (blocks.ToImmutable(), instructions.ToImmutable());
        }

        private int Called(CilInstruction instruction)
        {
            var method = Resolve(instruction)!;
            return (method.Signature.ReturnType == CliValueKind.Void ? 0 : 1) - method.Signature.ParameterTypes.Length;
        }

        public DispatchProxyReducer Reducer()
        {
            var planner = new DispatchProxyPlanner(this, this, this, this, DispatchProxy,
                ImmutableDictionary<AssemblyIdentity, MetadataReader>.Empty);
            var generated = new DispatchProxyGeneratedClasses(_generated, planner, this, this, this, this, this);
            var typeFlow = new DispatchProxyTypeFlow(this, this, new ConstantTypeNames([], this, Core), this,
                new AsWrittenMethodFinder(), CreateByType.Definition.Key);
            return new DispatchProxyReducer(this, GenericPlaceholder, new(TypePlaceholder.Definition.Key, [Type, Type]),
                InvalidGeneric, NotCompiled, planner, typeFlow, generated, Runtime, this);
        }

        public TypeDefinitionModel ResolveTypeIdentity(CliTypeIdentity identity) => _types[identity];

        public MethodDefinitionModel GetMethod(EntityKey key) => _methods[key];

        public ImmutableArray<CliTypeIdentity> GetInterfaces(CliTypeIdentity type) => _interfaces.GetValueOrDefault(type, []);

        public CliTypeIdentity? Resolve(CliTypeIdentity type) => _bases.GetValueOrDefault(type);

        public CliTypeIdentity GetTypeIdentity(EntityKey type) => _identities[type];

        public MethodInstanceModel ResolveMethodInstance(AssemblyIdentity source, int metadataToken, string methodDisplayName,
            int ilOffset, CliGenericContext? genericContext = null)
        {
            var method = _methods[new(source, metadataToken)];
            return new(method, _identities.GetValueOrDefault(method.DeclaringType, Object), [], method.Signature);
        }

        public CliTypeIdentity Resolve(CilInstruction instruction, MethodInstanceModel? methodInstance) =>
            ((CilOperand.TypeIdentity)instruction.Operand).Value;

        public MethodInstanceModel? Resolve(CilInstruction instruction) => (instruction.Operand as CilOperand.MethodInstance)?.Value;

        // Each body as written is the body built here; a method without one (a library call) has none to read.
        public ValidatedControlFlowGraph? Read(MethodInstanceModel method) => _written.GetValueOrDefault(method.CanonicalName);

        public CilMethodBody Rewrite(CilMethodBody body, ImmutableDictionary<int, AttributeCilFragment> replacements)
        {
            Rewrites.Add(replacements);
            return body;
        }

        private TypeDefinitionModel Definition(string name, bool valueType = false)
        {
            var definition = new TypeDefinitionModel(new(App, 0x02000000 + _nextType++), "Fx", name, valueType, [], []);
            var identity = CliTypeIdentity.Named(App, "Fx", name, valueType);
            _identities[definition.Key] = identity;
            _types[identity] = definition;
            return definition;
        }

        private CliTypeIdentity Interface(string name, MethodDefinitionModel method)
        {
            var definition = Definition(name) with { IsInterface = true, IsAbstract = true, Methods = [method.Key] };
            var identity = _identities[definition.Key];
            _types[identity] = definition;
            _methods[method.Key] = method with { DeclaringType = definition.Key };
            return identity;
        }

        private CliTypeIdentity Class(string name, CliTypeIdentity baseType, bool constructor, bool isSealed = false,
            bool isAbstract = false)
        {
            var definition = Definition(name);
            var methods = ImmutableArray<EntityKey>.Empty;
            if (constructor)
            {
                var ctor = new MethodDefinitionModel(new(App, 0x06000000 + _nextMethod++), definition.Key, ".ctor", false,
                    new MethodSignatureModel(CliValueKind.Void, []), 1)
                { IsPublic = true };
                _methods[ctor.Key] = ctor;
                methods = [ctor.Key];
            }
            var identity = _identities[definition.Key];
            _types[identity] = definition with { IsSealed = isSealed, IsAbstract = isAbstract, Methods = methods };
            _bases[identity] = baseType;
            return identity;
        }

        private MethodDefinitionModel Method(string name, CliTypeIdentity returned, params CliTypeIdentity[] parameters) =>
            new(new(App, 0x06000000 + _nextMethod++), default, name, false, new MethodSignatureModel(returned, [.. parameters]), 0)
            {
                IsPublic = true,
                IsVirtual = true,
                IsAbstract = true,
                IsNewSlot = true,
            };

        private MethodDefinitionModel Static(AssemblyIdentity assembly, string name, CliTypeIdentity returned,
            params CliTypeIdentity[] parameters)
        {
            var method = new MethodDefinitionModel(new(assembly, 0x06000000 + _nextMethod++), new(assembly, 0x02000100), name,
                true, new MethodSignatureModel(returned, [.. parameters]), 1)
            { IsPublic = true };
            _methods[method.Key] = method;
            return method;
        }

        private static MethodInstanceModel Instance(MethodDefinitionModel method) => new(method, Object, [], method.Signature);
    }
}
