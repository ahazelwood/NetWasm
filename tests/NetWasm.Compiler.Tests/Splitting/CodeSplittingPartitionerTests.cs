// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Metadata;
using NetWasm.Compiler.Pipeline;
using NetWasm.Compiler.Splitting;
using NetWasm.Compiler.Symbols;
using NetWasm.TestInfrastructure;
using AssemblyIdentity = NetWasm.Compiler.Core.AssemblyIdentity;

namespace NetWasm.Compiler.Tests.Splitting;

// The partitioner reads a LoadAsync call's arguments back from its IL, and a forwarder's attribute from metadata: the
// shapes here are the ones a C# compile seldom gives it.
public sealed class CodeSplittingPartitionerTests
{
    private static readonly AssemblyIdentity Assembly = new("Split");
    private static readonly MethodDefinitionModel LoadAsync = Method(1, "LoadAsync", CliValueKind.ManagedReference,
        CliValueKind.ManagedReference, CliValueKind.ManagedReference);
    private static readonly MethodDefinitionModel Lambda = Method(2, "<Run>b__0_0", CliValueKind.I4, isStatic: false);
    private static readonly MethodDefinitionModel Delegate = Method(3, ".ctor", CliValueKind.Void, isStatic: false,
        CliValueKind.ManagedReference, CliValueKind.NativeInt);
    private static readonly MethodDefinitionModel CallDirect = Method(4, "CallDirect", CliValueKind.Void);
    private static readonly MethodDefinitionModel CallDirectVirtual = Method(5, "CallDirectVirtual", CliValueKind.Void);
    private static readonly MethodDefinitionModel ContextsMayChange = Method(6, "ContextsMayChange", CliValueKind.I4);
    private static readonly MethodDefinitionModel Body = Method(7, "Body", CliValueKind.Void, isStatic: false);
    private static readonly MethodDefinitionModel Named = Method(8, "Run", CliValueKind.I4);
    private static readonly MethodDefinitionModel Instance = Method(9, "Count", CliValueKind.I4, isStatic: false);
    private static readonly IReadOnlyDictionary<EntityKey, MethodDefinitionModel> Methods =
        new[] { LoadAsync, Lambda, Delegate, CallDirect, CallDirectVirtual, ContextsMayChange, Body, Named, Instance }
            .ToDictionary(method => method.Key);

    // Each instruction an argument is made of says what it takes from the stack and leaves; any other ends the read.
    [Fact]
    public void ArgumentsAreReadBackByWhatEachInstructionTakesAndLeaves()
    {
        var none = new Branches();
        foreach (var operation in Enum.GetValues<CilOperation>())
        {
            // An argument of one instruction ends where it does; one that leaves nothing or takes more is not whole.
            var read = CodeSplittingPartitioner.BeforeArguments([Op(operation)], none, 0, 1, Methods);
            Assert.True(read is null or -1, operation.ToString());
        }
        Assert.Equal(-1, CodeSplittingPartitioner.BeforeArguments([Op(CilOperation.LoadInt32)], none, 0, 1, Methods));
        Assert.Null(CodeSplittingPartitioner.BeforeArguments([Op(CilOperation.Nop)], none, 0, 1, Methods));
        Assert.Equal(0, CodeSplittingPartitioner.BeforeArguments([Op(CilOperation.Nop)], none, 0, 0, Methods));

        // A call's effect is its callee's: its parameters, `this` for an instance method, and a result unless void.
        CilInstruction Calls(CilOperation operation, MethodDefinitionModel method) =>
            Op(operation, new CilOperand.Entity(method.Key));
        Assert.Equal(-1, CodeSplittingPartitioner.BeforeArguments([Calls(CilOperation.Call, Named)], none, 0, 1, Methods));
        Assert.Equal(-1, CodeSplittingPartitioner.BeforeArguments(
            [Op(CilOperation.LoadArgument), Calls(CilOperation.CallVirtual, Instance)], none, 1, 1, Methods));
        Assert.Equal(-1, CodeSplittingPartitioner.BeforeArguments(
            [Op(CilOperation.LoadInt32), Op(CilOperation.LoadArgument), Calls(CilOperation.Call, Body)], none, 2, 1, Methods));
        Assert.Equal(-1, CodeSplittingPartitioner.BeforeArguments(
            [Op(CilOperation.LoadNull), Op(CilOperation.LoadFunction), Calls(CilOperation.NewObject, Delegate)],
            none, 2, 1, Methods));
        Assert.Equal(0, CodeSplittingPartitioner.BeforeArguments(
            [Op(CilOperation.LoadInt32), Op(CilOperation.LoadInt32), Op(CilOperation.LoadInt32), Op(CilOperation.Add)],
            none, 3, 1, Methods));
        // A callee the program does not define, or an operand that names none, has no effect known here.
        Assert.Null(CodeSplittingPartitioner.BeforeArguments(
            [Op(CilOperation.Call, new CilOperand.Entity(new(Assembly, 0x06000099)))], none, 0, 1, Methods));
        Assert.Null(CodeSplittingPartitioner.BeforeArguments([Op(CilOperation.Call)], none, 0, 1, Methods));
        // Fewer values than asked for, or a branch from outside into them, is no whole argument.
        Assert.Null(CodeSplittingPartitioner.BeforeArguments([Op(CilOperation.LoadInt32)], none, 0, 2, Methods));
        Assert.Null(CodeSplittingPartitioner.BeforeArguments([Op(CilOperation.LoadInt32)], new Branches((0, 0)), 0, 1, Methods));
    }

