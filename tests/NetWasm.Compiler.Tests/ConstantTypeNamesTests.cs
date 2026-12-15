// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using NetWasm.Compiler.Analysis.Activation;
using NetWasm.Compiler.Core;
using NetWasm.Compiler.Metadata;

namespace NetWasm.Compiler.Tests;

// A constant type name resolves at build time as the trimmer resolves it: an assembly-qualified name in its assembly, any
// other name in the calling assembly and then CoreLib; nested types joined with '+', arrays and closed generics built
// from their parts. A name that does not parse, names no type, or names a by-reference or pointer names nothing.
public sealed class ConstantTypeNamesTests
{
    private static readonly AssemblyIdentity App = new("App");
    private static readonly AssemblyIdentity Library = new("Library");
    private static readonly AssemblyIdentity CoreLib = new("CoreLib");

    private static readonly TypeDefinitionModel Widget = Type(App, 1, "Shop", "Widget");
    private static readonly TypeDefinitionModel Part = Type(App, 2, "", "Part") with { DeclaringType = Widget.Key };
    private static readonly TypeDefinitionModel Box = Type(App, 3, "Shop", "Box`1");
    private static readonly TypeDefinitionModel Other = Type(Library, 1, "Shop", "Widget");
    private static readonly TypeDefinitionModel Int32 = Type(CoreLib, 1, "System", "Int32");
    // A nested type whose enclosing type is not among the definitions keeps its own name.
    private static readonly TypeDefinitionModel Orphan = Type(App, 4, "Shop", "Orphan") with { DeclaringType = new(App, 0x02000099) };

    private readonly ConstantTypeNames _names = new([Widget, Part, Box, Other, Int32, Orphan], new Identities(), CoreLib);

    [Fact]
    public void ANameResolvesInTheCallerThenCoreLib()
    {
        Assert.Equal(Identity(Widget), _names.Resolve("Shop.Widget", App));
        Assert.Equal(Identity(Other), _names.Resolve("Shop.Widget", Library));
        Assert.Equal(Identity(Int32), _names.Resolve("System.Int32", App));
        Assert.Equal(Identity(Orphan), _names.Resolve("Shop.Orphan", App));
    }

    [Fact]
    public void AnAssemblyQualifiedNameResolvesInItsAssembly()
    {
        Assert.Equal(Identity(Other), _names.Resolve("Shop.Widget, Library", App));
        Assert.Equal(Identity(Widget), _names.Resolve("Shop.Widget, App, Version=1.0.0.0", Library));
        // Only in its assembly: CoreLib is not tried for it.
        Assert.Null(_names.Resolve("System.Int32, App", App));
    }

    [Fact]
    public void NestedArrayAndGenericNamesResolveFromTheirParts()
    {
        Assert.Equal(Identity(Part), _names.Resolve("Shop.Widget+Part", App));
        Assert.Equal(CliTypeIdentity.SzArray(Identity(Widget)), _names.Resolve("Shop.Widget[]", App));
        Assert.Equal(CliTypeIdentity.Array(Identity(Widget), 2), _names.Resolve("Shop.Widget[,]", App));
        Assert.Equal(CliTypeIdentity.GenericInstantiation(Identity(Box), [Identity(Int32)]),
            _names.Resolve("Shop.Box`1[[System.Int32, CoreLib]]", App));
    }

    [Theory]
    [InlineData("Shop.Missing")]
    [InlineData("Shop.Widget&")]
    [InlineData("Shop.Widget*")]
    [InlineData("Shop.Missing[]")]
    [InlineData("Shop.Missing[,]")]
    [InlineData("Shop.Box`1[[Shop.Missing]]")]
    [InlineData("Shop.Missing`1[[System.Int32]]")]
    [InlineData("Shop.Widget, Elsewhere")]
    [InlineData("[[not a name")]
    [InlineData("")]
    public void ANameNoTypeAnswersNamesNothing(string name)
    {
        Assert.Null(_names.Resolve(name, App));
    }

    [Fact]
    public void ANameIsRequired()
    {
        Assert.Throws<ArgumentNullException>(() => _names.Resolve(null!, App));
    }

    private static TypeDefinitionModel Type(AssemblyIdentity assembly, int row, string ns, string name) =>
        new(new(assembly, 0x02000000 + row), ns, name, false, [], []);

    private static CliTypeIdentity Identity(TypeDefinitionModel type) => CliTypeIdentity.FromDefinition(type);

    private sealed class Identities : ITypeIdentityResolver
    {
        private static readonly TypeDefinitionModel[] All = [Widget, Part, Box, Other, Int32, Orphan];

        public CliTypeIdentity GetTypeIdentity(EntityKey type) => Identity(All.Single(definition => definition.Key == type));
    }
}
