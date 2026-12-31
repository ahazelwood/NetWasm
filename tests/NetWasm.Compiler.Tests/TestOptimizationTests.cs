// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using NetWasm.Compiler.ComponentModel;
using NetWasm.Compiler.Core;

namespace NetWasm.Compiler.Tests;

public sealed class TestOptimizationTests
{
    [Theory]
    [InlineData(null, FinalWasmOptimization.Oz)]
    [InlineData("", FinalWasmOptimization.Oz)]
    [InlineData("O3", FinalWasmOptimization.O3)]
    [InlineData("None", FinalWasmOptimization.None)]
    public void ParsesThePresetsName(string? value, FinalWasmOptimization expected) =>
        Assert.Equal(expected, TestOptimization.Parse(value));

    [Theory]
    [InlineData(null)]
    [InlineData("Tests.Compiles")]
    [InlineData("Tests.Compiles(optimize: True, target: Wasm32)")]
    [InlineData("Tests.Compiles(level: 3)")]
    [InlineData("Tests.Compiles(compressionLevel: None)")]
    public void ATestThatNamesNoLevelCompilesAtTheLanes(string? displayName) =>
        Assert.Equal(TestOptimization.Parse(Environment.GetEnvironmentVariable(TestOptimization.EnvironmentVariable)),
            TestOptimization.ForTest(displayName));

    [Theory]
    [InlineData("Tests.Compiles(optimization: O3)")]
    [InlineData("Tests.Compiles(target: Wasm64, level: Os)")]
    [InlineData("Tests.Compiles(preset: \"O1\", copies: False)")]
    [InlineData("Tests.Compiles(optimization: None)")]
    public void ATestThatNamesItsLevelMayNotCompileAtTheLanes(string displayName) =>
        Assert.Contains(displayName,
            Assert.Throws<InvalidOperationException>(() => TestOptimization.ForTest(displayName)).Message);

    [Theory]
    [InlineData(FinalWasmOptimization.O3)]
    public void AScenarioWithoutALevelFailsATestThatNamesOne(FinalWasmOptimization level)
    {
        var scenario = new CompilationScenario("Fixture", "", "EntryPoint", true, WasmTarget.Wasm32, 0, []);

        Assert.Contains($"(level: {level})",
            Assert.Throws<InvalidOperationException>(() => scenario.Optimization).Message);
        Assert.Equal(level, (scenario with { Optimization = level }).Optimization);
    }

    [Theory]
    [InlineData("o3")]
    [InlineData("3")]
    [InlineData("Fast")]
    public void RejectsWhatIsNotAPresetsName(string value) =>
        Assert.Contains(TestOptimization.EnvironmentVariable,
            Assert.Throws<InvalidOperationException>(() => TestOptimization.Parse(value)).Message);
}
