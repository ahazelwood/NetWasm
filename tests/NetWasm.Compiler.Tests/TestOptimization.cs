// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System.Text.RegularExpressions;
using NetWasm.Compiler.ComponentModel;

namespace NetWasm.Compiler.Tests;

// The preset that a corpus fixture or a compilation scenario naming none
// compiles at: Oz, or NETWASM_TEST_OPTIMIZATION's, so a lane runs every one of
// them at another preset against the same expectations. A test whose case names
// its preset may not read it: the O3 lane leaves such a case out
// (create-compiler-test-shard-filter.py), as one that does the same there.
internal static partial class TestOptimization
{
    public const string EnvironmentVariable = "NETWASM_TEST_OPTIMIZATION";

    private static readonly FinalWasmOptimization Lane =
        Parse(Environment.GetEnvironmentVariable(EnvironmentVariable));

    public static FinalWasmOptimization Default => ForTest(TestContext.Current.Test?.TestDisplayName);

    internal static FinalWasmOptimization ForTest(string? displayName) =>
        displayName is not null && NamedLevel().IsMatch(displayName)
            ? throw new InvalidOperationException(
                $"'{displayName}' names its level and also compiles at the lane's. Set Optimization, or name the parameter otherwise.")
            : Lane;

    // create-compiler-test-shard-filter.py has the same pattern.
    [GeneratedRegex(@"\b(?:optimization|optimizationLevel|preset|level): ""?(?:None|O[0-3sz])\b", RegexOptions.CultureInvariant)]
    private static partial Regex NamedLevel();

    internal static FinalWasmOptimization Parse(string? value) =>
        string.IsNullOrEmpty(value)
            ? FinalWasmOptimization.Oz
            : Enum.GetNames<FinalWasmOptimization>().Contains(value, StringComparer.Ordinal)
                ? Enum.Parse<FinalWasmOptimization>(value)
                : throw new InvalidOperationException(
                    $"{EnvironmentVariable} must be one of {string.Join(", ", Enum.GetNames<FinalWasmOptimization>())}");
}
