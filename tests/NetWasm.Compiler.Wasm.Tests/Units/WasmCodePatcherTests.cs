// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using NetWasm.Compiler.Wasm.Units;

namespace NetWasm.Compiler.Wasm.Tests.Units;

public sealed class WasmCodePatcherTests
{
    // A module with one type, two functions of it, their bodies and a custom section after them.
    private static readonly byte[] Module =
    [
        0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00,
        0x01, 0x04, 0x01, 0x60, 0x00, 0x00,             // type: () -> ()
        0x03, 0x03, 0x02, 0x00, 0x00,                   // functions: two of type 0
        0x0A, 0x08, 0x02,                               // code: two bodies
        0x02, 0x00, 0x0B,                               //   no locals, end
        0x03, 0x00, 0x01, 0x0B,                         //   no locals, nop, end
        0x00, 0x05, 0x04, 0x6E, 0x6F, 0x74, 0x65,       // custom "note", empty
    ];

    [Fact]
    public void ReplacesOneBodyAndKeepsEverythingElse()
    {
        var patched = WasmCodePatcher.ReplaceBodies(Module, new Dictionary<int, byte[]>
        {
            [1] = [0x00, 0x01, 0x01, 0x0B],
        });

        Assert.NotNull(patched);
        var bodies = WasmCodePatcher.Bodies(patched);
        Assert.Equal([[0x00, 0x0B], [0x00, 0x01, 0x01, 0x0B]], bodies!);
        Assert.Equal(Module[..19], patched![..19]);
        Assert.Equal(Module[^7..], patched[^7..]);
        Assert.Equal(Module.Length + 1, patched.Length);
    }

    [Fact]
    public void ReplacingABodyWithItselfGivesTheSameModule() =>
        Assert.Equal(Module, WasmCodePatcher.ReplaceBodies(Module, new Dictionary<int, byte[]>
        {
            [0] = [0x00, 0x0B],
        }));

    [Fact]
    public void RefusesAPositionPastTheDefinedFunctionsAndMalformedModules()
    {
        Assert.Null(WasmCodePatcher.ReplaceBodies(Module, new Dictionary<int, byte[]> { [2] = [0x00, 0x0B] }));
        Assert.Null(WasmCodePatcher.ReplaceBodies(Module.AsSpan(0, 24), new Dictionary<int, byte[]>()));
        Assert.Null(WasmCodePatcher.ReplaceBodies([1, 2, 3], new Dictionary<int, byte[]>()));
        Assert.Null(WasmCodePatcher.Bodies([1, 2, 3]));
    }

    private static readonly byte[] Header = [0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00];

    private static byte[] Section(byte id, params byte[] payload) => [id, (byte)payload.Length, .. payload];

    // Each malformed shape a module can take refuses the patch rather than guessing: an empty
    // function count, code for another number of functions, a body longer than its section,
    // trailing code bytes, an overlong LEB128, and no code at all.
    [Theory]
    [InlineData("function count")]
    [InlineData("code count")]
    [InlineData("other count")]
    [InlineData("long body")]
    [InlineData("trailing")]
    [InlineData("overlong")]
    [InlineData("no code")]
    public void RefusesEveryMalformedShapeToPatch(string damage)
    {
        byte[] functions = Section(0x03, 0x01, 0x00);
        byte[] module = damage switch
        {
            "function count" => [.. Header, .. Section(0x03)],
            "code count" => [.. Header, .. functions, .. Section(0x0A)],
            "other count" => [.. Header, .. functions, .. Section(0x0A, 0x02, 0x02, 0x00, 0x0B, 0x02, 0x00, 0x0B)],
            "long body" => [.. Header, .. functions, .. Section(0x0A, 0x01, 0x09, 0x00, 0x0B)],
            "trailing" => [.. Header, .. functions, .. Section(0x0A, 0x01, 0x02, 0x00, 0x0B, 0x00)],
            "overlong" => [.. Header, 0x01, 0x80, 0x80, 0x80, 0x80, 0x80],
            _ => [.. Header, .. functions],
        };

        Assert.Null(WasmCodePatcher.ReplaceBodies(module, new Dictionary<int, byte[]>()));
    }