    // A closure's delegate, a cached static lambda's, and an await's request before the call all give the piece; a
    // delegate also stored elsewhere, one made by no ldftn, or a name read through an unknown instruction do not.
    [Fact]
    public void ACallGivesItsPieceOnlyWhenItsBodyIsALambdaMadeAtTheCall()
    {
        var none = new Branches();
        CilInstruction[] closure =
        [
            Op(CilOperation.LoadString, new CilOperand.UserString("charts")),
            Op(CilOperation.LoadLocal),
            Op(CilOperation.LoadFunction, new CilOperand.Entity(Lambda.Key)),
            Op(CilOperation.NewObject, new CilOperand.Entity(Delegate.Key)),
        ];
        Assert.Equal(("charts", Lambda.Key, null), Match([.. closure, Load()], none));

        CilInstruction[] cached =
        [
            Op(CilOperation.LoadString, new CilOperand.UserString("maps")),
            Op(CilOperation.LoadStaticField, Field("<>9__0_0")),
            Op(CilOperation.Duplicate),
            Op(CilOperation.BranchIfTrue, new CilOperand.BranchTarget(99)),
            Op(CilOperation.Pop),
            Op(CilOperation.LoadStaticField, Field("<>9")),
            Op(CilOperation.LoadFunction, new CilOperand.Entity(Lambda.Key)),
            Op(CilOperation.NewObject, new CilOperand.Entity(Delegate.Key)),
            Op(CilOperation.Duplicate),
            Op(CilOperation.StoreStaticField, Field("<>9__0_0")),
        ];
        Assert.Equal(("maps", Lambda.Key, null), Match([.. cached, Load()], none));

        var stored = Match([.. closure, Op(CilOperation.Duplicate), Op(CilOperation.StoreStaticField, Field("s_saved")), Load()], none);
        Assert.Contains("also stored in a field", stored.Reason, StringComparison.Ordinal);
        var unnamed = Match([.. closure, Op(CilOperation.Duplicate), Op(CilOperation.StoreStaticField), Load()], none);
        Assert.Contains("also stored in a field", unnamed.Reason, StringComparison.Ordinal);

        var made = Match([Op(CilOperation.NewObject, new CilOperand.Entity(Delegate.Key)), Load()], none);
        Assert.Contains("not a delegate made at the call", made.Reason, StringComparison.Ordinal);

        var unread = Match(
        [
            Op(CilOperation.LoadString, new CilOperand.UserString("charts")),
            Op(CilOperation.LoadLocal),
            Op(CilOperation.Duplicate),
            Op(CilOperation.LoadFunction, new CilOperand.Entity(Lambda.Key)),
            Op(CilOperation.NewObject, new CilOperand.Entity(Delegate.Key)),
            Load(),
        ], none);
        Assert.Contains("not a constant string", unread.Reason, StringComparison.Ordinal);

        // An await's request comes between the arguments and the call: CallDirectVirtual's, or CallDirect's after its
        // ldftn, with or without the separate body's guard before it.
        var request = Op(CilOperation.LoadFunction, new CilOperand.Entity(LoadAsync.Key));
        Assert.Equal("charts", Match([.. closure, Call(CallDirectVirtual), Load()], none).Piece);
        Assert.Equal("charts", Match([.. closure, request, Call(CallDirect), Load()], none).Piece);
        Assert.Equal("charts", Match(
        [
            .. closure,
            Call(ContextsMayChange),
            Op(CilOperation.BranchIfTrue, new CilOperand.BranchTarget(99)),
            Op(CilOperation.LoadInt32),
            Call(Body),
            Op(CilOperation.Branch, new CilOperand.BranchTarget(99)),
            request,
            Call(CallDirect),
            Load(),
        ], none).Piece);
        Assert.Equal("charts", Match(
        [
            .. closure,
            Call(ContextsMayChange),
            Op(CilOperation.BranchIfTrue, new CilOperand.BranchTarget(99)),
            Op(CilOperation.LoadInt32),
            Op(CilOperation.CallVirtual, new CilOperand.Entity(Body.Key)),
            Op(CilOperation.Branch, new CilOperand.BranchTarget(99)),
            request,
            Call(CallDirect),
            Load(),
        ], none).Piece);
        // A guard that is not the lowering's leaves the request's instructions where they are, and the read fails.
        Assert.Null(Match(
        [
            .. closure,
            Call(Named),
            Op(CilOperation.BranchIfTrue, new CilOperand.BranchTarget(99)),
            Op(CilOperation.LoadInt32),
            Call(Body),
            Op(CilOperation.Branch, new CilOperand.BranchTarget(99)),
            request,
            Call(CallDirect),
            Load(),
        ], none).Piece);
        Assert.Null(Match([.. closure, Op(CilOperation.LoadInt32), Call(CallDirect), Load()], none).Piece);
        Assert.Null(Match([Call(CallDirect), Load()], none).Piece);
    }

