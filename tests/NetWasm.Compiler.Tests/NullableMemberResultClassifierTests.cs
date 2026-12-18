// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using NetWasm.Compiler.Analysis;
using NetWasm.Compiler.Core;
using static NetWasm.Compiler.Tests.ExecutionPlannerFixture;

namespace NetWasm.Compiler.Tests;

// A closed nullable result is boxed as its underlying scalar or struct.
public sealed class NullableMemberResultClassifierTests
{
    [Theory]
    [InlineData(CliValueKind.I4, (int)NullableMemberResult.Scalar)]
    [InlineData(CliValueKind.I8, (int)NullableMemberResult.Scalar)]
    [InlineData(CliValueKind.F4, (int)NullableMemberResult.Scalar)]
    [InlineData(CliValueKind.F8, (int)NullableMemberResult.Scalar)]
    [InlineData(CliValueKind.NativeInt, (int)NullableMemberResult.Unsupported)]
    [InlineData(CliValueKind.ManagedReference, (int)NullableMemberResult.Unsupported)]
    public void ScalarsOfAPreservedKindAreBoxedAndOthersAreNot(CliValueKind kind, int expected)
    {
        var f = new ExecutionPlannerFixture();
        var underlying = CliTypeIdentity.FromStackKind(kind);

        Assert.Equal((NullableMemberResult)expected, f.NullableResultClassifier().Classify(Nullable(f, underlying)));
        Assert.Empty(f.DefinitionLookups);
    }

    [Theory]
    [InlineData(false, (int)NullableMemberResult.Struct)]
    [InlineData(true, (int)NullableMemberResult.Unsupported)]
    public void AStructIsBoxedUnlessItIsByRefLike(bool byRefLike, int expected)
    {
        var f = new ExecutionPlannerFixture();
        var underlying = Type("Inner", valueType: true);
        f.Definitions[underlying] = f.RegisterType("Fixture.Inner") with { IsByRefLike = byRefLike };

        Assert.Equal((NullableMemberResult)expected, f.NullableResultClassifier().Classify(Nullable(f, underlying)));
    }

    [Fact]
    public void AnInstantiatedStructIsBoxedAndAnUnnamedOneIsNot()
    {
        var f = new ExecutionPlannerFixture();
        var pair = CliTypeIdentity.GenericInstantiation(Type("Pair`2", valueType: true), [Scalar, Scalar]);
        f.Definitions[pair] = f.RegisterType("Fixture.Pair`2");
        var classifier = f.NullableResultClassifier();

        Assert.Equal(NullableMemberResult.Struct, classifier.Classify(Nullable(f, pair)));
        Assert.Equal(NullableMemberResult.Unsupported, classifier.Classify(Nullable(f,
            CliTypeIdentity.Modified(Type("Inner", valueType: true), Type("IsConst"), isRequired: false))));
        Assert.Equal(new[] { pair }, f.DefinitionLookups);
    }

    [Fact]
    public void ANonNullableOrOpenTypeIsUnsupported()
    {
        var f = new ExecutionPlannerFixture();
        var classifier = f.NullableResultClassifier();
        var open = CliTypeIdentity.GenericInstantiation(Type("Nullable`1", true),
            [CliTypeIdentity.GenericParameter(false, 0)]);
        f.NullableTypes.Add(open, Scalar);

        Assert.Equal(NullableMemberResult.Unsupported, classifier.Classify(Type("Plain", valueType: true)));
        Assert.Equal(NullableMemberResult.Unsupported, classifier.Classify(Type("Reference")));
        Assert.Equal(NullableMemberResult.Unsupported, classifier.Classify(open));
        Assert.Empty(f.DefinitionLookups);
    }

    [Fact]
    public void MissingCollaboratorsAndTypesAreRejected()
    {
        var f = new ExecutionPlannerFixture();
        Assert.Throws<ArgumentNullException>(() => new NullableMemberResultClassifier(null!, f));
        Assert.Throws<ArgumentNullException>(() => new NullableMemberResultClassifier(f, null!));
        Assert.Throws<ArgumentNullException>(() => f.NullableResultClassifier().Classify(null!));
    }

    private static CliTypeIdentity Nullable(ExecutionPlannerFixture f, CliTypeIdentity underlying)
    {
        var nullable = CliTypeIdentity.GenericInstantiation(Type("Nullable`1", true), [underlying]);
        f.NullableTypes.Add(nullable, underlying);
        return nullable;
    }
}
