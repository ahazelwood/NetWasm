// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Collections.Immutable;
using NetWasm.Compiler.Analysis.Activation;
using NetWasm.Compiler.ControlFlow;
using NetWasm.Compiler.Core;

namespace NetWasm.Compiler.Tests;

public sealed class AsWrittenMethodFinderTests
{
    private static readonly AssemblyIdentity Assembly = new("Written");

    // A body the inliner left as it was holds its own IL only.
    [Fact]
    public void ABodyNothingWasCopiedIntoIsItsOwnMethod()
    {
        var method = Method(1);

        Assert.Equal([method], new AsWrittenMethodFinder().Find(Reached(method, [])));
    }

    // A body holds its own method's IL and every method's the inliner copied in, its own first, then by name, so each
    // compile reads them in one order.
    [Fact]
    public void ABodyHoldsItsOwnMethodThenEachCopiedMethodByName()
    {
        var method = Method(1);
        var later = Method(3, "Later");
        var earlier = Method(2, "Earlier");

        var found = new AsWrittenMethodFinder().Find(Reached(method, [later, earlier]));

        Assert.Equal([method, earlier, later], found);
    }

    [Fact]
    public void ANullBodyIsRejected()
    {
        Assert.Throws<ArgumentNullException>("reached", () => new AsWrittenMethodFinder().Find(null!).ToArray());
    }

    private static ManagedMethodBody Reached(MethodInstanceModel method, MethodInstanceModel[] copied)
    {
        var body = new CilMethodBody(method.Definition, 0, [], [new CilInstruction(0, 1, CilOperation.Return, new CilOperand.None())])
        {
            MethodInstance = method,
            InlinedInstances = ImmutableDictionary.CreateRange(StringComparer.Ordinal,
                copied.Select(instance => KeyValuePair.Create(instance.CanonicalName, instance))),
        };
        var graph = new ControlFlowGraphBuilderFactory().Create().Build(body);
        return new(method, new ValidatedControlFlowGraph(graph,
            ImmutableDictionary<int, ImmutableArray<CliValueKind>>.Empty,
            ImmutableDictionary<int, ImmutableArray<CliValueKind>>.Empty));
    }

    private static MethodInstanceModel Method(int token, string name = "Own")
    {
        var signature = MethodSignatureModel.Create(CliValueKind.Void);
        return new(new(new(Assembly, 0x06000000 + token), new(Assembly, 0x02000001), name, true, signature, 0),
            CliTypeIdentity.FromStackKind(CliValueKind.ManagedReference), [], signature);
    }
}