    [Theory]
    [InlineData("charts", true)]
    [InlineData("a-1", true)]
    [InlineData("9", true)]
    [InlineData("", false)]
    [InlineData("-charts", false)]
    [InlineData("Charts", false)]
    [InlineData("charts_2", false)]
    public void APieceNameIsOneTo64LowercaseLettersDigitsAndHyphens(string name, bool valid)
    {
        Assert.Equal(valid, CodeSplittingPartitioner.IsPieceName(name));
        Assert.False(CodeSplittingPartitioner.IsPieceName(new string('a', 65)));
        Assert.True(CodeSplittingPartitioner.IsPieceName(new string('a', 64)));
    }

    // A forwarder's attribute is found by its name and namespace, and read as its two parameter names; an attribute
    // the build cannot read, or one naming parameters the method does not have in that order, is reported.
    [Fact]
    public void AForwardersAttributeNamesItsPieceAndBodyParameters()
    {
        var (reader, tokens, image) = Read();
        using (image)
        {
            Assert.Equal((2, null), CodeSplittingPartitioner.ReadForwarder(reader, tokens["Good"], 4));
            Assert.Equal((null, null), CodeSplittingPartitioner.ReadForwarder(reader, tokens["Unmarked"], 2));
            Assert.Equal((null, null), CodeSplittingPartitioner.ReadForwarder(reader, 0x02000001, 2));
            Assert.Equal((null, null), CodeSplittingPartitioner.ReadForwarder(reader, 0x06000FFF, 2));
            Assert.Equal((null, "its attribute could not be read."), CodeSplittingPartitioner.ReadForwarder(reader, tokens["Prolog"], 1));
            Assert.Equal((null, "its attribute could not be read."), CodeSplittingPartitioner.ReadForwarder(reader, tokens["Truncated"], 1));
            Assert.Equal((null, "it has no parameter named 'name'."), CodeSplittingPartitioner.ReadForwarder(reader, tokens["NoPiece"], 2));
            Assert.Equal((null, "it has no parameter named 'work'."), CodeSplittingPartitioner.ReadForwarder(reader, tokens["NoBody"], 2));
            Assert.Contains("does not come right after", CodeSplittingPartitioner.ReadForwarder(reader, tokens["Spaced"], 3).Reason,
                StringComparison.Ordinal);
        }
    }

