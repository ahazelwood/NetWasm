// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using System;

namespace NetWasm.Compiler.ComponentModel;

public static class WasmOptToolRunnerFactory
{
    /// <summary>A runner for the native wasm-opt that gives it fewer threads when memory is short.</summary>
    public static IExternalToolRunner Create(IConfiguredExternalToolRunner tools) =>
        new ThreadLimitedToolRunner(tools, new WasmOptThreadLimitSelector(
            new AvailableMemoryReader(),
            Environment.ProcessorCount,
            Environment.GetEnvironmentVariable(WasmOptThreadLimitSelector.ThreadsVariable)));
}
