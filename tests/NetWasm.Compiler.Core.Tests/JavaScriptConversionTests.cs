// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using NetWasm.Compiler.Core;

namespace NetWasm.Compiler.Core.Tests;

// Each value that crosses a JavaScript boundary as a host handle, its manifest type and its conversions.
public sealed class JavaScriptConversionTests
{
    private static readonly AssemblyIdentity Assembly = new("NetWasm.CoreLib");
    private static readonly CliTypeIdentity Object =
        CliTypeIdentity.Primitive("object", CliValueKind.ManagedReference, isValueType: false);
    private static readonly CliTypeIdentity String =
        CliTypeIdentity.Primitive("string", CliValueKind.ManagedReference, isValueType: false);
    private static readonly CliTypeIdentity JSObject =
        CliTypeIdentity.Named(Assembly, "System.Runtime.InteropServices.JavaScript", "JSObject", isValueType: false);
    private static readonly CliTypeIdentity Exception =
        CliTypeIdentity.Named(Assembly, "System", "Exception", isValueType: false);

    public static TheoryData<string, string, string> HandleValues => new()
    {
        { "object", "any", "Object" },
        { "exception", "error", "Exception" },
        { "string[]", "string[]", "Strings" },
        { "JSObject[]", "object[]", "Objects" },
        { "object[]", "any[]", "Array" },
    };

    [Theory]
    [MemberData(nameof(HandleValues))]
    public void AHandleValueCrossesWithItsOwnConversion(string name, string abiType, string suffix)
    {
        var type = Type(name);

        Assert.True(JavaScriptConversion.IsHandleValue(type));
        Assert.Equal(abiType, JavaScriptConversion.HandleAbiType(type));
        Assert.Equal("To" + suffix, JavaScriptConversion.ToManaged(type));
        Assert.Equal("From" + suffix, JavaScriptConversion.FromManaged(type));
    }

    // A number, or an array of something no handle carries, needs no conversion.
    [Fact]
    public void AValueThatIsNoHandleHasNoConversion()
    {
        var number = CliTypeIdentity.Primitive("i4", CliValueKind.I4);
        foreach (var type in new[] { number, CliTypeIdentity.SzArray(number), CliTypeIdentity.SzArray(Exception) })
        {
            Assert.False(JavaScriptConversion.IsHandleValue(type));
            Assert.Null(JavaScriptConversion.ToManaged(type));
            Assert.Null(JavaScriptConversion.FromManaged(type));
        }
    }

    private static CliTypeIdentity Type(string name) => name switch
    {
        "object" => Object,
        "exception" => Exception,
        "string[]" => CliTypeIdentity.SzArray(String),
        "JSObject[]" => CliTypeIdentity.SzArray(JSObject),
        "object[]" => CliTypeIdentity.SzArray(Object),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };
}