    private const string ForwarderSource = """
        using System;

        namespace NetWasm.Splitting
        {
            [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
            public sealed class LazyLoadForwarderAttribute : Attribute
            {
                public LazyLoadForwarderAttribute(string piece, string body) { }
                public LazyLoadForwarderAttribute(int marker) { }
            }

            [AttributeUsage(AttributeTargets.Method)]
            public sealed class LazyLoadForwarderAttribute<T> : Attribute { }

            [AttributeUsage(AttributeTargets.Method)]
            public sealed class OtherAttribute : Attribute { }
        }

        namespace Elsewhere
        {
            [AttributeUsage(AttributeTargets.Method)]
            public sealed class LazyLoadForwarderAttribute : Attribute
            {
                public LazyLoadForwarderAttribute(string piece, string body) { }
            }
        }

        public static class Forwarders
        {
            [NetWasm.Splitting.LazyLoadForwarder("piece", "body")]
            public static void Good(string piece, Func<int> body, int first, int second) { }

            [NetWasm.Splitting.LazyLoadForwarder<int>]
            [Elsewhere.LazyLoadForwarder("piece", "body")]
            [NetWasm.Splitting.Other]
            public static void Unmarked(string piece, Func<int> body) { }

            [NetWasm.Splitting.LazyLoadForwarder(0x12345678)]
            public static void Prolog(string piece) { }

            [NetWasm.Splitting.LazyLoadForwarder(0x7F7F7F7F)]
            public static void Truncated(string piece) { }

            [NetWasm.Splitting.LazyLoadForwarder("name", "body")]
            public static void NoPiece(string piece, Func<int> body) { }

            [NetWasm.Splitting.LazyLoadForwarder("piece", "work")]
            public static void NoBody(string piece, Func<int> body) { }

            [NetWasm.Splitting.LazyLoadForwarder("piece", "body")]
            public static void Spaced(string piece, int between, Func<int> body) { }
        }
        """;

    // The forwarders compiled; the attribute marked 0x12345678 gets a prolog other than 1, which C# never writes.
    private static (MetadataReader Reader, Dictionary<string, int> Tokens, PEReader Image) Read()
    {
        var compilation = CSharpCompilation.Create("Forwarders", [CSharpSyntaxTree.ParseText(ForwarderSource)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "System.Runtime.dll"))],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        var bytes = stream.ToArray();
        byte[] marked = [1, 0, 0x78, 0x56, 0x34, 0x12];
        var at = bytes.AsSpan().IndexOf(marked);
        Assert.True(at >= 0 && bytes.AsSpan(at + 1).IndexOf(marked) < 0);
        bytes[at] = 2;
        var image = new PEReader(ImmutableArray.Create(bytes));
        var reader = image.GetMetadataReader();
        var tokens = new Dictionary<string, int>();
        foreach (var handle in reader.MethodDefinitions)
            tokens.TryAdd(reader.GetString(reader.GetMethodDefinition(handle).Name), MetadataTokens.GetToken(handle));
        return (reader, tokens, image);
    }

    private static (string? Piece, EntityKey Lambda, string? Reason) Match(CilInstruction[] instructions, IIncomingBranches branches) =>
        CodeSplittingPartitioner.Match([.. instructions], branches, instructions.Length - 1, Methods,
            operand => operand is CilOperand.UserString { Value: var name } ? name : null);

    // A field is named here by a user string, which the test's field reader answers with.
    private static CilOperand.UserString Field(string name) => new CilOperand.UserString(name);

    private static CilInstruction Load() => Call(LoadAsync);

    private static CilInstruction Call(MethodDefinitionModel method) => Op(CilOperation.Call, new CilOperand.Entity(method.Key));

    private static CilInstruction Op(CilOperation operation, CilOperand? operand = null) =>
        new(0, 1, operation, operand ?? new CilOperand.None());

    private static MethodDefinitionModel Method(int row, string name, CliValueKind result, bool isStatic = true,
        params CliValueKind[] parameters) =>
        new(new(Assembly, 0x06000000 + row), new(Assembly, 0x02000001), name, isStatic,
            MethodSignatureModel.Create(result, parameters), 1);

    private static MethodDefinitionModel Method(int row, string name, CliValueKind result, params CliValueKind[] parameters) =>
        Method(row, name, result, true, parameters);

    private sealed class Branches(params (int First, int Last)[] entered) : IIncomingBranches
    {
        public bool EnteredFromOutside(int first, int last) => entered.Contains((first, last));
    }
}

