// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using NetWasm.Compiler.Analysis.Activation;
using NetWasm.Compiler.Core;

namespace NetWasm.Compiler.Tests;

// The values the type-set flow carries: two paths' sets of types unite, the same value stays, and any other pair is
// Unknown, which holds no types; equality compares every part.
public sealed class TypeSetValueTests
{
    private static readonly AssemblyIdentity Assembly = new("TypeSets");
    private static readonly CliTypeIdentity First = CliTypeIdentity.Named(Assembly, "Sets", "First", false);
    private static readonly CliTypeIdentity Second = CliTypeIdentity.Named(Assembly, "Sets", "Second", false);

    [Fact]
    public void SetsOfTypesUnite()
    {
        var joined = TypeSetValue.Of(First).Join(TypeSetValue.Of(Second));

        Assert.Equal(TypeSetKind.Types, joined.Kind);
        Assert.True(joined.Types.SetEquals([First, Second]));
        Assert.Equal(TypeSetValue.Of(First), TypeSetValue.Empty.Join(TypeSetValue.Of(First)));
    }

    [Fact]
    public void TheSameValueStaysAndAnyOtherPairIsUnknown()
    {
        Assert.Equal(TypeSetValue.Integer(3), TypeSetValue.Integer(3).Join(TypeSetValue.Integer(3)));
        Assert.Equal(TypeSetValue.OfText("a"), TypeSetValue.OfText("a").Join(TypeSetValue.OfText("a")));
        Assert.Equal(default, TypeSetValue.Integer(3).Join(TypeSetValue.Integer(4)));
        Assert.Equal(default, TypeSetValue.OfText("a").Join(TypeSetValue.Of(First)));
        Assert.Equal(default, TypeSetValue.Token(First).Join(TypeSetValue.Token(Second)));
        // Unknown holds no types, so a default value reads as an empty set rather than failing.
        Assert.Empty(default(TypeSetValue).Types);
    }

    // Two constant strings meet as both: Type.GetType then names every type either path could name, whichever one an
    // optimization level would have folded the value to.
    [Fact]
    public void StringsUnite()
    {
        var joined = TypeSetValue.OfText("a").Join(TypeSetValue.OfText("b"));

        Assert.Equal(TypeSetKind.String, joined.Kind);
        Assert.True(joined.Texts.SetEquals(["a", "b"]));
        Assert.Equal(joined, joined.Join(TypeSetValue.OfText("a")));
        Assert.NotEqual(TypeSetValue.OfText("a"), joined);
        Assert.Empty(default(TypeSetValue).Texts);
    }

    [Fact]
    public void EqualityComparesEveryPart()
    {
        object boxed = TypeSetValue.Of(First);

        Assert.True(boxed.Equals(TypeSetValue.Of(First)));
        Assert.False(boxed.Equals(TypeSetValue.Of(Second)));
        Assert.False(boxed.Equals("First"));
        Assert.Equal(TypeSetValue.Of(First).GetHashCode(), TypeSetValue.Of(First).GetHashCode());
        Assert.NotEqual(TypeSetValue.ArrayAt(1), TypeSetValue.ArrayAt(2));
        Assert.Equal(2, TypeSetValue.ArrayAt(2).Allocation);
    }
}