    // A data section of four segments: passive "ab"; active at i32 16 "cdef"; active in memory 0 named, at i64 32,
    // "gh"; active at i32 -64 (a negative offset, sign-extended) "ij". The bytes start at module offset 13.
    private static readonly byte[] Data =
    [
        0x04,
        0x01, 0x02, (byte)'a', (byte)'b',
        0x00, 0x41, 0x10, 0x0B, 0x04, (byte)'c', (byte)'d', (byte)'e', (byte)'f',
        0x02, 0x00, 0x42, 0x20, 0x0B, 0x02, (byte)'g', (byte)'h',
        0x00, 0x41, 0x40, 0x0B, 0x02, (byte)'i', (byte)'j',
    ];

    // The program's bytes at an address lie in the module where an active data segment of memory 0 holds them all.
    [Theory]
    [InlineData(16, 4, 'c')]
    [InlineData(18, 2, 'e')]
    [InlineData(32, 2, 'g')]
    [InlineData(-64, 2, 'i')]
    public void FindsTheBytesAnActiveSegmentHolds(long address, int length, char first)
    {
        byte[] module = [.. Header, .. Section(0x0A, 0x00), .. Section(0x0B, Data)];

        var offset = WasmCodePatcher.DataOffset(module, address, length);

        Assert.NotNull(offset);
        Assert.Equal((byte)first, module[offset.Value]);
    }

    // Bytes no active segment holds whole, or a module that is not one, have no offset.
    [Theory]
    [InlineData("passive only")]
    [InlineData("past a segment")]
    [InlineData("negative length")]
    [InlineData("not a module")]
    [InlineData("no data")]
    [InlineData("section past the module")]
    [InlineData("no count")]
    [InlineData("unknown flags")]
    [InlineData("no memory")]
    [InlineData("no offset")]
    [InlineData("other offset")]
    [InlineData("no end")]
    [InlineData("other end")]
    [InlineData("overlong offset")]
    [InlineData("cut offset")]
    [InlineData("no length")]
    [InlineData("long data")]
    public void HasNoOffsetForBytesNoSegmentHoldsOrAMalformedModule(string damage)
    {
        var (address, length) = damage switch
        {
            "passive only" => (0L, 2),
            "past a segment" => (18L, 3),
            "negative length" => (16L, -1),
            _ => (16L, 1),
        };
        byte[] module = damage switch
        {
            "not a module" => [1, 2, 3, 4, 5, 6, 7, 8, 9],
            "no data" => [.. Header, .. Section(0x0A, 0x00)],
            "section past the module" => [.. Header, 0x0B, 0x09, 0x01],
            "no count" => [.. Header, .. Section(0x0B, 0x80)],
            "unknown flags" => [.. Header, .. Section(0x0B, 0x01, 0x03)],
            "no memory" => [.. Header, .. Section(0x0B, 0x01, 0x02)],
            "no offset" => [.. Header, .. Section(0x0B, 0x01, 0x00)],
            "other offset" => [.. Header, .. Section(0x0B, 0x01, 0x00, 0x23, 0x00, 0x0B, 0x00)],
            "no end" => [.. Header, .. Section(0x0B, 0x01, 0x00, 0x41, 0x10)],
            "other end" => [.. Header, .. Section(0x0B, 0x01, 0x00, 0x41, 0x10, 0x01, 0x00)],
            "overlong offset" => [.. Header, .. Section(0x0B, 0x01, 0x00, 0x42,
                0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x0B, 0x00)],
            "cut offset" => [.. Header, .. Section(0x0B, 0x01, 0x00, 0x41, 0x80)],
            "no length" => [.. Header, .. Section(0x0B, 0x01, 0x00, 0x41, 0x10, 0x0B)],
            "long data" => [.. Header, .. Section(0x0B, 0x01, 0x00, 0x41, 0x10, 0x0B, 0x05, 0x01)],
            _ => [.. Header, .. Section(0x0B, Data)],
        };

        Assert.Null(WasmCodePatcher.DataOffset(module, address, length));
    }

    [Theory]
    [InlineData("code count")]
    [InlineData("long body")]
    [InlineData("truncated")]
    [InlineData("no code")]
    public void RefusesEveryMalformedShapeToRead(string damage)
    {
        byte[] module = damage switch
        {
            "code count" => [.. Header, .. Section(0x0A)],
            "long body" => [.. Header, .. Section(0x0A, 0x01, 0x09, 0x00, 0x0B)],
            "truncated" => [.. Header, 0x0A, 0x09, 0x01],
            _ => [.. Header, .. Section(0x03, 0x01, 0x00)],
        };

        Assert.Null(WasmCodePatcher.Bodies(module));
    }
}
