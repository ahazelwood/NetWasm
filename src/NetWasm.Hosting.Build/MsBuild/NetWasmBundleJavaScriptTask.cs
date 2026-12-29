// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using Microsoft.Build.Framework;
using NetWasm.Hosting.Build.JavaScript;

namespace NetWasm.Hosting.Build.MsBuild;

public sealed class NetWasmBundleJavaScriptTask : Microsoft.Build.Utilities.Task
{
    private readonly IJavaScriptBundler _bundler;

    public NetWasmBundleJavaScriptTask()
        : this(new StampedJavaScriptBundler(new ProcessJavaScriptBundler()))
    {
    }

    internal NetWasmBundleJavaScriptTask(IJavaScriptBundler bundler)
    {
        _bundler = bundler ?? throw new ArgumentNullException(nameof(bundler));
    }

    [Required] public string NodePath { get; set; } = string.Empty;
    [Required] public string CommandPath { get; set; } = string.Empty;
    [Required] public string EntryPath { get; set; } = string.Empty;
    [Required] public string OutputPath { get; set; } = string.Empty;
    [Required] public string Platform { get; set; } = string.Empty;
    public bool Minify { get; set; }
    // The host of a worker of the same program, which then shares the page's code. Both or neither.
    public string WorkerEntryPath { get; set; } = string.Empty;
    public string WorkerOutputPath { get; set; } = string.Empty;

    [Output] public string BundlePath { get; private set; } = string.Empty;

    public override bool Execute()
    {
        try
        {
            var request = new JavaScriptBundleRequest(
                Path.GetFullPath(NodePath),
                Path.GetFullPath(CommandPath),
                Path.GetFullPath(EntryPath),
                Path.GetFullPath(OutputPath),
                Platform,
                Minify)
            {
                Worker = WorkerEntryPath.Length == 0 && WorkerOutputPath.Length == 0
                    ? null
                    : new(Path.GetFullPath(WorkerEntryPath), Path.GetFullPath(WorkerOutputPath)),
            };
            _bundler.Bundle(request);
            BundlePath = request.OutputPath;
            return true;
        }
        catch (Exception exception)
        {
            Log.LogError($"NWSDK140: {TaskFailureText.Describe(exception)}");
            return false;
        }
    }
}
