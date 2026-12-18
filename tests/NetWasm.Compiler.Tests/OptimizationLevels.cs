// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using NetWasm.Compiler.ComponentModel;
using NetWasm.Compiler.Core;

namespace NetWasm.Compiler.Tests;

// The targets and levels a program ships at. A program has to answer alike at every one of them, so a test that checks
// what a program does runs at each.
internal static class OptimizationLevels
{
    internal static readonly (WasmTarget Target, FinalWasmOptimization Optimization)[] Every =
    [
        (WasmTarget.Wasm32, FinalWasmOptimization.None),
        (WasmTarget.Wasm32, FinalWasmOptimization.O0),
        (WasmTarget.Wasm32, FinalWasmOptimization.O1),
        (WasmTarget.Wasm32, FinalWasmOptimization.O2),
        (WasmTarget.Wasm32, FinalWasmOptimization.O3),
        (WasmTarget.Wasm32, FinalWasmOptimization.Os),
        (WasmTarget.Wasm32, FinalWasmOptimization.Oz),
        (WasmTarget.Wasm64, FinalWasmOptimization.O0),
        (WasmTarget.Wasm64, FinalWasmOptimization.Oz),
    ];
}
