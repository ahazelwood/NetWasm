// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using NetWasm.Compiler.Core;
using NetWasm.Compiler.Wasm.Emission.Instructions.Interop;

namespace NetWasm.Compiler.Wasm.Tests;

using static EmitterTestSupport;

public sealed class InteropTypeClassifierTests
{
    [Fact]
    public void ClassifiesOnlySupportedInteropShapes()
    {
        var stringType = CliTypeIdentity.Primitive(
            "string",
            CliValueKind.ManagedReference,
            isValueType: false);
        var bytes = CliTypeIdentity.SzArray(CliTypeIdentity.Primitive("u1", CliValueKind.I4));
        var jsObject = CliTypeIdentity.Named(
            Assembly,
            "System.Runtime.InteropServices.JavaScript",
            "JSObject",
            isValueType: false);
        var subscription = CliTypeIdentity.Named(
            Assembly,
            "System.Runtime.InteropServices.JavaScript",
            "JSSubscription",
            isValueType: false);

        Assert.True(InteropTypeClassifier.IsString(stringType));
        Assert.True(InteropTypeClassifier.IsValueArray(bytes));
        Assert.True(InteropTypeClassifier.IsJSObject(jsObject));
        Assert.True(InteropTypeClassifier.IsSubscription(subscription));
        Assert.True(InteropTypeClassifier.IsHostObject(jsObject));
        Assert.True(InteropTypeClassifier.IsHostObject(subscription));
        Assert.False(InteropTypeClassifier.IsHostObject(stringType));
        Assert.True(InteropTypeClassifier.IsValueArray(CliTypeIdentity.SzArray(
            CliTypeIdentity.Primitive("i4", CliValueKind.I4))));
        Assert.False(InteropTypeClassifier.IsValueArray(CliTypeIdentity.SzArray(stringType)));
    }

    // An export or callback parameter arrives as a number array's address and length, a reference's handle, a date's
    // milliseconds, a nullable's presence and value (a nullable date's value its milliseconds), or the scalar.
    [Fact]
    public void ParametersArriveAsTheirTransportKinds()
    {
        var number = CliTypeIdentity.Primitive("i4", CliValueKind.I4);
        var date = CliTypeIdentity.Named(Assembly, "System", "DateTime", isValueType: true);

        Assert.Equal([CliValueKind.NativeInt, CliValueKind.I4],
            InteropTypeClassifier.TransportKinds(CliTypeIdentity.SzArray(number), CliValueKind.I4));
        Assert.Equal([CliValueKind.I4], InteropTypeClassifier.TransportKinds(
            CliTypeIdentity.Primitive("string", CliValueKind.ManagedReference, isValueType: false),
            CliValueKind.ManagedReference));
        Assert.Equal([CliValueKind.F8], InteropTypeClassifier.TransportKinds(date, CliValueKind.ValueType));
        Assert.Equal([CliValueKind.I4, CliValueKind.I4],
            InteropTypeClassifier.TransportKinds(Nullable(number), CliValueKind.ValueType));
        Assert.Equal([CliValueKind.I4, CliValueKind.F8],
            InteropTypeClassifier.TransportKinds(Nullable(date), CliValueKind.ValueType));
        Assert.Equal([CliValueKind.F8], InteropTypeClassifier.TransportKinds(
            CliTypeIdentity.Primitive("f8", CliValueKind.F8), CliValueKind.F8));
    }

    // A converted result leaves as a nullable's record address or a date's milliseconds.
    [Fact]
    public void AConvertedResultLeavesAsItsRecordOrMilliseconds()
    {
        var date = CliTypeIdentity.Named(Assembly, "System", "DateTime", isValueType: true);

        Assert.Equal(CliValueKind.ManagedAddress, InteropTypeClassifier.ConvertedResultKind(Nullable(date)));
        Assert.Equal(CliValueKind.F8, InteropTypeClassifier.ConvertedResultKind(date));
    }

    private static CliTypeIdentity Nullable(CliTypeIdentity underlying) =>
        CliTypeIdentity.GenericInstantiation(
            CliTypeIdentity.Named(Assembly, "System", "Nullable`1", isValueType: true), [underlying]);
}
