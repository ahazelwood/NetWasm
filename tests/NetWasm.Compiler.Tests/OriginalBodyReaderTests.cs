// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using NetWasm.Compiler.Analysis.Activation;
using NetWasm.Compiler.ControlFlow;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Metadata;

namespace NetWasm.Compiler.Tests;

public sealed class OriginalBodyReaderTests
{
    private static readonly AssemblyIdentity Assembly = new("Reads");

    [Fact]
    public void ReadsAMethodsBodyAsItsIlHoldsIt()
    {
        var method = Method(1);
        var bodies = new Bodies();

        var graph = Reader(bodies).Read(method);

        Assert.NotNull(graph);
        Assert.Same(bodies.Read[0], graph.Graph.MethodBody);
        Assert.Equal([method.CanonicalName], bodies.Names);
    }

    // The IL never changes, so a second read in a later round is the first one's graph.
    [Fact]
    public void ReadsEachInstanceOnce()
    {
        var method = Method(1);
        var bodies = new Bodies();
        var reader = Reader(bodies);

        var first = reader.Read(method);
        var second = reader.Read(Method(1));

        Assert.Same(first, second);
        Assert.Single(bodies.Names);
    }

    // Instances of one definition are read apart: each instance's IL names its own arguments.
    [Fact]
    public void ReadsEachInstanceOfOneDefinitionApart()
    {
        var bodies = new Bodies();
        var reader = Reader(bodies);

        var ints = reader.Read(Method(1, Int32));
        var strings = reader.Read(Method(1, String));

        Assert.NotSame(ints, strings);
        Assert.Equal(2, bodies.Names.Count);
    }

    // A body the IL names a missing member in is the method's own failure, reported where it compiles: it is none to
    // read, and asking again does not read it again.
    [Fact]
    public void AnUnreadableBodyIsNoneAndReadOnce()
    {
        var bodies = new Bodies { Unreadable = true };
        var reader = Reader(bodies);

        Assert.Null(reader.Read(Method(1)));
        Assert.Null(reader.Read(Method(1)));
        Assert.Single(bodies.Names);
    }

    // A known-argument copy holds its method's IL: it is read as the method, once for both, without the constants the
    // copy's callers pass.
    [Fact]
    public void AKnownArgumentCopyIsReadAsItsMethod()
    {
        var method = Method(1);
        var copy = method with { KnownArguments = KnownArgumentSet.Of([new(0, KnownNull.Instance)]) };
        var bodies = new Bodies();
        var reader = Reader(bodies);

        var copied = reader.Read(copy);
        var original = reader.Read(method);

        Assert.Same(original, copied);
        Assert.Equal([method.CanonicalName], bodies.Names);
        Assert.Null(bodies.Read[0].MethodInstance!.KnownArguments);
    }

    [Fact]
    public void ANullMethodIsRejected()
    {
        Assert.Throws<ArgumentNullException>("method", () => Reader(new Bodies()).Read(null!));
    }

    // A generated program of 1,000 methods, read in three rounds as a reduction reads it: each body is read once, so the
    // reading is linear in the program however many rounds there are.
    [Fact]
    public void AThousandMethodsReadInThreeRoundsAreEachReadOnce()
    {
        var methods = Enumerable.Range(1, 1000).Select(token => Method(token)).ToArray();
        var bodies = new Bodies();
        var reader = Reader(bodies);

        for (var round = 0; round < 3; round++)
        {
            foreach (var method in methods)
            {
                Assert.NotNull(reader.Read(method));
            }
        }

        Assert.Equal(1000, bodies.Names.Count);
        Assert.Equal(1000, bodies.Names.Distinct(StringComparer.Ordinal).Count());
    }

    private static readonly CliTypeIdentity Int32 = CliTypeIdentity.FromStackKind(CliValueKind.I4);
    private static readonly CliTypeIdentity String = CliTypeIdentity.FromStackKind(CliValueKind.ManagedReference);

    private static OriginalBodyReader Reader(Bodies bodies) =>
        new(bodies, new ControlFlowGraphBuilderFactory().Create(), new Unchecked());

    private static MethodInstanceModel Method(int token, params CliTypeIdentity[] arguments)
    {
        var signature = MethodSignatureModel.Create(CliValueKind.Void);
        var definition = new MethodDefinitionModel(new(Assembly, 0x06000000 + token), new(Assembly, 0x02000001),
            "M" + token, true, signature, 0)
        {
            GenericArity = arguments.Length,
        };
        return new(definition, CliTypeIdentity.FromStackKind(CliValueKind.ManagedReference), [.. arguments], signature);
    }

    // The IL a method holds: a return.
    private sealed class Bodies : ICalleeMethodBodyReader
    {
        public bool Unreadable { get; init; }
        public List<string> Names { get; } = [];
        public List<CilMethodBody> Read { get; } = [];

        public bool TryReadMethodBody(MethodDefinitionModel method, [NotNullWhen(true)] out CilMethodBody? body) =>
            throw new NotSupportedException();

        public bool TryReadMethodBody(MethodInstanceModel method, [NotNullWhen(true)] out CilMethodBody? body)
        {
            Names.Add(method.CanonicalName);
            body = Unreadable ? null : new CilMethodBody(method.Definition, 0, [],
                [new CilInstruction(0, 1, CilOperation.Return, new CilOperand.None())])
            {
                MethodInstance = method,
            };
            if (body is not null)
            {
                Read.Add(body);
            }
            return body is not null;
        }
    }

    // A graph whose stacks no test reads.
    private sealed class Unchecked : ITypedStackValidator
    {
        public ValidatedControlFlowGraph Validate(ControlFlowGraph graph) => new(graph,
            ImmutableDictionary<int, ImmutableArray<CliValueKind>>.Empty,
            ImmutableDictionary<int, ImmutableArray<CliValueKind>>.Empty);
    }
}
