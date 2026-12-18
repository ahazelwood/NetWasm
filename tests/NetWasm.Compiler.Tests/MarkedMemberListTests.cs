// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using NetWasm.Compiler.Analysis.Activation;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Metadata;

namespace NetWasm.Compiler.Tests;

// The member list's rules that need no compiled program: what a base type is marked with, and which of the core
// library's members a list may show.
public sealed class MarkedMemberListTests
{
    // DynamicallyAccessedMemberTypes as .NET defines them.
    [Theory]
    [InlineData(0, 0)]
    [InlineData(-1, -1)]
    // Public methods, fields, properties, events and interfaces carry to the base; constructors, nested types and
    // non-public members do not.
    [InlineData(0x0008 | 0x0020 | 0x0200 | 0x0800 | 0x2000, 0x0008 | 0x0020 | 0x0200 | 0x0800 | 0x2000)]
    [InlineData(0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0040 | 0x0080 | 0x0100 | 0x0400 | 0x1000, 0)]
    // Each *WithInherited request asks the same of every base type.
    [InlineData(0x4004, 0x4004)]
    [InlineData(0x8010, 0x8010)]
    [InlineData(0x10040, 0x10040)]
    [InlineData(0x20100, 0x20100)]
    [InlineData(0x40400, 0x40400)]
    [InlineData(0x81000, 0x81000)]
    [InlineData(0x100003, 0x100003)]
    [InlineData(0x200080, 0x200080)]
    // A bare *WithInherited bit still asks for its kind.
    [InlineData(0x8000, 0x8000 | 0x0010)]
    [InlineData(0x100000, 0x100000 | 0x0003)]
    public void ABaseTypeIsMarkedWithWhatItsDerivedTypesListsShow(int mask, int expected)
    {
        Assert.Equal(expected, MemberMask.Inherited(mask));
    }

    private static readonly AssemblyIdentity CoreLib = new("System.Private.CoreLib");

    private static EntityKey Key(int row) => new(CoreLib, 0x06000000 | row);

    private static ReflectableMethod Method(int row, string name, int access, int attributes = 0) =>
        new(Key(row), name, access | attributes, 0);

    // The core library's public (6), family (4) and family-or-assembly (5) members are kept; private (1), assembly (3),
    // family-and-assembly (2) and compiler-controlled (0) ones are NetWasm's own and are left out.
    [Fact]
    public void TheCoreLibraryShowsOnlyWhatAProgramCanName()
    {
        var methods = new[]
        {
            Method(1, "Public", 6), Method(2, "Family", 4), Method(3, "FamilyOrAssembly", 5), Method(4, "Private", 1),
            Method(5, "Assembly", 3), Method(6, "FamilyAndAssembly", 2), Method(7, "CompilerControlled", 0),
            Method(8, "get_Mixed", 6), Method(9, "set_Mixed", 3), Method(10, "get_Internal", 3),
            Method(11, "add_Shown", 6), Method(12, "remove_Shown", 3), Method(13, "raise_Shown", 1),
            Method(14, "add_Internal", 3), Method(15, "remove_Internal", 6),
        };
        var fields = new[]
        {
            new ReflectableField(new(CoreLib, 0x04000001), "PublicField", 6),
            new ReflectableField(new(CoreLib, 0x04000002), "FamilyField", 4 | 0x10),
            new ReflectableField(new(CoreLib, 0x04000003), "_private", 1),
            new ReflectableField(new(CoreLib, 0x04000004), "AssemblyField", 3),
        };
        var read = new ReflectableTypeMembers([.. methods], [.. fields],
            [
                new("Mixed", Key(8), Key(9)),
                new("Internal", Key(10), null),
                new("SetterOnlyHidden", null, Key(5)),
            ],
            [
                new("Shown", Key(11), Key(12), Key(13)),
                new("Internal", Key(14), Key(15), null),
            ],
            [
                new(new(CoreLib, 0x02000001), 0x2),
                new(new(CoreLib, 0x02000002), 0x3),
                new(new(CoreLib, 0x02000003), 0x4),
                new(new(CoreLib, 0x02000004), 0x5),
                new(new(CoreLib, 0x02000005), 0x6),
                new(new(CoreLib, 0x02000006), 0x7),
            ]);

        var visible = MarkedMemberList.Visible(read);

        Assert.Equal(["Public", "Family", "FamilyOrAssembly", "get_Mixed", "add_Shown", "remove_Internal"],
            visible.Methods.Select(method => method.Name));
        Assert.Equal(["PublicField", "FamilyField"], visible.Fields.Select(field => field.Name));
        // A property keeps its visible accessors, and one left with none is gone.
        var property = Assert.Single(visible.Properties);
        Assert.Equal(new ReflectableProperty("Mixed", Key(8), null), property);
        // An event needs its adder; its other accessors are kept only where visible.
        var @event = Assert.Single(visible.Events);
        Assert.Equal(new ReflectableEvent("Shown", Key(11), null, null), @event);
        // Nested public (2), family (4) and family-or-assembly (7) types.
        Assert.Equal([0x2, 0x4, 0x7], visible.NestedTypes.Select(nested => nested.Attributes));
    }
}
