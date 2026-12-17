// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

namespace NetWasm.Compiler.Tests;

// The size helper pay-to-play tests measure with: it drops custom sections and only those, refuses bytes that are not
// a well-formed module instead of reading past them, and gives the same hello and the same cost on every compile.
public sealed class PayToPlaySizeTests
{
    private static readonly byte[] Header = [0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00];

    // A type section with one () -> () function type, and a custom section of the given name and payload.
    private static readonly byte[] TypeSection = [0x01, 0x04, 0x01, 0x60, 0x00, 0x00];

    private static byte[] Custom(string name, params byte[] payload)
    {
        var nameBytes = System.Text.Encoding.UTF8.GetBytes(name);
        return [0x00, (byte)(1 + nameBytes.Length + payload.Length), (byte)nameBytes.Length, .. nameBytes, .. payload];
    }

    [Fact]
    public void CustomSectionsAnywhereAreDroppedAndEveryOtherSectionIsKept()
    {
        byte[] module = [.. Header, .. Custom("name", 1, 2, 3), .. TypeSection, .. Custom("producers"),
            .. Custom("x", 9)];

        byte[] expected = [.. Header, .. TypeSection];
        Assert.Equal(expected, PayToPlaySize.WithoutCustomSections(module));
        var size = PayToPlaySize.Measure(module);
        Assert.Equal(module.Length, size.Raw);
        Assert.Equal(Header.Length + TypeSection.Length, size.WithoutCustomSections);
        Assert.Equal(64, size.Sha256.Length);
    }

    [Fact]
    public void AModuleWithoutCustomSectionsIsUnchanged()
    {
        byte[] module = [.. Header, .. TypeSection];

        Assert.Equal(module, PayToPlaySize.WithoutCustomSections(module));
        Assert.Equal(Header, PayToPlaySize.WithoutCustomSections([.. Header]));
    }

    [Fact]
    public void ASectionSizeWrittenInMoreBytesThanItNeedsIsRead()
    {
        // A size of 4 written in five bytes, as some producers pad it.
        byte[] padded = [0x01, 0x84, 0x80, 0x80, 0x80, 0x00, 0x01, 0x60, 0x00, 0x00];

        byte[] expected = [.. Header, .. padded];
        Assert.Equal(expected, PayToPlaySize.WithoutCustomSections([.. Header, .. padded, .. Custom("name")]));
    }

    // Each case is named by its shape alone: a byte array in a test's name is shortened, and a shortened name can't be
    // selected again by name.
    private static readonly Dictionary<string, byte[]> MalformedBytes = new()
    {
        ["empty"] = [],
        ["short header"] = [0x00, 0x61, 0x73],
        ["wrong magic"] = [0x00, 0x61, 0x73, 0x6E, 0x01, 0x00, 0x00, 0x00],
        ["wrong version"] = [0x00, 0x61, 0x73, 0x6D, 0x02, 0x00, 0x00, 0x00],
        ["no size"] = [.. Header, 0x01],
        ["size cut off"] = [.. Header, 0x00, 0x80],
        ["size past the end"] = [.. Header, 0x00, 0x05, 0x01],
        ["custom size past the end"] = [.. Header, 0x00, 0x7F],
        ["size over 32 bits"] = [.. Header, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0x1F],
        ["size of six bytes"] = [.. Header, 0x01, 0x80, 0x80, 0x80, 0x80, 0x80, 0x00],
        ["largest size"] = [.. Header, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F],
    };

    public static TheoryData<string> Malformed() => new(MalformedBytes.Keys);

    [Theory]
    [MemberData(nameof(Malformed))]
    public void BytesThatAreNotAWellFormedModuleAreRefused(string shape)
    {
        var bytes = MalformedBytes[shape];
        var error = Assert.Throws<InvalidDataException>(() => PayToPlaySize.WithoutCustomSections(bytes));
        Assert.False(string.IsNullOrEmpty(error.Message), shape);
        Assert.Throws<InvalidDataException>(() => PayToPlaySize.Measure(bytes));
    }

    [Fact]
    public void ArgumentsAreChecked()
    {
        Assert.Throws<ArgumentNullException>(() => PayToPlaySize.WithoutCustomSections(null!));
        Assert.Throws<ArgumentNullException>(() => PayToPlaySize.Measure(null!));
        Assert.Throws<ArgumentNullException>(() => PayToPlaySize.Compile(null!, "A.B"));
        Assert.Throws<ArgumentException>(() => PayToPlaySize.Compile("", ""));
        Assert.Throws<ArgumentNullException>(() => PayToPlaySize.CostPerType(null!, "A.B", 1, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => PayToPlaySize.CostPerType(Marked, "Sized.EntryPoint", -1, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => PayToPlaySize.CostPerType(Marked, "Sized.EntryPoint", 2, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => PayToPlaySize.CostPerType(Marked, "Sized.EntryPoint", 3, 2));
    }

    // Byte-identical checks rely on a compile giving the same module every time. Hello carries a name section in a
    // test compile, and the shipped part is what is left without it.
    [Fact]
    public void HelloIsTheSameOnEveryCompile()
    {
        var first = PayToPlaySize.CompileHello();
        var second = PayToPlaySize.CompileHello();

        Assert.Equal(first, second);
        var size = PayToPlaySize.Measure(first);
        Assert.Equal(size, PayToPlaySize.Hello());
        Assert.InRange(size.WithoutCustomSections, 1, size.Raw - 1);
        TestContext.Current.TestOutputHelper?.WriteLine($"hello {size}");
    }

    // Programs that mark n types for activation: the cost per type is positive, the same measured either way round
    // the range, and the part without custom sections costs no more than the raw module.
    [Fact]
    public void TheCostPerTypeIsMeasuredOnTheModule()
    {
        var cost = PayToPlaySize.CostPerType(Marked, "Sized.EntryPoint", 1, 3);

        Assert.True(cost.WithoutCustomSections > 0, $"cost {cost}");
        Assert.True(cost.Raw >= cost.WithoutCustomSections, $"cost {cost}");
        var one = PayToPlaySize.Measure(PayToPlaySize.Compile(Marked(1), "Sized.EntryPoint"));
        var three = PayToPlaySize.Measure(PayToPlaySize.Compile(Marked(3), "Sized.EntryPoint"));
        Assert.Equal(cost.WithoutCustomSections, (three.WithoutCustomSections - one.WithoutCustomSections) / 2.0);
        TestContext.Current.TestOutputHelper?.WriteLine($"one {one}; three {three}; per type {cost}");
    }

    private static string Marked(int count)
    {
        var classes = string.Join("\n", Enumerable.Range(0, count).Select(index => $"public class A{index} {{ }}"));
        var marks = string.Join("\n", Enumerable.Range(0, count).Select(index => $"Keep(typeof(A{index}));"));
        var activations = string.Join("\n", Enumerable.Range(0, count).Select(index =>
            $"total += Activator.CreateInstance(input > {index} ? typeof(A{index}) : typeof(A0)) is null ? 0 : 1;"));
        return $$"""
            using System;
            using System.Diagnostics.CodeAnalysis;
            using System.Runtime.CompilerServices;
            namespace Sized;
            {{classes}}
            public static class EntryPoint
            {
                [MethodImpl(MethodImplOptions.NoInlining)]
                private static void Keep(
                    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type type) { }

                public static int Run(int input)
                {
                    var total = 0;
                    {{marks}}
                    {{activations}}
                    return total;
                }
            }
            """;
    }
}