// The partition of a compiled program, with its inputs varied: what the program pins stays in the main module, a
// core library without the splitting types splits nothing, and a piece the analysis cannot take or that keeps no
// method is the compiler's to report.
public sealed class CodeSplittingPartitionTests
{
    private const string Source = """
        using System.Runtime.CompilerServices;
        using System.Threading.Tasks;
        using NetWasm.Splitting;

        public static class Charts
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            public static int Draw(int points) => points * 7 + 1;
        }

        public static class EntryPoint
        {
            public static int Run(int input) =>
                LazyModule.LoadAsync("charts", () => Charts.Draw(input)).GetAwaiter().GetResult();
        }
        """;

    [Fact]
    public void APieceTakesItsLambdaAndWhatOnlyItReachesButNotWhatTheProgramPins()
    {
        using var compiled = Compiled.Create();
        var plan = Assert.Single(compiled.Partition().Pieces);
        Assert.Equal("charts", plan.Name);
        var lambda = Assert.Single(plan.Roots);
        Assert.Contains(lambda, plan.Methods);
        Assert.Contains(compiled.Draw, plan.Methods);

        var draw = compiled.Program.Methods[compiled.Draw].Method;
        foreach (var pinned in new[]
                 {
                     compiled.Program with { ModuleInitializers = [compiled.Draw] },
                     compiled.Program with { NativeCallbacks = ImmutableDictionary<string, MethodInstanceModel>.Empty.Add("draw", draw) },
                     compiled.Program with { HostCallbacks = [new(compiled.Draw, 0, draw, "draw")] },
                 })
        {
            Assert.DoesNotContain(compiled.Draw, Assert.Single(compiled.Partition(program: pinned).Pieces).Methods);
        }
    }

    [Fact]
    public void ACoreLibraryWithoutTheSplittingTypesOrTheirHelpersSplitsNothingOrIsTheCompilers()
    {
        using var compiled = Compiled.Create();
        var lazyModule = compiled.Type("LazyModule");
        var lazyHost = compiled.Type("LazyModuleHost");
        MetadataCompilationSnapshot Without(TypeDefinitionModel type, Func<string, bool>? keep = null) =>
            compiled.Metadata with
            {
                Types = keep is null
                    ? compiled.Metadata.Types.Remove(type)
                    : compiled.Metadata.Types.Replace(type, type with
                    {
                        Methods = [.. type.Methods.Where(key => keep(compiled.MethodName(key)))],
                    }),
            };

        Assert.Same(CodeSplittingPartition.Empty, compiled.Partition(Without(lazyModule)));
        Assert.Same(CodeSplittingPartition.Empty, compiled.Partition(Without(lazyHost)));
        // A program that calls no LoadAsync splits nothing, and needs no thrower.
        var noCalls = compiled.Program with
        {
            Methods = compiled.Program.Methods.RemoveRange(compiled.Program.Methods.Keys.Where(key => compiled.MethodName(key) == "Run")),
        };
        Assert.Equal(new CodeSplittingPartition([], null),
            compiled.Partition(Without(lazyHost, name => name != "ThrowNotLoaded"), noCalls));

        foreach (var helper in new[] { "ThrowNotLoaded", "Unknown" })
        {
            var exception = Assert.Throws<CompilerException>(() => compiled.Partition(Without(lazyHost, name => name != helper)));
            Assert.Equal(DiagnosticCode.CompilerInvariant, exception.Diagnostic.Code);
            Assert.Contains($"lacks {helper}", exception.Diagnostic.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void APieceTheAnalysisCannotTakeIsTheCompilersAndOneThatKeepsNothingIsReported()
    {
        using var compiled = Compiled.Create();
        var failing = Assert.Throws<CompilerException>(() => compiled.Partition(analysis: new Analysis(_ =>
            throw new CompilerException(new CompilerDiagnostic(DiagnosticCode.CompilerInvariant, "no closure")))));
        Assert.Contains("'charts' could not be analyzed on its own: no closure", failing.Diagnostic.Message, StringComparison.Ordinal);
        Assert.IsType<CompilerException>(failing.InnerException);

        // Everything runs before the piece loads, and its lambda compiled into its caller: the piece keeps nothing.
        var lambda = Assert.Single(Assert.Single(compiled.Partition().Pieces).Roots);
        var inlined = compiled.Program with { Methods = compiled.Program.Methods.Remove(lambda) };
        var empty = Assert.Single(compiled.Partition(program: inlined, analysis: new Analysis(_ => compiled.Program)).Pieces);
        Assert.Empty(empty.Methods);
        Assert.Contains(compiled.Logs.Entries, entry => entry.Message.Contains("'charts' is empty", StringComparison.Ordinal));
    }

    // A body only IL, not C#, writes: one lambda passed to two LoadAsync calls roots both pieces, so it is neither's and
    // stays in the main module; and a delegate also stored in a field, named by a field instance or by a field the
    // compile does not define, or not named at all, is reported.
    [Fact]
    public void ALambdaTwoPiecesShareStaysInTheMainModuleAndAStoredOneIsReported()
    {
        using var compiled = Compiled.Create();
        var reader = new RewrittenRun(compiled.Bodies, run =>
        {
            CilInstruction Find(Func<CilInstruction, bool> match) => run.Instructions.FirstOrDefault(match) ??
                throw new InvalidOperationException(string.Join("\n", run.Instructions.Select(i => $"{i.Operation} {i.Operand}")));
            var call = Find(instruction => instruction.Operation == CilOperation.Call &&
                instruction.Operand is CilOperand.MethodInstance { Value.Definition.Name: "LoadAsync" });
            var function = Find(instruction => instruction.Operation == CilOperation.LoadFunction);
            var constructed = run.Instructions[run.Instructions.IndexOf(function) + 1];
            var field = compiled.Metadata.Assemblies.SelectMany(assembly => assembly.Fields.Values).First();
            CilOperand[] stores =
            [
                new CilOperand.FieldInstance(new(field, CliTypeIdentity.Named(Assembly, "", "Holder", false), CliTypeIdentity.FromStackKind(CliValueKind.ManagedReference))),
                new CilOperand.Entity(new(new AssemblyIdentity("Elsewhere"), field.Key.MetadataToken)),
                new CilOperand.Entity(new(field.Key.Assembly, 0x04FFFFFF)),
                new CilOperand.None(),
            ];
            List<(CilOperation Operation, CilOperand Operand)> code = [];
            void Load(string piece, CilOperand? store = null)
            {
                code.Add((CilOperation.LoadString, new CilOperand.UserString(piece)));
                code.Add((CilOperation.LoadNull, new CilOperand.None()));
                code.Add((function.Operation, function.Operand));
                code.Add((constructed.Operation, constructed.Operand));
                if (store is not null)
                {
                    code.Add((CilOperation.Duplicate, new CilOperand.None()));
                    code.Add((CilOperation.StoreStaticField, store));
                }
                code.Add((call.Operation, call.Operand));
                code.Add((CilOperation.Pop, new CilOperand.None()));
            }
            Load("charts");
            Load("maps");
            foreach (var store in stores) Load("stored", store);
            code.Add((CilOperation.LoadInt32, new CilOperand.ConstantI4(0)));
            code.Add((CilOperation.Return, new CilOperand.None()));
            return run with { Instructions = [.. code.Select((op, at) => new CilInstruction(at, at + 1, op.Operation, op.Operand))] };
        });

        var partition = compiled.Partition(bodies: reader);

        Assert.Equal(["charts", "maps"], partition.Pieces.Select(piece => piece.Name));
        var lambda = Assert.Single(partition.Pieces[0].Roots);
        Assert.Equal([lambda], partition.Pieces[1].Roots);
        Assert.All(partition.Pieces, piece => Assert.DoesNotContain(lambda, piece.Methods));
        Assert.Equal(4, compiled.Logs.Entries.Count(entry => entry.Message.Contains("also stored in a field", StringComparison.Ordinal)));
    }

    private static readonly AssemblyIdentity Assembly = new("Partition");

    private sealed class RewrittenRun(IMethodBodyReaderFactory inner, Func<CilMethodBody, CilMethodBody> rewrite) :
        IMethodBodyReaderFactory
    {
        public IMethodBodyReader Create(MetadataCompilationSnapshot snapshot, bool wholeProgramSuspension = false) =>
            new Reader(inner.Create(snapshot, wholeProgramSuspension), rewrite);

        private sealed class Reader(IMethodBodyReader inner, Func<CilMethodBody, CilMethodBody> rewrite) : IMethodBodyReader
        {
            public CilMethodBody ReadMethodBody(MethodDefinitionModel method) => Rewrite(inner.ReadMethodBody(method));

            public CilMethodBody ReadMethodBody(MethodInstanceModel method) => Rewrite(inner.ReadMethodBody(method));

            private CilMethodBody Rewrite(CilMethodBody body) =>
                body.Method.Name == "Run" && body.Method.Key.Assembly.Name == "Partition" ? rewrite(body) : body;
        }
    }

    private sealed class Compiled : IDisposable
    {
        private readonly TestAssets _assets;
        private readonly ServiceProvider _services;
        private readonly IMetadataCompilationLease _lease;

        private Compiled(TestAssets assets, ServiceProvider services, IMetadataCompilationLease lease,
            CompilationPreparation preparation, ReachableProgram program)
        {
            _assets = assets;
            _services = services;
            _lease = lease;
            Preparation = preparation;
            Program = program;
            Draw = program.Methods.Single(pair => pair.Value.Method.Definition.Name == "Draw").Key;
        }

        public CapturingLogs Logs { get; } = new();

        public MetadataCompilationSnapshot Metadata => _lease.Snapshot;

        public CompilationPreparation Preparation { get; }

        public ReachableProgram Program { get; }

        public EntityKey Draw { get; }

        public static Compiled Create()
        {
            var assets = TestAssets.Create();
            var options = new CompilerOptions(assets.CompileOptimizedSource("Partition", Source), [assets.CoreLib],
                "EntryPoint", "Run", []) { CodeSplitting = true };
            var services = new ServiceCollection().AddNetWasmCompiler().BuildServiceProvider();
            var program = services.GetRequiredService<INetWasmCompiler>().Compile(options).Program;
            var lease = services.GetRequiredService<IMetadataCompilationLoader>().Load(options.EntryAssemblyPath, options.ReferencePaths);
            var preparation = services.GetRequiredService<ICompilationPreparationBuilder>().Prepare(lease.Snapshot, options);
            return new(assets, services, lease, preparation, program);
        }

        public TypeDefinitionModel Type(string name) =>
            Metadata.Types.Single(type => type.Namespace == "NetWasm.Splitting" && type.Name == name);

        public string MethodName(EntityKey key) => Metadata.Methods.Single(method => method.Key == key).Name;

        public IMethodBodyReaderFactory Bodies => _services.GetRequiredService<IMethodBodyReaderFactory>();

        public CodeSplittingPartition Partition(MetadataCompilationSnapshot? metadata = null, ReachableProgram? program = null,
            ICompilationAnalysisBuilder? analysis = null, IMethodBodyReaderFactory? bodies = null) =>
            new CodeSplittingPartitioner(
                    analysis ?? _services.GetRequiredService<ICompilationAnalysisBuilder>(),
                    bodies ?? Bodies,
                    _services.GetRequiredService<IMethodInstanceResolverFactory>(),
                    _services.GetRequiredService<ISymbolFormatterFactory>(),
                    new IncomingBranchesFactory(),
                    Logs)
                .Partition(metadata ?? Metadata, Preparation, program ?? Program);

        public void Dispose()
        {
            _lease.Dispose();
            _services.Dispose();
            _assets.Dispose();
        }
    }

    private sealed class Analysis(Func<MetadataCompilationSnapshot, ReachableProgram> analyze) : ICompilationAnalysisBuilder
    {
        public CompilationAnalysis Analyze(MetadataCompilationSnapshot metadata, CompilationPreparation preparation,
            CodeSplittingStubs? stubs = null) => new(analyze(metadata));
    }

    private sealed class CapturingLogs : ILogger<CodeSplittingPartitioner>
    {
        public ConcurrentQueue<(LogLevel Level, EventId Id, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Enqueue((logLevel, eventId, formatter(state, exception)));
    }
}
